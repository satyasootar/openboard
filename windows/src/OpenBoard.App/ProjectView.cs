using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.Foundation;
using Windows.System;

namespace OpenBoard.App;

public sealed partial class ProjectView
{
    private readonly MainWindow shell;
    private readonly Grid root = new();
    private readonly Grid header = new() { Padding = new Thickness(24, 14, 16, 12) };
    private readonly ContentControl content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly BoardView board;
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Left,
    };
    private (string?, ProjectTab) lastPage;
    private Flyout? openFilter;
    // The Overview is rebuilt on every change, so its description editor is kept. Its card is the
    // first child of the Overview's page for good, and only what is under it is built again: a kept
    // element is not moved from one rebuilt page to the next. Once a page has been dropped, the
    // `Parent` of what was in it reads null while it is still that page's child, and adding it to
    // another panel then throws (OB-43). Staying where it is also keeps the keyboard on Show more
    // through a render.
    private readonly MarkdownEditor description;
    private readonly Border descriptionCard;
    private readonly TextBlock descriptionTitle = Ui.Subtitle("Description");
    private readonly StackPanel overviewPage = new()
    {
        Spacing = 20,
        Padding = new Thickness(24, 24, 24, 32),
        HorizontalAlignment = HorizontalAlignment.Left,
    };
    /// A long description is cut here with a fade and Show more; the card doesn't scroll (OB-43).
    private const double DescriptionFold = 320;
    private const double DescriptionWidth = 900;
    private readonly ScrollViewer descriptionClip;
    private readonly Border descriptionFade = new() { Height = 64, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
    private readonly Button descriptionMore;
    /// The projects whose description is shown whole (Show more, or it was edited), until the app closes.
    private readonly HashSet<string> descriptionOpen = new();
    private readonly DispatcherTimer descriptionPause = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? descriptionProjectId;
    private readonly FrameAnimation listDoneMotion = new();
    private DoneDisplay? lastListDoneDisplay;
    private string? lastListProjectId;

    public FrameworkElement Element => root;
    internal bool IsFilterOpen => openFilter is not null;
    internal void DismissFilters() => openFilter?.Hide();
    private AppModel Model => shell.Model;
    private AppSettings Settings => shell.Settings;

    public bool TryUpdateSelection(string? taskId)
    {
        if (Model.ProjectTab != ProjectTab.WorkItems || Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban) != WorkLayout.Kanban)
            return false;
        if (!ReferenceEquals(content.Content, board.Element)) return false;
        board.UpdateSelection(taskId);
        return true;
    }

    private int headerTier;

    public ProjectView(MainWindow shell)
    {
        this.shell = shell;
        board = new BoardView(shell);
        // Its toolbar stays above the fold: the text under it is what Show more cuts.
        description = new MarkdownEditor(shell, inputId: "overview-description-input", inputName: "Project description", detachedToolbar: true) { Placeholder = "Add a description…" };
        // A readable line length: on a wide window the card is wide, the text in it is not (OB-15).
        // The field has that width whatever is in it (set below, from the card's): left to size
        // itself it was only as wide as its text while that was being edited.
        description.Element.MaxWidth = DescriptionWidth;
        description.Element.HorizontalAlignment = HorizontalAlignment.Left;
        // A viewer that never scrolls: it measures the whole text and shows the top of it, so the
        // text's own height says whether there is more.
        descriptionClip = new ScrollViewer
        {
            Content = description.Element,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        descriptionClip.SizeChanged += (_, e) => description.Element.Width = Math.Min(DescriptionWidth, e.NewSize.Width);
        descriptionMore = Ui.Button("Show more", ToggleDescription).Id("overview-description-more", "Show more of the description");
        descriptionMore.HorizontalAlignment = HorizontalAlignment.Left;
        var descriptionText = new Grid();
        descriptionText.Children.Add(descriptionClip);
        descriptionText.Children.Add(descriptionFade);
        descriptionCard = Ui.Card(Ui.Column(10, descriptionTitle, description.Toolbar, descriptionText, descriptionMore), 20, 12)
            .Id("overview-description", "Project description");
        overviewPage.Children.Add(descriptionCard);
        description.Element.SizeChanged += (_, _) => RefreshDescriptionFold();
        // Editing shows the whole text, and it stays whole until Show less.
        description.Element.GotFocus += (_, _) =>
        {
            if (description.IsFocused && descriptionProjectId is { } id && descriptionOpen.Add(id)) RefreshDescriptionFold();
        };
        // Saved like a work item's notes: after a pause in typing and on leaving the field.
        description.Changed += () =>
        {
            descriptionPause.Stop();
            descriptionPause.Start();
        };
        description.FocusLost += SaveDescription;
        descriptionPause.Tick += (_, _) => SaveDescription();
        header.SizeChanged += (_, e) =>
        {
            var tier = HeaderTier(e.NewSize.Width);
            if (tier == headerTier) return;
            headerTier = tier;
            if (Model.SelectedProject is { } current && openFilter is null) RenderHeader(current);
        };
        scroll.SizeChanged += (_, e) =>
        {
            if (Model.ProjectTab == ProjectTab.Overview && scroll.Content is FrameworkElement overview)
                overview.Width = OverviewWidth(e.NewSize.Width);
            // The timeline is drawn for one page width: draw it again for the new one.
            else if (Model.ProjectTab == ProjectTab.WorkItems && ReferenceEquals(content.Content, scroll) && e.NewSize.Width != e.PreviousSize.Width
                && Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban) == WorkLayout.Gantt && Model.SelectedProject is not null)
                Show(GanttLayout(), keepScroll: true);
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(header);
        var divider = new Border { Background = Ui.Divider };
        Grid.SetRow(divider, 1);
        root.Children.Add(divider);
        Grid.SetRow(content, 2);
        root.Children.Add(content);
        root.Id("project-page");
    }

    public void Render()
    {
        if (Model.SelectedProject is not { } project) return;
        ((Border)root.Children[1]).Background = Ui.Divider;
        var page = (project.Id, Model.ProjectTab);
        var keepScroll = page == lastPage;
        if (!keepScroll) openFilter?.Hide();
        if (openFilter is null || !keepScroll) RenderHeader(project);
        else RefreshFilterState();
        lastPage = page;
        switch (Model.ProjectTab)
        {
            case ProjectTab.Overview:
                // Typing in the description: the page stays as it is, or the field would lose its caret.
                if (keepScroll && description.IsFocused && descriptionProjectId == project.Id && ReferenceEquals(content.Content, scroll)) break;
                Show(Overview(project), keepScroll);
                break;
            case ProjectTab.WorkItems:
                var workLayout = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
                if (workLayout == WorkLayout.List) Show(ListLayout(), keepScroll);
                else if (workLayout == WorkLayout.Gantt) Show(GanttLayout(), keepScroll);
                else if (workLayout == WorkLayout.Calendar) Show(CalendarPage(), keepScroll);
                else if (workLayout == WorkLayout.Spreadsheet) content.Content = SpreadsheetLayout();
                else
                {
                    content.Content = board.Element;
                    board.Render();
                }
                break;
            case ProjectTab.Prototypes:
                if (Model.OpenPrototype is { } open) RenderPrototype(open);
                else Show(PrototypeList(project), keepScroll);
                break;
            case ProjectTab.Modules:
                Show(Modules(project), keepScroll);
                break;
            case ProjectTab.Canvas:
                RenderCanvas(project, keepScroll);
                break;
            default:
                Show(Labels(project), keepScroll);
                break;
        }
    }

    private void Show(FrameworkElement page, bool keepScroll)
    {
        var offset = keepScroll ? scroll.VerticalOffset : 0;
        scroll.Content = page;
        content.Content = scroll;
        if (offset > 0) scroll.ChangeView(null, offset, null, true);
        else scroll.ChangeView(null, 0, null, true);
    }


    // 1: the text buttons of Work Items fold to icons. 2: every tab is compact. 3: Work Items takes two rows.
    private static int HeaderTier(double width) => width <= 0 ? 0 : width < 480 ? 4 : width < 680 ? 3 : width < 880 ? 2 : width < 1000 ? 1 : 0;

    // The parts of the Work Items header that follow the filters. They are kept so a filter set in the
    // open Filters flyout shows at once, without rebuilding the header under the flyout.
    private TextBlock? countText;
    private Border? countChip;
    private Border? filterRow;
    private Button? filtersButton;
    private bool filtersIconOnly;

    private void RenderHeader(Project project)
    {
        header.Children.Clear();
        header.ColumnDefinitions.Clear();
        header.RowDefinitions.Clear();
        countText = null;
        countChip = null;
        filterRow = null;
        filtersButton = null;
        var tab = Model.ProjectTab;
        var workItems = tab == ProjectTab.WorkItems;
        var tier = header.ActualWidth > 0 ? HeaderTier(header.ActualWidth) : headerTier;
        var compact = tier >= 2;
        var icons = tier >= 1;
        var twoRow = tier >= 3 && workItems;

        header.Padding = new Thickness(twoRow ? 14 : compact ? 16 : 24, 12, twoRow ? 12 : 16, 12);
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The breadcrumb and the buttons, the buttons again when they take their own row, the filter chips.
        for (var row = 0; row < 3; row++) header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var projectTitle = Ui.Text(project.Name, 20, FontWeights.SemiBold).Id("project-title").Margin(0, 0, 8, 0);
        projectTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        projectTitle.MaxLines = 1;
        // Project name, then the tab, as one breadcrumb. Only the name gives way when the header is short.
        var crumbs = new CrumbPanel { Flexible = 1 };
        crumbs.Children.Add(Parts.ProjectIcon(project, 18).Margin(0, 0, 8, 0));
        crumbs.Children.Add(projectTitle);
        if (!compact || workItems)
        {
            crumbs.Children.Add(Ui.Icon("\uE76C", 10, Ui.TextTertiary).Margin(0, 0, 8, 0));
            crumbs.Children.Add(Ui.Text(tab.Title(), 14, null, Ui.TextSecondary).Id("project-tab-title"));
        }
        if (tab == ProjectTab.Canvas) CanvasCrumbs(crumbs);
        if (workItems)
        {
            countText = Ui.Text("", 11.5, FontWeights.SemiBold, Ui.AccentText).Id("work-item-count");
            countChip = new Border
            {
                Child = countText,
                Background = Ui.Solid(Ui.AccentColor with { A = 0x24 }),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            crumbs.Children.Add(countChip);
        }
        crumbs.VerticalAlignment = VerticalAlignment.Center;
        crumbs.Margin = new Thickness(0, 0, 10, 0);
        header.Children.Add(crumbs);

        var actions = Ui.Row(compact ? 6 : 8);
        actions.VerticalAlignment = VerticalAlignment.Center;
        switch (tab)
        {
            case ProjectTab.Overview:
                actions.Children.Add(Ui.Button("Edit Project\u2026", () => Model.ProjectBeingEdited = project, glyph: "\uE70F").Id("overview-edit-project"));
                break;
            case ProjectTab.WorkItems:
                var addButton = icons
                    ? new Button
                    {
                        Content = Ui.Icon("\uE710", 14),
                        Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                        Padding = new Thickness(10, 6, 10, 6),
                    }
                    : Ui.Button("Add work item", () => Model.BeginNewTask(), accent: true, glyph: "\uE710");
                if (icons) addButton.Click += (_, _) => Model.BeginNewTask();
                addButton.Tip("Add work item (Ctrl+N)").Id("add-work-item", "Add work item");

                filtersIconOnly = icons;
                filtersButton = FiltersButton();
                filterRow = new Border { Margin = new Thickness(0, 10, 0, 0) }.Id("filter-row", "Filters in use");
                Grid.SetRow(filterRow, 2);
                Grid.SetColumnSpan(filterRow, 2);
                header.Children.Add(filterRow);

                actions.Children.Add(ViewSwitcher());
                actions.Children.Add(filtersButton);
                if (SettledDoneButton() is { } settled) actions.Children.Add(settled);
                actions.Children.Add(DisplayMenu(icons));
                var analytics = icons
                    ? Ui.IconButton("\uE9D2", "Analytics", () => Model.AnalyticsProjectId = project.Id, 14)
                    : Ui.Button("Analytics", () => Model.AnalyticsProjectId = project.Id, glyph: "\uE9D2").Tip("Counts, created vs done, and module progress");
                actions.Children.Add(analytics.Id("analytics-button", "Analytics"));
                RefreshFilterState();
                if (twoRow)
                {
                    Grid.SetColumn(addButton, 1);
                    header.Children.Add(addButton);
                    actions.Margin = new Thickness(0, 8, 0, 0);
                    Grid.SetRow(actions, 1);
                    Grid.SetColumnSpan(actions, 2);
                    header.Children.Add(actions);
                    return;
                }
                actions.Children.Add(addButton);
                break;
            case ProjectTab.Canvas:
                CanvasActions(actions, compact);
                break;
            case ProjectTab.Prototypes:
                // Agents make prototypes; a page's own buttons are in its toolbar.
                break;
            case ProjectTab.Modules:
                actions.Children.Add(ModulesViewMenu(compact));
                actions.Children.Add(Ui.Button("New Module", () => Model.IsCreatingModule = true, accent: true, glyph: "\uE710").Id("modules-new"));
                break;
            default:
                actions.Children.Add(Ui.Button("Edit Labels", () => Model.ProjectBeingEdited = project, accent: true, glyph: "\uE70F").Id("labels-edit"));
                break;
        }
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
    }

    /// The one place a view's icon comes from, so a drawn icon set only has to change this.
    private static FrameworkElement ViewIcon(WorkLayout layout, Brush brush) => Icons.Of(layout.Icon(), brush);

    /// The views of Work Items as one group of icon buttons. The current one is filled.
    private FrameworkElement ViewSwitcher()
    {
        var current = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
        return Segments("view-switcher", "View", WorkLayouts.All.Select(layout => new Segment(
            $"view-{AppSettings.RawValue(layout)}", $"{layout.Title()} view", $"{layout.Title()} ({layout.Shortcut()})",
            ViewIcon(layout, layout == current ? Ui.TextPrimary : Ui.TextSecondary), layout == current,
            () => Settings.Set(SettingKey.WorkLayout, layout))));
    }

    private sealed record Segment(string Id, string Name, string Tip, UIElement Content, bool Current, Action Click);

    /// Buttons drawn as one control, of which the current one is filled: the view switcher, the Gantt's scale.
    private static Border Segments(string id, string name, IEnumerable<Segment> segments)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        foreach (var segment in segments)
        {
            var button = new Button
            {
                Content = segment.Content,
                Padding = new Thickness(8, 5, 8, 5),
                MinWidth = 32,
                MinHeight = 26,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(0),
                Background = segment.Current ? Ui.SubtleSecondary : Ui.Transparent,
            }.Id(segment.Id, segment.Name);
            ToolTipService.SetToolTip(button, segment.Tip);
            // What a screen reader says for the pressed look.
            if (segment.Current) AutomationProperties.SetItemStatus(button, "Current");
            var click = segment.Click;
            button.Click += (_, _) => click();
            group.Children.Add(button);
        }
        return new Border
        {
            Child = group,
            Padding = new Thickness(3, 2, 3, 2),
            CornerRadius = new CornerRadius(4),
            Background = Ui.CardBackground,
            BorderBrush = Ui.CardStroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        }.Id(id, name);
    }

    /// One button for every filter. Its flyout is built as it opens, so it shows the filters as they are then.
    private Button FiltersButton()
    {
        var button = new Button { Padding = new Thickness(10, 5, 10, 6), MinHeight = 32 }.Id("filters-button", "Filters");
        var flyout = FilterFlyout();
        flyout.Opening += (_, _) => flyout.Content = FiltersPanel(flyout);
        button.Flyout = flyout;
        return button;
    }

    private FrameworkElement FiltersPanel(Flyout flyout)
    {
        var list = Ui.Column(2);
        Button clear = null!;

        void Section(string title) => list.Children.Add(Ui.Caption(title, Ui.TextTertiary).Margin(0, list.Children.Count == 0 ? 0 : 10, 0, 2));

        void Checks<T>(string group, IEnumerable<(string Title, T Value)> options, Func<HashSet<T>> selected, Action<HashSet<T>> apply)
        {
            foreach (var (title, value) in options)
            {
                var check = new CheckBox { Content = title, IsChecked = selected().Contains(value), MinHeight = 30 }
                    .Id($"filter-{group}-{value?.ToString()?.ToLowerInvariant()}");
                check.Click += (_, _) =>
                {
                    var selection = new HashSet<T>(selected());
                    if (check.IsChecked == true) selection.Add(value);
                    else selection.Remove(value);
                    apply(selection);
                    clear.IsEnabled = Model.HasActiveFilters;
                };
                list.Children.Add(check);
            }
        }

        Section("Type");
        Checks("kind", Names.Kinds.Select(kind => (kind.Title(), kind)), () => Model.KindFilter, next => Model.KindFilter = next);
        Section("Priority");
        Checks("priority", Names.Priorities.Select(priority => (priority.Title(), priority)), () => Model.PriorityFilter, next => Model.PriorityFilter = next);
        Section("Status");
        Checks("status", Names.Statuses.Select(status => (status.Title(), status)), () => Model.StatusFilter, next => Model.StatusFilter = next);
        if (Model.Labels.Count > 0)
        {
            Section("Labels");
            Checks("label", Model.Labels.Select(label => (label.Name, label.Id)), () => Model.LabelFilter, next => Model.LabelFilter = next);
        }
        if (Model.Modules.Count > 0)
        {
            Section("Module");
            void Option(string title, string? moduleId, string id)
            {
                var radio = new RadioButton
                {
                    Content = title,
                    GroupName = "filter-module-group",
                    IsChecked = Equals(Model.ModuleFilter, moduleId),
                    MinHeight = 30,
                }.Id(id);
                radio.Click += (_, _) =>
                {
                    Model.ModuleFilter = moduleId;
                    clear.IsEnabled = Model.HasActiveFilters;
                };
                list.Children.Add(radio);
            }
            Option("Any module", null, "filter-module-any");
            foreach (var module in Model.Modules) Option(module.Name, module.Id, $"filter-module-{module.Id}");
        }

        clear = Ui.Button("Clear all", () =>
        {
            Model.ClearFilters();
            flyout.Hide();
        }, glyph: "\uE894").Id("filters-clear");
        clear.IsEnabled = Model.HasActiveFilters;

        var viewport = Ui.Scroll(list);
        viewport.MaxHeight = 420;
        var panel = Ui.Column(10, Ui.BodyStrong("Filters"), viewport, new Border { Height = 1, Background = Ui.Divider }, clear);
        panel.Width = 240;
        return panel.Id("filters-panel", "Filters");
    }

    /// The count chip, the Filters button's color, and the chip row, from the filters as they are now.
    private void RefreshFilterState()
    {
        if (countText is null || countChip is null || filtersButton is null || filterRow is null) return;
        var filters = Model.ActiveFilters();
        var active = filters.Count > 0;
        // The number of items the current view shows; the tooltip splits the project's into open and done.
        var layout = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
        var shown = Model.ShownTaskCount(layout);
        var open = Model.OpenTaskCount;
        countText.Text = shown.ToString(CultureInfo.InvariantCulture);
        var all = Model.Tasks.Count(Model.MatchesFilters);
        ToolTipService.SetToolTip(countChip, $"{shown} in the {layout.Title()} view. {open} open, {all - open} done" + (active ? ", with the filters on" : ""));

        var brush = active ? Ui.AccentText : Ui.TextPrimary;
        var icon = Ui.Icon("\uE71C", 14, brush);
        filtersButton.Content = filtersIconOnly ? icon : Ui.Row(8, icon, Ui.Text("Filters", 14, null, brush));
        if (active) filtersButton.Background = Ui.Solid(Ui.AccentColor with { A = 0x24 });
        else filtersButton.ClearValue(Control.BackgroundProperty);
        ToolTipService.SetToolTip(filtersButton, active ? $"Filters ({filters.Count} on)" : "Filters");
        AutomationProperties.SetItemStatus(filtersButton, active ? $"{filters.Count} on" : "");

        filterRow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active)
        {
            filterRow.Child = null;
            return;
        }
        var chips = new FlowPanel { Spacing = 6 };
        foreach (var filter in filters)
        {
            var remove = new Button
            {
                Content = Ui.Icon("\uE711", 8, Ui.TextSecondary),
                Padding = new Thickness(5),
                MinWidth = 0,
                MinHeight = 0,
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            }.Id($"filter-chip-remove-{filter.Id}", $"Remove the filter {filter.Kind}: {filter.Title}");
            ToolTipService.SetToolTip(remove, "Remove this filter");
            remove.Click += (_, _) => filter.Remove();
            var title = Ui.Text(filter.Title, 12);
            title.MaxWidth = 180;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            chips.Children.Add(new Border
            {
                Child = Ui.Row(4, Ui.Text($"{filter.Kind}:", 12, null, Ui.TextSecondary), title, remove),
                Background = Ui.CardBackground,
                BorderBrush = Ui.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 1, 2, 1),
                VerticalAlignment = VerticalAlignment.Center,
            }.Id($"filter-chip-{filter.Id}", $"{filter.Kind}: {filter.Title}"));
        }
        var clearAll = new HyperlinkButton { Content = Ui.Text("Clear all", 12), Padding = new Thickness(6, 2, 6, 3), VerticalAlignment = VerticalAlignment.Center }
            .Id("filters-clear-all", "Clear all filters");
        clearAll.Click += (_, _) => Model.ClearFilters();
        chips.Children.Add(clearAll);
        filterRow.Child = chips;
    }

    private Flyout FilterFlyout()
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Standard };
        if (Ui.UsesTintedOverlays) flyout.FlyoutPresenterStyle = Ui.OverlayStyle<FlyoutPresenter>();
        // A flyout's content isn't under the window's root, so its buttons ask for the hand here.
        flyout.Opened += (_, _) => { if (flyout.Content is UIElement content) Cursors.Watch(content); };
        flyout.Opening += (_, _) => openFilter = flyout;
        flyout.Closed += (_, _) =>
        {
            if (!ReferenceEquals(openFilter, flyout)) return;
            openFilter = null;
            shell.Invalidate();
        };
        return flyout;
    }

    private FrameworkElement? SettledDoneButton()
    {
        var doneDisplay = Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        if (doneDisplay != DoneDisplay.Hidden) return null;
        var doneLanes = Model.Lanes.Where(lane => lane.Status == TaskStatus.Done).ToList();
        if (doneLanes.Count == 0) return null;

        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var visible = doneLanes
            .SelectMany(lane => Model.VisibleTasks(lane, cutoff))
            .OrderByDescending(task => task.CompletedAt ?? 0)
            .ThenByDescending(task => task.Number)
            .ToList();
        var totalMatching = doneLanes.Sum(lane => Model.TasksIn(lane).Count(Model.MatchesFilters));
        var hiddenOlder = Math.Max(0, totalMatching - visible.Count);

        var badge = new Border
        {
            MinWidth = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = Ui.SubtleTertiary,
            Padding = new Thickness(5, 0, 5, 0),
            Child = Ui.Text(visible.Count.ToString(CultureInfo.InvariantCulture), 11, FontWeights.SemiBold, Ui.TextSecondary).Center(),
        };
        var button = new Button
        {
            Content = Ui.Row(6, Parts.StatusIcon(TaskStatus.Done), badge),
            Padding = new Thickness(8, 5, 8, 5),
            CornerRadius = new CornerRadius(4),
            Background = Ui.CardBackground,
            BorderBrush = Ui.CardStroke,
            BorderThickness = new Thickness(1),
        }.Tip($"Browse hidden Done items ({visible.Count})").Id("settled-done-button", $"Hidden Done items ({visible.Count})");

        var flyout = FilterFlyout();
        flyout.Placement = FlyoutPlacementMode.BottomEdgeAlignedRight;

        var list = Ui.Column(2);
        if (visible.Count == 0)
        {
            list.Children.Add(Ui.Text(Model.HasActiveFilters ? "No matching done items." : "No completed items yet.", 13, null, Ui.TextSecondary).Margin(6, 8, 6, 8));
        }
        else
        {
            foreach (var task in visible)
            {
                var id = Model.Identifier(task);
                var title = Ui.Column(2,
                    Ui.Text(task.Title, 13, FontWeights.Medium, Ui.TextSecondary, wrap: true),
                    Ui.Caption(id, Ui.TextTertiary));
                FrameworkElement? when = task.CompletedAt is { } completed
                    ? Ui.Caption(Day.Relative(completed), Ui.TextTertiary).Margin(8, 0, 0, 0)
                    : null;
                var row = OverviewLink(
                    Ui.Columns("auto,*,auto", Parts.KindIcon(task.Kind, 12).Margin(0, 0, 8, 0), title, when),
                    $"settled-task-{id}", $"{id} {task.Title}", () =>
                    {
                        flyout.Hide();
                        Model.SelectedTaskId = task.Id;
                    });
                row.DoubleTapped += (_, _) =>
                {
                    flyout.Hide();
                    Model.OpenInSheet(task);
                };
                row.ContextFlyout = Parts.TaskMenu(shell, task);
                list.Children.Add(row);
            }
        }
        if (hiddenOlder > 0)
        {
            var window = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month);
            list.Children.Add(Ui.Caption($"{hiddenOlder} older hidden · {window.Title().ToLowerInvariant()} shown", Ui.TextTertiary).Margin(8, 6, 8, 4));
        }

        var viewport = Ui.Scroll(list);
        viewport.MaxHeight = 340;

        var footer = Ui.Row(6);
        footer.Children.Add(Ui.Button("Expand", () =>
        {
            flyout.Hide();
            Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        }).Id("settled-done-expand"));
        if (doneDisplay == DoneDisplay.Hidden)
        {
            footer.Children.Add(Ui.Button("Collapse to rail", () =>
            {
                flyout.Hide();
                Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Collapsed);
            }).Id("settled-done-collapse"));
        }
        else
        {
            footer.Children.Add(Ui.Button("Hide", () =>
            {
                flyout.Hide();
                Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Hidden);
            }).Id("settled-done-hide"));
        }

        var panel = Ui.Column(10,
            Ui.Columns("*,auto",
                Ui.BodyStrong($"Done ({visible.Count})"),
                Ui.Caption(doneDisplay == DoneDisplay.Hidden ? "Hidden" : "Collapsed", Ui.TextTertiary)),
            viewport,
            new Border { Height = 1, Background = Ui.Divider },
            footer);
        panel.Width = 340;
        flyout.Content = panel.Id("settled-done-panel", "Settled Done items");
        button.Flyout = flyout;
        return button;
    }

    private FrameworkElement DisplayMenu(bool compact = false)
    {
        var content = compact
            ? (UIElement)Ui.Icon("", 14)
            : Ui.Row(8, Ui.Icon("", 14), Ui.Text("Display"));
        var button = new DropDownButton { Content = content }.Tip("Display options").Id("display-menu");
        var density = Settings.Choice(SettingKey.Density, CardDensity.Comfortable);
        var doneDisplay = Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        var doneWindow = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month);
        var swimlanes = Settings.Choice(SettingKey.Swimlanes, SwimlaneGroup.None);
        var menu = Ui.Menu();
        menu.Items.Add(Ui.Header("Show on cards"));
        foreach (var (key, title) in CardProperties) menu.Items.Add(Ui.Toggle(title, Settings.Bool(key), on => Settings.Set(key, on)));
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Toggle("Backlog column", Settings.Bool(SettingKey.ShowBacklogColumn), on => Settings.Set(SettingKey.ShowBacklogColumn, on)));
        menu.Items.Add(Ui.Submenu("Done lanes", null,
            Ui.Radio("Expanded", "done-display", doneDisplay == DoneDisplay.Expanded, () => Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded)),
            Ui.Radio("Collapsed", "done-display", doneDisplay == DoneDisplay.Collapsed, () => Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Collapsed)),
            Ui.Radio("Hidden", "done-display", doneDisplay == DoneDisplay.Hidden, () => Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Hidden))));
        menu.Items.Add(Ui.Submenu("Density", null,
            Ui.Radio("Comfortable", "density", density == CardDensity.Comfortable, () => Settings.Set(SettingKey.Density, CardDensity.Comfortable)),
            Ui.Radio("Compact", "density", density == CardDensity.Compact, () => Settings.Set(SettingKey.Density, CardDensity.Compact))));
        menu.Items.Add(Ui.Submenu("Swimlanes", null,
            Ui.Radio("None", "swimlanes", swimlanes == SwimlaneGroup.None, () => Settings.Set(SettingKey.Swimlanes, SwimlaneGroup.None)),
            Ui.Radio("Module", "swimlanes", swimlanes == SwimlaneGroup.Module, () => Settings.Set(SettingKey.Swimlanes, SwimlaneGroup.Module)),
            Ui.Radio("Priority", "swimlanes", swimlanes == SwimlaneGroup.Priority, () => Settings.Set(SettingKey.Swimlanes, SwimlaneGroup.Priority)),
            Ui.Radio("Label", "swimlanes", swimlanes == SwimlaneGroup.Label, () => Settings.Set(SettingKey.Swimlanes, SwimlaneGroup.Label))));
        menu.Items.Add(Ui.Submenu("Done lanes show", null, new[] { DoneWindow.Week, DoneWindow.Month, DoneWindow.All }.Select(value =>
            (MenuFlyoutItemBase)Ui.Radio(value.Title(), "done-window", doneWindow == value, () => Settings.Set(SettingKey.DoneWindow, value))).ToArray()));
        button.Flyout = menu;
        return button;
    }

    public static readonly (string Key, string Title)[] CardProperties =
    {
        (SettingKey.ShowTaskId, "Type and ID"),
        (SettingKey.ShowPriority, "Priority"),
        (SettingKey.ShowDueDate, "Due date"),
        (SettingKey.ShowLabels, "Labels"),
        (SettingKey.ShowModule, "Module"),
        (SettingKey.ShowAgents, "Agents"),
    };


    private FrameworkElement Overview(Project project)
    {
        var tasks = Model.Tasks;
        var open = tasks.Where(task => task.Status != TaskStatus.Done).ToList();
        var due = open.Where(task => task.DueDate is not null)
            .OrderBy(task => task.DueDate, StringComparer.Ordinal).ToList();
        var overdue = due.Where(task => Day.IsOverdue(task.DueDate!)).ToList();
        var horizon = Day.DaysFromToday(7);
        var upcoming = due.Where(task => !Day.IsOverdue(task.DueDate!) &&
            string.CompareOrdinal(task.DueDate, horizon) <= 0).ToList();
        var complete = tasks.Where(task => task.Status == TaskStatus.Done)
            .OrderByDescending(task => task.CompletedAt ?? 0).ToList();

        var attention = Ui.Column(12, Ui.Subtitle("Due dates"),
            AttentionList("Overdue", overdue, 4, Ui.Critical),
            AttentionList("Next 7 days", upcoming, 5, Ui.TextSecondary));
        if (overdue.Count == 0 && upcoming.Count == 0)
            attention.Children.Add(Ui.Text("Nothing due in the next 7 days.", 14, null, Ui.TextSecondary));

        var recent = Ui.Column(10, Ui.Subtitle("Recently completed"),
            AttentionList(null, complete, 4, Ui.TextSecondary));
        if (complete.Count == 0)
            recent.Children.Add(Ui.Text("No completed work yet.", 14, null, Ui.TextSecondary));

        var dueCard = Ui.Card(attention, 20, 12).Id("overview-due-soon", "Due dates");
        var recentCard = Ui.Card(recent, 20, 12).Id("overview-recently-done", "Recently completed");
        var work = new Grid { ColumnSpacing = 20, RowSpacing = 20 };
        work.ColumnDefinitions.Add(new ColumnDefinition());
        work.ColumnDefinitions.Add(new ColumnDefinition());
        work.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        work.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        work.Children.Add(dueCard);
        work.Children.Add(recentCard);
        var summary = Ui.Column(16,
            ProgressSummary(tasks, open.Count),
            ModuleSummary(),
            LabelSummary());

        var layout = new Grid { ColumnSpacing = 20, RowSpacing = 20 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(work);
        layout.Children.Add(summary);
        void Arrange(double width)
        {
            var stacked = width < 790;
            // Room for the two lists side by side, with the summary as a third column.
            var wide = width >= Ui.WidePage;
            layout.ColumnDefinitions[0].Width = new GridLength(wide ? 6 : 3, GridUnitType.Star);
            Grid.SetColumnSpan(dueCard, wide ? 1 : 2);
            Grid.SetColumn(recentCard, wide ? 1 : 0);
            Grid.SetColumnSpan(recentCard, wide ? 1 : 2);
            Grid.SetRow(recentCard, wide ? 0 : 1);
            Grid.SetColumnSpan(work, stacked ? 2 : 1);
            Grid.SetColumn(summary, stacked ? 0 : 1);
            Grid.SetColumnSpan(summary, stacked ? 2 : 1);
            Grid.SetRow(summary, stacked ? 1 : 0);
        }
        Arrange(scroll.ActualWidth);
        layout.SizeChanged += (_, args) => Arrange(args.NewSize.Width);

        overviewPage.Width = OverviewWidth(scroll.ActualWidth);
        if (descriptionProjectId != project.Id)
        {
            // Another project's page: what was typed for the last one is saved once this render is over.
            if (EditedDescription() is { } pending) root.DispatcherQueue.TryEnqueue(() => Model.UpdateProject(pending));
            descriptionPause.Stop();
            descriptionProjectId = project.Id;
            description.Text = project.Notes;
        }
        else if (!description.IsFocused)
        {
            description.Text = project.Notes;
        }
        // The card is kept, so it takes the theme's colors on each render, as a card built again does.
        descriptionCard.Background = Ui.CardBackground;
        descriptionCard.BorderBrush = Ui.CardStroke;
        descriptionTitle.Foreground = Ui.TextPrimary;
        description.RefreshTheme();
        RefreshDescriptionFold();
        // Under the card: this render's lists and summary in place of the last one's.
        while (overviewPage.Children.Count > 1) overviewPage.Children.RemoveAt(1);
        overviewPage.Children.Add(layout);
        return overviewPage;
    }

    /// Cuts a long description at the fold, or shows it whole, and names the button for what it does.
    private void RefreshDescriptionFold()
    {
        var open = descriptionProjectId is { } id && descriptionOpen.Contains(id);
        // A text a line or so over the fold is shown whole: no button to reveal one line.
        var tall = description.Element.ActualHeight > DescriptionFold + 24;
        var cut = tall && !open;
        descriptionClip.MaxHeight = cut ? DescriptionFold : double.PositiveInfinity;
        descriptionFade.Visibility = cut ? Visibility.Visible : Visibility.Collapsed;
        descriptionMore.Visibility = tall ? Visibility.Visible : Visibility.Collapsed;
        if (descriptionMore.Content is TextBlock label) label.Text = open ? "Show less" : "Show more";
        AutomationProperties.SetName(descriptionMore, open ? "Show less of the description" : "Show more of the description");
        if (!cut) return;
        // ponytail: the fade ends in the card's color as it looks on the page (in dark, the card's 8 %
        // white over the page layer), not a mask over the text; a Composition mask if a strong
        // theme backdrop ever shows the band.
        var surface = Ui.IsDark ? Windows.UI.Color.FromArgb(255, 0x30, 0x30, 0x33) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
        var fade = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        fade.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, surface.R, surface.G, surface.B), Offset = 0 });
        fade.GradientStops.Add(new GradientStop { Color = surface, Offset = 1 });
        descriptionFade.Background = fade;
    }

    private void ToggleDescription()
    {
        if (descriptionProjectId is not { } id) return;
        var folds = descriptionOpen.Remove(id);
        if (!folds) descriptionOpen.Add(id);
        // Show less: the text from its top again.
        else descriptionClip.ChangeView(null, 0, null, true);
        RefreshDescriptionFold();
        if (!folds) return;
        // And the page at its top, where the card is. The page is laid out at its shorter height
        // first and then sent there: a page that gets shorter is left at its new end, and bringing
        // the card into view was asked for while the page still had its old height, so the first
        // Show less after a launch stayed at the card's last lines (OB-43).
        scroll.UpdateLayout();
        scroll.ChangeView(null, 0, null, true);
    }

    private Project? EditedDescription() =>
        Model.Projects.FirstOrDefault(project => project.Id == descriptionProjectId) is { } project && project.Notes != description.Text
            ? project with { Notes = description.Text }
            : null;

    private void SaveDescription()
    {
        descriptionPause.Stop();
        if (EditedDescription() is { } edited) Model.UpdateProject(edited);
    }

    private static double OverviewWidth(double viewport) => Math.Max(viewport, 0);

    private FrameworkElement ProgressSummary(IReadOnlyList<TaskItem> tasks, int openCount)
    {
        var progress = Parts.Progress(tasks);
        var working = tasks.Count(task => task.Status == TaskStatus.Doing);
        var quickStats = new FlowPanel { Spacing = 12 };
        quickStats.Children.Add(Ui.Caption($"{openCount} open", Ui.TextSecondary));
        quickStats.Children.Add(Ui.Caption($"{working} in progress", Ui.TextSecondary));
        var body = Ui.Column(12, Ui.Subtitle("Progress"),
            Ui.Text($"{progress.Done} of {progress.Total} complete", 17, FontWeights.SemiBold, wrap: true),
            Parts.ProgressBar(progress.Fraction, Ui.Accent, 6),
            quickStats,
            Ui.Button("Open Work Items", () => Model.ProjectTab = ProjectTab.WorkItems).Id("overview-open-board"));
        return Ui.Card(body, 20, 12).Id("overview-stats", "Project progress");
    }

    private FrameworkElement? AttentionList(string? heading, IReadOnlyList<TaskItem> tasks, int limit,
        Microsoft.UI.Xaml.Media.Brush tint)
    {
        if (tasks.Count == 0) return null;
        var rows = new StackPanel { Spacing = 2 };
        if (heading is not null)
            rows.Children.Add(Ui.Text(heading, 12, FontWeights.SemiBold, tint).Margin(8, 0, 0, 4));
        foreach (var task in tasks.Take(limit))
        {
            var id = Model.Identifier(task);
            var title = Ui.Column(2,
                Ui.Text(task.Title, 14, FontWeights.Medium, wrap: true),
                Ui.Caption(id, Ui.TextSecondary));
            FrameworkElement? date = task.Status == TaskStatus.Done
                ? task.CompletedAt is { } completed ? Ui.Caption(Day.Relative(completed), Ui.TextSecondary) : null
                : task.DueDate is { } due ? Parts.DueChip(due, false) : null;
            var row = OverviewLink(
                Ui.Columns("auto,*,auto", Parts.KindIcon(task.Kind).Margin(0, 0, 10, 0), title, date?.Margin(10, 0, 0, 0)),
                $"overview-task-{id}", $"{id} {task.Title}", () => Model.Open(task));
            row.ContextFlyout = Parts.TaskMenu(shell, task);
            rows.Children.Add(row);
        }
        if (tasks.Count > limit)
            rows.Children.Add(Ui.Caption($"+{tasks.Count - limit} more in Work Items", Ui.TextSecondary).Margin(8, 5, 0, 0));
        return rows;
    }

    private FrameworkElement? ModuleSummary()
    {
        if (Model.Modules.Count == 0) return null;
        var rows = Ui.Column(6, Ui.Subtitle("Modules"));
        foreach (var module in Model.Modules)
        {
            var progress = Parts.Progress(Model.TasksInModule(module));
            rows.Children.Add(OverviewLink(Ui.Columns("auto,*,auto",
                Ui.Icon("", 15, Ui.TextSecondary).Margin(0, 0, 10, 0),
                Ui.Text(module.Name, 14, wrap: true),
                Ui.Caption($"{progress.Done}/{progress.Total}", Ui.TextSecondary)),
                $"progress-{module.Name}", $"{module.Name}, {progress.Done} of {progress.Total} complete",
                () => Model.ShowWorkItems(module: module)));
        }
        return Ui.Card(rows, 20, 12).Id("overview-modules", "Modules");
    }

    private FrameworkElement? LabelSummary()
    {
        if (Model.Labels.Count == 0) return null;
        var labels = new FlowPanel { Spacing = 6 };
        foreach (var label in Model.Labels)
        {
            var badge = OverviewLink(Ui.Row(7, Ui.Dot(Ui.Token(label.Color), 8), Ui.Caption(label.Name)),
                $"progress-{label.Name}", label.Name, () => Model.ShowWorkItems(label: label));
            badge.Background = Ui.SubtleSecondary;
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            labels.Children.Add(badge);
        }
        return Ui.Card(Ui.Column(12, Ui.Subtitle("Labels"), labels), 20, 12).Id("overview-labels", "Labels");
    }

    private static Button OverviewLink(FrameworkElement content, string id, string name, Action action)
    {
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 7, 8, 7),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
        }.Id(id, name);
        button.Click += (_, _) => action();
        return button;
    }

    /// `byStatus`: the row is under its lane's band (the List), so its status chip only repeats the
    /// band and is the first chip with a value to give way on a narrow row.
    private FrameworkElement WorkItemRow(TaskItem task, bool byStatus = true)
    {
        var selected = Model.SelectedTaskId == task.Id;
        var done = task.Status == TaskStatus.Done;
        var id = Model.Identifier(task);
        // The properties, in one order on every row: status, priority, dates, module, labels, then
        // the agent. Each chip changes its value in place (`TaskChips`); the Display menu decides
        // which ones show. A chip for a value the item doesn't have stays out of sight until the row
        // is hovered or focused; those sit before the others, so the chips with a value end the row
        // with even gaps and none moves when the empty ones appear. They lie over the end of the
        // title's column and take no room of their own: the title runs up to the chips with a value,
        // and gives way to the empty ones only while they show (OB-29).
        var quiet = new List<Button>();
        var valued = new List<(FrameworkElement Chip, int Keep)>();
        void Add(FrameworkElement? chip, int keep, bool empty = false)
        {
            if (chip is null) return;
            if (empty) quiet.Add((Button)chip);
            else valued.Add((chip, keep));
        }
        var overdue = !done && task.DueDate is { } dueDay && Day.IsOverdue(dueDay);
        Add(TaskChips.Status(shell, task), byStatus ? ChipFit.GroupedStatus : ChipFit.Status);
        if (Settings.Bool(SettingKey.ShowPriority)) Add(TaskChips.Priority(shell, task), ChipFit.Priority, task.Priority == Priority.None);
        if (Settings.Bool(SettingKey.ShowDueDate)) Add(TaskChips.Dates(shell, task), overdue ? ChipFit.Overdue : ChipFit.Dates, task.StartDate is null && task.DueDate is null);
        if (Settings.Bool(SettingKey.ShowModule)) Add(TaskChips.Module(shell, task), ChipFit.Module, task.ModuleId is null);
        if (Settings.Bool(SettingKey.ShowLabels)) Add(TaskChips.Labels(shell, task, named: 2), ChipFit.Labels, task.LabelIds.Count == 0);
        if (task.AgentSession.Holds()) Add(Parts.AgentChip(task), ChipFit.AgentClaim);
        Add(AgentMarks.OnCard(Model, task), ChipFit.AgentMarks);
        var (empties, chips) = (Ui.Row(6), Ui.Row(6));
        var keeps = quiet.Select(_ => ChipFit.Empty).Concat(valued.Select(chip => chip.Keep)).ToArray();
        var all = quiet.Concat(valued.Select(chip => chip.Chip)).ToArray();
        foreach (var chip in quiet) empties.Children.Add(chip);
        foreach (var chip in valued) chips.Children.Add(chip.Chip);

        void Select()
        {
            if (Model.ProjectTab == ProjectTab.WorkItems) Model.SelectedTaskId = task.Id;
            else Model.Open(task);
        }
        // The id and the title are one button, so Tab stops on the row and Return opens it. The title
        // has the one column that stretches and ends in an ellipsis; the chips give way before it does.
        var title = Ui.Text(task.Title, 14, null, done ? Ui.TextSecondary : Ui.TextPrimary);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var showsId = Settings.Bool(SettingKey.ShowTaskId);
        var open = new Button
        {
            Content = Ui.Columns("auto,auto,*",
                showsId ? Parts.KindIcon(task.Kind, 14).Margin(0, 0, 8, 0) : null,
                showsId ? Ui.Text(id, 12, FontWeights.Medium, Ui.TextSecondary).Margin(0, 0, 12, 0) : null,
                title),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 6, 0, 6),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
        }.Id($"row-open-{id}", $"{id} {task.Title}");
        // The row shows the hover, not the button inside it.
        open.Resources["ButtonBackgroundPointerOver"] = Ui.Transparent;
        open.Resources["ButtonBackgroundPressed"] = Ui.Transparent;
        open.Click += (_, _) => Select();
        open.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            Model.OpenInSheet(task);
        };
        var more = Ui.IconButton("\uE712", "More", () => { }, 14).Id($"row-menu-{id}", $"More for {id}");
        more.Flyout = Parts.TaskMenu(shell, task);

        var grid = Ui.Columns("*,auto,auto", open, chips.Margin(6, 0, 0, 0), more.Margin(2, 0, 0, 0));
        // In the title's column, at its end, and after the title for Tab.
        grid.Children.Insert(1, empties.Align(HorizontalAlignment.Right, VerticalAlignment.Center));
        const double besidesChips = 44, titleRoom = 260;
        var widths = new double[all.Length];
        grid.SizeChanged += (_, args) =>
        {
            // Whole chips only: the ones that don't fit beside the title are left out, not cut, the
            // least telling first (`ChipFit`), so a red date and the agent outlast the status.
            for (var index = 0; index < widths.Length; index++)
            {
                if (all[index].DesiredSize.Width > 0) widths[index] = all[index].DesiredSize.Width;
            }
            var shown = ChipFit.Shown(widths.Zip(keeps).ToArray(), args.NewSize.Width - besidesChips - titleRoom, chips.Spacing);
            for (var index = 0; index < shown.Length; index++)
                all[index].Visibility = shown[index] ? Visibility.Visible : Visibility.Collapsed;
        };
        var row = new Border
        {
            Child = grid,
            MinHeight = 44,
            Padding = new Thickness(10, 3, 4, 3),
            BorderBrush = Ui.Divider,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = selected ? Ui.SubtleSecondary : Ui.Transparent,
        }.Id($"row-{id}", task.Title);
        SidebarView.Hover(row, selected);
        // While the empty chips show, the title ends before them; the row keeps its height.
        TaskChips.RevealOnHover(row, quiet, shown =>
            title.Margin = new Thickness(0, 0, shown && empties.ActualWidth > 0 ? empties.ActualWidth + chips.Spacing : 0, 0));
        // A tap on a chip or the menu is that button's own; anywhere else on the row selects the item.
        row.Tapped += (_, e) =>
        {
            if (TaskChips.ButtonAt(e.OriginalSource, row) is null) Select();
        };
        row.DoubleTapped += (_, e) =>
        {
            if (TaskChips.ButtonAt(e.OriginalSource, row) is null) Model.OpenInSheet(task);
        };
        row.ContextFlyout = Parts.TaskMenu(shell, task);
        return row;
    }

    private const int ListPage = 50;
    /// How many rows a lane's group shows beyond the first 50, for this run of the app.
    private readonly Dictionary<string, int> listShown = new();
    // The List's quick-add field is kept while it is open and moved into each rebuilt page, so a
    // render under it (another program wrote, a setting changed) keeps what was typed.
    private TextBox? listDraft;
    private string? listDraftLaneId;
    private long listDraftMovedAt;
    /// The panel the kept field was last put in. It is remembered, not asked of the field: once the
    /// page that held it has been dropped, the field's `Parent` reads null while it is still that
    /// page's child, and adding it to the next page then throws (OB-43).
    private Panel? listDraftIn;

    // ponytail: a selected item past the first 50 of its lane isn't brought into the rows; raise the limit to its index if that is missed.
    private int ListShown(Lane lane) => Math.Max(ListPage, listShown.GetValueOrDefault(lane.Id));

    /// A group's header band: the fold toggle (status icon, name, count) and `+` at the far right.
    private static FrameworkElement ListBand(Lane lane, FrameworkElement toggle, FrameworkElement add) => new Border
    {
        Child = Ui.Columns("*,auto", toggle, add),
        Background = Ui.SubtleSecondary,
        CornerRadius = new CornerRadius(6),
        Margin = new Thickness(0, 12, 0, 2),
        Padding = new Thickness(0, 0, 4, 0),
    }.Id($"list-lane-{lane.Name}");

    private Button ListFoldButton(Lane lane, int count, bool folded)
    {
        var chevron = Ui.Icon("\uE76C", 10, Ui.TextSecondary);
        chevron.Width = 12;
        chevron.Height = 12;
        chevron.RenderTransformOrigin = new Point(0.5, 0.5);
        chevron.RenderTransform = new RotateTransform { Angle = folded ? 0 : 90 };
        var toggle = new Button
        {
            Content = Ui.Row(8, chevron, Parts.StatusIcon(lane.Status),
                Ui.Text(lane.Name, 14, FontWeights.SemiBold, folded ? Ui.TextSecondary : Ui.TextPrimary),
                Ui.Caption(count.ToString(CultureInfo.InvariantCulture))),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 10, 8),
        }.Tip(folded ? $"Unfold {lane.Name} ({count})" : $"Fold {lane.Name}")
         .Id(folded ? $"list-lane-collapsed-{lane.Name}" : $"list-collapse-{lane.Name}",
             folded ? $"{lane.Name} (folded, {count})" : $"Fold {lane.Name} ({count})");
        toggle.Click += (_, _) => Model.SetLaneFolded(lane, !folded);
        return toggle;
    }

    /// `+` on a band and New work item under a group: the quick-add field in that lane, or the full form with Shift held.
    private void StartListAdd(Lane lane)
    {
        if (lane.Status != TaskStatus.Done) Model.SetLaneFolded(lane, false);
        else if (Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Expanded) != DoneDisplay.Expanded) Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        Model.BeginTaskFromLane(lane, MainWindow.ShiftIsDown());
    }

    private void ListRows(StackPanel column, Lane lane, IReadOnlyList<TaskItem> tasks)
    {
        foreach (var task in tasks.Take(ListShown(lane))) column.Children.Add(WorkItemRow(task));
        ListFooter(column, lane, tasks.Count);
    }

    /// Under a group's rows: Load more while the lane has more than it shows, then the quick add.
    private void ListFooter(StackPanel column, Lane lane, int total)
    {
        Button Quiet(string glyph, string text, string id, Action click)
        {
            var button = new Button
            {
                Content = Ui.Row(8, Ui.Icon(glyph, 12, Ui.TextSecondary), Ui.Text(text, 13, FontWeights.Medium, Ui.TextSecondary)),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 7, 10, 7),
                HorizontalAlignment = HorizontalAlignment.Left,
            }.Id(id, text);
            button.Click += (_, _) => click();
            return button;
        }
        var shown = ListShown(lane);
        if (total > shown)
        {
            column.Children.Add(Quiet("\uE70D", $"Load more ({total - shown} more)", $"list-more-{lane.Name}", () =>
            {
                listShown[lane.Id] = shown + ListPage;
                Render();
            }));
        }
        if (Model.AddingTaskInLaneId == lane.Id) AddListQuickAdd(column, lane);
        else column.Children.Add(Quiet("\uE710", "New work item", $"list-new-{lane.Name}", () => StartListAdd(lane)).Tip("Type a title and press Return; Shift-click for the full form"));
    }

    /// Puts the lane's quick-add field at the end of `panel`: the List's group, the Spreadsheet's
    /// footer. A kept field is taken out of the panel it was put in last; taking it out of a panel
    /// it has already left (the footer is cleared first) does nothing.
    private void AddListQuickAdd(Panel panel, Lane lane)
    {
        var box = ListQuickAdd(lane);
        listDraftIn?.Children.Remove(box);
        panel.Children.Add(box);
        listDraftIn = panel;
    }

    private FrameworkElement ListQuickAdd(Lane lane)
    {
        if (listDraft is { } kept && listDraftLaneId == lane.Id)
        {
            // The focus it loses on the way to the new page comes back as it loads there.
            listDraftMovedAt = Environment.TickCount64;
            return kept;
        }
        var box = new TextBox
        {
            PlaceholderText = "Title, then Return. Shift+Return opens the full form.",
            Margin = new Thickness(10, 4, 10, 4),
        }.Id($"list-new-field-{lane.Name}", $"New work item in {lane.Name}");
        listDraft = box;
        listDraftLaneId = lane.Id;
        void Close()
        {
            if (ReferenceEquals(listDraft, box)) (listDraft, listDraftLaneId, listDraftIn) = (null, null, null);
            Model.AddingTaskInLaneId = null;
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                box.Text = "";
                Close();
            }
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            var title = box.Text.Trim();
            box.Text = "";
            if (MainWindow.ShiftIsDown())
            {
                // The full form, with what was typed as its title.
                Close();
                Model.BeginNewTask(lane);
                if (Model.TaskDraft is { EditingTaskId: null } draft) draft.Title = title;
            }
            else if (title.Length == 0) Close();
            else Model.AddTask(title, lane);
        };
        box.LostFocus += (_, _) =>
        {
            if (!ReferenceEquals(listDraft, box) || Environment.TickCount64 - listDraftMovedAt < 400) return;
            var title = box.Text.Trim();
            box.Text = "";
            if (title.Length > 0) Model.AddTask(title, lane);
            Close();
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return box;
    }


    private FrameworkElement ListLayout()
    {
        listDoneMotion.Stop();
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var doneDisplay = Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        var projectId = Model.SelectedProject?.Id;
        var previousDone = lastListDoneDisplay;
        var animateDone = Motion.Enabled
            && previousDone is not null
            && previousDone.Value != doneDisplay
            && lastListProjectId == projectId;
        lastListDoneDisplay = doneDisplay;
        lastListProjectId = projectId;

        var column = Ui.Column(0);
        column.Padding = new Thickness(16, 4, 16, 24);
        if (Model.AddingTaskInLaneId is null) (listDraft, listDraftLaneId, listDraftIn) = (null, null, null);
        if (!Model.Tasks.Any(Model.MatchesFilters))
        {
            column.Children.Add((Model.HasActiveFilters
                ? Ui.Unavailable("\uE71C", "No Matching Work Items", "No work item passes the filters. Clear all shows every item again.")
                : Ui.Unavailable("\uE8FD", "No Work Items Yet", "Add one with New work item under a lane, or with Ctrl+N.")).Margin(0, 24, 0, 8).Id("list-empty"));
        }
        var hiddenDoneCount = 0;
        var hasHiddenDoneLane = false;
        var animatedPanels = new List<(Border Wrapper, StackPanel Rows, TranslateTransform Shift, RectangleGeometry Clip, double StartH, double EndH, bool RemoveOnEnd, List<(FrameworkElement Row, TranslateTransform Shift)> CascadeRows)>();
        var chevronRotations = new List<(RotateTransform Rotate, double FromAngle, double ToAngle)>();
        var measureWidth = Math.Max(scroll.ActualWidth - 32, 600);
        var maxAnimHeight = Math.Clamp(scroll.ActualHeight > 0 ? scroll.ActualHeight * 0.65 : 360, 220, 480);

        foreach (var lane in Model.Lanes)
        {
            var tasks = Model.VisibleTasks(lane, cutoff);
            if (lane.Status == TaskStatus.Done)
            {
                if (doneDisplay == DoneDisplay.Hidden)
                {
                    hasHiddenDoneLane = true;
                    hiddenDoneCount += tasks.Count;
                    continue;
                }
                var collapsed = doneDisplay == DoneDisplay.Collapsed;
                var addDone = Ui.IconButton("", $"Add a work item to {lane.Name}", () => StartListAdd(lane), 12).Id($"list-add-{lane.Name}");
                var badge = new Border
                {
                    MinWidth = 22,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Background = Ui.SubtleTertiary,
                    Padding = new Thickness(6, 0, 6, 0),
                    Child = Ui.Text(tasks.Count.ToString(CultureInfo.InvariantCulture), 11, FontWeights.SemiBold, Ui.TextSecondary).Center(),
                };
                var chevron = Ui.Icon("\uE76C", 10, Ui.TextSecondary);
                chevron.Width = 12;
                chevron.Height = 12;
                chevron.RenderTransformOrigin = new Point(0.5, 0.5);
                var chevronRotate = new RotateTransform { Angle = collapsed ? 0 : 90 };
                chevron.RenderTransform = chevronRotate;
                if (animateDone && ((collapsed && previousDone == DoneDisplay.Expanded) || (!collapsed && previousDone == DoneDisplay.Collapsed)))
                {
                    var fromA = collapsed ? 90.0 : 0.0;
                    var toA = collapsed ? 0.0 : 90.0;
                    chevronRotate.Angle = fromA;
                    chevronRotations.Add((chevronRotate, fromA, toA));
                }
                var titleText = Ui.Text(lane.Name, 14, FontWeights.SemiBold, collapsed ? Ui.TextSecondary : Ui.TextPrimary);
                var toggle = new Button
                {
                    Content = Ui.Row(8, chevron, Parts.StatusIcon(lane.Status), titleText, badge),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = Ui.Transparent,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 8, 10, 8),
                }.Tip(collapsed ? $"Expand {lane.Name} ({tasks.Count})" : $"Collapse {lane.Name} (Ctrl+Shift+D)")
                 .Id(collapsed ? $"list-lane-collapsed-{lane.Name}" : $"list-collapse-{lane.Name}",
                     collapsed ? $"{lane.Name} (collapsed, {tasks.Count})" : $"Collapse {lane.Name} ({tasks.Count})");
                toggle.Click += (_, _) => Settings.Set(SettingKey.DoneDisplay, collapsed ? DoneDisplay.Expanded : DoneDisplay.Collapsed);
                column.Children.Add(ListBand(lane, toggle, addDone));

                if (collapsed)
                {
                    if (animateDone && previousDone == DoneDisplay.Expanded && tasks.Count > 0)
                    {
                        var closingRows = Ui.Column(4);
                        foreach (var task in tasks.Take(8)) closingRows.Children.Add(WorkItemRow(task));
                        closingRows.Measure(new Size(measureWidth, double.PositiveInfinity));
                        var startH = Math.Min(closingRows.DesiredSize.Height, maxAnimHeight);
                        var shift = new TranslateTransform();
                        closingRows.RenderTransform = shift;
                        var clip = new RectangleGeometry { Rect = new Rect(0, 0, measureWidth + 200, startH) };
                        var wrapper = new Border
                        {
                            Child = closingRows,
                            Height = startH,
                            Clip = clip,
                            IsHitTestVisible = false,
                        };
                        column.Children.Add(wrapper);
                        animatedPanels.Add((wrapper, closingRows, shift, clip, startH, 0, true, new()));
                    }
                    continue;
                }
                if (animateDone && tasks.Count > 0)
                {
                    var doneRows = Ui.Column(4);
                    var cascadeRows = new List<(FrameworkElement Row, TranslateTransform Shift)>();
                    var idx = 0;
                    foreach (var task in tasks.Take(ListShown(lane)))
                    {
                        var rowEl = WorkItemRow(task);
                        if (idx < 7)
                        {
                            var rowShift = new TranslateTransform { Y = -10 };
                            rowEl.RenderTransform = rowShift;
                            rowEl.Opacity = 0;
                            cascadeRows.Add((rowEl, rowShift));
                        }
                        doneRows.Children.Add(rowEl);
                        idx++;
                    }
                    doneRows.Measure(new Size(measureWidth, double.PositiveInfinity));
                    var endH = Math.Min(doneRows.DesiredSize.Height, maxAnimHeight);
                    var shift = new TranslateTransform();
                    doneRows.RenderTransform = shift;
                    var clip = new RectangleGeometry { Rect = new Rect(0, 0, measureWidth + 200, 0) };
                    var wrapper = new Border
                    {
                        Child = doneRows,
                        Height = 0,
                        Clip = clip,
                    };
                    column.Children.Add(wrapper);
                    animatedPanels.Add((wrapper, doneRows, shift, clip, 0, endH, false, cascadeRows));
                    ListFooter(column, lane, tasks.Count);
                }
                else
                {
                    ListRows(column, lane, tasks);
                }
                continue;
            }
            var add = Ui.IconButton("", $"Add a work item to {lane.Name}", () => StartListAdd(lane), 12).Id($"list-add-{lane.Name}");
            // Every lane's group folds from its band; which ones are folded is kept per project.
            var folded = Model.IsLaneFolded(lane);
            column.Children.Add(ListBand(lane, ListFoldButton(lane, tasks.Count, folded), add));
            if (!folded) ListRows(column, lane, tasks);
        }
        if (animatedPanels.Count > 0 || chevronRotations.Count > 0)
        {
            var clipWidth = Math.Max(measureWidth + 200, 1800);
            listDoneMotion.StartSpring(p =>
            {
                var clampedP = Math.Clamp(p, 0, 1);
                foreach (var rot in chevronRotations)
                {
                    rot.Rotate.Angle = rot.FromAngle + (rot.ToAngle - rot.FromAngle) * p;
                }
                foreach (var item in animatedPanels)
                {
                    var h = Math.Max(0, item.StartH + (item.EndH - item.StartH) * p);
                    item.Wrapper.Height = h;
                    item.Clip.Rect = new Rect(0, 0, clipWidth, h);
                    if (item.RemoveOnEnd)
                    {
                        item.Rows.Opacity = Math.Clamp(1 - clampedP * 1.15, 0, 1);
                        item.Shift.Y = -8 * clampedP;
                    }
                    else
                    {
                        for (var i = 0; i < item.CascadeRows.Count; i++)
                        {
                            var rp = Math.Clamp((clampedP - i * 0.045) / 0.58, 0, 1);
                            var eased = Motion.EaseOut(rp);
                            item.CascadeRows[i].Row.Opacity = eased;
                            item.CascadeRows[i].Shift.Y = -10 * (1 - eased);
                        }
                    }
                }
            }, () =>
            {
                foreach (var rot in chevronRotations) rot.Rotate.Angle = rot.ToAngle;
                foreach (var item in animatedPanels)
                {
                    if (item.RemoveOnEnd)
                    {
                        column.Children.Remove(item.Wrapper);
                    }
                    else
                    {
                        item.Wrapper.Height = double.NaN;
                        item.Wrapper.Clip = null;
                        item.Rows.Opacity = 1;
                        item.Rows.RenderTransform = null;
                        foreach (var (rowEl, _) in item.CascadeRows)
                        {
                            rowEl.Opacity = 1;
                            rowEl.RenderTransform = null;
                        }
                    }
                }
            }, response: 0.30, damping: 0.84);
        }
        if (hasHiddenDoneLane)
        {
            var showDone = new Button
            {
                Content = Ui.Row(8,
                    Parts.StatusIcon(TaskStatus.Done),
                    Ui.Caption($"Done hidden ({hiddenDoneCount}) · Show", Ui.TextSecondary)),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            }.Tip("Show Done lanes").Id("list-show-done");
            showDone.Click += (_, _) => Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded);
            column.Children.Add(showDone);
        }
        column.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Delete && Model.SelectedTask is { } task) Model.RequestDelete(task);
        };
        return column.Id("list-layout", "Work item list");
    }


    private FrameworkElement Modules(Project project)
    {
        if (Model.Modules.Count == 0)
        {
            return Ui.Unavailable("", "No Modules Yet", "A module groups related work, like an epic or a feature, so you can see how far it is.",
                Ui.Button("New Module", () => Model.IsCreatingModule = true, accent: true)).Margin(0, 80, 0, 0);
        }
        if (Settings.Choice(SettingKey.ModulesView, ModulesView.Cards) == ModulesView.List) return ModuleList();
        var cards = new List<FrameworkElement>();
        foreach (var module in Model.Modules)
        {
            var progress = Parts.Progress(Model.TasksInModule(module));
            var more = Ui.IconButton("", "More", () => { }, 14);
            more.Flyout = Parts.ModuleMenu(shell, module);
            var view = Ui.Button("View in Work Items", () => Model.ShowWorkItems(module: module));
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
            view.Id($"module-view-{module.Name}");
            // A card is as tall as what it holds: no line kept free for a description that isn't there.
            TextBlock? description = null;
            if (module.Description.Length > 0)
            {
                description = Ui.Text(module.Description, 13, null, Ui.TextSecondary, wrap: true);
                description.MaxLines = 3;
                description.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            var card = Ui.Card(Ui.Column(10,
                Ui.Columns("auto,*,auto", Ui.Icon("", 16, Ui.TextSecondary).Margin(0, 0, 8, 0), Ui.BodyStrong(module.Name), more),
                description,
                Parts.ProgressBar(progress.Fraction, Ui.Accent),
                Ui.Columns("*,auto", Ui.Caption($"{progress.Done} of {progress.Total} done"), Ui.Text(progress.Percent, 12, FontWeights.SemiBold)),
                view));
            card.Id($"module-card-{module.Name}", module.Name);
            card.ContextFlyout = Parts.ModuleMenu(shell, module);
            cards.Add(card);
        }
        return CardGrid(cards, 280).Id("modules-page", "Project modules");
    }


    private FrameworkElement ModulesViewMenu(bool compact)
    {
        var view = Settings.Choice(SettingKey.ModulesView, ModulesView.Cards);
        var glyph = (view == ModulesView.List ? WorkLayout.List : WorkLayout.Kanban).Glyph();
        var button = new DropDownButton
        {
            Content = compact ? Ui.Icon(glyph, 14) : Ui.Row(8, Ui.Icon(glyph, 14), Ui.Text(view.ToString())),
        }.Tip("View").Id("modules-view-menu");
        button.Flyout = Ui.Menu(
            Ui.Radio("Cards", "modules-view", view == ModulesView.Cards, () => Settings.Set(SettingKey.ModulesView, ModulesView.Cards)),
            Ui.Radio("List", "modules-view", view == ModulesView.List, () => Settings.Set(SettingKey.ModulesView, ModulesView.List)));
        return button;
    }

    /// The modules one to a row: the progress ring the sidebar shows, name, description, counts.
    private FrameworkElement ModuleList()
    {
        var rows = Ui.Column(0).Id("modules-list", "Modules");
        foreach (var module in Model.Modules)
        {
            var tasks = Model.TasksInModule(module);
            var progress = Parts.Progress(tasks);
            var (parts, total) = ModuleProgress.Of(tasks, Model.Lanes);
            var name = Ui.BodyStrong(module.Name);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var description = Ui.Caption(module.Description.ReplaceLineEndings(" "));
            description.TextTrimming = TextTrimming.CharacterEllipsis;
            description.MaxLines = 1;
            var view = Ui.Button("View in Work Items", () => Model.ShowWorkItems(module: module)).Id($"module-view-{module.Name}");
            var more = Ui.IconButton("", "More", () => { }, 14);
            more.Flyout = Parts.ModuleMenu(shell, module);
            var counts = Ui.Caption($"{progress.Done} of {progress.Total} done");
            counts.TextAlignment = TextAlignment.Right;
            var percent = Ui.Text(progress.Percent, 12, FontWeights.SemiBold);
            percent.TextAlignment = TextAlignment.Right;
            Grid columns;
            var row = new Border
            {
                // Name and description share what the fixed columns leave; the description gives way first.
                Child = columns = Ui.Columns("auto,*,2*,auto,auto,auto,auto",
                    Parts.ProgressRing(parts, total, Ui.TextPrimary).Margin(0, 0, 12, 0), name, description.Margin(12, 0, 12, 0),
                    counts, percent, view.Margin(16, 0, 4, 0), more),
                Padding = new Thickness(12, 8, 8, 8),
                CornerRadius = new CornerRadius(4),
                Background = Ui.Transparent,
            }.Id($"module-row-{module.Name}", module.Name).Tip(ModuleProgress.Summary(parts, total));
            columns.ColumnDefinitions[1].MinWidth = 120;
            columns.ColumnDefinitions[1].MaxWidth = 240;
            // Fixed widths keep the numbers in line from row to row; on the narrowest page the count
            // gives way (the percentage and the ring's tooltip still say it) so the menu stays in reach.
            counts.Width = 110;
            percent.Width = 48;
            columns.SizeChanged += (_, args) => counts.Visibility = args.NewSize.Width < 500 ? Visibility.Collapsed : Visibility.Visible;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(row, ModuleProgress.Summary(parts, total));
            row.ContextFlyout = Parts.ModuleMenu(shell, module);
            SidebarView.Hover(row, false);
            rows.Children.Add(row);
        }
        var card = Ui.Card(rows, 6, 8);
        card.Margin = new Thickness(24);
        return card.Id("modules-page", "Project modules");
    }

    private Grid CardGrid(IReadOnlyList<FrameworkElement> cards, double minWidth)
    {
        var grid = Parts.CardGrid(cards, minWidth, Math.Max(scroll.ActualWidth - 48, 0));
        grid.Margin = new Thickness(24);
        return grid;
    }

    private FrameworkElement Labels(Project project)
    {
        if (Model.Labels.Count == 0)
        {
            return Ui.Unavailable("", "No Labels Yet", "Labels sort work across modules, like Bug, Design, or Docs.",
                Ui.Button("Add Labels", () => Model.ProjectBeingEdited = project, accent: true)).Margin(0, 80, 0, 0);
        }
        var cards = new List<FrameworkElement>();
        foreach (var label in Model.Labels)
        {
            var tasks = Model.TasksWithLabel(label);
            var progress = Parts.Progress(tasks);
            var view = Ui.Button("View in Work Items", () => Model.ShowWorkItems(label: label));
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
            view.Id($"label-view-{label.Name}");
            var card = Ui.Card(Ui.Column(10,
                Ui.Columns("auto,*,auto", Ui.Dot(Ui.Token(label.Color), 10).Margin(0, 0, 8, 0), Ui.BodyStrong(label.Name),
                    Ui.Caption($"{tasks.Count} {(tasks.Count == 1 ? "item" : "items")}")),
                Parts.ProgressBar(progress.Fraction, Ui.Solid(Ui.Token(label.Color))),
                Ui.Columns("*,auto", Ui.Caption($"{progress.Done} of {progress.Total} done"), Ui.Text(progress.Percent, 12, FontWeights.SemiBold)),
                view));
            card.Id($"label-card-{label.Name}", label.Name);
            cards.Add(card);
        }
        return CardGrid(cards, 250).Id("labels-page", "Project labels");
    }
}

/// A row that stays packed to the left, in which one child (`Flexible`, by index) gives way: the
/// others take the width they ask for, it takes what is left and trims its text.
public sealed class CrumbPanel : Panel
{
    public int Flexible { get; set; }

    private double Fixed() => Children.Where((_, index) => index != Flexible).Sum(child => child.DesiredSize.Width);

    protected override Size MeasureOverride(Size availableSize)
    {
        for (var index = 0; index < Children.Count; index++)
        {
            if (index != Flexible) Children[index].Measure(new Size(double.PositiveInfinity, availableSize.Height));
        }
        var rest = Fixed();
        if (Flexible < Children.Count) Children[Flexible].Measure(new Size(Math.Max(0, availableSize.Width - rest), availableSize.Height));
        return new Size(Children.Sum(child => child.DesiredSize.Width), Children.Count == 0 ? 0 : Children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rest = Fixed();
        double x = 0;
        for (var index = 0; index < Children.Count; index++)
        {
            var width = Children[index].DesiredSize.Width;
            if (index == Flexible) width = Math.Min(width, Math.Max(0, finalSize.Width - rest));
            Children[index].Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
