using BudgetTenable.Core.Budget;

namespace BudgetTenable.Tests;

public class DeferredCycleTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DeferredRule Rule = new(1, 4);   // achats groupés jusqu'au 1er (inclus), prélevés le 4

    private static readonly CardEntry[] Entries =
    {
        new(D("2026-11-03"), -30m),
        new(D("2026-11-20"), 5m),     // remboursement par carte
        new(D("2026-11-30"), -50m),
        new(D("2026-12-01"), -20m),   // le jour de la clôture : encore dans le cycle de novembre
        new(D("2026-12-02"), -10m),   // premier jour du cycle suivant
    };

    [Theory]
    [InlineData("2026-12-01", "2026-12-01")]
    [InlineData("2026-12-02", "2027-01-01")]
    [InlineData("2026-12-31", "2027-01-01")]
    [InlineData("2026-11-15", "2026-12-01")]
    [InlineData("2027-02-01", "2027-02-01")]
    public void A_purchase_closes_on_the_first_cutoff_day_on_or_after_it(string purchase, string close) =>
        Assert.Equal(D(close), Rule.CloseOf(D(purchase)));

    [Theory]
    [InlineData("2026-12-01", "2026-12-04")]
    [InlineData("2027-01-01", "2027-01-04")]
    public void The_debit_is_the_first_debit_day_after_the_close(string close, string debit) =>
        Assert.Equal(D(debit), Rule.DebitOf(D(close)));

    [Fact]
    public void A_debit_day_before_the_cutoff_day_falls_in_the_following_month()
    {
        var rule = new DeferredRule(20, 5);
        Assert.Equal(D("2026-12-05"), rule.DebitOf(D("2026-11-20")));
        Assert.Equal(D("2026-12-20"), rule.CloseOf(D("2026-12-05")));
    }

    [Fact]
    public void Equal_cutoff_and_debit_days_debit_a_month_later()
    {
        var rule = new DeferredRule(10, 10);
        Assert.Equal(D("2026-12-10"), rule.CloseOf(D("2026-12-10")));
        Assert.Equal(D("2027-01-10"), rule.DebitOf(D("2026-12-10")));
    }

    [Fact]
    public void The_year_change_is_handled()
    {
        var rule = new DeferredRule(28, 4);
        Assert.Equal(D("2027-01-28"), rule.CloseOf(D("2026-12-29")));
        Assert.Equal(D("2027-01-04"), rule.DebitOf(D("2026-12-28")));
    }

    [Theory]
    [InlineData(1, 4, true)]
    [InlineData(28, 28, true)]
    [InlineData(0, 4, false)]
    [InlineData(1, 29, false)]
    public void Days_must_be_between_1_and_28(int cutoff, int debit, bool valid) =>
        Assert.Equal(valid, DeferredRule.IsValid(cutoff, debit));

    [Fact]
    public void Between_the_close_and_the_debit_the_closed_cycle_waits_to_be_debited_while_the_next_one_builds_up()
    {
        var s = Rule.Summarize(Entries, D("2026-12-03"));

        Assert.NotNull(s.Closed);
        Assert.Equal(D("2026-12-01"), s.Closed!.ClosesOn);
        Assert.Equal(D("2026-12-04"), s.Closed.DebitOn);
        Assert.Equal(D("2026-12-03"), s.Closed.TransferOn);        // le virement se fait la veille
        Assert.Equal(95m, s.Closed.Amount);                        // 30 + 50 + 20 - 5
        Assert.Equal(95m, s.Closed.Transfer);
        Assert.Equal(4, s.Closed.Count);

        Assert.Equal(D("2027-01-01"), s.Open.ClosesOn);
        Assert.Equal(D("2027-01-04"), s.Open.DebitOn);
        Assert.Equal(10m, s.Open.Amount);
        Assert.Equal(1, s.Open.Count);
    }

    [Fact]
    public void On_the_debit_day_the_closed_cycle_is_considered_debited()
    {
        var s = Rule.Summarize(Entries, D("2026-12-04"));
        Assert.Null(s.Closed);
        Assert.Equal(10m, s.Open.Amount);
    }

    [Fact]
    public void On_the_cutoff_day_itself_the_cycle_is_still_open_and_takes_that_days_purchases()
    {
        var s = Rule.Summarize(Entries, D("2026-12-01"));
        Assert.Null(s.Closed);                                     // le cycle d'octobre a été prélevé le 4 novembre
        Assert.Equal(D("2026-12-01"), s.Open.ClosesOn);
        Assert.Equal(95m, s.Open.Amount);
    }

    [Fact]
    public void Only_a_refund_gives_a_negative_total_and_no_transfer()
    {
        var s = Rule.Summarize(new[] { new CardEntry(D("2026-11-20"), 5m) }, D("2026-12-03"));
        Assert.Equal(-5m, s.Closed!.Amount);
        Assert.Equal(0m, s.Closed.Transfer);
    }

    [Fact]
    public void No_entry_gives_empty_cycles()
    {
        var s = Rule.Summarize(Array.Empty<CardEntry>(), D("2026-12-03"));
        Assert.Equal(0m, s.Closed!.Amount);
        Assert.Equal(0, s.Open.Count);
    }

    [Fact]
    public void The_window_starts_the_day_after_the_oldest_cycle_still_to_debit_closed()
    {
        Assert.Equal(D("2026-11-02"), Rule.WindowStart(D("2026-12-03")));
        // Le jour même de la clôture, la fenêtre remonte un cycle plus tôt que nécessaire : large, mais jamais trop courte.
        Assert.Equal(D("2026-10-02"), Rule.WindowStart(D("2026-12-01")));
    }
}
