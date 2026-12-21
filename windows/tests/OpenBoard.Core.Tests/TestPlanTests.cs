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
