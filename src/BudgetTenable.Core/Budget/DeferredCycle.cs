namespace BudgetTenable.Core.Budget;

/// <summary>Paiement par carte d'un compte à débit différé : montant signé comme en banque (négatif = achat).</summary>
public readonly record struct CardEntry(DateOnly Date, decimal Amount);

/// <summary>
/// Un cycle de carte : les achats d'un intervalle sont regroupés, clôturés à <see cref="ClosesOn"/> (jour inclus),
/// puis prélevés d'un coup à <see cref="DebitOn"/>.
/// </summary>
/// <param name="Amount">Total à prélever (positif) ; un remboursement par carte le réduit.</param>
/// <param name="TransferOn">Veille du prélèvement : le jour où virer le total sur le compte.</param>
/// <param name="Transfer">Montant du virement à prévoir : le total, jamais négatif.</param>
public sealed record DeferredCycle(DateOnly ClosesOn, DateOnly DebitOn, DateOnly TransferOn, decimal Amount, decimal Transfer, int Count);

/// <param name="Closed">Cycle clôturé mais pas encore prélevé, s'il y en a un.</param>
/// <param name="Open">Cycle en cours : celui où tombent les achats d'aujourd'hui.</param>
public sealed record DeferredSummary(DeferredCycle? Closed, DeferredCycle Open);

/// <summary>
/// Règle d'un compte à débit différé : achats regroupés jusqu'au jour <see cref="CutoffDay"/> (inclus) de chaque mois,
/// prélevés le jour <see cref="DebitDay"/> qui suit. Calculs en dates locales (<see cref="DateOnly"/>), jamais en UTC.
/// Un prélèvement qui tombe un week-end ou un jour férié n'est pas décalé : la date affichée reste celle du quantième.
/// </summary>
public readonly record struct DeferredRule(int CutoffDay, int DebitDay)
{
    public static bool IsValid(int cutoffDay, int debitDay) =>
        Periods.IsValidStartDay(cutoffDay) && Periods.IsValidStartDay(debitDay);

    /// <summary>Date de clôture du cycle d'un achat : premier jour, à partir de celui de l'achat, qui porte le quantième de clôture.</summary>
    public DateOnly CloseOf(DateOnly date)
    {
        var close = new DateOnly(date.Year, date.Month, CutoffDay);
        return close >= date ? close : close.AddMonths(1);
    }

    /// <summary>Date de prélèvement d'un cycle : premier jour après la clôture qui porte le quantième de prélèvement.</summary>
    public DateOnly DebitOf(DateOnly close)
    {
        var debit = new DateOnly(close.Year, close.Month, DebitDay);
        return debit > close ? debit : debit.AddMonths(1);
    }

    /// <summary>Premier jour dont <see cref="Summarize"/> a besoin : le début du cycle clôturé le plus ancien encore à prélever.</summary>
    public DateOnly WindowStart(DateOnly today) => CloseOf(today).AddMonths(-2).AddDays(1);

    /// <summary>
    /// Encours à la date <paramref name="today"/>. Un cycle reste à prélever tant que sa date de prélèvement n'est pas
    /// arrivée : le jour même, il est considéré comme débité.
    /// </summary>
    public DeferredSummary Summarize(IEnumerable<CardEntry> entries, DateOnly today)
    {
        var rule = this; // une fonction locale d'un struct ne peut pas lire `this`
        var list = entries as IReadOnlyCollection<CardEntry> ?? entries.ToList();
        var openClose = CloseOf(today);
        var closedClose = openClose.AddMonths(-1);

        DeferredCycle Cycle(DateOnly close)
        {
            var mine = list.Where(e => rule.CloseOf(e.Date) == close).ToList();
            var debit = rule.DebitOf(close);
            var amount = -mine.Sum(e => e.Amount);
            return new DeferredCycle(close, debit, debit.AddDays(-1), amount, Math.Max(0, amount), mine.Count);
        }

        var closed = Cycle(closedClose);
        return new DeferredSummary(closed.DebitOn > today ? closed : null, Cycle(openClose));
    }
}
