using System.Globalization;

namespace OpenBoard.Core;

/// The columns of the Spreadsheet view. `Title` is the fixed first column (id and title); the
/// others can be hidden, resized, and sorted by.
public enum SheetColumn { Title, Status, Priority, Type, Start, Due, Module, Labels, Created, Completed, Commit }

/// The column the Spreadsheet is sorted by. Without one the rows are in board order.
public sealed record SheetSort(SheetColumn Column, bool Descending);

/// The Spreadsheet's rules: its columns, what a click on a header does to the sort, the order of
/// the rows, and how the per-project choices (hidden columns, widths, sort) are kept as settings.
public static class Spreadsheet
{
    /// The columns after the fixed one, in their order.
    public static readonly SheetColumn[] Columns =
    {
        SheetColumn.Status, SheetColumn.Priority, SheetColumn.Type, SheetColumn.Start, SheetColumn.Due, SheetColumn.Module,
        SheetColumn.Labels, SheetColumn.Created, SheetColumn.Completed, SheetColumn.Commit,
    };

    public const double MinWidth = 60, MaxWidth = 600;

    public static string Key(this SheetColumn column) => AppSettings.RawValue(column);

    public static string Title(this SheetColumn column) => column switch
    {
        SheetColumn.Title => "Work item",
        SheetColumn.Start => "Start date",
        SheetColumn.Due => "Due date",
        _ => column.ToString(),
    };

    public static double DefaultWidth(this SheetColumn column) => column switch
    {
        SheetColumn.Title => 340,
        SheetColumn.Labels => 200,
        SheetColumn.Module or SheetColumn.Status => 150,
        // Seven characters of the hash and a date ("1c8d998 · Dec 23, 2026") in the fixed-width font.
        SheetColumn.Commit => 210,
        _ => 130,
    };

    /// Whether the value is changed in the cell. Created, Completed, and Commit are read-only.
    public static bool IsEditable(this SheetColumn column) => column is not (SheetColumn.Created or SheetColumn.Completed or SheetColumn.Commit);

    private static SheetColumn? Column(string key) =>
        Enum.GetValues<SheetColumn>().Cast<SheetColumn?>().FirstOrDefault(column => column!.Value.Key() == key);

    /// A click on a header: ascending, then descending, then board order again.
    public static SheetSort? NextSort(SheetSort? current, SheetColumn column) =>
        current?.Column != column ? new SheetSort(column, false) : current.Descending ? null : new SheetSort(column, true);

    /// "due:desc", "priority", or "" for board order. Anything unreadable is board order.
    public static SheetSort? ParseSort(string setting)
    {
        var parts = setting.Split(':');
        return Column(parts[0]) is { } column ? new SheetSort(column, parts.Length > 1 && parts[1] == "desc") : null;
    }

    public static string FormatSort(SheetSort? sort) => sort is null ? "" : sort.Descending ? $"{sort.Column.Key()}:desc" : sort.Column.Key();

    /// The hidden columns, kept as "created,commit". The fixed column can't be hidden.
    public static HashSet<SheetColumn> ParseHidden(string setting) =>
        setting.Split(',').Select(Column).OfType<SheetColumn>().Where(column => column != SheetColumn.Title).ToHashSet();

    public static string FormatHidden(IEnumerable<SheetColumn> hidden) => string.Join(",", Columns.Where(hidden.Contains).Select(Key));

    /// The widths that differ from the default, kept as "title:420,labels:260".
    public static Dictionary<SheetColumn, double> ParseWidths(string setting)
    {
        var widths = new Dictionary<SheetColumn, double>();
        foreach (var part in setting.Split(','))
        {
            var pair = part.Split(':');
            if (pair.Length == 2 && Column(pair[0]) is { } column && double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var width))
                widths[column] = Math.Clamp(width, MinWidth, MaxWidth);
        }
        return widths;
    }

    public static string FormatWidths(IReadOnlyDictionary<SheetColumn, double> widths) =>
        string.Join(",", Enum.GetValues<SheetColumn>().Where(widths.ContainsKey)
            .Select(column => $"{column.Key()}:{Math.Round(Math.Clamp(widths[column], MinWidth, MaxWidth)).ToString(CultureInfo.InvariantCulture)}"));

    /// The rows in the order to show them. `tasks` come in board order, which a sort keeps among
    /// equal values. Items without a value for the column come last, whichever way it is sorted.
    /// Status sorts by the lane's place on the board (`laneIndex`), priority from Low to Urgent,
    /// labels by their names in the project's order.
    public static List<TaskItem> Sort(IReadOnlyList<TaskItem> tasks, SheetSort? sort, Func<TaskItem, int> laneIndex,
        Func<TaskItem, string?> moduleName, Func<TaskItem, string> labelNames)
    {
        if (sort is null) return tasks.ToList();
        var text = StringComparer.CurrentCultureIgnoreCase;
        Func<TaskItem, IComparable?> key = sort.Column switch
        {
            SheetColumn.Status => task => laneIndex(task),
            SheetColumn.Priority => task => task.Priority == Priority.None ? null : (int)task.Priority,
            SheetColumn.Start => task => task.StartDate,
            SheetColumn.Due => task => task.DueDate,
            SheetColumn.Created => task => task.CreatedAt,
            SheetColumn.Completed => task => task.CompletedAt,
            SheetColumn.Commit => task => CommitTime(task),
            _ => _ => null,
        };
        Func<TaskItem, string?>? words = sort.Column switch
        {
            SheetColumn.Title => task => task.Title,
            SheetColumn.Type => task => task.Kind.Title(),
            SheetColumn.Module => moduleName,
            SheetColumn.Labels => task => labelNames(task) is { Length: > 0 } names ? names : null,
            _ => null,
        };
        bool Has(TaskItem task) => words is not null ? words(task) is not null : key(task) is not null;
        var with = tasks.Where(Has);
        var ordered = words is not null
            ? sort.Descending ? with.OrderByDescending(words, text) : with.OrderBy(words, text)
            : sort.Descending ? with.OrderByDescending(key) : with.OrderBy(key);
        return ordered.Concat(tasks.Where(task => !Has(task))).ToList();
    }

    /// When the linked commit was made, for sorting: its timestamp carries a time zone, so the text doesn't sort.
    private static DateTimeOffset? CommitTime(TaskItem task) =>
        DateTimeOffset.TryParse(task.CommitDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : task.CommitId is null ? null : DateTimeOffset.MinValue;

    /// The commit as the cell shows it: seven characters of the hash.
    public static string ShortCommit(string? commitId) => commitId is null ? "" : commitId.Length > 7 ? commitId[..7] : commitId;
}
