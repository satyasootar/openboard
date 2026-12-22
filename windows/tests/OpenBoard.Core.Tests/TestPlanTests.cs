using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public sealed class TestPlanTests
{
    [Fact]
    public void TestPlansPersistWithHistoryAndTransfer()
    {
        using var temp = new TempStore(seeded: true);
        var project = temp.Store.Projects(false).First();
        var task = temp.Store.Tasks(project.Id).First();
        temp.Store.UpdateTask(task with { HowToTest = "1. Open\n2. Check", Notes = "Original notes" });
        var saved = temp.Store.Tasks(project.Id).First(t => t.Id == task.Id);
        Assert.Equal("1. Open\n2. Check", saved.HowToTest);
        Assert.Equal("Original notes", saved.Notes);
        Assert.Contains(temp.Store.TaskHistory(task.Id), change => change.Field == "how to test");
        var copy = ProjectStore.Open(Path.Combine(temp.Folder, "copy.sqlite"));
        using (copy)
        {
            copy.ImportJson(temp.Store.ExportJson(), ImportMode.Merge);
            Assert.Equal(saved.HowToTest, copy.Tasks(project.Id).First(t => t.Id == task.Id).HowToTest);
        }
    }
}

public sealed class StartDateTests
{
    [Fact]
    public void StartDatesPersistWithHistoryAndNeverPassTheDueDate()
    {
        using var temp = new TempStore(seeded: true);
        var project = temp.Store.Projects(false).First();
        var task = temp.Store.Tasks(project.Id).First();
        temp.Store.UpdateTask(task with { StartDate = "2026-12-01", DueDate = "2026-12-10" });
        var saved = temp.Store.Tasks(project.Id).First(t => t.Id == task.Id);
        Assert.Equal(("2026-12-01", "2026-12-10"), (saved.StartDate, saved.DueDate));
        Assert.Contains(temp.Store.TaskHistory(task.Id), change => change.Field == "start date" && change.NewValue == "2026-12-01");

        Assert.ThrowsAny<Exception>(() => temp.Store.UpdateTask(saved with { StartDate = "2026-12-11" }));
        Assert.Equal("2026-12-01", temp.Store.Tasks(project.Id).First(t => t.Id == task.Id).StartDate);

        temp.Store.UpdateTask(saved with { StartDate = null });
        Assert.Null(temp.Store.Tasks(project.Id).First(t => t.Id == task.Id).StartDate);
    }

    [Fact]
    public void SeededWorkInProgressHasBarsForTheGanttLayout()
    {
        using var temp = new TempStore(seeded: true);
        var project = temp.Store.Projects(false).First();
        var chart = Gantt.Plan(temp.Store.Tasks(project.Id), temp.Store.Modules(project.Id), DateTime.Today);
        Assert.Contains(chart.Groups.SelectMany(group => group.Bars), bar => bar.End > bar.Start);
        Assert.NotEmpty(chart.Unscheduled);
    }
}
