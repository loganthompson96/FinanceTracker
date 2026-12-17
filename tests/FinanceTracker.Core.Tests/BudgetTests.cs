using FinanceTracker.Core.Budget;
using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core.Tests;

public class BudgetTextTests
{
    private static readonly string[] Categories = ["Housing", "Utilities", "Gas", "Groceries", "Insurance", "Loan Payment", "Income", "Subscriptions"];

    private const string Sample = """
        Big payments due dates:
        Partner car due day after payday
        Partner insurance due 12th
        Partner phone due the 17th
        My car due the 17th
        My Insurance due 22nd
        Rent due end of month

        Income:
        Salary = 3800 [Income: ACME PAYROLL]
        Side job = 600
        Total: $4,400

        Bills:
        Rent = 1850 [Housing]
        Utilities  =  200
        My Car = 425
        My Car insurance = 120
        Partner car = 400 [group: Partner; match: ZELLE TO PARTNER]
        Partner car insurance = 150
        Phone = 45
        Food = 0 (paid from savings) [Groceries]
        Pet (food, litter, toys) = 150
        Total: $3,840

        Utilities:
        WiFi $40 [Utilities: Netcom]
        Water $60
        =about $200
        """;

    private static ParsedBudgetItem Get(BudgetParseResult r, string name) => r.Items.Single(i => i.Name == name);

    [Fact]
    public void Reads_income_and_bills_and_skips_totals()
    {
        var r = BudgetText.Parse(Sample, Categories);

        Assert.Empty(r.Warnings);
        Assert.Equal(BudgetKind.Income, Get(r, "Salary").Kind);
        Assert.Equal(3800m, Get(r, "Salary").Amount);
        Assert.Equal(BudgetKind.Expense, Get(r, "Rent").Kind);
        Assert.Equal(150m, Get(r, "Pet (food, litter, toys)").Amount);
        Assert.DoesNotContain(r.Items, i => i.Name.StartsWith("Total", StringComparison.Ordinal));
    }

    [Fact]
    public void Breakdown_section_replaces_its_line_with_a_group()
    {
        var r = BudgetText.Parse(Sample, Categories);

        Assert.DoesNotContain(r.Items, i => i.Name == "Utilities");
        Assert.Equal("Utilities", Get(r, "WiFi").Group);
        Assert.Equal(60m, Get(r, "Water").Amount);
    }

    [Fact]
    public void Hints_set_category_match_and_group()
    {
        var r = BudgetText.Parse(Sample, Categories);

        Assert.Equal("Housing", Get(r, "Rent").Category);
        Assert.Null(Get(r, "Rent").Match);
        Assert.Equal(("Utilities", "Netcom"), (Get(r, "WiFi").Category, Get(r, "WiFi").Match));
        Assert.Equal(("Partner", "ZELLE TO PARTNER"), (Get(r, "Partner car").Group, Get(r, "Partner car").Match));
        Assert.Equal("paid from savings", Get(r, "Food").Note);
        Assert.Equal("Groceries", Get(r, "Food").Category);
    }

    [Fact]
    public void Due_dates_go_to_the_closest_named_line()
    {
        var r = BudgetText.Parse(Sample, Categories);

        Assert.Equal(BudgetDueRule.DayAfterPayday, Get(r, "Partner car").DueRule);
        Assert.Equal((BudgetDueRule.DayOfMonth, 12), (Get(r, "Partner car insurance").DueRule, Get(r, "Partner car insurance").DueDay!.Value));
        Assert.Equal(17, Get(r, "Phone").DueDay);
        Assert.Equal(17, Get(r, "My Car").DueDay);
        Assert.Equal(22, Get(r, "My Car insurance").DueDay);
        Assert.Equal(BudgetDueRule.EndOfMonth, Get(r, "Rent").DueRule);
        Assert.Equal(BudgetDueRule.None, Get(r, "Food").DueRule);
    }

    [Fact]
    public void Unreadable_lines_and_unknown_categories_are_reported()
    {
        var r = BudgetText.Parse("Bills:\nRent = lots\nGym = 30 [Fitness]\nDue dates:\nBoat due someday", Categories);

        Assert.Single(r.Items);
        Assert.Equal(3, r.Warnings.Count);
    }
}

public class BudgetCalendarTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    [Fact]
    public void Detects_every_two_weeks_and_the_next_payday()
    {
        var pay = BudgetCalendar.DetectPaydays(
            [new(2026, 10, 30), new(2026, 11, 13), new(2026, 11, 27), new(2026, 12, 10)], Today);

        Assert.NotNull(pay);
        Assert.Equal("Every 2 weeks", pay.Cadence);
        Assert.Equal(new DateOnly(2026, 12, 24), pay.Next);
    }

    [Fact]
    public void No_schedule_from_a_single_deposit()
    {
        Assert.Null(BudgetCalendar.DetectPaydays([new(2026, 12, 1)], Today));
    }

    [Fact]
    public void Due_dates_by_rule()
    {
        var pay = new PaySchedule(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 24), 14, "Every 2 weeks");

        Assert.Equal(new DateOnly(2026, 12, 11), BudgetCalendar.NextDue(BudgetDueRule.DayAfterPayday, null, Today, pay));
        Assert.Equal(new DateOnly(2027, 1, 8), BudgetCalendar.DueInMonth(BudgetDueRule.DayAfterPayday, null, 2027, 1, pay));
        Assert.Equal(new DateOnly(2026, 12, 31), BudgetCalendar.NextDue(BudgetDueRule.EndOfMonth, null, Today, pay));
        Assert.Equal(new DateOnly(2027, 1, 5), BudgetCalendar.NextDue(BudgetDueRule.DayOfMonth, 5, Today, pay));
        Assert.Equal(new DateOnly(2027, 2, 28), BudgetCalendar.DueInMonth(BudgetDueRule.DayOfMonth, 31, 2027, 2, pay));
        Assert.Null(BudgetCalendar.NextDue(BudgetDueRule.None, null, Today, pay));
        Assert.Null(BudgetCalendar.NextDue(BudgetDueRule.DayAfterPayday, null, Today, null));
    }
}

public class BudgetActualsTests
{
    private static BudgetTransaction Tx(decimal amount, string description, string? category) =>
        new(Guid.NewGuid(), new DateOnly(2026, 11, 5), amount, description, null, category);

    [Fact]
    public void Each_transaction_counts_once_with_merchant_lines_first()
    {
        var broad = new BudgetItem { Name = "Utilities", Kind = BudgetKind.Expense, Category = "Utilities", SortOrder = 1 };
        var wifi = new BudgetItem { Name = "WiFi", Kind = BudgetKind.Expense, Category = "Utilities", Match = "netcom", SortOrder = 2 };
        var mom = new BudgetItem { Name = "Family", Kind = BudgetKind.Income, Match = "ZELLE FROM", SortOrder = 3 };
        var unlinked = new BudgetItem { Name = "Water", Kind = BudgetKind.Expense, SortOrder = 4 };

        var result = BudgetActuals.Assign([broad, wifi, mom, unlinked],
        [
            Tx(-40.84m, "NETCOM ACP", "Utilities"),
            Tx(-58.24m, "CITY POWER", "Utilities"),
            Tx(1000m, "ZELLE FROM FAMILY", null),
            Tx(-100m, "ZELLE TO SOMEONE", null),
        ], out var unassigned);

        Assert.Equal(-40.84m, Assert.Single(result[wifi.Id]).Amount);
        Assert.Equal(-58.24m, Assert.Single(result[broad.Id]).Amount);
        Assert.Equal(1000m, Assert.Single(result[mom.Id]).Amount);
        Assert.Empty(result[unlinked.Id]);
        Assert.Equal("ZELLE TO SOMEONE", Assert.Single(unassigned).Description);
    }
}
