using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class SpreadsheetTests
{
    private static TaskItem Task(string id, Priority priority = Priority.None, string? due = null, string lane = "todo", string? module = null,
        string labels = "", TaskKind kind = TaskKind.Task, long created = 0, long? completed = null, string? commit = null, string? commitDate = null) => new()
    {
        Id = id, Title = id, Priority = priority, DueDate = due, LaneId = lane, ModuleId = module, Notes = labels, Kind = kind,
        CreatedAt = created, CompletedAt = completed, CommitId = commit, CommitDate = commitDate,
    };

    private static string[] Sorted(IReadOnlyList<TaskItem> tasks, SheetColumn column, bool descending = false) =>
        Spreadsheet.Sort(tasks, new SheetSort(column, descending), task => task.LaneId == "todo" ? 1 : task.LaneId == "doing" ? 2 : 0,
            task => task.ModuleId, task => task.Notes).Select(task => task.Id).ToArray();

    [Fact]
    public void AHeaderClickGoesUpThenDownThenBackToBoardOrder()
    {
        var up = Spreadsheet.NextSort(null, SheetColumn.Due);
        Assert.Equal(new SheetSort(SheetColumn.Due, false), up);
        var down = Spreadsheet.NextSort(up, SheetColumn.Due);
        Assert.Equal(new SheetSort(SheetColumn.Due, true), down);
        Assert.Null(Spreadsheet.NextSort(down, SheetColumn.Due));
        // Another column starts over, ascending.
        Assert.Equal(new SheetSort(SheetColumn.Priority, false), Spreadsheet.NextSort(down, SheetColumn.Priority));
    }

    [Fact]
    public void WithoutASortTheRowsKeepBoardOrder()
    {
        var tasks = new[] { Task("b"), Task("a"), Task("c") };
        Assert.Equal(new[] { "b", "a", "c" }, Spreadsheet.Sort(tasks, null, _ => 0, _ => null, _ => "").Select(task => task.Id));
    }

    [Fact]
    public void EmptyValuesComeLastBothWaysAndTiesKeepBoardOrder()
    {
        var tasks = new[]
        {
            Task("none"), Task("late", due: "2026-12-31"), Task("early", due: "2026-01-05"), Task("late-too", due: "2026-12-31"), Task("none-too"),
        };
        Assert.Equal(new[] { "early", "late", "late-too", "none", "none-too" }, Sorted(tasks, SheetColumn.Due));
        Assert.Equal(new[] { "late", "late-too", "early", "none", "none-too" }, Sorted(tasks, SheetColumn.Due, descending: true));
    }

    [Fact]
    public void EveryColumnSorts()
    {
        var tasks = new[]
        {
            Task("b", Priority.Urgent, lane: "doing", module: "Launch", labels: "Bug, Design", kind: TaskKind.Feature, created: 30, completed: 90,
                commit: "1111111111", commitDate: "2026-12-01T09:00:00+05:30"),
            Task("C", Priority.Low, lane: "backlog", module: "checkout", labels: "", kind: TaskKind.Bug, created: 10,
                commit: "2222222222", commitDate: "2026-12-01T04:00:00+00:00"),
            Task("a", Priority.None, lane: "todo", labels: "Bug", kind: TaskKind.Task, created: 20, completed: 50),
        };
        Assert.Equal(new[] { "a", "b", "C" }, Sorted(tasks, SheetColumn.Title));
        Assert.Equal(new[] { "C", "a", "b" }, Sorted(tasks, SheetColumn.Status));
        // Low to Urgent; no priority is no value.
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Priority));
        Assert.Equal(new[] { "b", "C", "a" }, Sorted(tasks, SheetColumn.Priority, descending: true));
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Type));
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Module));
        Assert.Equal(new[] { "a", "b", "C" }, Sorted(tasks, SheetColumn.Labels));
        Assert.Equal(new[] { "C", "a", "b" }, Sorted(tasks, SheetColumn.Created));
        Assert.Equal(new[] { "a", "b", "C" }, Sorted(tasks, SheetColumn.Completed));
        // By the moment, not the text: 09:00 at +05:30 is before 04:00 UTC.
        Assert.Equal(new[] { "b", "C", "a" }, Sorted(tasks, SheetColumn.Commit));
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Commit, descending: true));
    }

    [Fact]
    public void TheChoicesAreKeptAsSettingsPerProject()
    {
        Assert.Equal(new SheetSort(SheetColumn.Due, true), Spreadsheet.ParseSort("due:desc"));
        Assert.Equal(new SheetSort(SheetColumn.Title, false), Spreadsheet.ParseSort("title"));
        Assert.Null(Spreadsheet.ParseSort(""));
        Assert.Null(Spreadsheet.ParseSort("nonsense:desc"));
        Assert.Equal("due:desc", Spreadsheet.FormatSort(new SheetSort(SheetColumn.Due, true)));
        Assert.Equal("", Spreadsheet.FormatSort(null));

        var hidden = Spreadsheet.ParseHidden("commit,created,title,nonsense");
        Assert.Equal(new[] { SheetColumn.Created, SheetColumn.Commit }, hidden.Order());
        Assert.Equal("created,commit", Spreadsheet.FormatHidden(hidden));
        Assert.Empty(Spreadsheet.ParseHidden(""));

        var widths = Spreadsheet.ParseWidths("title:420,labels:9999,status:x,nonsense:100,due:10");
        Assert.Equal(420, widths[SheetColumn.Title]);
        Assert.Equal(Spreadsheet.MaxWidth, widths[SheetColumn.Labels]);
        Assert.Equal(Spreadsheet.MinWidth, widths[SheetColumn.Due]);
        Assert.Equal(3, widths.Count);
        Assert.Equal("title:420,due:60,labels:600", Spreadsheet.FormatWidths(widths));

        // The three settings are per project.
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var (first, second) = (model.Projects[0], model.Projects[1]);
        model.Destination = Destination.Project(first.Id);
        settings.Set(SettingKey.SheetSort, "due:desc");
        settings.Set(SettingKey.SheetHidden, "commit");
        settings.Set(SettingKey.SheetWidths, "title:420");
        model.Destination = Destination.Project(second.Id);
        Assert.Equal("", settings.String(SettingKey.SheetSort));
        Assert.Equal("", settings.String(SettingKey.SheetHidden));
        Assert.Equal("", settings.String(SettingKey.SheetWidths));
        model.Destination = Destination.Project(first.Id);
        Assert.Equal("due:desc", settings.String(SettingKey.SheetSort));
        Assert.Equal("commit", settings.String(SettingKey.SheetHidden));
        Assert.Equal("title:420", settings.String(SettingKey.SheetWidths));
    }

    [Fact]
    public void EveryColumnHasATitleAWidthAndAKey()
    {
        Assert.Equal(Enum.GetValues<SheetColumn>().Length - 1, Spreadsheet.Columns.Length);
        Assert.DoesNotContain(SheetColumn.Title, Spreadsheet.Columns);
        Assert.Equal(Enum.GetValues<SheetColumn>().Length, Enum.GetValues<SheetColumn>().Select(column => column.Key()).Distinct().Count());
        Assert.Equal("Work item", SheetColumn.Title.Title());
        Assert.Equal("Due date", SheetColumn.Due.Title());
        Assert.All(Enum.GetValues<SheetColumn>(), column => Assert.InRange(column.DefaultWidth(), Spreadsheet.MinWidth, Spreadsheet.MaxWidth));
        // Room for "1c8d998 · Dec 23, 2026" in the fixed-width font: 22 characters of about 7 px and the cell's 20 px.
        Assert.True(SheetColumn.Commit.DefaultWidth() >= 22 * 7.5 + 20);
        Assert.False(SheetColumn.Commit.IsEditable());
        Assert.True(SheetColumn.Labels.IsEditable());
        Assert.Equal("1c8d998", Spreadsheet.ShortCommit("1c8d998abcdef0123456789"));
        Assert.Equal("", Spreadsheet.ShortCommit(null));
    }

    [Fact]
    public void ASaveNeverSendsTheCommitLink()
    {
        // The store answers a task with its commit; an update that carried `commit_id` back would
        // be taken as an edit of the link (and resolve the commit again, which fails offline).
        var task = Json.Read<TaskItem>("""{"id":"t1","title":"Linked","commit_id":"1c8d998abcdef","commit_date":"2026-12-23T10:00:00+05:30"}""");
        Assert.Equal("1c8d998abcdef", task.CommitId);
        Assert.Equal("2026-12-23T10:00:00+05:30", task.CommitDate);
        var sent = ProjectStore.WithoutCommit(task);
        Assert.False(sent.ContainsKey("commit_id"));
        Assert.False(sent.ContainsKey("commit_date"));
        Assert.Equal("Linked", (string?)sent["title"]);

        // Against the real store: saving an item leaves the fields as the store has them.
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var item = model.Tasks[0];
        Assert.Null(item.CommitId);
        model.Save(item with { CommitId = "not-a-commit", Title = "Renamed in a cell" });
        var saved = model.Tasks.First(other => other.Id == item.Id);
        Assert.Equal("Renamed in a cell", saved.Title);
        Assert.Null(saved.CommitId);
    }
}
