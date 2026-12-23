using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OpenBoard.Core;

namespace OpenBoard.App;

/// A work item's properties as chips that change the value in place: each is a button that opens
/// the property's menu, or the two date pickers. The List rows, the Kanban cards, and the
/// Spreadsheet's cells share them, so a property is edited the same way everywhere.
public static class TaskChips
{
    private static Button Chip(string id, string name, string tip, FlyoutBase flyout, params UIElement?[] content)
    {
        var button = new Button
        {
            Content = Ui.Row(5, content),
            Padding = new Thickness(7, 2, 7, 3),
            MinWidth = 0,
            MinHeight = 24,
            CornerRadius = new CornerRadius(4),
            Background = Ui.Transparent,
            BorderBrush = Ui.Divider,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = flyout,
        }.Id(id, name);
        ToolTipService.SetToolTip(button, tip);
        return button;
    }

    private static TextBlock Label(string text, Microsoft.UI.Xaml.Media.Brush? brush = null, double maxWidth = 150)
    {
        var label = Ui.Text(text, 12, null, brush ?? Ui.TextSecondary);
        label.MaxWidth = maxWidth;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        return label;
    }

    private static MenuFlyout Radios<T>(string group, IEnumerable<T> values, Func<T, string> title, Func<T, bool> isCurrent, Action<T> pick) =>
        Ui.LazyMenu(() => Ui.Menu(values.Select(value => (MenuFlyoutItemBase)Ui.Radio(title(value), group, isCurrent(value), () =>
        {
            if (!isCurrent(value)) pick(value);
        })).ToArray()));

    /// The lane as the status; its menu moves the item to the top of another lane.
    public static Button Status(MainWindow shell, TaskItem task)
    {
        var model = shell.Model;
        var lanes = model.LanesFor(task.ProjectId);
        var name = lanes.FirstOrDefault(lane => lane.Id == task.LaneId)?.Name ?? task.Status.Title();
        return Chip($"chip-status-{model.Identifier(task)}", $"Status: {name}", "Status",
            Radios($"chip-lane-{task.Id}", lanes, lane => lane.Name, lane => lane.Id == task.LaneId, lane => model.MoveTask(task.Id, lane, 0)),
            Parts.StatusIcon(task.Status, 12), Label(name));
    }

    /// The priority; with none it reads "Priority", for a row to show only on hover or focus.
    public static Button Priority(MainWindow shell, TaskItem task)
    {
        var model = shell.Model;
        var none = task.Priority == OpenBoard.Core.Priority.None;
        return Chip($"chip-priority-{model.Identifier(task)}", $"Priority: {task.Priority.Title()}", "Priority",
            Radios($"chip-priority-{task.Id}", Names.Priorities, value => value.Title(), value => value == task.Priority, value => model.SetPriority(value, task)),
            none ? null : Parts.PriorityIcon(task.Priority, 12, task.Status == TaskStatus.Done),
            Label(none ? "Priority" : task.Priority.Title(), none ? Ui.TextTertiary : null));
    }

    public static Button Kind(MainWindow shell, TaskItem task)
    {
        var model = shell.Model;
        return Chip($"chip-type-{model.Identifier(task)}", $"Type: {task.Kind.Title()}", "Type",
            Radios($"chip-kind-{task.Id}", Names.Kinds, value => value.Title(), value => value == task.Kind, value => model.Save(task with { Kind = value })),
            Parts.KindIcon(task.Kind, 12), Label(task.Kind.Title()));
    }

    /// The module, or a quiet "Module" for an item without one. Null when the project has no modules.
    public static Button? Module(MainWindow shell, TaskItem task)
    {
        var model = shell.Model;
        var modules = model.ModulesFor(task.ProjectId);
        if (modules.Count == 0) return null;
        var module = model.ModuleOf(task);
        return Chip($"chip-module-{model.Identifier(task)}", $"Module: {module?.Name ?? "none"}", "Module",
            Radios($"chip-module-{task.Id}", modules.Select(item => (Module?)item).Prepend(null), item => item?.Name ?? "No module",
                item => item?.Id == task.ModuleId, item => model.Save(task with { ModuleId = item?.Id })),
            Ui.Icon("\uE7B8", 11, module is null ? Ui.TextTertiary : Ui.TextSecondary), Label(module?.Name ?? "Module", module is null ? Ui.TextTertiary : null));
    }

    /// The labels: the first `named` by name and the rest as "+2", or with `named` 0 one label by
    /// name and more as "3 labels". The tooltip names them all. Null when the project has no labels.
    public static Button? Labels(MainWindow shell, TaskItem task, int named)
    {
        var model = shell.Model;
        var all = model.LabelsFor(task.ProjectId);
        if (all.Count == 0) return null;
        var labels = model.LabelsOf(task);
        var content = new List<UIElement?>();
        if (labels.Count == 0)
        {
            content.Add(Ui.Icon("\uE8EC", 11, Ui.TextTertiary));
            content.Add(Label("Labels", Ui.TextTertiary));
        }
        else if (named == 0 && labels.Count > 1)
        {
            content.Add(Ui.Icon("\uE8EC", 11, Ui.TextSecondary));
            content.Add(Label($"{labels.Count} labels"));
        }
        else
        {
            foreach (var label in labels.Take(Math.Max(named, 1)))
            {
                content.Add(Ui.Dot(Ui.Token(label.Color), 7));
                content.Add(Label(label.Name, maxWidth: 110));
            }
            if (labels.Count > Math.Max(named, 1)) content.Add(Label($"+{labels.Count - Math.Max(named, 1)}"));
        }
        var names = labels.Count == 0 ? "none" : string.Join(", ", labels.Select(label => label.Name));
        return Chip($"chip-labels-{model.Identifier(task)}", $"Labels: {names}", labels.Count == 0 ? "Labels" : names,
            Ui.LazyMenu(() => Ui.Menu(all.Select(label =>
                (MenuFlyoutItemBase)Ui.Toggle(label.Name, task.LabelIds.Contains(label.Id), _ => model.ToggleLabel(label, task))).ToArray())),
            content.ToArray());
    }

    /// Start and due date as one chip ("Dec 20 - 26, 2026"), red when the due date has passed on
    /// an item that isn't done; without dates it reads "Due date". Its flyout holds the two date
    /// pickers and saves once, as it closes, so the row isn't rebuilt under it.
    public static Button Dates(MainWindow shell, TaskItem task)
    {
        var model = shell.Model;
        var empty = task.StartDate is null && task.DueDate is null;
        var overdue = task.Status != TaskStatus.Done && task.DueDate is { } day && Day.IsOverdue(day);
        var brush = overdue ? Ui.Critical : empty ? Ui.TextTertiary : Ui.TextSecondary;
        var text = empty ? "Due date" : Day.Range(task.StartDate, task.DueDate);
        var id = model.Identifier(task);

        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        if (Ui.UsesTintedOverlays) flyout.FlyoutPresenterStyle = Ui.OverlayStyle<FlyoutPresenter>();
        // A flyout's content isn't under the window's root, so its buttons ask for the hand here.
        flyout.Opened += (_, _) => { if (flyout.Content is UIElement content) Cursors.Watch(content); };
        CalendarDatePicker? start = null, due = null;
        flyout.Opening += (_, _) =>
        {
            CalendarDatePicker Picker(string? value, string placeholder, string pickerId) => new CalendarDatePicker
            {
                Date = Day.Date(value) is { } date ? new DateTimeOffset(date) : null,
                PlaceholderText = placeholder,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            }.Id(pickerId);
            start = Picker(task.StartDate, "No start date", $"chip-start-{id}");
            due = Picker(task.DueDate, "No due date", $"chip-due-{id}");
            var (first, last) = (start, due);
            flyout.Content = Ui.Column(8,
                Ui.Caption("Start date"),
                Ui.Columns("*,auto", first, Ui.IconButton("\uE711", "No start date", () => first.Date = null, 10).Id($"chip-clear-start-{id}")),
                Ui.Caption("Due date"),
                Ui.Columns("*,auto", last, Ui.IconButton("\uE711", "No due date", () => last.Date = null, 10).Id($"chip-clear-due-{id}")))
                .Width(250).Id($"chip-dates-panel-{id}", "Dates");
        };
        flyout.Closed += (_, _) =>
        {
            if (start is null || due is null) return;
            var newStart = start.Date is { } from ? Day.String(from.DateTime) : null;
            var newDue = due.Date is { } to ? Day.String(to.DateTime) : null;
            if (newStart == task.StartDate && newDue == task.DueDate) return;
            // The item as it is now: something else may have changed it while the flyout was open.
            var current = model.Tasks.FirstOrDefault(item => item.Id == task.Id) ?? task;
            model.Save(current with { StartDate = newStart, DueDate = newDue });
        };
        return Chip($"chip-dates-{id}", empty ? "Dates: none" : $"Dates: {text}" + (overdue ? ", overdue" : ""),
            overdue ? "Overdue" : "Start and due date", flyout, Ui.Icon("\uE787", 11, brush), Label(text, brush, 190));
    }

    /// The button a tap landed in, when it was inside one in `within` (a row, a card): chips and
    /// menus handle their own taps, so the row or card leaves those alone.
    public static ButtonBase? ButtonAt(object source, DependencyObject within)
    {
        for (var at = source as DependencyObject; at is not null && !ReferenceEquals(at, within); at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is ButtonBase button) return button;
        }
        return null;
    }

    /// Chips for values an item doesn't have ("Due date", "Module") stay out of sight until the
    /// pointer is over their row or the keyboard is on them, so a list of plain items isn't a wall of empty chips.
    /// `revealed` hears whether any of them shows: a row that draws them over the end of its text
    /// makes room there only then, so the text has that room while they are out of sight.
    public static void RevealOnHover(FrameworkElement row, IReadOnlyList<Button> quiet, Action<bool>? revealed = null)
    {
        if (quiet.Count == 0) return;
        var inside = false;
        void Show(Button chip, bool shown)
        {
            chip.Opacity = shown ? 1 : 0;
            revealed?.Invoke(quiet.Any(each => each.Opacity > 0));
        }
        foreach (var chip in quiet)
        {
            Show(chip, false);
            chip.GotFocus += (_, _) => Show(chip, true);
            chip.LostFocus += (_, _) => Show(chip, inside);
        }
        row.PointerEntered += (_, _) =>
        {
            inside = true;
            foreach (var chip in quiet) Show(chip, true);
        };
        row.PointerExited += (_, _) =>
        {
            inside = false;
            foreach (var chip in quiet) Show(chip, chip.FocusState != FocusState.Unfocused);
        };
    }
}
