using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core.Budget;

/// <summary>Paydays, estimated from paycheck deposits: weekly, every two weeks or monthly.</summary>
public sealed record PaySchedule(DateOnly Last, DateOnly Next, int IntervalDays, string Cadence)
{
    /// <summary>Paydays from <paramref name="from"/> to <paramref name="to"/>, projected both ways from the last one.</summary>
    public IEnumerable<DateOnly> Between(DateOnly from, DateOnly to)
    {
        if (Cadence == "Monthly")
        {
            var start = Last;
            while (start > from) start = start.AddMonths(-1);
            for (var d = start; d <= to; d = d.AddMonths(1))
                if (d >= from) yield return d;
            yield break;
        }

        var first = Last.AddDays(-IntervalDays * (int)Math.Ceiling((Last.DayNumber - from.DayNumber) / (double)IntervalDays));
        for (var d = first; d <= to; d = d.AddDays(IntervalDays))
            if (d >= from) yield return d;
    }
}

public static class BudgetCalendar
{
    /// <summary>Works out the pay schedule from recent paycheck dates (at least two), or null if there's no clear rhythm.</summary>
    public static PaySchedule? DetectPaydays(IEnumerable<DateOnly> depositDates, DateOnly today)
    {
        var dates = depositDates.Where(d => d <= today).Distinct().Order().ToList();
        if (dates.Count < 2) return null;

        var gaps = dates.Zip(dates.Skip(1), (a, b) => b.DayNumber - a.DayNumber).TakeLast(4).Order().ToList();
        var gap = gaps[gaps.Count / 2];
        var (interval, cadence) = gap switch
        {
            >= 6 and <= 8 => (7, "Weekly"),
            >= 12 and <= 16 => (14, "Every 2 weeks"),
            >= 25 and <= 35 => (0, "Monthly"),
            _ => (-1, ""),
        };
        if (interval < 0) return null;

        var last = dates[^1];
        var next = interval == 0 ? last.AddMonths(1) : last.AddDays(interval);
        while (next <= today) next = interval == 0 ? next.AddMonths(1) : next.AddDays(interval);
        return new PaySchedule(last, next, interval == 0 ? 30 : interval, cadence);
    }

    /// <summary>The line's due date in the given month, or null when it has no due date (or the payday is unknown).</summary>
    public static DateOnly? DueInMonth(BudgetDueRule rule, int? dueDay, int year, int month, PaySchedule? pay)
    {
        var days = DateTime.DaysInMonth(year, month);
        switch (rule)
        {
            case BudgetDueRule.DayOfMonth when dueDay is { } d:
                return new DateOnly(year, month, Math.Clamp(d, 1, days));
            case BudgetDueRule.EndOfMonth:
                return new DateOnly(year, month, days);
            case BudgetDueRule.DayAfterPayday when pay is not null:
                var monthStart = new DateOnly(year, month, 1);
                var firstPayday = pay.Between(monthStart, monthStart.AddDays(days - 1)).FirstOrDefault();
                return firstPayday == default ? null : firstPayday.AddDays(1);
            default:
                return null;
        }
    }

    /// <summary>The next due date on or after <paramref name="today"/>.</summary>
    public static DateOnly? NextDue(BudgetDueRule rule, int? dueDay, DateOnly today, PaySchedule? pay)
    {
        for (var i = 0; i < 2; i++)
        {
            var month = new DateOnly(today.Year, today.Month, 1).AddMonths(i);
            if (DueInMonth(rule, dueDay, month.Year, month.Month, pay) is { } due && due >= today) return due;
        }

        return null;
    }
}
