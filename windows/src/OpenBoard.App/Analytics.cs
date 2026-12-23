using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace OpenBoard.App;

/// The Analytics panel: a dialog over the window with a project's numbers, as the core counts them
/// (`AppModel.ProjectAnalytics`). Six numbers that open their items in Work Items, Created vs Done
/// over twelve weeks or months with its table, the open and done items by a property, and each
/// module's ring. The app draws the charts itself, in the status colors and the system accent.
public static class AnalyticsPanel
{
    private const double ChartHeight = 220;

    public static ContentDialog Build(MainWindow shell, string projectId)
    {
        var model = shell.Model;
        var settings = shell.Settings;
        var project = model.ProjectWithId(projectId);
        var dialog = new ContentDialog
        {
            Title = Ui.Row(8, Parts.ProjectIcon(project, 20), Ui.Text($"Analytics for {project?.Name ?? ""}", 20, FontWeights.SemiBold)),
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        }.Id("analytics");
        dialog.Resources["ContentDialogMaxWidth"] = 1080.0;
        dialog.Resources["ContentDialogMaxHeight"] = 900.0;
        // As wide and tall as the window allows, up to a size the charts read well at.
        var width = Math.Clamp(shell.Root.ActualWidth - 140, 420, 960);
        var height = Math.Clamp(shell.Root.ActualHeight - 300, 240, 640);

        if (model.ProjectAnalytics(projectId) is not { } analytics)
        {
            dialog.Content = Ui.Text("The numbers couldn\u2019t be read.", 14, null, Ui.TextSecondary).Width(width);
            return dialog;
        }
        if (analytics.Total == 0)
        {
            dialog.Content = new Grid
            {
                Width = width,
                Height = 260,
                Children =
                {
                    Ui.Unavailable("\uE9D2", "No Work Items Yet", "Add a work item to this project and its numbers show here.")
                        .Id("analytics-empty", "No work items yet"),
                },
            };
            return dialog;
        }

        var inner = width - 16;
        var page = Ui.Column(16,
            Numbers(model, projectId, analytics, inner),
            CreatedAndDone(settings, analytics, inner),
            Breakdown(settings, analytics),
            Modules(analytics, inner));
        page.Margin = new Thickness(0, 0, 16, 0);
        var scroll = Ui.Scroll(page).Id("analytics-scroll");
        scroll.Width = width;
        scroll.Height = height;
        dialog.Content = scroll;
        return dialog;
    }

    /// The six numbers on top. Each is a button: it closes the panel and shows those items in Work Items.
    private static FrameworkElement Numbers(AppModel model, string projectId, Analytics analytics, double width)
    {
        FrameworkElement Number(string id, string title, int count, TaskStatus? status, bool overdue = false)
        {
            var value = Ui.Text(count.ToString(), 28, FontWeights.SemiBold, overdue && count > 0 ? Ui.Critical : null);
            var label = Ui.Row(6,
                status is { } shown ? Parts.StatusIcon(shown, 12) : overdue ? Ui.Icon("\uE823", 12, Ui.TextSecondary) : (UIElement?)null,
                Ui.Caption(title));
            var button = Ui.Subtle(Ui.Column(2, value, label), () => model.ShowInWorkItems(projectId, status, overdue));
            button.Padding = new Thickness(14, 10, 14, 10);
            button.Background = Ui.CardBackground;
            button.BorderBrush = Ui.CardStroke;
            button.CornerRadius = new CornerRadius(8);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            return button.Tip($"Show {(status is null && !overdue ? "every item" : "these")} in Work Items")
                .Id($"analytics-number-{id}", $"{title}: {count}. Show in Work Items");
        }
        var numbers = new[]
        {
            Number("total", "Total", analytics.Total, null),
            Number("backlog", "Backlog", analytics.Backlog, TaskStatus.Backlog),
            Number("todo", "To Do", analytics.Todo, TaskStatus.Todo),
            Number("doing", "In Progress", analytics.Doing, TaskStatus.Doing),
            Number("done", "Done", analytics.Done, TaskStatus.Done),
            Number("overdue", "Overdue", analytics.Overdue, null, overdue: true),
        };
        // Six across, or three by two when the window is narrow.
        return Parts.CardGrid(numbers, 132, width).Id("analytics-numbers", "Numbers");
    }

    private static Border Section(string id, string name, UIElement header, params UIElement?[] body)
    {
        var column = Ui.Column(12, header);
        foreach (var part in body)
        {
            if (part is not null) column.Children.Add(part);
        }
        return Ui.Card(column).Id(id, name);
    }

    private static FrameworkElement Legend(string id, params (string Title, Brush Brush)[] entries)
    {
        var row = Ui.Row(14);
        foreach (var (title, brush) in entries)
        {
            row.Children.Add(Ui.Row(6,
                new Ellipse { Width = 9, Height = 9, Fill = brush, VerticalAlignment = VerticalAlignment.Center },
                Ui.Caption(title)));
        }
        return row.Id(id, "Legend: " + string.Join(", ", entries.Select(entry => entry.Title)));
    }

    /// Created vs Done: two lines over the last twelve weeks or months, and the same numbers as a table.
    private static FrameworkElement CreatedAndDone(AppSettings settings, Analytics analytics, double width)
    {
        var chart = new Canvas { Height = ChartHeight }.Id("analytics-chart", "Created and done over time");
        var tableHost = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
        var span = settings.Choice(SettingKey.AnalyticsSpan, AnalyticsSpan.Week);
        var spanButton = new DropDownButton().Id("analytics-span");
        Button tableToggle = null!;

        void Render()
        {
            spanButton.Content = span.Title();
            AutomationProperties.SetName(spanButton, $"Period: {span.Title()}");
            var periods = analytics.Periods(span);
            DrawLines(chart, periods, span, chart.ActualWidth > 0 ? chart.ActualWidth : width - 34);
            if (tableHost.Visibility == Visibility.Visible) tableHost.Content = Table(periods, span);
        }

        spanButton.Flyout = Ui.LazyMenu(() => Ui.Menu(Enum.GetValues<AnalyticsSpan>().Select(value => (MenuFlyoutItemBase)
            Ui.Radio(value.Title(), "analytics-span", value == span, () =>
            {
                span = value;
                settings.Set(SettingKey.AnalyticsSpan, value);
                Render();
            }).Id($"analytics-span-{AppSettings.RawValue(value)}")).ToArray()));
        tableToggle = Ui.Button("Show table", () =>
        {
            var show = tableHost.Visibility != Visibility.Visible;
            tableHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            var words = show ? "Hide table" : "Show table";
            ((TextBlock)((StackPanel)tableToggle.Content).Children[^1]).Text = words;
            AutomationProperties.SetName(tableToggle, words);
            Render();
        }, glyph: "\uE8A9").Id("analytics-table-toggle");
        chart.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width != args.PreviousSize.Width) Render();
        };

        var title = Ui.BodyStrong("Created vs Done");
        var header = Ui.Columns("auto,*,auto,auto", title,
            Legend("analytics-legend-lines", ("Created", Ui.Accent), ("Done", Ui.Success)).Margin(16, 0, 0, 0),
            tableToggle.Margin(0, 0, 8, 0), spanButton);
        Render();
        return Section("analytics-created-done", "Created vs Done", header, chart, tableHost);
    }

    /// The two lines, the axis, and a dot per period with its numbers as a tooltip.
    private static void DrawLines(Canvas chart, IReadOnlyList<AnalyticsPeriod> periods, AnalyticsSpan span, double width)
    {
        chart.Children.Clear();
        if (periods.Count == 0 || width < 120) return;
        const double left = 34, right = 14, top = 8, bottom = 26;
        var plotWidth = width - left - right;
        var plotHeight = ChartHeight - top - bottom;
        var ceiling = AnalyticsCharts.Ceiling(periods.Max(period => Math.Max(period.Created, period.Done)));
        double X(int index) => left + (periods.Count == 1 ? plotWidth / 2 : plotWidth * index / (periods.Count - 1));
        double Y(int value) => top + plotHeight * (1 - (double)value / ceiling);

        for (var step = 0; step <= 4; step++)
        {
            var value = ceiling * step / 4;
            chart.Children.Add(new Line { X1 = left, X2 = width - right, Y1 = Y(value), Y2 = Y(value), Stroke = Ui.Divider, StrokeThickness = 1 });
            var label = Ui.Text(value.ToString(), 11, null, Ui.TextTertiary);
            label.Width = left - 8;
            label.TextAlignment = TextAlignment.Right;
            Canvas.SetTop(label, Y(value) - 8);
            chart.Children.Add(label);
        }
        // Every period has a label while they fit; in a narrow window every second one.
        var every = plotWidth / periods.Count < 52 ? 2 : 1;
        for (var index = periods.Count - 1; index >= 0; index -= every)
        {
            var label = Ui.Text(AnalyticsCharts.Short(periods[index], span), 11, null, Ui.TextTertiary);
            label.Width = 70;
            label.TextAlignment = TextAlignment.Center;
            Canvas.SetLeft(label, Math.Clamp(X(index) - 35, 0, width - 70));
            Canvas.SetTop(label, ChartHeight - bottom + 6);
            chart.Children.Add(label);
        }

        void Series(string id, string word, Func<AnalyticsPeriod, int> value, Brush brush)
        {
            var line = new Polyline { Stroke = brush, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            for (var index = 0; index < periods.Count; index++) line.Points.Add(new Point(X(index), Y(value(periods[index]))));
            chart.Children.Add(line);
            for (var index = 0; index < periods.Count; index++)
            {
                var period = periods[index];
                var words = $"{AnalyticsCharts.Long(period, span)}: {period.Created} created, {period.Done} done";
                // A target larger than the dot, so the tooltip is easy to reach.
                var point = new Border
                {
                    Width = 20,
                    Height = 20,
                    Background = Ui.Transparent,
                    Child = new Ellipse { Width = 8, Height = 8, Fill = brush, Stroke = Ui.CardBackground, StrokeThickness = 1.5 },
                }.Tip(words).Id($"analytics-point-{id}-{period.Start}", $"{word} {words}");
                Canvas.SetLeft(point, X(index) - 10);
                Canvas.SetTop(point, Y(value(period)) - 10);
                chart.Children.Add(point);
            }
        }
        Series("created", "Created.", period => period.Created, Ui.Accent);
        Series("done", "Done.", period => period.Done, Ui.Success);
    }

    /// The chart's numbers as rows, newest first, with a button that copies them all.
    private static FrameworkElement Table(IReadOnlyList<AnalyticsPeriod> periods, AnalyticsSpan span)
    {
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 6 }.Id("analytics-table", "Created and done, as a table");
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Row(string id, string period, string created, string done, bool heading)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var column = 0;
            foreach (var (key, text) in new[] { ("period", period), ("created", created), ("done", done) })
            {
                var cell = heading ? Ui.Caption(text, Ui.TextTertiary) : Ui.Text(text, 13);
                // Selectable, so one row or a few copy with the mouse and Ctrl+C.
                cell.IsTextSelectionEnabled = !heading;
                if (column > 0) cell.TextAlignment = TextAlignment.Right;
                if (!heading) cell.Id($"analytics-table-{key}-{id}");
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column++);
                grid.Children.Add(cell);
            }
        }
        Row("", span == AnalyticsSpan.Week ? "Week" : "Month", "Created", "Done", heading: true);
        foreach (var period in periods.Reverse()) Row(period.Start, AnalyticsCharts.Long(period, span), period.Created.ToString(), period.Done.ToString(), heading: false);

        Button copy = null!;
        copy = Ui.Button("Copy table", async () =>
        {
            var package = new DataPackage();
            package.SetText(AnalyticsCharts.Table(periods.Reverse(), span));
            Clipboard.SetContent(package);
            var label = (TextBlock)((StackPanel)copy.Content).Children[^1];
            label.Text = "Copied";
            await Task.Delay(1500);
            label.Text = "Copy table";
        }, glyph: "\uE8C8").Id("analytics-table-copy");
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        return Ui.Column(10, new Border { Height = 1, Background = Ui.Divider }, grid, copy);
    }

    /// One bar per value of a property: its open items in the accent, its done ones in green.
    private static FrameworkElement Breakdown(AppSettings settings, Analytics analytics)
    {
        var breakdown = settings.Choice(SettingKey.AnalyticsBreakdown, AnalyticsBreakdown.Priority);
        var bars = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var button = new DropDownButton().Id("analytics-breakdown");

        void Render()
        {
            button.Content = breakdown.Title();
            AutomationProperties.SetName(button, $"Break down by: {breakdown.Title()}");
            var slices = analytics.Slices(breakdown);
            var rows = Ui.Column(8).Id("analytics-bars", $"Open and done by {breakdown.Title().ToLowerInvariant()}");
            if (slices.Count == 0)
            {
                rows.Children.Add(Ui.Caption($"Nothing to show by {breakdown.Title().ToLowerInvariant()}."));
            }
            var largest = Math.Max(1, slices.Count == 0 ? 1 : slices.Max(slice => slice.Total));
            foreach (var slice in slices)
            {
                var name = Ui.Text(slice.Name, 13);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                var words = $"{slice.Name}: {slice.Open} open, {slice.Done} done";
                // The two parts share the row by their counts; the rest of the longest bar's length stays empty.
                var bar = new Grid { Height = 14, VerticalAlignment = VerticalAlignment.Center };
                foreach (var (count, brush, word) in new (int, Brush?, string)[] { (slice.Open, Ui.Accent, "open"), (slice.Done, Ui.Success, "done"), (largest - slice.Total, null, "") })
                {
                    bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star) });
                    if (brush is null || count == 0) continue;
                    var part = new Border { Background = brush, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 2, 0) }
                        .Tip($"{slice.Name}: {count} {word}");
                    Grid.SetColumn(part, bar.ColumnDefinitions.Count - 1);
                    bar.Children.Add(part);
                }
                var counts = Ui.Caption($"{slice.Open} open \u00B7 {slice.Done} done");
                counts.TextAlignment = TextAlignment.Right;
                var row = Ui.Columns("170,*,130", name, bar, counts)
                    .Id($"analytics-bar-{(slice.Key.Length == 0 ? "none" : slice.Name)}", words);
                row.ColumnSpacing = 10;
                rows.Children.Add(row);
            }
            if (breakdown == AnalyticsBreakdown.Label && slices.Count > 0)
            {
                rows.Children.Add(Ui.Caption("An item with two labels counts under both, so these can add up to more than the total.", Ui.TextTertiary)
                    .Id("analytics-label-note"));
            }
            bars.Content = rows;
        }

        button.Flyout = Ui.LazyMenu(() => Ui.Menu(Enum.GetValues<AnalyticsBreakdown>().Select(value => (MenuFlyoutItemBase)
            Ui.Radio(value.Title(), "analytics-breakdown", value == breakdown, () =>
            {
                breakdown = value;
                settings.Set(SettingKey.AnalyticsBreakdown, value);
                Render();
            }).Id($"analytics-breakdown-{AppSettings.RawValue(value)}")).ToArray()));
        var header = Ui.Columns("auto,*,auto", Ui.BodyStrong("Open and done by"),
            Legend("analytics-legend-bars", ("Open", Ui.Accent), ("Done", Ui.Success)).Margin(16, 0, 0, 0), button);
        Render();
        return Section("analytics-breakdown-card", "Open and done by a property", header, bars);
    }

    /// Each module with the ring the sidebar shows for it, and how much of it is done.
    private static FrameworkElement Modules(Analytics analytics, double width)
    {
        var header = Ui.BodyStrong("Module progress");
        if (analytics.Modules.Count == 0)
        {
            return Section("analytics-modules", "Module progress", header, Ui.Caption("This project has no modules."));
        }
        var cards = analytics.Modules.Select(module =>
        {
            var name = Ui.Text(module.Name, 13, FontWeights.SemiBold);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var counts = Ui.Caption(module.Total == 0 ? "No work items" : $"{module.Done} of {module.Total} done");
            var percent = Ui.Text($"{module.Percent}%", 13, FontWeights.SemiBold);
            var row = Ui.Columns("auto,*,auto", Parts.ProgressRing(module.Parts, module.Total, Ui.TextPrimary, 26).Margin(0, 0, 12, 0),
                Ui.Column(0, name, counts), percent.Margin(12, 0, 0, 0));
            return (FrameworkElement)new Border { Padding = new Thickness(4, 6, 4, 6), Background = Ui.Transparent, Child = row }
                .Tip(ModuleProgress.Summary(module.Parts, module.Total))
                .Id($"analytics-module-{module.Name}", $"{module.Name}: {module.Percent}% done, {ModuleProgress.Summary(module.Parts, module.Total)}");
        }).ToList();
        return Section("analytics-modules", "Module progress", header, Parts.CardGrid(cards, 240, width - 34));
    }
}
