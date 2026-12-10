using BudgetTenable.Core.Domain;

namespace BudgetTenable.Core.Budget;

public sealed record EnvelopeLine(string CategoryId, string Label, decimal Budget, decimal Spent);
public sealed record PotLine(string CategoryId, string Label, decimal Monthly, decimal Balance, decimal SpentThisPeriod);
public sealed record HistoryPoint(string Key, string Label, int MonthIndex, decimal Spent, decimal Budget);

/// <summary>Une charge fixe de la période : montant attendu face à ce qui a été réellement classé dedans.</summary>
public sealed record FixedLine(
    string CategoryId, string Label, decimal Expected, decimal Paid, int Count, DateOnly? LastDate,
    IReadOnlyList<int> TransactionIds,
    /// <summary>Vrai si toutes les opérations sont des saisies manuelles (donc annulables d'un clic).</summary>
    bool AllManual,
    int? AccountId,
    /// <summary>due (rien de classé), paid (montant conforme) ou gap (payée, mais montant différent).</summary>
    string Status);

/// <summary>Une prime ou rentrée exceptionnelle de la période (montant positif).</summary>
public sealed record ExtraLine(int Id, DateOnly Date, string? Label, decimal Amount, bool FromBank);

/// <summary>Une ligne de budget exceptionnel de la période : montant prévu face aux dépenses classées dedans.</summary>
public sealed record OneOffLine(string CategoryId, string Label, decimal Budget, decimal Spent, int Count);

/// <summary>
/// Entrées, sorties et delta d'une période. Les sorties sont les charges fixes, le variable et les budgets exceptionnels ;
/// le virement vers le LDDS (<see cref="Saved"/>) est de l'épargne mise de côté : il vient après le delta, pas dedans.
/// </summary>
/// <param name="CardPending">Réel seulement : dépensé dans la période par carte (compte à débit différé) et pas encore prélevé : cet argent est encore à la banque.</param>
/// <param name="CardEarlier">Réel seulement : prélevé dans la période pour des achats par carte datés d'avant la période.</param>
public sealed record PeriodFlow(decimal Income, decimal Extra, decimal Fixed, decimal Variable, decimal OneOff, decimal Saved,
    decimal CardPending = 0, decimal CardEarlier = 0)
{
    public decimal TotalIn => Income + Extra;
    /// <summary>Décalage de la carte différée : positif = encore à la banque, négatif = déjà sorti pour des achats d'avant. Il corrige la date, pas le montant.</summary>
    public decimal CardShift => CardPending - CardEarlier;
    public decimal TotalOut => Fixed + Variable + OneOff - CardShift;
    /// <summary>Entrées moins sorties, avant le virement vers le LDDS.</summary>
    public decimal Delta => TotalIn - TotalOut;
    /// <summary>Ce qui reste sur le compte une fois le LDDS viré.</summary>
    public decimal AfterSaving => Delta - Saved;
}

public sealed record PeriodSummary(
    string Key,
    string Label,
    DateOnly Start,
    DateOnly End,
    int Length,
    /// <summary>Jours écoulés pris en compte : jusqu'à aujourd'hui (période en cours), tous (passée), zéro (à venir).</summary>
    int Elapsed,
    bool IsCurrent,
    bool IsPast,
    bool HasTransactions,
    decimal Income,
    decimal FixedMonthly,
    decimal Provisions,
    decimal VariableBudget,
    decimal VariableSpent,
    decimal Rest,
    int DaysLeft,
    decimal? PerDay,
    decimal? Projection,
    decimal Balance,
    decimal SavingsTarget,
    IReadOnlyList<EnvelopeLine> Envelopes,
    IReadOnlyList<PotLine> Pots,
    decimal PotsTotal,
    /// <summary>Dépenses variables cumulées, indice i = fin du jour i (0 = début), jusqu'à <see cref="Elapsed"/>.</summary>
    IReadOnlyList<decimal> DailyCumulative,
    IReadOnlyList<HistoryPoint> History,
    bool LddsDone,
    IReadOnlyList<FixedLine> FixedLines,
    /// <summary>Somme des primes et rentrées exceptionnelles de la période : elle s'ajoute à <see cref="Balance"/> uniquement.</summary>
    decimal ExtraIncome,
    IReadOnlyList<ExtraLine> ExtraLines,
    /// <summary>Total prévu des budgets exceptionnels de la période : il réduit l'objectif d'épargne, pas les enveloppes.</summary>
    decimal OneOffBudget,
    /// <summary>Dépensé sur les budgets exceptionnels (y compris ceux d'une autre période) : il réduit <see cref="Balance"/>.</summary>
    decimal OneOffSpent,
    IReadOnlyList<OneOffLine> OneOffLines,
    /// <summary>Le mois tel que le budget le prévoit : variable et exceptionnels à leur montant budgété.</summary>
    PeriodFlow Planned,
    /// <summary>Le mois à date : variable et exceptionnels réellement dépensés (charges fixes comptées en entier, comme dans <see cref="Balance"/>).</summary>
    PeriodFlow Actual);

/// <summary>
/// Dépense imputée à une catégorie : montant signé comme en banque (négatif = débit).
/// Un crédit rattaché à une catégorie réduit donc la dépense de cette catégorie.
/// </summary>
/// <summary>
/// Achat par carte d'un compte à débit différé, classé dans une catégorie variable ou exceptionnelle (donc compté dans le réel) :
/// sa date d'achat, la date où il est prélevé, et le montant dépensé (positif).
/// </summary>
public readonly record struct CardLine(DateOnly Date, DateOnly DebitOn, decimal Spent);

public readonly record struct SpendEntry(DateOnly Date, string CategoryId, decimal Amount, int Id = 0, bool FromBank = false, string? Label = null)
{
    public decimal Spent => -Amount;
}

public static class PeriodSummaryCalculator
{
    public const int HistoryLength = 6;
    public const string InactiveEnvelopeId = "__inactive";
    public const string OtherOneOffId = "__other-oneoff";
    private const int MaxPotMonths = 600;

    /// <summary>Fenêtre de dates dont <see cref="Calculate"/> a besoin pour une période donnée.</summary>
    public static (DateOnly From, DateOnly To) RequiredWindow(BudgetSettings s, PeriodKey key)
    {
        var from = Periods.Start(key.AddMonths(-(HistoryLength - 1)), s.StartDay);
        if (PeriodKey.TryParse(s.PotStart, out var potStart))
        {
            var ps = Periods.Start(potStart, s.StartDay);
            if (ps < from) from = ps;
        }
        return (from, Periods.EndExclusive(key, s.StartDay));
    }

    /// <summary>Budget sans historique (mêmes valeurs à toutes les périodes).</summary>
    public static PeriodSummary Calculate(
        BudgetSettings s, IReadOnlyCollection<Category> categories, IReadOnlyCollection<SpendEntry> entries, PeriodKey key, DateOnly today,
        IReadOnlyCollection<CardLine>? cardLines = null) =>
        Calculate(BudgetTimeline.Static(s, categories), entries, key, today, cardLines);

    /// <param name="entries">Transactions catégorisées, hors virements internes, dans la fenêtre requise.</param>
    /// <param name="cardLines">Achats par carte des comptes à débit différé (voir <see cref="CardLine"/>) : ils servent au décalage du réel.</param>
    public static PeriodSummary Calculate(BudgetTimeline timeline, IReadOnlyCollection<SpendEntry> entries, PeriodKey key, DateOnly today,
        IReadOnlyCollection<CardLine>? cardLines = null)
    {
        var view = timeline.At(key);
        var s = view.Settings;
        var categories = view.Categories;
        var r = BudgetCalculator.Compute(s, categories);
        var day = s.StartDay;
        var start = Periods.Start(key, day);
        var endEx = Periods.EndExclusive(key, day);
        var length = Periods.Length(key, day);

        var current = Periods.KeyFor(today, day);
        var isCurrent = key == current;
        var isPast = key < current;
        var elapsed = isCurrent ? Periods.Elapsed(key, day, today) : (isPast ? length : 0);

        // Une dépense reste comptée même si sa catégorie est arrêtée ou n'existait pas encore à cette période.
        var all = timeline.AllCategories;
        var fixedIds = all.Where(c => c.Group == CategoryGroup.Fixe).Select(c => c.Id).ToHashSet();
        var variableIds = all.Where(c => c.Group == CategoryGroup.Variable).Select(c => c.Id).ToHashSet();
        var extraIds = all.Where(c => c.Group == CategoryGroup.Extra).Select(c => c.Id).ToHashSet();
        var oneOffIds = all.Where(c => c.Group == CategoryGroup.Exceptional).Select(c => c.Id).ToHashSet();

        bool InPeriod(SpendEntry e) => e.Date >= start && e.Date < endEx;
        var inPeriodAll = entries.Where(InPeriod).ToList();
        // Les primes et les budgets exceptionnels ne sont ni des dépenses variables ni des charges : hors enveloppe et hors « aucune dépense saisie ».
        var inPeriod = inPeriodAll.Where(e => !fixedIds.Contains(e.CategoryId) && !extraIds.Contains(e.CategoryId) && !oneOffIds.Contains(e.CategoryId)).ToList();
        var extraLines = inPeriodAll
            .Where(e => extraIds.Contains(e.CategoryId))
            .OrderBy(e => e.Date).ThenBy(e => e.Id)
            .Select(e => new ExtraLine(e.Id, e.Date, e.Label, e.Amount, e.FromBank))
            .ToList();
        var extraIncome = extraLines.Sum(l => l.Amount);
        var spentBy = inPeriod.GroupBy(e => e.CategoryId).ToDictionary(g => g.Key, g => g.Sum(e => e.Spent));
        decimal SpentIn(string id) => spentBy.GetValueOrDefault(id);

        var variableCats = categories.Where(c => c is { IsAllocation: true, Group: CategoryGroup.Variable }).OrderBy(c => c.Order).ToList();
        var potCats = categories.Where(c => c.Group == CategoryGroup.Pot).OrderBy(c => c.Annual).ThenBy(c => c.Order).ToList();

        var envelopes = variableCats
            .Select(c => new EnvelopeLine(c.Id, c.Label, Math.Max(0, r.Amounts[c.Id]), SpentIn(c.Id)))
            .ToList();
        var varSpent = variableIds.Sum(SpentIn);
        var elsewhere = varSpent - envelopes.Sum(e => e.Spent);
        if (elsewhere != 0) envelopes.Add(new EnvelopeLine(InactiveEnvelopeId, "Catégories arrêtées ou pas encore créées", 0, elsewhere));
        var varBudget = r.VariableTotal;
        var rest = varBudget - varSpent;

        var daysLeft = isCurrent ? length - elapsed + 1 : 0;
        decimal? perDay = daysLeft > 0 ? Math.Max(0, rest) / daysLeft : null;
        decimal? projection = elapsed > 0 ? varSpent / elapsed * length : null;

        var results = new Dictionary<PeriodKey, BudgetResult>();
        BudgetResult ResultAt(PeriodKey q)
        {
            if (!results.TryGetValue(q, out var res)) results[q] = res = BudgetCalculator.Compute(timeline.At(q).Settings, timeline.At(q).Categories);
            return res;
        }

        // Solde d'un pot : départ + virements de chaque période depuis la première (au montant en vigueur à cette période) - dépenses.
        var potStartOk = PeriodKey.TryParse(s.PotStart, out var potStart);
        if (potStartOk && PeriodKey.MonthsBetween(potStart, key) > MaxPotMonths) potStart = key.AddMonths(-MaxPotMonths);
        var pots = potCats.Select(c =>
        {
            var balance = s.PotOpening.GetValueOrDefault(c.Id);
            if (potStartOk)
            {
                for (var q = potStart; q <= key; q = q.AddMonths(1))
                {
                    var cq = timeline.At(q).Categories.FirstOrDefault(x => x.Id == c.Id);
                    if (cq is not null) balance += BudgetCalculator.MonthlyAmount(cq, ResultAt(q));
                }
                balance -= entries
                    .Where(e => e.CategoryId == c.Id)
                    .Where(e => { var k = Periods.KeyFor(e.Date, day); return k >= potStart && k <= key; })
                    .Sum(e => e.Spent);
            }
            return new PotLine(c.Id, c.Label, BudgetCalculator.MonthlyAmount(c, r), balance, SpentIn(c.Id));
        }).ToList();

        var daily = new decimal[Math.Max(0, Math.Min(elapsed, length)) + 1];
        if (daily.Length > 1)
        {
            var perDayVar = inPeriod
                .Where(e => variableIds.Contains(e.CategoryId))
                .GroupBy(e => e.Date.DayNumber - start.DayNumber)
                .ToDictionary(g => g.Key, g => g.Sum(e => e.Spent));
            for (var i = 1; i < daily.Length; i++)
                daily[i] = daily[i - 1] + perDayVar.GetValueOrDefault(i - 1);
        }

        var history = new List<HistoryPoint>();
        for (var i = HistoryLength - 1; i >= 0; i--)
        {
            var k = key.AddMonths(-i);
            var a = Periods.Start(k, day);
            var b = Periods.EndExclusive(k, day);
            var v = entries.Where(e => e.Date >= a && e.Date < b && variableIds.Contains(e.CategoryId)).Sum(e => e.Spent);
            history.Add(new HistoryPoint(k.ToString(), Periods.Label(k, day), k.Month, v, ResultAt(k).VariableTotal));
        }

        var fixedLines = categories
            .Where(c => c.Group == CategoryGroup.Fixe && c.Amount > 0)
            .OrderBy(c => c.Order)
            .Select(c =>
            {
                var es = inPeriodAll.Where(e => e.CategoryId == c.Id).OrderBy(e => e.Date).ToList();
                var paid = es.Sum(e => e.Spent);
                var status = es.Count == 0 ? "due" : Math.Abs(paid - c.Amount) <= 0.5m ? "paid" : "gap";
                return new FixedLine(c.Id, c.Label, c.Amount, paid, es.Count, es.Count > 0 ? es[^1].Date : null,
                    es.Select(e => e.Id).ToList(), es.All(e => !e.FromBank), c.AccountId, status);
            }).ToList();

        // Budgets exceptionnels : seuls ceux qui existent à cette période ont un montant prévu. Une dépense classée dans une ligne
        // d'une autre période réduit quand même le reste du mois, et apparaît à part.
        var oneOffSpentBy = inPeriodAll.Where(e => oneOffIds.Contains(e.CategoryId)).GroupBy(e => e.CategoryId).ToDictionary(g => g.Key, g => g.ToList());
        var oneOffLines = categories
            .Where(c => c.Group == CategoryGroup.Exceptional)
            .OrderBy(c => c.Order)
            .Select(c =>
            {
                var es = oneOffSpentBy.GetValueOrDefault(c.Id) ?? new List<SpendEntry>();
                return new OneOffLine(c.Id, c.Label, c.Amount, es.Sum(e => e.Spent), es.Count);
            }).ToList();
        var oneOffSpent = oneOffSpentBy.Values.Sum(es => es.Sum(e => e.Spent));
        var oneOffElsewhere = oneOffSpent - oneOffLines.Sum(l => l.Spent);
        if (oneOffElsewhere != 0)
            oneOffLines.Add(new OneOffLine(OtherOneOffId, "Budgets exceptionnels d'une autre période", 0, oneOffElsewhere,
                oneOffSpentBy.Where(kv => oneOffLines.All(l => l.CategoryId != kv.Key)).Sum(kv => kv.Value.Count)));
        var oneOffBudget = oneOffLines.Sum(l => l.Budget);

        // Décalage de la carte différée, « à date » : aujourd'hui pour la période en cours, son dernier jour pour une période passée,
        // rien pour une période à venir. Les achats de la période pas encore prélevés restent à la banque ; les prélèvements de la
        // période pour des achats d'avant ont déjà quitté le compte.
        decimal cardPending = 0, cardEarlier = 0;
        if (cardLines is { Count: > 0 } && (isCurrent || isPast))
        {
            var asOf = isCurrent ? today : endEx.AddDays(-1);
            cardPending = cardLines.Where(l => l.Date >= start && l.Date < endEx && l.DebitOn > asOf).Sum(l => l.Spent);
            cardEarlier = cardLines.Where(l => l.Date < start && l.DebitOn >= start && l.DebitOn <= asOf).Sum(l => l.Spent);
        }

        var provisions = r.LddsTransfer;
        return new PeriodSummary(
            key.ToString(), Periods.Label(key, day), start, endEx.AddDays(-1), length, elapsed, isCurrent, isPast,
            inPeriod.Count > 0, r.Income, r.FixedMonthly, provisions, varBudget, varSpent, rest, daysLeft, perDay, projection,
            r.Income + extraIncome - r.FixedMonthly - provisions - varSpent - oneOffSpent, r.SavingsAmount - oneOffBudget, envelopes, pots, pots.Sum(p => p.Balance),
            daily, history, s.LddsDone.GetValueOrDefault(key.ToString()), fixedLines, extraIncome, extraLines, oneOffBudget, oneOffSpent, oneOffLines,
            new PeriodFlow(r.Income, extraIncome, r.FixedMonthly, varBudget, oneOffBudget, provisions),
            new PeriodFlow(r.Income, extraIncome, r.FixedMonthly, varSpent, oneOffSpent, provisions, cardPending, cardEarlier));
    }
}
