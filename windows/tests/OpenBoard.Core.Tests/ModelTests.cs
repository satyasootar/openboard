using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class ModelTests
{
    [Fact]
    public void OpensTheLastProjectOnLaunch()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var read = temp.Store.Projects(false)[1];
        settings.Set(SettingKey.LastProjectId, read.Id);
        Assert.Equal(read.Id, temp.Model(settings).Destination.ProjectId);
        settings.Set(SettingKey.LaunchPage, LaunchPage.Home);
        Assert.True(temp.Model(settings).Destination.IsHome);
    }

    [Fact]
    public void HomeLoadsEveryProjectsTasks()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Home;
        Assert.Equal(18, model.Tasks.Count);
        Assert.Empty(model.Lanes);
    }

    [Fact]
    public void HomeShowsWhereEveryProjectStandsFromOneCall()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Home;
        var home = model.Home;

        // The numbers are counts anyone can make from the work items.
        var open = model.Tasks.Count(task => task.Status != TaskStatus.Done);
        Assert.Equal(open, home.Counts.Open);
        Assert.Equal(model.Tasks.Count(task => task.Status == TaskStatus.Doing), home.Counts.InProgress);
        Assert.Equal(home.Counts.InProgress, home.InProgress.Count);
        Assert.Equal(model.Projects.Select(project => project.Id), home.Projects.Select(project => project.ProjectId));
        Assert.Equal(open, home.Projects.Sum(project => project.Open));
        Assert.Equal(home.Deadlines.Count(deadline => deadline.Group == DeadlineGroup.Overdue), home.Counts.Overdue);

        // The seeded store has one item due two days ago, one today, one tomorrow.
        string Due(DeadlineGroup group) => Assert.Single(home.Deadlines, deadline => deadline.Group == group).Task.Title;
        Assert.Equal("Fix the HTTPS redirect loop", Due(DeadlineGroup.Overdue));
        Assert.Equal("Write the About page", Due(DeadlineGroup.Today));
        Assert.Equal("Notes on “Deep Work”", Due(DeadlineGroup.Tomorrow));
        Assert.Equal(DeadlineGroup.Overdue, home.Deadlines[0].Group);
        // In progress names the lane, which need not be called In Progress.
        Assert.Contains(home.InProgress, item => item.Lane == "Review" && item.Task.Title == "Contact page copy");
        // Up next is the urgent To Do item, as `openboard next` picks it.
        var website = home.Projects[0];
        Assert.Equal("Fix the HTTPS redirect loop", website.UpNext?.Title);
        Assert.Equal(Day.DaysFromToday(-2), website.NextDue);
        Assert.True(website.ChangedAt > 0);
        Assert.Equal(10, home.Recent.Count);
        Assert.All(home.Recent, item => Assert.NotEqual("", item.Change));

        // Kept between two draws; read again once the store has changed.
        Assert.Same(home, model.Home);
        var overdue = home.Deadlines[0].Task;
        var done = temp.Store.Lanes(overdue.ProjectId).First(lane => lane.Status == TaskStatus.Done);
        temp.Store.MoveTask(overdue.Id, done.Id, 0);
        model.Reload();
        var after = model.Home;
        Assert.NotSame(home, after);
        Assert.Equal(0, after.Counts.Overdue);
        Assert.Equal(home.Counts.Open - 1, after.Counts.Open);
        Assert.Equal(home.Counts.DoneThisWeek + 1, after.Counts.DoneThisWeek);
        Assert.Equal(overdue.Id, after.Done[0].Id);
        Assert.Equal((overdue.Id, $"moved to {done.Name}"), (after.Recent[0].Task.Id, after.Recent[0].Change));
        Assert.NotEqual(overdue.Id, after.Projects[0].UpNext?.Id);
    }

    [Fact]
    public void OnlyOnePresentationIsOpen()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.IsSearching = true;
        model.BeginNewTask();
        Assert.False(model.IsSearching);
        Assert.NotNull(model.TaskDraft);
        model.IsManagingProjects = true;
        Assert.Null(model.TaskDraft);
        Assert.Equal(Presentation.ManageProjects, model.OpenPresentation);
        model.CloseAll();
        Assert.Null(model.OpenPresentation);
    }

    [Fact]
    public void FiltersNarrowTheBoard()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        Assert.Equal(3, model.VisibleTasks(todo).Count);
        model.PriorityFilter = new() { Priority.Urgent };
        Assert.Single(model.VisibleTasks(todo));
        Assert.True(model.HasActiveFilters);
        model.ClearFilters();
        model.KindFilter = new() { TaskKind.Improvement };
        Assert.Equal("Compress hero images", model.VisibleTasks(todo).Single().Title);
        var bug = model.Labels.First(label => label.Name == "Bug");
        model.ShowWorkItems(label: bug);
        Assert.Single(model.VisibleTasks(todo));
        model.Destination = Destination.Home;
        Assert.False(model.HasActiveFilters);
    }

    [Fact]
    public void ALaneFromTheSidebarShowsOnlyThatLane()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        var doing = model.BoardLanes.First(lane => lane.Status == TaskStatus.Doing);
        var inTodo = model.VisibleTasks(todo).Count;
        Assert.True(inTodo > 0 && model.VisibleTasks(doing).Count > 0);

        // It replaces the filters in use, shows as one chip, and counts in the header.
        model.PriorityFilter = new() { Priority.Urgent };
        model.ShowWorkItems(lane: todo);
        Assert.Equal(ProjectTab.WorkItems, model.ProjectTab);
        Assert.Empty(model.PriorityFilter);
        Assert.Equal(inTodo, model.VisibleTasks(todo).Count);
        Assert.Empty(model.VisibleTasks(doing));
        Assert.Equal("Lane: To Do", string.Join(", ", model.ActiveFilters().Select(filter => $"{filter.Kind}: {filter.Title}")));
        Assert.Equal(inTodo, model.OpenTaskCount);

        // A Done lane asked for shows all of its items, the old ones too.
        var done = model.BoardLanes.First(lane => lane.Status == TaskStatus.Done);
        model.ShowWorkItems(lane: done);
        Assert.Equal(model.TasksIn(done).Count, model.VisibleTasks(done, doneCutoff: long.MaxValue).Count);

        // The chip's x, another sidebar row, and leaving the project all take it off.
        model.ActiveFilters().Single().Remove();
        Assert.False(model.HasActiveFilters);
        model.ShowWorkItems(lane: todo);
        model.ShowWorkItems(module: model.Modules[0]);
        Assert.Null(model.LaneFilter);
        model.ShowWorkItems(lane: todo);
        model.Destination = Destination.Home;
        Assert.Null(model.LaneFilter);
    }

    [Fact]
    public void WorkItemsHeaderFollowsTheFilters()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        Assert.Equal("Work Items", ProjectTab.WorkItems.Title());
        var open = model.Tasks.Count(task => task.Status != TaskStatus.Done);
        Assert.True(open < model.Tasks.Count);
        Assert.Equal(open, model.OpenTaskCount);
        Assert.Empty(model.ActiveFilters());

        // The count follows what is added and archived.
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        model.AddTask("One more", todo);
        Assert.Equal(open + 1, model.OpenTaskCount);
        model.ArchiveTask(model.Tasks.First(task => task.Title == "One more"));
        Assert.Equal(open, model.OpenTaskCount);

        model.PriorityFilter = new() { Priority.Urgent, Priority.Low };
        model.LabelFilter = new() { model.Labels.First(label => label.Name == "Bug").Id };
        model.ModuleFilter = model.Modules.First(module => module.Name == "Launch").Id;
        Assert.Equal(new[] { "Label: Bug", "Module: Launch", "Priority: Low", "Priority: Urgent" },
            model.ActiveFilters().Select(filter => $"{filter.Kind}: {filter.Title}").Order());
        Assert.Equal(new[] { "label-Bug", "module", "priority-low", "priority-urgent" }, model.ActiveFilters().Select(filter => filter.Id).Order());
        Assert.Equal(1, model.OpenTaskCount);

        // Each chip's x takes off its own filter and leaves the others.
        model.ActiveFilters().Single(filter => filter.Id == "priority-low").Remove();
        Assert.Equal(new[] { Priority.Urgent }, model.PriorityFilter);
        model.ActiveFilters().Single(filter => filter.Id == "module").Remove();
        Assert.Null(model.ModuleFilter);
        Assert.Equal(2, model.ActiveFilters().Count);
        model.ClearFilters();
        Assert.Empty(model.ActiveFilters());
        Assert.Equal(open, model.OpenTaskCount);
    }

    [Fact]
    public void TheCountIsWhatTheViewShows()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        model.Settings.Set(SettingKey.DoneWindow, DoneWindow.All);
        var all = model.Tasks.Count;
        var done = model.Tasks.Count(task => task.Status == TaskStatus.Done);
        var backlog = model.Tasks.Count(task => task.Status == TaskStatus.Backlog);
        Assert.True(done > 0 && backlog > 0 && all > done + backlog);

        // Every view shows done items until Display hides them, so the chip is not the open count.
        foreach (var layout in Enum.GetValues<WorkLayout>()) Assert.Equal(all, model.ShownTaskCount(layout));
        Assert.Equal(all - done, model.OpenTaskCount);

        // Hiding the Done lane takes its items out of Kanban and List; the other views have no such switch.
        model.Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Hidden);
        Assert.Equal(all - done, model.ShownTaskCount(WorkLayout.Kanban));
        Assert.Equal(all - done, model.ShownTaskCount(WorkLayout.List));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Spreadsheet));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Gantt));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Calendar));
        // Collapsed is still on the page, with its number on the band.
        model.Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Collapsed);
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.List));

        // The Kanban without its backlog column; the List always has the backlog group.
        model.Settings.Set(SettingKey.ShowBacklogColumn, false);
        Assert.Equal(all - backlog, model.ShownTaskCount(WorkLayout.Kanban));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.List));

        // Done items older than the done window are not on the Kanban or in the List.
        model.Settings.Set(SettingKey.ShowBacklogColumn, true);
        model.Settings.Set(SettingKey.DoneWindow, DoneWindow.Week);
        var cutoff = DoneWindow.Week.CutoffMillis();
        var recent = model.Tasks.Count(task => task.Status != TaskStatus.Done || task.CompletedAt is not { } at || at >= cutoff);
        Assert.Equal(recent, model.ShownTaskCount(WorkLayout.Kanban));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Spreadsheet));

        // Filters count in every view.
        model.PriorityFilter = new() { Priority.Urgent };
        var urgent = model.Tasks.Count(task => task.Priority == Priority.Urgent);
        Assert.True(urgent > 0 && urgent < all);
        Assert.Equal(urgent, model.ShownTaskCount(WorkLayout.Spreadsheet));
    }

    [Fact]
    public void AStartAfterTheDueDateIsRefusedAndShown()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var task = model.Tasks.First(item => item.Status == TaskStatus.Todo);
        model.Save(task with { StartDate = "2026-12-20", DueDate = "2026-12-26" });
        Assert.Null(model.ErrorMessage);
        // What the date chip does when it closes with a start after the due date.
        var saved = model.Tasks.First(item => item.Id == task.Id);
        model.Save(saved with { StartDate = "2026-12-27" });
        Assert.NotNull(model.ErrorMessage);
        var after = temp.Store.Tasks(task.ProjectId).First(item => item.Id == task.Id);
        Assert.Equal(("2026-12-20", "2026-12-26"), (after.StartDate, after.DueDate));
    }

    [Fact]
    public void FoldedLanesAreKeptPerProject()
    {
        using var temp = new TempStore(seeded: true);
        var settingsPath = Path.Combine(temp.Folder, "settings.json");
        var model = temp.Model(AppSettings.Load(settingsPath));
        var (first, second) = (model.Projects[0], model.Projects[1]);
        model.Destination = Destination.Project(first.Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        var doing = model.BoardLanes.First(lane => lane.Status == TaskStatus.Doing);
        Assert.False(model.IsLaneFolded(todo));
        model.SetLaneFolded(todo, true);
        model.SetLaneFolded(doing, true);
        model.SetLaneFolded(doing, false);
        Assert.True(model.IsLaneFolded(todo));
        Assert.False(model.IsLaneFolded(doing));

        model.Destination = Destination.Project(second.Id);
        Assert.All(model.Lanes, lane => Assert.False(model.IsLaneFolded(lane)));

        // Still folded after a restart, and only in its own project.
        var again = temp.Model(AppSettings.Load(settingsPath));
        again.Destination = Destination.Project(first.Id);
        Assert.Equal(new[] { todo.Id }, again.Lanes.Where(again.IsLaneFolded).Select(lane => lane.Id));
    }

    [Fact]
    public void EveryViewIsInTheSwitcherWithAShortcut()
    {
        Assert.Equal(Enum.GetValues<WorkLayout>().Order(), WorkLayouts.All.Order());
        Assert.Equal("Ctrl+Shift+1", WorkLayouts.All[0].Shortcut());
        Assert.Equal($"Ctrl+Shift+{WorkLayouts.All.Length}", WorkLayout.Gantt.Shortcut());
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var commands = PaletteCommand.Available(model);
        foreach (var layout in WorkLayouts.All)
        {
            var command = commands.Single(command => command.Id == $"layout-{AppSettings.RawValue(layout)}");
            Assert.Equal(layout.Shortcut(), command.Shortcut);
            // No other command of the palette is on a view's keys.
            Assert.Single(commands, other => other.Shortcut == layout.Shortcut());
            model.ProjectTab = ProjectTab.Overview;
            command.Run(model);
            Assert.Equal(layout, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
            Assert.Equal(ProjectTab.WorkItems, model.ProjectTab);
        }
    }

    [Fact]
    public void CreatesAndEditsWorkItemsFromDrafts()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        model.BeginNewTask();
        var draft = model.TaskDraft!;
        Assert.Equal(TaskStatus.Todo, model.Lanes.First(lane => lane.Id == draft.LaneId).Status);
        draft.Title = "Add a sitemap";
        draft.Priority = Priority.High;
        draft.LabelIds = new() { model.Labels[0].Id };
        Assert.True(model.Create(draft));
        var task = model.Tasks.Single(item => item.Title == "Add a sitemap");
        Assert.Equal(Priority.High, task.Priority);
        Assert.Single(task.LabelIds);

        var edit = TaskDraft.Editing(task);
        edit.Title = "  Add a sitemap.xml ";
        edit.LaneId = model.BoardLanes.First(lane => lane.Status == TaskStatus.Done).Id;
        Assert.True(model.Apply(edit));
        task = model.Tasks.Single(item => item.Id == task.Id);
        Assert.Equal("Add a sitemap.xml", task.Title);
        Assert.Equal(TaskStatus.Done, task.Status);
        edit.Title = " ";
        Assert.False(model.Apply(edit));
    }

    [Fact]
    public void LaneTaskRoutingOpensInlineOrFullSheetWithContext()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var backlog = model.Lanes.First(lane => lane.Status == TaskStatus.Backlog);
        var todo = model.Lanes.First(lane => lane.Status == TaskStatus.Todo);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        var done = model.Lanes.First(lane => lane.Status == TaskStatus.Done);
        var launch = model.Modules.First(module => module.Name == "Launch");

        model.BeginTaskFromLane(todo, openDetails: false);
        Assert.Equal(todo.Id, model.AddingTaskInLaneId);
        Assert.Null(model.TaskDraft);

        model.ModuleFilter = launch.Id;
        model.PriorityFilter = new() { Priority.Urgent };
        model.LabelFilter = new() { model.Labels[0].Id };
        model.BeginTaskFromLane(review, openDetails: true);
        Assert.Null(model.AddingTaskInLaneId);
        var firstDraft = model.TaskDraft!;
        Assert.Equal(web.Id, firstDraft.ProjectId);
        Assert.Equal(review.Id, firstDraft.LaneId);
        Assert.Equal(launch.Id, firstDraft.ModuleId);
        Assert.Equal(Priority.None, firstDraft.Priority);
        Assert.Empty(firstDraft.LabelIds);
        Assert.Equal(TaskKind.Task, firstDraft.Kind);

        model.BeginTaskFromLane(review, openDetails: true);
        Assert.Same(firstDraft, model.TaskDraft);

        var countBeforeCancel = model.Tasks.Count;
        model.TaskDraft = null;
        Assert.Equal(countBeforeCancel, model.Tasks.Count);

        model.ModuleFilter = "missing-module-id";
        model.BeginTaskFromLane(backlog, openDetails: true);
        Assert.Equal(backlog.Id, model.TaskDraft!.LaneId);
        Assert.Null(model.TaskDraft.ModuleId);

        model.ModuleFilter = null;
        model.BeginTaskFromLane(done, openDetails: true);
        var doneDraft = model.TaskDraft!;
        Assert.Equal(done.Id, doneDraft.LaneId);
        Assert.Null(doneDraft.ModuleId);
        doneDraft.Title = "Created at bottom";
        Assert.True(model.Create(doneDraft));
        Assert.Equal(countBeforeCancel + 1, model.Tasks.Count);
        Assert.Equal("Created at bottom", model.TasksIn(done)[^1].Title);

        settings.Set(SettingKey.NewTaskPosition, NewTaskPosition.Top);
        model.TaskDraft = null;
        model.BeginTaskFromLane(done, openDetails: true);
        var topDraft = model.TaskDraft!;
        topDraft.Title = "Created at top";
        Assert.True(model.Create(topDraft));
        Assert.Equal("Created at top", model.TasksIn(done)[0].Title);

        var staleLane = todo with { Id = "deleted-lane-id" };
        model.BeginNewTask(staleLane);
        Assert.Equal(todo.Id, model.TaskDraft!.LaneId);
    }

    [Fact]
    public void NewTasksGoWhereTheSettingSays()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        model.AddTask("Last", todo);
        Assert.Equal("Last", model.TasksIn(todo)[^1].Title);
        settings.Set(SettingKey.NewTaskPosition, NewTaskPosition.Top);
        model.AddTask("First", todo);
        Assert.Equal("First", model.TasksIn(todo)[0].Title);
    }

    [Fact]
    public void MovesTasksBetweenLanes()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var task = model.Tasks.First(item => item.Title == "Compress hero images");
        Assert.True(model.CanMoveTask(task, 1));
        model.MoveTaskByLanes(task, 1);
        Assert.Equal(TaskStatus.Doing, model.Tasks.First(item => item.Id == task.Id).Status);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        model.MoveTask(task.Id, review, 0);
        Assert.Equal(review.Id, model.TasksIn(review)[0].LaneId);
        Assert.Equal(task.Id, model.TasksIn(review)[0].Id);
    }

    [Fact]
    public void LocalTaskPatchesMatchStoreAfterReload()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        var done = model.BoardLanes.First(lane => lane.Status == TaskStatus.Done);
        var bug = model.Labels.First(label => label.Name == "Bug");

        Assert.True(model.AddTask("Blocker", todo));
        Assert.True(model.AddTask("Dependent", todo));
        var blocker = model.TasksIn(todo).Single(t => t.Title == "Blocker");
        var dependent = model.TasksIn(todo).Single(t => t.Title == "Dependent");
        Assert.True(model.CreateItemLink(blocker.Id, LinkKind.Blocks, dependent.Id, null));
        Assert.True(model.IsBlocked(dependent.Id));

        model.ToggleLabel(bug, dependent);
        Assert.Contains(bug.Id, model.Tasks.Single(t => t.Id == dependent.Id).LabelIds);

        model.MoveTask(blocker.Id, done, 0);
        Assert.False(model.IsBlocked(dependent.Id));
        var beforeReloadOrder = model.TasksIn(done).Select(t => t.Id).ToList();
        model.ReloadTasks();
        Assert.Equal(beforeReloadOrder, model.TasksIn(done).Select(t => t.Id).ToList());
    }

    [Fact]
    public void DeletingALaneMovesItsTasksLeft()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        var receiving = model.LaneReceivingTasks(review)!;
        Assert.Equal(TaskStatus.Doing, receiving.Status);
        model.DeleteLane(review);
        Assert.DoesNotContain(model.Lanes, lane => lane.Id == review.Id);
        Assert.Contains(model.TasksIn(receiving), task => task.Title == "Contact page copy");
    }

    [Fact]
    public void ArchiveRestoreAndDelete()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var contact = model.Tasks.First(task => task.Title == "Contact page copy");
        model.SelectedTaskId = contact.Id;
        model.ArchiveTask(contact);
        Assert.Null(model.SelectedTaskId);
        Assert.Single(model.ArchivedTasks(web.Id));
        Assert.False(model.IsPinned(PinKind.Task, contact.Id, web.Id));
        model.RestoreTask(contact);
        Assert.Contains(model.Tasks, task => task.Id == contact.Id);

        model.RequestDelete(contact);
        Assert.Equal(contact.Id, model.TaskPendingDeletion?.Id);
        settings.Set(SettingKey.ConfirmDeletes, false);
        model.RequestDelete(contact);
        Assert.DoesNotContain(model.Tasks, task => task.Id == contact.Id);
    }

    [Fact]
    public void NewProjectDraftSavesOnlyOnCreate()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.BeginNewProject();
        Assert.NotNull(model.ProjectDraft);
        model.EditDraft(draft => draft with { Name = "Garden" });
        Assert.Equal("GAR", model.DraftKey);
        Assert.Equal(3, temp.Store.Projects(false).Count);
        model.CancelNewProject();
        Assert.Null(model.ProjectDraft);

        model.BeginNewProject();
        model.EditDraft(draft => draft with { Name = "Garden", Key = "gdn", ThemeColors = new() { "#46A758" } });
        model.DraftKeyEdited = true;
        Assert.True(model.CreateDraftProject());
        Assert.Null(model.ProjectDraft);
        var garden = model.SelectedProject!;
        Assert.Equal("GDN", garden.Key);
        Assert.Equal(new[] { "#46A758" }, garden.ThemeColors);
        Assert.Equal(ProjectTab.Overview, model.ProjectTab);
    }

    [Fact]
    public void PinsResolveToTheirItems()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        var items = model.PinnedItems(web.Id);
        Assert.Equal("Contact page copy", items[0].Task?.Title);
        Assert.Equal("Launch", items[1].Module?.Name);
        model.MovePin(items[1].Pin.Id, 0);
        Assert.Equal("Launch", model.PinnedItems(web.Id)[0].Module?.Name);
    }

    [Fact]
    public void PicksUpOutsideChanges()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        Assert.False(model.PollOutsideChanges());
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.CreateTask(model.Lanes[1].Id, "Written by an agent", false);
        }
        model.IsDragging = true;
        Assert.False(model.PollOutsideChanges());
        model.IsDragging = false;
        Assert.True(model.PollOutsideChanges());
        Assert.Contains(model.Tasks, task => task.Title == "Written by an agent");
    }

    [Fact]
    public void ErrorsShowAsMessages()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        Assert.False(model.UpdateProject(web with { Key = "READ" }));
        Assert.False(string.IsNullOrEmpty(model.ErrorMessage));
    }

    [Fact]
    public void PaletteCommandsMatchWordPrefixes()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        Assert.Contains(PaletteCommand.Matching(model, "new work"), command => command.Id == "new-task");
        Assert.Contains(PaletteCommand.Matching(model, "swi read"), command => command.Title == "Switch to Reading List");
        Assert.Empty(PaletteCommand.Matching(model, "ork"));
        model.SelectedTaskId = model.Tasks[0].Id;
        var done = PaletteCommand.Available(model).Single(command => command.Id == "task-done");
        done.Run(model);
        Assert.Equal(TaskStatus.Done, model.Tasks.First(task => task.Id == model.SelectedTaskId || task.Title == "Dark mode for the blog").Status);
        PaletteCommand.Available(model).Single(command => command.Id == "tab-Modules").Run(model);
        Assert.Equal(ProjectTab.Modules, model.ProjectTab);
    }

    [Fact]
    public void SwitchingProjectsKeepsBoardLayoutAndBacklogColumn()
    {
        using var temp = new TempStore(seeded: true);
        var settingsPath = Path.Combine(temp.Folder, "settings.json");
        var settings = AppSettings.Load(settingsPath);
        var model = temp.Model(settings);
        var school = model.Projects[0];
        var main = model.Projects[1];

        model.Destination = Destination.Project(school.Id);
        Assert.Equal(school.Id, model.Settings.BoardProjectId);
        model.Settings.Set(SettingKey.WorkLayout, WorkLayout.List);
        model.Settings.Set(SettingKey.ShowBacklogColumn, false);

        model.Destination = Destination.Project(main.Id);
        Assert.Equal(main.Id, model.Settings.BoardProjectId);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.True(model.Settings.Bool(SettingKey.ShowBacklogColumn));
        model.Settings.Set(SettingKey.WorkLayout, WorkLayout.Kanban);
        model.Settings.Set(SettingKey.ShowBacklogColumn, true);

        model.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.List, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
        Assert.False(model.Settings.Bool(SettingKey.ShowBacklogColumn));

        PaletteCommand.Available(model).Single(command => command.Id == "layout-kanban").Run(model);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        model.Destination = Destination.Project(main.Id);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        model.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));

        var reloaded = AppSettings.Load(settingsPath);
        var again = temp.Model(reloaded);
        again.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.Kanban, again.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.False(again.Settings.Bool(SettingKey.ShowBacklogColumn));
        again.Destination = Destination.Project(main.Id);
        Assert.Equal(WorkLayout.Kanban, again.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.True(again.Settings.Bool(SettingKey.ShowBacklogColumn));
    }

    [Fact]
    public void BackupsKeepTheNewestFourteen()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        try
        {
            for (var day = 0; day < 16; day++)
            {
                Day.Now = () => start.AddDays(day);
                Assert.True(Backups.RunIfDue(model));
                Assert.False(Backups.RunIfDue(model));
            }
            var files = Directory.GetFiles(Backups.Folder(temp.Path), "*.json");
            Assert.Equal(Backups.Kept, files.Length);
            Assert.Contains(files, file => file.EndsWith("OpenBoard 2026-01-16T09-00-00.json"));
            settings.Set(SettingKey.AutomaticBackups, false);
            Day.Now = () => start.AddDays(40);
            Assert.False(Backups.RunIfDue(model));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public async Task BackgroundBackupWritesFileAndRespectsSchedule()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var now = new DateTime(2026, 2, 1, 10, 0, 0);
        try
        {
            Day.Now = () => now;
            string? error = null;
            Assert.True(await Backups.RunIfDueAsync(temp.Path, settings, msg => error = msg));
            Assert.Null(error);
            Assert.Single(Directory.GetFiles(Backups.Folder(temp.Path), "*.json"));
            Assert.False(await Backups.RunIfDueAsync(temp.Path, settings, msg => error = msg));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void ActorsGetTheirProviderFromTheCoreAndAnAppItemIsYours()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        // One table, in the core: the app only asks.
        Assert.Equal(("claude", "Claude"), (model.ProviderOf("Claude-Code").Id, model.ProviderOf("claude-code").Name));
        Assert.Equal("Claude · claude-code", model.ActorTitle("claude-code"));
        Assert.Equal("Claude", model.ActorTitle("claude"));
        Assert.Equal("OpenAI · codex", model.ActorTitle("codex"));
        Assert.Equal("my-bot", model.ActorTitle(" my-bot "));
        Assert.Equal("agent", model.ProviderOf("my-bot").Id);
        Assert.Equal("You", model.ActorTitle(""));
        Assert.Equal("Command line", model.ActorTitle("cli"));

        // What the app makes and finishes has no actor: it is yours.
        var project = temp.Store.CreateProject("Agents");
        var lanes = temp.Store.Lanes(project.Id);
        var task = temp.Store.CreateTask(lanes.First(lane => lane.Status == TaskStatus.Todo).Id, "Mine", atTop: false);
        Assert.Equal(("", ""), (task.CreatedBy, task.CompletedBy));
        Assert.Equal("you", model.ProviderOf(task.CreatedBy).Id);
        var done = temp.Store.MoveTask(task.Id, lanes.First(lane => lane.Status == TaskStatus.Done).Id, 0);
        Assert.Equal(TaskStatus.Done, done.Status);
        Assert.Equal("", done.CompletedBy);
        Assert.True(AppSettings.InMemory().Bool(SettingKey.ShowAgents));
        Assert.Contains(SettingKey.ShowAgents, BoardSettings.Keys);
    }
}
