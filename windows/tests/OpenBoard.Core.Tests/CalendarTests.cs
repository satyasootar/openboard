using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class CalendarTests
{
    private static TaskItem Task(string id, string? start, string? due) => new() { Id = id, Title = id, StartDate = start, DueDate = due };

    private static DateTime D(string day) => Day.Date(day)!.Value;

    [Fact]
    public void AMonthIsWholeWeeksFromTheFirstWeekday()
    {
        // December 2026 starts on a Tuesday and ends on a Thursday: over the year change.
        var december = CalendarPlanner.Plan(Array.Empty<TaskItem>(), D("2026-12-23"), CalendarLayout.Month, DayOfWeek.Monday, weekends: true);
        Assert.Equal((D("2026-11-30"), D("2027-01-03"), 5), (december.From, december.To, december.Weeks.Count));
        Assert.All(december.Weeks, week => Assert.Equal(7, week.Days.Count));

        // November 2026 starts on a Sunday: with Monday first that is the last column of its first row.
        var november = CalendarPlanner.Plan(Array.Empty<TaskItem>(), D("2026-11-10"), CalendarLayout.Month, DayOfWeek.Monday, weekends: true);
        Assert.Equal((D("2026-10-26"), D("2026-12-06"), 6), (november.From, november.To, november.Weeks.Count));
        Assert.Equal(D("2026-11-01"), november.Weeks[0].Days[6]);

        // February 2026, Sunday to Saturday: exactly four rows.
        var february = CalendarPlanner.Plan(Array.Empty<TaskItem>(), D("2026-02-14"), CalendarLayout.Month, DayOfWeek.Sunday, weekends: true);
        Assert.Equal((D("2026-02-01"), D("2026-02-28"), 4), (february.From, february.To, february.Weeks.Count));

        var week = CalendarPlanner.Plan(Array.Empty<TaskItem>(), D("2026-12-23"), CalendarLayout.Week, DayOfWeek.Monday, weekends: false);
        Assert.Equal(new[] { D("2026-12-21"), D("2026-12-22"), D("2026-12-23"), D("2026-12-24"), D("2026-12-25") }, Assert.Single(week.Weeks).Days);
    }

    [Fact]
    public void ItemsSitOnTheirDueDateAndSpanFromTheirStart()
    {
        var plan = CalendarPlanner.Plan(new[]
        {
            Task("due", null, "2026-12-31"),
            Task("span", "2026-12-24", "2026-12-29"),
            Task("none", null, null),
            Task("start-only", "2026-12-10", null),
            Task("backwards", "2026-12-20", "2026-12-15"),
            Task("other-month", null, "2026-10-01"),
        }, D("2026-12-01"), CalendarLayout.Month, DayOfWeek.Monday, weekends: true);

        Assert.Equal(new[] { "none", "start-only" }, plan.Unscheduled.Select(task => task.Id));
        var bars = plan.Weeks.SelectMany((week, index) => week.Bars.Select(bar => (bar.Task.Id, Week: index, bar.Column, bar.Span, bar.StartsBefore, bar.EndsAfter))).ToList();
        Assert.Equal(new[]
        {
            ("backwards", 2, 1, 1, false, false),
            ("span", 3, 3, 4, false, true),
            ("span", 4, 0, 2, true, false),
            ("due", 4, 3, 1, false, false),
        }, bars);
        Assert.Equal(D("2026-12-31"), plan.Weeks[4].Days[3]);
    }

    [Fact]
    public void WithoutWeekendsABarKeepsToTheWeekdays()
    {
        var plan = CalendarPlanner.Plan(new[]
        {
            Task("span", "2026-12-24", "2026-12-29"),
            Task("saturday", null, "2026-12-19"),
        }, D("2026-12-01"), CalendarLayout.Month, DayOfWeek.Monday, weekends: false);
        Assert.All(plan.Weeks, week => Assert.Equal(5, week.Days.Count));
        Assert.Equal(new[] { ("span", 3, 2), ("span", 0, 2) }, plan.Weeks.SelectMany(week => week.Bars).Select(bar => (bar.Task.Id, bar.Column, bar.Span)));
        Assert.Empty(plan.Unscheduled);
    }

    [Fact]
    public void ItemsOnOneDayStackAndTheRestAreCounted()
    {
        var tasks = Enumerable.Range(1, 6).Select(number => Task($"t{number}", null, "2026-12-23")).Append(Task("long", "2026-12-21", "2026-12-25")).ToList();
        var week = CalendarPlanner.Plan(tasks, D("2026-12-23"), CalendarLayout.Week, DayOfWeek.Monday, weekends: true).Weeks[0];
        Assert.Equal(7, week.Lines);
        // The bar that starts first is on top; the others keep the order they came in.
        Assert.Equal(new[] { "long", "t1", "t2", "t3", "t4", "t5", "t6" }, week.On(2).Select(task => task.Id));
        Assert.Equal(new[] { "long" }, week.On(0).Select(task => task.Id));
        Assert.Equal(3, week.Hidden(2, 4));
        Assert.Equal(0, week.Hidden(0, 4));
    }

    [Fact]
    public void ADropMovesTheDueDateAndKeepsABarsLength()
    {
        Assert.Equal((null, "2026-12-25"), CalendarPlanner.Drop(Task("a", null, "2026-12-20"), D("2026-12-20"), D("2026-12-25")));
        // Dragged by its third day onto the 25th: three days later, still seven days long.
        Assert.Equal(("2026-12-23", "2026-12-29"), CalendarPlanner.Drop(Task("b", "2026-12-20", "2026-12-26"), D("2026-12-22"), D("2026-12-25")));
        Assert.Equal(("2026-12-28", "2027-01-03"), CalendarPlanner.Drop(Task("c", "2026-12-20", "2026-12-26"), null, D("2027-01-03")));
        // From the No date list.
        Assert.Equal((null, "2026-12-25"), CalendarPlanner.Drop(Task("d", null, null), null, D("2026-12-25")));
        Assert.Equal(("2026-12-10", "2026-12-25"), CalendarPlanner.Drop(Task("e", "2026-12-10", null), null, D("2026-12-25")));
        Assert.Equal(("2026-12-25", "2026-12-25"), CalendarPlanner.Drop(Task("f", "2026-12-28", null), null, D("2026-12-25")));
    }

    [Fact]
    public void StepsTitlesAndDayLabels()
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(D("2027-01-01"), CalendarPlanner.Step(D("2026-12-31"), CalendarLayout.Month, 1));
        Assert.Equal(D("2026-02-01"), CalendarPlanner.Step(D("2026-03-31"), CalendarLayout.Month, -1));
        Assert.Equal(D("2026-12-30"), CalendarPlanner.Step(D("2026-12-23"), CalendarLayout.Week, 1));
        Assert.Equal("December 2026", CalendarPlanner.Title(D("2026-12-23"), CalendarLayout.Month, DayOfWeek.Monday, invariant));
        Assert.Equal("Dec 28, 2026 - Jan 3, 2027", CalendarPlanner.Title(D("2026-12-30"), CalendarLayout.Week, DayOfWeek.Monday, invariant));
        Assert.Equal("Dec 1", CalendarPlanner.DayLabel(D("2026-12-01"), false, invariant));
        Assert.Equal("Nov 30", CalendarPlanner.DayLabel(D("2026-11-30"), true, invariant));
        Assert.Equal("23", CalendarPlanner.DayLabel(D("2026-12-23"), false, invariant));
        Assert.Equal(DayOfWeek.Sunday, CalendarPlanner.FirstDay("sunday", invariant));
        Assert.Equal(invariant.DateTimeFormat.FirstDayOfWeek, CalendarPlanner.FirstDay("system", invariant));
        Assert.Equal(D("2026-12-20"), CalendarPlanner.WeekStart(D("2026-12-23"), DayOfWeek.Sunday));
    }
}
