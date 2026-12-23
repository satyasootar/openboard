using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.Foundation;
using Windows.System;

namespace OpenBoard.App;

/// The Spreadsheet view of Work Items: one row per item, one column per property, edited in the
/// cell. `Spreadsheet` (Core) holds the columns, the sort, and how the choices are kept; this draws.
///
/// The table scrolls itself. Rows are all one height, so only the rows in view (and a few beyond)
/// exist: `SheetRealize` makes and drops them as the table scrolls. Up and down is a ScrollViewer.
/// Sideways is not: the first column stays put, so each row is two parts, the fixed one and its
/// cells, and all the cells sit in one canvas (`sheetCells`) that moves left under a clip.
public sealed partial class ProjectView
{
    private const double SheetRowHeight = 44, SheetHeaderHeight = 36;
    /// Rows kept beyond each end of what is in view, so the arrow keys always have a next row.
    private const int SheetBuffer = 8;

    private Grid? sheetRoot;
    private readonly ScrollViewer sheetScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsTabStop = false,
    };
    private readonly Grid sheetBody = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas sheetFixed = new(), sheetClip = new(), sheetCells = new(), sheetHeaderClip = new();
    private readonly Grid sheetHeader = new() { Height = SheetHeaderHeight };
    private readonly Grid sheetFooter = new();
    private readonly Grid sheetEmpty = new();
    private readonly ScrollBar sheetBar = new() { Orientation = Orientation.Horizontal, IndicatorMode = ScrollingIndicatorMode.MouseIndicator, SmallChange = 48 };
    private StackPanel sheetHeaderCells = new();
    private readonly Dictionary<int, (FrameworkElement Fixed, FrameworkElement Cells)> sheetRealized = new();
    private List<TaskItem> sheetTasks = new();
    private List<(SheetColumn Column, double Width)> sheetColumns = new();
    private double sheetTitleWidth = SheetColumn.Title.DefaultWidth();
    /// How far the cells are scrolled sideways.
    private double sheetX;
    private string? sheetProjectId;
    /// The title being edited in place. While it has the caret the rows aren't made again.
    private TextBox? sheetRename;
    private bool sheetRendering;
    /// The cell the keyboard was on, to put it back there when the rows are made again.
    private SheetCellId? sheetFocus;
    private bool sheetFocusWanted;

    private void SheetSetup()
    {
        var root = sheetRoot = new Grid { Margin = new Thickness(16, 8, 16, 12) }.Id("sheet", "Spreadsheet");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.BorderBrush = Ui.Divider;
        root.BorderThickness = new Thickness(1);
        root.CornerRadius = new CornerRadius(6);

        sheetBody.ColumnDefinitions.Add(new ColumnDefinition());
        sheetBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sheetBody.Children.Add(sheetFixed);
        Grid.SetColumn(sheetClip, 1);
        sheetBody.Children.Add(sheetClip);
        sheetClip.Children.Add(sheetCells);
        sheetScroll.Content = sheetBody;

        root.Children.Add(sheetHeader);
        Grid.SetRow(sheetScroll, 1);
        root.Children.Add(sheetScroll);
        Grid.SetRow(sheetEmpty, 1);
        root.Children.Add(sheetEmpty);
        Grid.SetRow(sheetFooter, 2);
        root.Children.Add(sheetFooter);
        Grid.SetRow(sheetBar, 3);
        root.Children.Add(sheetBar);

        // What is outside the part in view is cut off, not drawn over the first column.
        sheetClip.SizeChanged += (_, e) =>
        {
            sheetClip.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            SheetFitBar();
        };
        sheetHeaderClip.SizeChanged += (_, e) => sheetHeaderClip.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        sheetScroll.ViewChanged += (_, _) => SheetRealize();
        sheetScroll.SizeChanged += (_, _) => SheetRealize();
        sheetBar.ValueChanged += (_, e) => SheetScrollTo(e.NewValue);

        // Sideways: a tilted wheel, two fingers on a touchpad, or Shift with the wheel. Inside the
        // viewer, so it gets the wheel before the viewer takes it for up and down.
        void Wheel(object sender, PointerRoutedEventArgs e)
        {
            var wheel = e.GetCurrentPoint(root).Properties;
            if (!wheel.IsHorizontalMouseWheel && !e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) return;
            SheetScrollTo(sheetX + (wheel.IsHorizontalMouseWheel ? wheel.MouseWheelDelta : -wheel.MouseWheelDelta));
            e.Handled = true;
        }
        sheetBody.PointerWheelChanged += Wheel;
        sheetHeader.PointerWheelChanged += Wheel;

        // Arrow keys move between cells, F2 edits the title of the row the keyboard is on. Also
        // inside the viewer, which would scroll on the arrow keys.
        void Keys(object sender, KeyRoutedEventArgs e)
        {
            if (e.OriginalSource is TextBox) return;
            if (e.Key == VirtualKey.F2 && sheetFocus is { TaskId.Length: > 0 } cell)
            {
                Model.RenamingTaskId = cell.TaskId;
                e.Handled = true;
                return;
            }
            FocusNavigationDirection? direction = e.Key switch
            {
                VirtualKey.Left => FocusNavigationDirection.Left,
                VirtualKey.Right => FocusNavigationDirection.Right,
                VirtualKey.Up => FocusNavigationDirection.Up,
                VirtualKey.Down => FocusNavigationDirection.Down,
                _ => null,
            };
            if (direction is null) return;
            FocusManager.TryMoveFocus(direction.Value, new FindNextElementOptions { SearchRoot = root });
            e.Handled = true;
        }
        sheetBody.KeyDown += Keys;
        sheetHeader.KeyDown += Keys;

        root.GotFocus += (_, e) =>
        {
            for (var at = e.OriginalSource as DependencyObject; at is not null && !ReferenceEquals(at, root); at = VisualTreeHelper.GetParent(at))
            {
                if (at is not FrameworkElement { Tag: string tag } element || SheetCellId.Read(tag) is not { } cell) continue;
                sheetFocus = cell;
                if (cell.Column != SheetColumn.Title) SheetReveal(element);
                return;
            }
        };
    }

    /// Scrolls sideways just enough to show a cell the keyboard moved to.
    private void SheetReveal(FrameworkElement cell)
    {
        if (cell.ActualWidth <= 0 || sheetClip.ActualWidth <= 0) return;
        var left = cell.TransformToVisual(sheetCells).TransformPoint(new Point(0, 0)).X;
        if (left < sheetX) SheetScrollTo(left);
        else if (left + cell.ActualWidth > sheetX + sheetClip.ActualWidth) SheetScrollTo(left + cell.ActualWidth - sheetClip.ActualWidth);
    }

    private void SheetScrollTo(double x)
    {
        x = Math.Clamp(x, 0, sheetBar.Maximum);
        sheetX = x;
        Canvas.SetLeft(sheetCells, -x);
        Canvas.SetLeft(sheetHeaderCells, -x);
        if (Math.Abs(sheetBar.Value - x) > 0.5) sheetBar.Value = x;
    }

    /// The bar under the table: as long as the columns that don't fit.
    private void SheetFitBar()
    {
        var view = sheetClip.ActualWidth;
        var total = sheetColumns.Sum(column => column.Width);
        sheetBar.Maximum = view > 0 ? Math.Max(0, total - view) : 0;
        sheetBar.ViewportSize = Math.Max(view, 1);
        sheetBar.LargeChange = Math.Max(view, 1);
        sheetBar.Visibility = sheetBar.Maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
        SheetScrollTo(sheetX);
    }

    private FrameworkElement SpreadsheetLayout()
    {
        if (sheetRoot is null) SheetSetup();
        var root = sheetRoot!;
        // A title is being typed: the rows stay as they are, or the field would lose its caret.
        if (sheetRename is { } typing && typing.FocusState != FocusState.Unfocused && Model.RenamingTaskId is not null) return root;
        sheetRendering = true;
        sheetRename = null;
        var focused = root.XamlRoot is null ? null : FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject;
        sheetFocusWanted = false;
        for (var at = focused; at is not null && sheetFocus is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, sheetBody) || ReferenceEquals(at, sheetHeader)) sheetFocusWanted = true;
        }
        var newProject = sheetProjectId != Model.SelectedProject?.Id;
        sheetProjectId = Model.SelectedProject?.Id;
        if (newProject)
        {
            sheetX = 0;
            sheetFocus = null;
            sheetScroll.ChangeView(null, 0, null, true);
        }
        root.BorderBrush = Ui.Divider;

        var widths = Spreadsheet.ParseWidths(Settings.String(SettingKey.SheetWidths));
        var hidden = Spreadsheet.ParseHidden(Settings.String(SettingKey.SheetHidden));
        var sort = Spreadsheet.ParseSort(Settings.String(SettingKey.SheetSort));
        double WidthOf(SheetColumn column) => widths.TryGetValue(column, out var width) ? width : column.DefaultWidth();
        // The first column gives way on a narrow page, so there is always room to see other columns.
        // (Fitted when the table is drawn, not as the window is resized.)
        sheetTitleWidth = content.ActualWidth > 0 ? Math.Min(WidthOf(SheetColumn.Title), Math.Max(160, (content.ActualWidth - 32) * 0.55)) : WidthOf(SheetColumn.Title);
        sheetColumns = Spreadsheet.Columns.Where(column => !hidden.Contains(column)).Select(column => (column, WidthOf(column))).ToList();

        var lanes = Model.Lanes.Select((lane, index) => (lane.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
        sheetTasks = Spreadsheet.Sort(Model.Lanes.SelectMany(lane => Model.VisibleTasks(lane)).ToList(), sort,
            task => lanes.GetValueOrDefault(task.LaneId),
            task => Model.ModuleOf(task)?.Name,
            task => string.Join(", ", Model.LabelsOf(task).Select(label => label.Name)));

        SheetBuildHeader(sort, hidden, widths);

        sheetFixed.Children.Clear();
        sheetCells.Children.Clear();
        sheetRealized.Clear();
        sheetBody.ColumnDefinitions[0].Width = new GridLength(sheetTitleWidth);
        sheetBody.Height = sheetTasks.Count * SheetRowHeight;
        sheetCells.Width = sheetColumns.Sum(column => column.Width);
        // The item whose title is to be edited may be far down: bring it into view first.
        if (Model.RenamingTaskId is { } renaming && sheetTasks.FindIndex(task => task.Id == renaming) is >= 0 and var row && sheetScroll.ViewportHeight > 0
            && (row * SheetRowHeight < sheetScroll.VerticalOffset || (row + 1) * SheetRowHeight > sheetScroll.VerticalOffset + sheetScroll.ViewportHeight))
            sheetScroll.ChangeView(null, Math.Max(0, row * SheetRowHeight - sheetScroll.ViewportHeight / 2), null, true);
        SheetRealize();

        sheetEmpty.Children.Clear();
        if (sheetTasks.Count == 0)
        {
            sheetEmpty.Children.Add((Model.HasActiveFilters
                ? Ui.Unavailable("\uE71C", "No Matching Work Items", "No work item passes the filters. Clear all shows every item again.")
                : Ui.Unavailable("\uE8FD", "No Work Items Yet", "Add one with New work item below, or with Ctrl+N.")).Id("sheet-empty"));
        }
        sheetEmpty.IsHitTestVisible = false;

        SheetBuildFooter();
        SheetFitBar();
        sheetRendering = false;
        return root;
    }

    /// Makes the rows in view and a few beyond, and drops the ones that scrolled away.
    private void SheetRealize()
    {
        var height = sheetScroll.ViewportHeight > 0 ? sheetScroll.ViewportHeight : 900;
        var first = Math.Max(0, (int)(sheetScroll.VerticalOffset / SheetRowHeight) - SheetBuffer);
        var last = Math.Min(sheetTasks.Count - 1, (int)((sheetScroll.VerticalOffset + height) / SheetRowHeight) + SheetBuffer);
        foreach (var index in sheetRealized.Keys.Where(index => index < first || index > last).ToList())
        {
            sheetFixed.Children.Remove(sheetRealized[index].Fixed);
            sheetCells.Children.Remove(sheetRealized[index].Cells);
            sheetRealized.Remove(index);
        }
        for (var index = first; index <= last; index++)
        {
            if (sheetRealized.ContainsKey(index)) continue;
            var parts = SheetRow(sheetTasks[index]);
            Canvas.SetTop(parts.Fixed, index * SheetRowHeight);
            Canvas.SetTop(parts.Cells, index * SheetRowHeight);
            sheetFixed.Children.Add(parts.Fixed);
            sheetCells.Children.Add(parts.Cells);
            sheetRealized[index] = parts;
        }
    }

    private void SheetBuildHeader(SheetSort? sort, HashSet<SheetColumn> hidden, Dictionary<SheetColumn, double> widths)
    {
        FrameworkElement HeaderCell(SheetColumn column, double width)
        {
            var sorted = sort?.Column == column;
            var label = Ui.Text(column.Title(), 12, FontWeights.SemiBold, Ui.TextSecondary);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            var button = new Button
            {
                Content = Ui.Columns("*,auto", label, sorted ? Ui.Icon(sort!.Descending ? "\uE74B" : "\uE74A", 10, Ui.TextSecondary).Margin(6, 0, 0, 0) : null),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                // The right side is the menu arrow's and the width grip's.
                Padding = new Thickness(column == SheetColumn.Title ? 12 : 10, 0, 30, 0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
            }.Id($"sheet-header-{column.Key()}", $"{column.Title()}, {(sorted ? sort!.Descending ? "sorted descending" : "sorted ascending" : "not sorted")}");
            ToolTipService.SetToolTip(button, "Click to sort; the arrow has more. Drag the right edge to change the width.");
            void SortBy(SheetSort? next) => Settings.Set(SettingKey.SheetSort, Spreadsheet.FormatSort(next));
            button.Click += (_, _) => SortBy(Spreadsheet.NextSort(sort, column));
            if (sheetFocusWanted && sheetFocus == new SheetCellId("", column))
            {
                // Sorting from the keyboard: the header that was pressed keeps the keyboard.
                sheetFocusWanted = false;
                button.Loaded += (_, _) => button.Focus(FocusState.Programmatic);
            }
            // The header's menu, from its arrow and from a right-click.
            MenuFlyout HeaderMenu() => Ui.LazyMenu(() => Ui.Menu(
                Ui.Item("Sort ascending", () => SortBy(new SheetSort(column, false)), "\uE74A", $"sheet-sort-up-{column.Key()}"),
                Ui.Item("Sort descending", () => SortBy(new SheetSort(column, true)), "\uE74B", $"sheet-sort-down-{column.Key()}"),
                Ui.Item("Board order", () => SortBy(null), null, $"sheet-sort-none-{column.Key()}", enabled: sort is not null),
                column == SheetColumn.Title ? null : Ui.Separator(),
                column == SheetColumn.Title ? null : Ui.Item("Hide column", () =>
                {
                    if (sorted) SortBy(null);
                    Settings.Set(SettingKey.SheetHidden, Spreadsheet.FormatHidden(hidden.Append(column)));
                }, "\uED1A", $"sheet-hide-{column.Key()}"),
                widths.ContainsKey(column) ? Ui.Item("Default width", () => Settings.Set(SettingKey.SheetWidths,
                    Spreadsheet.FormatWidths(widths.Where(pair => pair.Key != column).ToDictionary(pair => pair.Key, pair => pair.Value))), null, $"sheet-width-default-{column.Key()}") : null));
            button.ContextFlyout = HeaderMenu();
            var arrow = new Button
            {
                Content = Ui.Icon("\uE70D", 8, Ui.TextTertiary),
                Width = 20,
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 6, 8, 6),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                Flyout = HeaderMenu(),
            }.Id($"sheet-menu-{column.Key()}", column == SheetColumn.Title ? $"Sort by {column.Title()}" : $"Sort or hide {column.Title()}");
            ToolTipService.SetToolTip(arrow, column == SheetColumn.Title ? "Sort" : "Sort or hide this column");

            var cell = new Grid { Width = width, Height = SheetHeaderHeight, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 1, 1), Tag = new SheetCellId("", column).Tag };
            cell.Children.Add(button);
            cell.Children.Add(arrow);
            // The right edge changes the width: the header follows the pointer, the rows when it lets go.
            var grip = new SheetGrip().Id($"sheet-grip-{column.Key()}", $"Width of {column.Title()}");
            double from = 0, startWidth = width;
            var dragging = false;
            grip.PointerPressed += (_, e) =>
            {
                dragging = grip.CapturePointer(e.Pointer);
                from = e.GetCurrentPoint(sheetRoot).Position.X;
                startWidth = cell.Width;
                e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                cell.Width = Math.Clamp(startWidth + e.GetCurrentPoint(sheetRoot).Position.X - from, Spreadsheet.MinWidth, Spreadsheet.MaxWidth);
                if (column == SheetColumn.Title) sheetHeader.ColumnDefinitions[0].Width = new GridLength(cell.Width);
            };
            void Finish(bool save)
            {
                if (!dragging) return;
                dragging = false;
                if (!save || Math.Abs(cell.Width - startWidth) < 1)
                {
                    cell.Width = startWidth;
                    if (column == SheetColumn.Title) sheetHeader.ColumnDefinitions[0].Width = new GridLength(startWidth);
                    return;
                }
                var changed = new Dictionary<SheetColumn, double>(widths) { [column] = cell.Width };
                Settings.Set(SettingKey.SheetWidths, Spreadsheet.FormatWidths(changed));
            }
            grip.PointerReleased += (_, e) =>
            {
                grip.ReleasePointerCapture(e.Pointer);
                Finish(save: true);
            };
            grip.PointerCaptureLost += (_, _) => Finish(save: false);
            cell.Children.Add(grip);
            return cell;
        }

        sheetHeader.Children.Clear();
        sheetHeader.ColumnDefinitions.Clear();
        sheetHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(sheetTitleWidth) });
        sheetHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sheetHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = HeaderCell(SheetColumn.Title, sheetTitleWidth);
        sheetHeader.Children.Add(title);

        sheetHeaderClip.Children.Clear();
        sheetHeaderCells = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (column, width) in sheetColumns) sheetHeaderCells.Children.Add(HeaderCell(column, width));
        sheetHeaderClip.Children.Add(sheetHeaderCells);
        Grid.SetColumn(sheetHeaderClip, 1);
        sheetHeader.Children.Add(sheetHeaderClip);

        var columns = Ui.IconButton("\uE8FD", "Columns", () => { }, 13).Id("sheet-columns", "Columns");
        columns.Flyout = Ui.LazyMenu(() => Ui.Menu(Spreadsheet.Columns.Select(column =>
            (MenuFlyoutItemBase)Ui.Toggle(column.Title(), !hidden.Contains(column), shown =>
            {
                if (!shown && sort?.Column == column) Settings.Set(SettingKey.SheetSort, "");
                Settings.Set(SettingKey.SheetHidden, Spreadsheet.FormatHidden(shown ? hidden.Where(other => other != column) : hidden.Append(column)));
            }).Id($"sheet-column-{column.Key()}")).ToArray()));
        var corner = new Border { Child = columns, BorderBrush = Ui.Divider, BorderThickness = new Thickness(1, 0, 0, 1), Padding = new Thickness(2, 0, 2, 0) };
        Grid.SetColumn(corner, 2);
        sheetHeader.Children.Add(corner);
    }

    /// Add work item, fixed under the rows: the List's quick add, for the first To Do lane.
    private void SheetBuildFooter()
    {
        sheetFooter.Children.Clear();
        sheetFooter.BorderBrush = Ui.Divider;
        sheetFooter.BorderThickness = new Thickness(0, 1, 0, 0);
        if (Model.AddingTaskInLaneId is null) (listDraft, listDraftLaneId, listDraftIn) = (null, null, null);
        if ((Model.Lanes.FirstOrDefault(lane => lane.Status == TaskStatus.Todo) ?? Model.Lanes.FirstOrDefault()) is not { } lane) return;
        if (Model.AddingTaskInLaneId == lane.Id)
        {
            AddListQuickAdd(sheetFooter, lane);
            return;
        }
        var add = new Button
        {
            Content = Ui.Row(8, Ui.Icon("\uE710", 12, Ui.TextSecondary), Ui.Text("New work item", 13, null, Ui.TextSecondary)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = SheetRowHeight,
            Padding = new Thickness(12, 0, 12, 0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
        }.Id("sheet-new", $"New work item in {lane.Name}");
        ToolTipService.SetToolTip(add, $"Adds to {lane.Name}. Shift+click opens the full form.");
        add.Click += (_, _) => Model.BeginTaskFromLane(lane, MainWindow.ShiftIsDown());
        sheetFooter.Children.Add(add);
    }

    /// One row as its two parts: the fixed first column, and the cells that scroll sideways.
    private (FrameworkElement Fixed, FrameworkElement Cells) SheetRow(TaskItem task)
    {
        var id = Model.Identifier(task);
        var selected = Model.SelectedTaskId == task.Id;
        var done = task.Status == TaskStatus.Done;
        var back = selected ? Ui.SubtleSecondary : Ui.Transparent;

        void Focusable(FrameworkElement element, SheetColumn column)
        {
            element.Tag = new SheetCellId(task.Id, column).Tag;
            if (!sheetFocusWanted || sheetFocus != new SheetCellId(task.Id, column) || element is not Control control) return;
            sheetFocusWanted = false;
            control.Loaded += (_, _) => control.Focus(FocusState.Programmatic);
        }

        var first = new Grid { Width = sheetTitleWidth, Height = SheetRowHeight, Background = back, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 1, 1) };
        if (Model.RenamingTaskId == task.Id)
        {
            var box = new TextBox { Text = task.Title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) }.Id("sheet-rename", $"Title of {id}");
            box.Tag = new SheetCellId(task.Id, SheetColumn.Title).Tag;
            var finished = false;
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
                finished = true;
                e.Handled = true;
                sheetFocus = new SheetCellId(task.Id, SheetColumn.Title);
                // An empty title is refused: the item keeps the one it has.
                if (e.Key == VirtualKey.Enter) Model.RenameTask(task, box.Text);
                else Model.RenamingTaskId = null;
            };
            box.LostFocus += (_, _) =>
            {
                if (finished || sheetRendering || !ReferenceEquals(sheetRename, box)) return;
                finished = true;
                Model.RenameTask(task, box.Text);
            };
            box.Loaded += (_, _) =>
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            };
            sheetRename = box;
            first.Children.Add(box);
        }
        else
        {
            var title = Ui.Text(task.Title, 13, null, done ? Ui.TextSecondary : Ui.TextPrimary);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var open = new Button
            {
                Content = Ui.Columns("auto,*", Settings.Bool(SettingKey.ShowTaskId) ? Ui.Text(id, 12, FontWeights.Medium, Ui.TextTertiary).Margin(0, 0, 10, 0) : null, title),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 0, 10, 0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
            }.Id($"sheet-open-{id}", $"{id} {task.Title}");
            ToolTipService.SetToolTip(open, $"{task.Title}\nDouble-click or F2 edits the title.");
            open.Click += (_, _) => Model.SelectedTaskId = task.Id;
            open.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                sheetFocus = new SheetCellId(task.Id, SheetColumn.Title);
                Model.RenamingTaskId = task.Id;
            };
            open.ContextFlyout = Parts.TaskMenu(shell, task);
            Focusable(open, SheetColumn.Title);
            first.Children.Add(open);
        }

        var cells = new StackPanel { Orientation = Orientation.Horizontal, Height = SheetRowHeight, Background = back }.Id($"sheet-row-{id}", $"{id} {task.Title}");
        cells.ContextFlyout = Parts.TaskMenu(shell, task);
        // A click on a part of the row that isn't a cell's own button opens the item.
        cells.Tapped += (_, e) =>
        {
            if (TaskChips.ButtonAt(e.OriginalSource, cells) is null) Model.SelectedTaskId = task.Id;
        };
        foreach (var (column, width) in sheetColumns)
        {
            var content = SheetCell(task, column, id);
            if (content is Button button)
            {
                // A chip as a cell: no border of its own, as wide and tall as the cell.
                button.BorderThickness = new Thickness(0);
                button.CornerRadius = new CornerRadius(0);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.VerticalAlignment = VerticalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Padding = new Thickness(10, 0, 10, 0);
                Focusable(button, column);
            }
            cells.Children.Add(new Border { Width = width, Child = content, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 1, 1) });
        }
        return (first, cells);
    }

    /// What a cell shows. A value that can be changed is its chip (`TaskChips`), so it is edited
    /// here as in the List and on a card; a value the item doesn't have is an empty cell that
    /// still opens the picker.
    private FrameworkElement? SheetCell(TaskItem task, SheetColumn column, string id)
    {
        TextBlock Plain(string text, string? tip = null, Brush? brush = null)
        {
            var label = Ui.Text(text, 12, null, brush ?? Ui.TextSecondary).Margin(10, 0, 10, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            if (tip is not null) ToolTipService.SetToolTip(label, tip);
            return label;
        }
        Button Date(string? day, string name, bool overdue)
        {
            var chip = TaskChips.Dates(shell, task).Id($"sheet-{name}-{id}", $"{(name == "start" ? "Start date" : "Due date")}: {(day is null ? "none" : Day.Range(null, day))}{(overdue ? ", overdue" : "")}");
            chip.Content = day is null ? null : Ui.Text(Day.Range(null, day), 12, null, overdue ? Ui.Critical : Ui.TextSecondary);
            return chip;
        }
        string Stamp(long millis) => DateTimeOffset.FromUnixTimeMilliseconds(millis).LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
        switch (column)
        {
            case SheetColumn.Status:
                return TaskChips.Status(shell, task);
            case SheetColumn.Priority:
                var priority = TaskChips.Priority(shell, task);
                if (task.Priority == Priority.None) priority.Content = null;
                return priority;
            case SheetColumn.Type:
                return TaskChips.Kind(shell, task);
            case SheetColumn.Start:
                return Date(task.StartDate, "start", false);
            case SheetColumn.Due:
                return Date(task.DueDate, "due", task.Status != TaskStatus.Done && task.DueDate is { } due && Day.IsOverdue(due));
            case SheetColumn.Module:
                var module = TaskChips.Module(shell, task);
                if (module is not null && task.ModuleId is null) module.Content = null;
                return module;
            case SheetColumn.Labels:
                var labels = TaskChips.Labels(shell, task, 2);
                if (labels is not null && task.LabelIds.Count == 0) labels.Content = null;
                return labels;
            case SheetColumn.Created:
                return Plain(Stamp(task.CreatedAt), Day.Timestamp(task.CreatedAt)).Id($"sheet-created-{id}");
            case SheetColumn.Completed:
                return task.CompletedAt is { } completed ? Plain(Stamp(completed), Day.Timestamp(completed)).Id($"sheet-completed-{id}") : null;
            case SheetColumn.Commit:
                if (task.CommitId is not { } commit) return null;
                var made = DateTimeOffset.TryParse(task.CommitDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                    ? at.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture) : "";
                var text = Plain(made.Length > 0 ? $"{Spreadsheet.ShortCommit(commit)} \u00B7 {made}" : Spreadsheet.ShortCommit(commit), $"{commit}\n{task.CommitDate}");
                text.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                return text.Id($"sheet-commit-{id}", $"Commit {commit}");
            default:
                return null;
        }
    }

    /// A cell by its row's item and its column (a header's item is ""): what the keyboard is on.
    /// Kept on the element as a string `Tag`, the kind of tag the rest of the app uses.
    private sealed record SheetCellId(string TaskId, SheetColumn Column)
    {
        public string Tag => $"sheet\n{TaskId}\n{(int)Column}";

        public static SheetCellId? Read(string tag) =>
            tag.Split('\n') is ["sheet", var task, var column] && int.TryParse(column, out var number) ? new SheetCellId(task, (SheetColumn)number) : null;
    }

    /// The strip on a header's right edge that changes the column's width; it shows the resize pointer.
    private sealed class SheetGrip : Grid
    {
        public SheetGrip()
        {
            Width = 8;
            HorizontalAlignment = HorizontalAlignment.Right;
            Background = Ui.Transparent;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        }
    }
}
