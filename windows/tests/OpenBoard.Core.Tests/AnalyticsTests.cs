using System.Globalization;
using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class AnalyticsTests
{
    [Fact]
    public void TheCoreCountsWhatTheBoardHolds()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var project = model.Projects[0];
        model.Destination = Destination.Project(project.Id);
        model.ArchiveTask(model.Tasks.First(task => task.Status == TaskStatus.Todo));

        var analytics = model.ProjectAnalytics(project.Id)!;
        int In(TaskStatus status) => model.Tasks.Count(task => task.Status == status);
        Assert.Equal(model.Tasks.Count, analytics.Total);
        Assert.Equal(In(TaskStatus.Backlog), analytics.Backlog);
        Assert.Equal(In(TaskStatus.Todo), analytics.Todo);
        Assert.Equal(In(TaskStatus.Doing), analytics.Doing);
        Assert.Equal(In(TaskStatus.Done), analytics.Done);
        Assert.Equal(model.Tasks.Count(task => task.Status != TaskStatus.Done && task.DueDate is { } due && Day.IsOverdue(due)), analytics.Overdue);
        Assert.Equal(analytics.Total, analytics.Backlog + analytics.Todo + analytics.Doing + analytics.Done);

        // Twelve weeks and months, the newest last; the seeded items were all made just now.
        Assert.Equal(12, analytics.Weekly.Count);
        Assert.Equal(12, analytics.Monthly.Count);
        Assert.Equal(Day.String(CalendarPlanner.WeekStart(Day.Now(), DayOfWeek.Monday)), analytics.Weekly[^1].Start);
        Assert.Equal(Day.String(new DateTime(Day.Now().Year, Day.Now().Month, 1)), analytics.Monthly[^1].Start);
        Assert.True(analytics.Weekly.Sum(week => week.Created) <= analytics.Total);
        Assert.True(analytics.Weekly[^1].Created > 0);

        // Every breakdown but labels adds up to the total; an item counts under each of its labels.
        foreach (var breakdown in new[] { AnalyticsBreakdown.Priority, AnalyticsBreakdown.Type, AnalyticsBreakdown.Module, AnalyticsBreakdown.Lane })
        {
            Assert.Equal(analytics.Total, analytics.Slices(breakdown).Sum(slice => slice.Total));
            Assert.Equal(analytics.Done, analytics.Slices(breakdown).Sum(slice => slice.Done));
        }
        foreach (var label in model.Labels)
        {
            var slice = analytics.ByLabel.Single(slice => slice.Key == label.Id);
            Assert.Equal(label.Name, slice.Name);
            Assert.Equal(model.Tasks.Count(task => task.LabelIds.Contains(label.Id)), slice.Total);
        }
        Assert.Equal(model.Tasks.Count(task => task.LabelIds.Count == 0), analytics.ByLabel.Where(slice => slice.Key == "").Sum(slice => slice.Total));
        Assert.Equal(model.Lanes.Select(lane => lane.Name), analytics.ByLane.Select(slice => slice.Name));
        Assert.Equal(Names.Priorities.Select(priority => priority.Title()), analytics.ByPriority.Select(slice => slice.Name));
    }

    [Fact]
    public void ModuleProgressIsTheSidebarRings()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var project = model.Projects.First(project => temp.Store.Modules(project.Id).Count > 0);
        model.Destination = Destination.Project(project.Id);
        var analytics = model.ProjectAnalytics(project.Id)!;
        Assert.Equal(model.Modules.Select(module => module.Name), analytics.Modules.Select(module => module.Name));
        Assert.Contains(analytics.Modules, module => module.Parts.Count > 0);
        foreach (var module in model.Modules)
        {
            var (parts, total) = ModuleProgress.Of(model.TasksInModule(module), model.Lanes);
            var counted = analytics.Modules.Single(other => other.Id == module.Id);
            Assert.Equal(total, counted.Total);
            Assert.Equal(parts, counted.Parts);
        }
    }

    [Fact]
    public void ANumberShowsItsItemsInWorkItems()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var project = model.Projects[0];
        model.Destination = Destination.Project(project.Id);
        model.ProjectTab = ProjectTab.Overview;
        model.PriorityFilter = new() { Priority.High };
        model.AnalyticsProjectId = project.Id;
        Assert.Equal(Presentation.Analytics, model.OpenPresentation);

        model.ShowInWorkItems(project.Id, TaskStatus.Doing);
        Assert.Null(model.OpenPresentation);
        Assert.Equal(ProjectTab.WorkItems, model.ProjectTab);
        Assert.Empty(model.PriorityFilter);
        var shown = model.Tasks.Where(model.MatchesFilters).ToList();
        Assert.NotEmpty(shown);
        Assert.All(shown, task => Assert.Equal(TaskStatus.Doing, task.Status));
        Assert.Equal(model.ProjectAnalytics(project.Id)!.Doing, shown.Count);
        var filter = Assert.Single(model.ActiveFilters());
        Assert.Equal(("Status", "In Progress"), (filter.Kind, filter.Title));
        filter.Remove();
        Assert.False(model.HasActiveFilters);

        // Overdue: open items past their due date, never a done one.
        var late = model.Tasks.First(task => task.Status == TaskStatus.Todo);
        late.DueDate = Day.DaysFromToday(-3);
        temp.Store.UpdateTask(late);
        var finished = model.Tasks.First(task => task.Status == TaskStatus.Done);
        finished.DueDate = Day.DaysFromToday(-3);
        temp.Store.UpdateTask(finished);
        model.Reload();
        model.ShowInWorkItems(project.Id, null, overdue: true);
        shown = model.Tasks.Where(model.MatchesFilters).ToList();
        Assert.Contains(shown, task => task.Id == late.Id);
        Assert.DoesNotContain(shown, task => task.Id == finished.Id);
        Assert.Equal(model.ProjectAnalytics(project.Id)!.Overdue, shown.Count);
        Assert.Equal("Overdue", Assert.Single(model.ActiveFilters()).Title);

        // Total clears every filter; Done shows the old done items too, past the board's cutoff.
        model.ShowInWorkItems(project.Id, null);
        Assert.False(model.HasActiveFilters);
        var doneLane = model.Lanes.First(lane => lane.Status == TaskStatus.Done);
        var cutoff = Day.NowMillis + 60_000;
        Assert.Empty(model.VisibleTasks(doneLane, cutoff));
        model.ShowInWorkItems(project.Id, TaskStatus.Done);
        Assert.Equal(model.ProjectAnalytics(project.Id)!.Done, model.Lanes.Where(lane => lane.Status == TaskStatus.Done).Sum(lane => model.VisibleTasks(lane, cutoff).Count));
    }

    [Fact]
    public void OneDialogAtATime()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.AnalyticsProjectId = model.Projects[0].Id;
        model.IsSearching = true;
        Assert.Null(model.AnalyticsProjectId);
        model.AnalyticsProjectId = model.Projects[0].Id;
        Assert.False(model.IsSearching);
        model.CloseAll();
        Assert.Null(model.OpenPresentation);
        Assert.Contains(PaletteCommand.Available(model), command => command.Id == "analytics");
    }

    [Fact]
    public void PeriodsHaveWordsAndTheTableCopies()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        var week = new AnalyticsPeriod { Start = "2026-12-21", Created = 3, Done = 1 };
        var month = new AnalyticsPeriod { Start = "2026-12-01", Created = 9, Done = 4 };
        Assert.Equal("Dec 21", AnalyticsCharts.Short(week, AnalyticsSpan.Week, culture));
        Assert.Equal("Dec", AnalyticsCharts.Short(month, AnalyticsSpan.Month, culture));
        Assert.Equal("Jan 2027", AnalyticsCharts.Short(new AnalyticsPeriod { Start = "2027-01-01" }, AnalyticsSpan.Month, culture));
        Assert.StartsWith("W52", AnalyticsCharts.Long(week, AnalyticsSpan.Week, culture));
        Assert.Equal("December 2026", AnalyticsCharts.Long(month, AnalyticsSpan.Month, culture));
        var table = AnalyticsCharts.Table(new[] { month }, AnalyticsSpan.Month, culture).Split(Environment.NewLine);
        Assert.Equal(new[] { "Month\tCreated\tDone", "December 2026\t9\t4" }, table);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, 4)]
    [InlineData(5, 8)]
    [InlineData(9, 10)]
    [InlineData(17, 20)]
    [InlineData(21, 40)]
    [InlineData(81, 100)]
    [InlineData(4000, 4000)]
    [InlineData(4001, 8000)]
    public void TheAxisEndsOnARoundNumber(int largest, int top) => Assert.Equal(top, AnalyticsCharts.Ceiling(largest));
}
