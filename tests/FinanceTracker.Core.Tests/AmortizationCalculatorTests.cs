using FinanceTracker.Core.Loans;

namespace FinanceTracker.Core.Tests;

public class AmortizationCalculatorTests
{
    private static readonly DateOnly Today = new(2026, 1, 10);

    [Fact]
    public void Standard_60_month_auto_loan_matches_reference_schedule()
    {
        // $20,000 at 6% APR: textbook payment is $386.66 for 60 months.
        var result = AmortizationCalculator.Build(20_000m, 6m, 386.66m, 15, Today);

        Assert.True(result.PaysOff);
        Assert.Equal(60, result.PaymentsRemaining);
        Assert.Equal(3199.35m, result.TotalInterest);
        Assert.Equal(0m, result.Schedule[^1].RemainingBalance);
        Assert.Equal(100.00m, result.Schedule[0].Interest); // 20,000 * 0.5%
        Assert.Equal(new DateOnly(2026, 1, 15), result.NextDueDate);
        Assert.Equal(5, result.DaysUntilDue);
        Assert.Equal(new DateOnly(2030, 12, 15), result.PayoffDate);
    }

    [Fact]
    public void Extra_payment_saves_interest_and_months()
    {
        var comparison = AmortizationCalculator.Compare(20_000m, 6m, 386.66m, 15, Today, 100m);

        Assert.Equal(47, comparison.WithExtra.PaymentsRemaining);
        Assert.Equal(13, comparison.MonthsSaved);
        Assert.Equal(3199.35m - 2444.36m, comparison.InterestSaved);
    }

    [Fact]
    public void Payment_that_does_not_cover_interest_is_flagged()
    {
        var result = AmortizationCalculator.Build(50_000m, 7m, 250m, 1, Today); // interest ≈ $291.67/mo

        Assert.False(result.PaysOff);
        Assert.NotNull(result.Warning);
        Assert.Null(result.PayoffDate);
        Assert.Empty(result.Schedule);
    }

    [Fact]
    public void Zero_apr_divides_evenly()
    {
        var result = AmortizationCalculator.Build(1_200m, 0m, 100m, 1, Today);

        Assert.Equal(12, result.PaymentsRemaining);
        Assert.Equal(0m, result.TotalInterest);
        Assert.Equal(1_200m, result.TotalPaid);
    }

    [Theory]
    [InlineData(2026, 2, 1, 31, 2026, 2, 28)]   // clamps to end of February
    [InlineData(2028, 2, 1, 30, 2028, 2, 29)]   // leap year
    [InlineData(2026, 3, 20, 15, 2026, 4, 15)]  // already passed this month
    [InlineData(2026, 3, 15, 15, 2026, 3, 15)]  // due today counts as next
    public void Next_due_date_handles_short_months(int y, int m, int d, int dueDay, int ey, int em, int ed)
    {
        Assert.Equal(new DateOnly(ey, em, ed), AmortizationCalculator.NextDueDate(new DateOnly(y, m, d), dueDay));
    }

    [Fact]
    public void Schedule_due_dates_keep_original_day_after_short_month()
    {
        var result = AmortizationCalculator.Build(1_000m, 0m, 100m, 31, new DateOnly(2026, 1, 31));

        Assert.Equal(new DateOnly(2026, 1, 31), result.Schedule[0].DueDate);
        Assert.Equal(new DateOnly(2026, 2, 28), result.Schedule[1].DueDate);
        Assert.Equal(new DateOnly(2026, 3, 31), result.Schedule[2].DueDate);
    }

    [Fact]
    public void Project_balance_applies_payments_due_since_statement()
    {
        var asOf = new DateOnly(2026, 1, 1);
        var schedule = AmortizationCalculator.Build(20_000m, 6m, 386.66m, 15, asOf);
        var projected = AmortizationCalculator.ProjectBalance(20_000m, 6m, 386.66m, 15, asOf, new DateOnly(2026, 3, 20));

        Assert.Equal(schedule.Schedule[2].RemainingBalance, projected); // Jan 15, Feb 15, Mar 15 paid
    }

    [Fact]
    public void Project_balance_is_unchanged_before_first_due_date()
    {
        var projected = AmortizationCalculator.ProjectBalance(5_000m, 5m, 200m, 20, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 19));
        Assert.Equal(5_000m, projected);
    }
}
