using System.Globalization;

namespace OpenBoard.Core;

/// The numbers of a project's Analytics panel, as the core counts them (`project_analytics`):
/// one function there, so every app shows the same. Archived items are not in them.
public sealed record Analytics
{
    public int Total { get; set; }
    public int Backlog { get; set; }
    public int Todo { get; set; }
    public int Doing { get; set; }
    public int Done { get; set; }
    /// Items that aren't done and whose due date has passed.
    public int Overdue { get; set; }
    /// The last twelve weeks (from Monday) and months, oldest first.
    public List<AnalyticsPeriod> Weekly { get; set; } = new();
    public List<AnalyticsPeriod> Monthly { get; set; } = new();
    public List<AnalyticsSlice> ByPriority { get; set; } = new();
    public List<AnalyticsSlice> ByType { get; set; } = new();
    /// An item with two labels counts under both, so these can add up to more than `Total`.
    public List<AnalyticsSlice> ByLabel { get; set; } = new();
    public List<AnalyticsSlice> ByModule { get; set; } = new();
    public List<AnalyticsSlice> ByLane { get; set; } = new();
    /// Every module that isn't archived, with its progress ring.
    public List<AnalyticsModule> Modules { get; set; } = new();
}

/// A module's progress as the core counts it: the same parts `ModuleProgress.Of` gives the sidebar's ring.
public sealed record AnalyticsModule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Total { get; set; }
    public int Done { get; set; }
    public List<ProgressPart> Parts { get; set; } = new();
    public int Percent => Total == 0 ? 0 : (int)Math.Round(100.0 * Done / Total);
}

/// A week or month by its first day (`YYYY-MM-DD`), with the items created and finished in it.
public sealed record AnalyticsPeriod
{
    public string Start { get; set; } = "";
    public int Created { get; set; }
    public int Done { get; set; }
}

/// One bar of a breakdown. `Key` is the value's name in the data or an id; empty for "No label".
public sealed record AnalyticsSlice
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int Open { get; set; }
    public int Done { get; set; }
    public int Total => Open + Done;
}

public enum AnalyticsSpan { Week, Month }

public enum AnalyticsBreakdown { Priority, Type, Label, Module, Lane }

/// What the Analytics panel needs besides the numbers: which series and breakdown a choice means,
/// the words for a period, the top of a chart's axis, and the table as text to copy.
public static class AnalyticsCharts
{
    public static string Title(this AnalyticsSpan span) => span == AnalyticsSpan.Week ? "Weekly" : "Monthly";

    public static string Title(this AnalyticsBreakdown breakdown) => breakdown.ToString();

    public static IReadOnlyList<AnalyticsPeriod> Periods(this Analytics analytics, AnalyticsSpan span) =>
        span == AnalyticsSpan.Week ? analytics.Weekly : analytics.Monthly;

    public static IReadOnlyList<AnalyticsSlice> Slices(this Analytics analytics, AnalyticsBreakdown breakdown) => breakdown switch
    {
        AnalyticsBreakdown.Priority => analytics.ByPriority,
        AnalyticsBreakdown.Type => analytics.ByType,
        AnalyticsBreakdown.Label => analytics.ByLabel,
        AnalyticsBreakdown.Module => analytics.ByModule,
        _ => analytics.ByLane,
    };

    /// Under the chart: "Dec 21" for the week from that day, "Dec" for a month ("Jan 2027" in January).
    public static string Short(AnalyticsPeriod period, AnalyticsSpan span, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (Day.Date(period.Start) is not { } start) return period.Start;
        return span == AnalyticsSpan.Week ? start.ToString("MMM d", culture) : start.ToString(start.Month == 1 ? "MMM yyyy" : "MMM", culture);
    }

    /// In the table and the tooltips: "W52 · Dec 21 - 27, 2026" for a week, "December 2026" for a month.
    public static string Long(AnalyticsPeriod period, AnalyticsSpan span, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (Day.Date(period.Start) is not { } start) return period.Start;
        return span == AnalyticsSpan.Week
            ? $"W{Gantt.Week(start).Week} \u00B7 {Day.Range(period.Start, Day.String(start.AddDays(6)), culture)}"
            : start.ToString("MMMM yyyy", culture);
    }

    /// The top of a chart's axis for a largest value: the next of 4, 8, 10, 20, 40, 50, 100, ... so
    /// the four steps of the axis are whole numbers.
    public static int Ceiling(int largest)
    {
        if (largest <= 4) return 4;
        for (var scale = 1; ; scale *= 10)
        {
            foreach (var step in new[] { 4, 8, 10, 20 })
            {
                if (largest <= step * scale) return step * scale;
            }
        }
    }

    /// How much of a slice is done, in whole percent; 0 for an empty one.
    public static int Percent(AnalyticsSlice slice) => slice.Total == 0 ? 0 : (int)Math.Round(100.0 * slice.Done / slice.Total);

    /// The table under Created vs Done as text for the clipboard: tab-separated, a header line first.
    public static string Table(IEnumerable<AnalyticsPeriod> periods, AnalyticsSpan span, CultureInfo? culture = null) =>
        string.Join(Environment.NewLine, periods
            .Select(period => $"{Long(period, span, culture)}\t{period.Created}\t{period.Done}")
            .Prepend($"{(span == AnalyticsSpan.Week ? "Week" : "Month")}\tCreated\tDone"));
}
