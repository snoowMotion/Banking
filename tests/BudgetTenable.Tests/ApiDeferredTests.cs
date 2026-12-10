using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BudgetTenable.Tests;

public class ApiDeferredTests
{
    // 3 décembre 2026 : la veille du prélèvement du 4.
    private static AppFactory Factory() => new() { Now = new DateTimeOffset(2026, 12, 3, 11, 0, 0, TimeSpan.Zero) };
    private const int Commun = 2;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<JsonElement> Add(HttpClient c, string date, decimal amount, int account, string? category = "shop", bool? isCard = null) =>
        await Json(await c.PostAsJsonAsync("/api/transactions", new { date, amount, categoryId = category, note = "test", accountId = account, isCard }));

    private static Task<HttpResponseMessage> SetRule(HttpClient c, int account, int? cutoff, int? debit) =>
        c.PutAsJsonAsync($"/api/accounts/{account}/deferred", new { cutoffDay = cutoff, debitDay = debit });

    private static async Task<JsonElement> Deferred(HttpClient c) => await Json(await c.GetAsync("/api/deferred"));

    [Fact]
    public async Task Enabling_validates_the_days_and_flags_the_recent_spending_but_not_fixed_charges_or_old_entries()
    {
        using var f = Factory();
        var c = await f.LoggedInAsync();
        await Add(c, "2026-10-15", -99m, Commun);                 // avant la fenêtre : ignorée
        await Add(c, "2026-11-30", -50m, Commun);
        await Add(c, "2026-12-01", -20m, Commun);
        await Add(c, "2026-12-02", -10m, Commun);
        await Add(c, "2026-11-30", -959m, Commun, "immo");        // charge fixe : prélevée, pas une carte
        await Add(c, "2026-11-25", 8m, Commun);                   // crédit : pas une dépense

        Assert.Equal(HttpStatusCode.BadRequest, (await SetRule(c, Commun, 0, 4)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRule(c, Commun, 1, 29)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRule(c, Commun, 1, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetRule(c, 99, 1, 4)).StatusCode);
        Assert.Empty((await Deferred(c)).EnumerateArray());

        var saved = await Json(await SetRule(c, Commun, 1, 4));
        Assert.Equal(3, saved.GetProperty("flagged").GetInt32());

        var list = (await Deferred(c)).EnumerateArray().ToArray();
        var d = Assert.Single(list);
        Assert.Equal(Commun, d.GetProperty("accountId").GetInt32());
        var closed = d.GetProperty("closed");
        Assert.Equal("2026-12-01", closed.GetProperty("closesOn").GetString());
        Assert.Equal("2026-12-04", closed.GetProperty("debitOn").GetString());
        Assert.Equal("2026-12-03", closed.GetProperty("transferOn").GetString());
        Assert.Equal(70m, closed.GetProperty("amount").GetDecimal());
        Assert.Equal(2, closed.GetProperty("count").GetInt32());
        var open = d.GetProperty("open");
        Assert.Equal("2027-01-04", open.GetProperty("debitOn").GetString());
        Assert.Equal(10m, open.GetProperty("amount").GetDecimal());

        // Réactiver ne reprend pas ce que l'utilisateur a pu décocher.
        var accounts = await Json(await c.GetAsync("/api/accounts"));
        var commun = accounts.EnumerateArray().Single(a => a.GetProperty("id").GetInt32() == Commun);
        Assert.Equal(1, commun.GetProperty("deferredCutoffDay").GetInt32());
        Assert.Equal(4, commun.GetProperty("deferredDebitDay").GetInt32());
    }

    [Fact]
    public async Task A_new_entry_on_a_deferred_account_is_a_card_payment_unless_unchecked_and_other_accounts_are_untouched()
    {
        using var f = Factory();
        var c = await f.LoggedInAsync();
        await SetRule(c, Commun, 1, 4);

        var card = await Add(c, "2026-12-02", -15m, Commun);
        var debit = await Add(c, "2026-12-02", -62m, Commun, "eau", isCard: false);    // prélèvement : immédiat
        var perso = await Add(c, "2026-12-02", -7m, 1);
        Assert.True(card.GetProperty("isCard").GetBoolean());
        Assert.False(debit.GetProperty("isCard").GetBoolean());
        Assert.False(perso.GetProperty("isCard").GetBoolean());

        var d = Assert.Single((await Deferred(c)).EnumerateArray());
        Assert.Equal(15m, d.GetProperty("open").GetProperty("amount").GetDecimal());

        // « Carte » se corrige après coup, y compris sur une opération venue de la banque.
        var id = debit.GetProperty("id").GetInt32();
        var edited = await Json(await c.PutAsJsonAsync($"/api/transactions/{id}", new { date = "2026-12-02", amount = -62m, categoryId = "eau", note = "test", accountId = Commun, isCard = true }));
        Assert.True(edited.GetProperty("isCard").GetBoolean());
        d = Assert.Single((await Deferred(c)).EnumerateArray());
        Assert.Equal(77m, d.GetProperty("open").GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task The_budget_still_counts_the_purchase_by_its_own_date_not_by_the_debit_date()
    {
        using var f = Factory();
        var c = await f.LoggedInAsync();
        await SetRule(c, Commun, 1, 4);
        await Add(c, "2026-11-30", -40m, Commun);                 // période 2026-11 (28 nov. → 27 déc.), prélevée le 4 déc.

        var before = await Json(await c.GetAsync("/api/periods/2026-10"));
        var after = await Json(await c.GetAsync("/api/periods/2026-11"));
        Assert.Equal(0m, before.GetProperty("variableSpent").GetDecimal());
        Assert.Equal(40m, after.GetProperty("variableSpent").GetDecimal());
    }

    [Fact]
    public async Task Disabling_clears_the_rule_and_the_card_flags()
    {
        using var f = Factory();
        var c = await f.LoggedInAsync();
        await SetRule(c, Commun, 1, 4);
        await Add(c, "2026-12-02", -15m, Commun);

        var off = await Json(await SetRule(c, Commun, null, null));
        Assert.Equal(0, off.GetProperty("flagged").GetInt32());
        Assert.Empty((await Deferred(c)).EnumerateArray());
        var t = (await Json(await c.GetAsync("/api/transactions?limit=10"))).GetProperty("items")[0];
        Assert.False(t.GetProperty("isCard").GetBoolean());
    }

    [Fact]
    public async Task Reconciling_a_card_entry_with_the_bank_line_keeps_the_purchase_date()
    {
        using var f = new AppFactory { Now = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero) };
        var c = await f.LoggedInAsync();
        await SetRule(c, 1, 1, 4);
        var manual = await Add(c, "2026-10-30", -86.25m, 1);

        var preview = await Json(await c.PostAsJsonAsync("/api/paste/preview", new { text = PastedStatementParserTests.Sample, accountId = 1 }));
        var sephora = preview.GetProperty("items").EnumerateArray().ToArray()[1];
        Assert.Equal("reconcile", sephora.GetProperty("kind").GetString());

        var result = await Json(await c.PostAsJsonAsync("/api/paste/commit", new
        {
            accountId = 1,
            items = new[]
            {
                new
                {
                    date = sephora.GetProperty("date").GetString(),
                    label = sephora.GetProperty("label").GetString(),
                    detail = (string?)null,
                    bankCategory = sephora.GetProperty("bankCategory").GetString(),
                    paymentMethod = sephora.GetProperty("paymentMethod").GetString(),
                    pending = sephora.GetProperty("pending").GetBoolean(),
                    amount = sephora.GetProperty("amount").GetDecimal(),
                    providerId = sephora.GetProperty("providerId").GetString(),
                    action = "reconcile",
                    reconcileId = (int?)manual.GetProperty("id").GetInt32(),
                    categoryId = (string?)"shop",
                    newCategoryKey = (string?)null,
                    @internal = false,
                },
            },
        }));
        Assert.Equal(1, result.GetProperty("reconciled").GetInt32());

        var t = (await Json(await c.GetAsync("/api/transactions?limit=10"))).GetProperty("items")[0];
        Assert.Equal("2026-10-30", t.GetProperty("date").GetString());          // la date de la banque (1er nov.) n'écrase pas celle de l'achat
        Assert.False(t.GetProperty("isManual").GetBoolean());
        Assert.True(t.GetProperty("isCard").GetBoolean());
    }

    [Fact]
    public async Task The_period_actual_carries_the_card_shift_but_the_budget_balance_does_not_move()
    {
        // 10 décembre : le cycle de novembre (jusqu'au 1er déc.) a été prélevé le 4.
        using var f = new AppFactory { Now = new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.Zero) };
        var c = await f.LoggedInAsync();
        await SetRule(c, Commun, 1, 4);
        await Add(c, "2026-11-15", -100m, Commun);                          // période précédente, prélevé le 4 déc. : déjà sorti
        await Add(c, "2026-11-30", -50m, Commun);                           // dans la période, prélevé le 4 déc. : déjà sorti
        await Add(c, "2026-12-05", -30m, Commun);                           // dans la période, prélevé le 4 janv. : encore à la banque
        await Add(c, "2026-12-06", -25m, Commun, isCard: false);            // immédiat : pas de décalage
        await Add(c, "2026-12-05", -12m, 1);                                // autre compte : pas de décalage

        var p = await Json(await c.GetAsync("/api/periods/2026-11"));
        var actual = p.GetProperty("actual");
        Assert.Equal(30m, actual.GetProperty("cardPending").GetDecimal());
        Assert.Equal(100m, actual.GetProperty("cardEarlier").GetDecimal());
        Assert.Equal(-70m, actual.GetProperty("cardShift").GetDecimal());
        Assert.Equal(0m, p.GetProperty("planned").GetProperty("cardShift").GetDecimal());

        // Le budget reste à la date d'achat : 50 + 30 + 25 + 12 dépensés, et le reste du mois est celui d'avant.
        Assert.Equal(117m, p.GetProperty("variableSpent").GetDecimal());
        Assert.Equal(p.GetProperty("balance").GetDecimal() - 70m, actual.GetProperty("afterSaving").GetDecimal());

        // Sans débit différé réglé, aucun décalage.
        await SetRule(c, Commun, null, null);
        var off = await Json(await c.GetAsync("/api/periods/2026-11"));
        Assert.Equal(0m, off.GetProperty("actual").GetProperty("cardShift").GetDecimal());
        Assert.Equal(off.GetProperty("balance").GetDecimal(), off.GetProperty("actual").GetProperty("afterSaving").GetDecimal());
    }
}
