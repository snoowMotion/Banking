using BudgetTenable.Api.Data;
using BudgetTenable.Api.Services;
using BudgetTenable.Core.Budget;
using BudgetTenable.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace BudgetTenable.Api.Endpoints;

public sealed record DeferredAccountSummary(int AccountId, string AccountLabel, int CutoffDay, int DebitDay, DeferredCycle? Closed, DeferredCycle Open);

/// <summary>Règle d'un compte à débit différé ; deux jours nuls désactivent le débit différé.</summary>
public sealed record DeferredInput(int? CutoffDay, int? DebitDay);

/// <param name="Flagged">Opérations existantes classées « carte » à l'activation, pour que l'encours ne démarre pas à zéro.</param>
public sealed record DeferredSaved(DeferredAccountSummary? Summary, int Flagged);

/// <summary>
/// Débit différé : les paiements par carte d'un compte sont regroupés jusqu'à un jour du mois, puis prélevés d'un coup.
/// Cette vue de trésorerie est indépendante du budget, qui reste calculé à la date d'achat.
/// </summary>
public static class DeferredEndpoints
{
    public static void MapDeferred(this IEndpointRouteBuilder api)
    {
        api.MapGet("/deferred", async (BudgetDbContext db, IClock clock, CancellationToken ct) =>
        {
            var accounts = await db.Accounts.AsNoTracking()
                .Where(a => a.DeferredCutoffDay != null && a.DeferredDebitDay != null).OrderBy(a => a.Id).ToListAsync(ct);
            var result = new List<DeferredAccountSummary>();
            foreach (var a in accounts) result.Add(await SummaryAsync(db, a, clock.Today, ct));
            return Results.Ok(result);
        });

        api.MapPut("/accounts/{id:int}/deferred", async (int id, DeferredInput? input, BudgetDbContext db, IClock clock, CancellationToken ct) =>
        {
            var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (account is null) return Results.NotFound();

            if (input?.CutoffDay is null && input?.DebitDay is null)
            {
                account.DeferredCutoffDay = null;
                account.DeferredDebitDay = null;
                await db.Transactions.Where(t => t.AccountId == id && t.IsCardPayment).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsCardPayment, false), ct);
                await db.SaveChangesAsync(ct);
                return Results.Ok(new DeferredSaved(null, 0));
            }
            if (input?.CutoffDay is not { } cutoff || input.DebitDay is not { } debit || !DeferredRule.IsValid(cutoff, debit))
                return BudgetEndpoints.Bad("Les jours de clôture et de prélèvement doivent être compris entre 1 et 28.");

            var wasDeferred = account.IsDeferred;
            account.DeferredCutoffDay = cutoff;
            account.DeferredDebitDay = debit;

            // À l'activation seulement : les dépenses déjà saisies sur ce compte, dans les cycles encore à prélever, deviennent des
            // paiements par carte (hors charges fixes, qui sont prélevées). Un nouveau réglage ne reprend pas les choix déjà faits.
            var flagged = 0;
            var today = clock.Today;
            if (!wasDeferred)
            {
                var from = new DeferredRule(cutoff, debit).WindowStart(today);
                var fixedIds = await db.Categories.Where(c => c.Group == CategoryGroup.Fixe).Select(c => c.Id).ToListAsync(ct);
                var candidates = await db.Transactions
                    .Where(t => t.AccountId == id && !t.IsCardPayment && !t.IsInternalTransfer && t.Amount < 0 && t.BookingDate >= from
                        && (t.CategoryId == null || !fixedIds.Contains(t.CategoryId)))
                    .ToListAsync(ct);
                foreach (var t in candidates) t.IsCardPayment = true;
                flagged = candidates.Count;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new DeferredSaved(await SummaryAsync(db, account, today, ct), flagged));
        });
    }

    private static async Task<DeferredAccountSummary> SummaryAsync(BudgetDbContext db, Account a, DateOnly today, CancellationToken ct)
    {
        var rule = new DeferredRule(a.DeferredCutoffDay!.Value, a.DeferredDebitDay!.Value);
        var from = rule.WindowStart(today);
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => t.AccountId == a.Id && t.IsCardPayment && !t.IsInternalTransfer && t.BookingDate >= from)
            .Select(t => new { t.BookingDate, t.Amount })
            .ToListAsync(ct);
        var s = rule.Summarize(rows.Select(r => new CardEntry(r.BookingDate, r.Amount)), today);
        return new DeferredAccountSummary(a.Id, a.Label, rule.CutoffDay, rule.DebitDay, s.Closed, s.Open);
    }
}
