namespace FinanceTracker.Core.Loans;

public sealed record AmortizationRow(
    int Number,
    DateOnly DueDate,
    decimal Payment,
    decimal Interest,
    decimal Principal,
    decimal RemainingBalance);

public sealed record AmortizationResult(
    bool PaysOff,
    string? Warning,
    DateOnly NextDueDate,
    int DaysUntilDue,
    int PaymentsRemaining,
    DateOnly? PayoffDate,
    decimal TotalInterest,
    decimal TotalPaid,
    IReadOnlyList<AmortizationRow> Schedule);

public sealed record ExtraPaymentComparison(
    AmortizationResult Baseline,
    AmortizationResult WithExtra,
    decimal InterestSaved,
    int MonthsSaved);

/// <summary>
/// Standard fixed-rate monthly amortization: each period accrues balance * APR/12 interest
/// (rounded to cents) and the remainder of the payment reduces principal.
/// </summary>
public static class AmortizationCalculator
{
    public const int MaxPeriods = 1200;

    public static AmortizationResult Build(
        decimal balance,
        decimal aprPercent,
        decimal monthlyPayment,
        int dueDay,
        DateOnly today,
        decimal extraPayment = 0m)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(balance);
        ArgumentOutOfRangeException.ThrowIfNegative(aprPercent);
        ArgumentOutOfRangeException.ThrowIfNegative(monthlyPayment);
        ArgumentOutOfRangeException.ThrowIfNegative(extraPayment);
        ArgumentOutOfRangeException.ThrowIfLessThan(dueDay, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dueDay, 31);

        var nextDue = NextDueDate(today, dueDay);
        var daysUntil = nextDue.DayNumber - today.DayNumber;
        var rate = aprPercent / 100m / 12m;
        var payment = monthlyPayment + extraPayment;
        var schedule = new List<AmortizationRow>();

        if (balance == 0m)
        {
            return new AmortizationResult(true, null, nextDue, daysUntil, 0, today, 0m, 0m, schedule);
        }

        var firstInterest = Round(balance * rate);
        if (payment <= firstInterest)
        {
            return new AmortizationResult(
                false,
                $"Payment of {payment:C} does not cover the {firstInterest:C} of monthly interest; the balance will never be paid off.",
                nextDue, daysUntil, 0, null, 0m, 0m, schedule);
        }

        var remaining = balance;
        decimal totalInterest = 0m, totalPaid = 0m;
        var due = nextDue;

        for (var n = 1; remaining > 0m && n <= MaxPeriods; n++)
        {
            var interest = Round(remaining * rate);
            var thisPayment = Math.Min(payment, remaining + interest);
            var principal = thisPayment - interest;
            remaining -= principal;
            totalInterest += interest;
            totalPaid += thisPayment;
            schedule.Add(new AmortizationRow(n, due, thisPayment, interest, principal, remaining));
            due = DueDateInMonth(due.AddMonths(1), dueDay);
        }

        var paysOff = remaining == 0m;
        return new AmortizationResult(
            paysOff,
            paysOff ? null : $"Loan is not paid off within {MaxPeriods} payments.",
            nextDue,
            daysUntil,
            schedule.Count,
            paysOff ? schedule[^1].DueDate : null,
            totalInterest,
            totalPaid,
            schedule);
    }

    public static ExtraPaymentComparison Compare(
        decimal balance, decimal aprPercent, decimal monthlyPayment, int dueDay, DateOnly today, decimal extraPayment)
    {
        var baseline = Build(balance, aprPercent, monthlyPayment, dueDay, today);
        var withExtra = Build(balance, aprPercent, monthlyPayment, dueDay, today, extraPayment);
        var interestSaved = baseline.PaysOff && withExtra.PaysOff ? baseline.TotalInterest - withExtra.TotalInterest : 0m;
        var monthsSaved = baseline.PaysOff && withExtra.PaysOff ? baseline.PaymentsRemaining - withExtra.PaymentsRemaining : 0;
        return new ExtraPaymentComparison(baseline, withExtra, interestSaved, monthsSaved);
    }

    /// <summary>
    /// Estimates today's principal from a balance recorded on <paramref name="asOf"/>, assuming every
    /// scheduled payment due after that date (up to and including today) was made on time.
    /// </summary>
    public static decimal ProjectBalance(
        decimal balanceAsOf, decimal aprPercent, decimal monthlyPayment, int dueDay, DateOnly asOf, DateOnly today, decimal extraPayment = 0m)
    {
        var rate = aprPercent / 100m / 12m;
        var payment = monthlyPayment + extraPayment;
        var remaining = balanceAsOf;
        var due = NextDueDate(asOf.AddDays(1), dueDay);
        while (due <= today && remaining > 0m)
        {
            var interest = Round(remaining * rate);
            var principal = Math.Min(payment, remaining + interest) - interest;
            if (principal <= 0m)
            {
                break; // payment doesn't cover interest; don't pretend the balance shrinks
            }

            remaining -= principal;
            due = DueDateInMonth(due.AddMonths(1), dueDay);
        }

        return remaining;
    }

    /// <summary>
    /// The balance on an earlier <paramref name="date"/>: undoes each payment due after it, up to
    /// <paramref name="asOf"/> (the inverse of <see cref="ProjectBalance"/>).
    /// </summary>
    public static decimal BalanceBefore(
        decimal balanceAsOf, decimal aprPercent, decimal monthlyPayment, int dueDay, DateOnly asOf, DateOnly date, decimal extraPayment = 0m)
    {
        var rate = aprPercent / 100m / 12m;
        var payment = monthlyPayment + extraPayment;
        var balance = balanceAsOf;
        var due = DueDateInMonth(asOf, dueDay);
        if (due > asOf) due = DueDateInMonth(asOf.AddMonths(-1), dueDay);
        while (due > date)
        {
            balance = Round((balance + payment) / (1m + rate));
            due = DueDateInMonth(due.AddMonths(-1), dueDay);
        }

        return balance;
    }

    /// <summary>The next due date on or after <paramref name="today"/>.</summary>
    public static DateOnly NextDueDate(DateOnly today, int dueDay)
    {
        var candidate = DueDateInMonth(today, dueDay);
        return candidate >= today ? candidate : DueDateInMonth(today.AddMonths(1), dueDay);
    }

    private static DateOnly DueDateInMonth(DateOnly anyDayInMonth, int dueDay) =>
        new(anyDayInMonth.Year, anyDayInMonth.Month, Math.Min(dueDay, DateTime.DaysInMonth(anyDayInMonth.Year, anyDayInMonth.Month)));

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
