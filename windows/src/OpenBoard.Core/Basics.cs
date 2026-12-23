using System.Globalization;

namespace OpenBoard.Core;

public static class Day
{
    public static Func<DateTime> Now { get; set; } = () => DateTime.Now;

    public static string Today => String(Now());

    public static string String(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTime? Date(string? day) =>
        DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public static string DaysFromToday(int offset) => String(Now().AddDays(offset));

    public static string Label(string day)
    {
        if (day == Today) return "Today";
        if (day == DaysFromToday(1)) return "Tomorrow";
        if (day == DaysFromToday(-1)) return "Yesterday";
        if (Date(day) is not { } date) return day;
        var culture = CultureInfo.CurrentCulture;
        return date.Year == Now().Year
            ? date.ToString("MMM d", culture)
            : date.ToString("MMM d, yyyy", culture);
    }

    /// A work item's start and due date as one label: "Dec 20 - 26, 2026", "Nov 28 - Dec 2, 2026",
    /// "Dec 28, 2026 - Jan 2, 2027"; one date when both are the same day or only the due date is
    /// set; "From Dec 20, 2026" with only a start; empty with neither.
    public static string Range(string? start, string? due, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        string Full(DateTime day) => day.ToString("MMM d, yyyy", culture);
        string Short(DateTime day) => day.ToString("MMM d", culture);
        if (Date(start) is not { } from) return Date(due) is { } only ? Full(only) : "";
        if (Date(due) is not { } to) return $"From {Full(from)}";
        if (from == to) return Full(from);
        if (from.Year != to.Year) return $"{Full(from)} - {Full(to)}";
        return from.Month == to.Month ? $"{Short(from)} - {to.Day.ToString(culture)}, {to.ToString("yyyy", culture)}" : $"{Short(from)} - {Full(to)}";
    }

    public static bool IsOverdue(string day) => string.CompareOrdinal(day, Today) < 0;

    public static DateTime FromMillis(long millis) => DateTimeOffset.FromUnixTimeMilliseconds(millis).LocalDateTime;

    public static long NowMillis => new DateTimeOffset(Now()).ToUnixTimeMilliseconds();

    public static string Timestamp(long millis)
    {
        var date = FromMillis(millis);
        return $"{date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}, {date.ToString("t", CultureInfo.CurrentCulture)}";
    }

    public static string Relative(long millis)
    {
        var seconds = (Now() - FromMillis(millis)).TotalSeconds;
        if (seconds < 60) return "now";
        if (seconds < 3600) return Counted((int)(seconds / 60), "minute") + " ago";
        if (seconds < 86400) return Counted((int)(seconds / 3600), "hour") + " ago";
        var days = (int)(seconds / 86400);
        if (days == 1) return "yesterday";
        if (days < 7) return Counted(days, "day") + " ago";
        if (days < 30) return days / 7 == 1 ? "last week" : Counted(days / 7, "week") + " ago";
        if (days < 365) return days / 30 == 1 ? "last month" : Counted(days / 30, "month") + " ago";
        return days / 365 == 1 ? "last year" : Counted(days / 365, "year") + " ago";
    }

    public static string Counted(long count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    public static string Greeting(DateTime now) => now.Hour switch
    {
        >= 5 and < 12 => "Good morning",
        >= 12 and < 18 => "Good afternoon",
        _ => "Good evening",
    };
}

public static class Names
{
    public static readonly TaskStatus[] BoardKinds = { TaskStatus.Todo, TaskStatus.Doing, TaskStatus.Done };
    public static readonly TaskKind[] Kinds = { TaskKind.Task, TaskKind.Feature, TaskKind.Improvement, TaskKind.Bug };
    public static readonly TaskStatus[] Statuses = { TaskStatus.Backlog, TaskStatus.Todo, TaskStatus.Doing, TaskStatus.Done };
    public static readonly Priority[] Priorities = { Priority.Urgent, Priority.High, Priority.Medium, Priority.Low, Priority.None };

    public static string Title(this TaskStatus status) => status switch
    {
        TaskStatus.Backlog => "Backlog",
        TaskStatus.Todo => "To Do",
        TaskStatus.Doing => "In Progress",
        _ => "Done",
    };

    public static string Title(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => "Feature",
        TaskKind.Improvement => "Improvement",
        TaskKind.Bug => "Bug",
        _ => "Task",
    };

    public static bool Holds(this AgentSession session) => session is AgentSession.Working or AgentSession.Blocked;

    public static string Title(this AgentSession session) => session switch
    {
        AgentSession.Working => "Working",
        AgentSession.Blocked => "Blocked",
        AgentSession.Idle => "Idle",
        _ => "None",
    };

    public static string Title(this Priority priority) => priority switch
    {
        Priority.Urgent => "Urgent",
        Priority.High => "High",
        Priority.Medium => "Medium",
        Priority.Low => "Low",
        _ => "No priority",
    };

    public static string Glyph(this TaskStatus status) => status switch
    {
        TaskStatus.Backlog => "",
        TaskStatus.Todo => "",
        TaskStatus.Doing => "",
        _ => "",
    };

    public static string Glyph(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => "",
        TaskKind.Improvement => "",
        TaskKind.Bug => "",
        _ => "",
    };

    public static string Color(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => Palette.Hex("indigo"),
        TaskKind.Improvement => Palette.Hex("green"),
        TaskKind.Bug => Palette.Hex("red"),
        _ => Palette.Hex("blue"),
    };

    public static string? Color(this TaskStatus status) => status switch
    {
        TaskStatus.Doing => Palette.Hex("orange"),
        TaskStatus.Done => Palette.Hex("green"),
        _ => null,
    };

    public static string? Color(this Priority priority) => priority switch
    {
        Priority.Urgent => Palette.Hex("red"),
        Priority.High => Palette.Hex("orange"),
        Priority.Medium => Palette.Hex("yellow"),
        Priority.Low => Palette.Hex("blue"),
        _ => null,
    };

    public static int Bars(this Priority priority) => priority switch
    {
        Priority.Urgent or Priority.High => 3,
        Priority.Medium => 2,
        Priority.Low => 1,
        _ => 0,
    };

    /// Urgent badge fill: gray when the task is done (fades with the title), otherwise red.
    public static string UrgentBadgeHex(this Priority priority, bool done) =>
        Palette.Hex(priority == Priority.Urgent && done ? "gray" : "red");

    public static string HistoryGlyph(string field) => field switch
    {
        "created" => "",
        "title" => "",
        "notes" => "",
        "status" => "",
        "type" => "",
        "priority" => "",
        "due date" => "",
        "module" => "",
        "labels" => "",
        "archived" => "",
        "restored" => "",
        "agent" => "\uE945",
        _ => "",
    };
}

public static class Palette
{
    public static readonly string[] Tokens = { "indigo", "blue", "teal", "green", "yellow", "orange", "red", "pink", "purple", "gray" };

    public static string Hex(string token) => token switch
    {
        "indigo" => "#5856D6",
        "blue" => "#0078D4",
        "teal" => "#00B7C3",
        "green" => "#10893E",
        "yellow" => "#FFB900",
        "orange" => "#F7630C",
        "red" => "#E81123",
        "pink" => "#E3008C",
        "purple" => "#8764B8",
        _ => "#7A7574",
    };

    public static string Title(string token) => token.Length == 0 ? token : char.ToUpperInvariant(token[0]) + token[1..];
}

public readonly record struct Hsb(double Hue, double Saturation, double Brightness)
{
    public static Hsb? FromHex(string hex)
    {
        var digits = hex.StartsWith('#') ? hex[1..] : hex;
        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return null;
        return FromRgb(((value >> 16) & 0xFF) / 255.0, ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0);
    }

    public static Hsb FromRgb(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        double hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = (g - b) / delta % 6;
            else if (max == g) hue = (b - r) / delta + 2;
            else hue = (r - g) / delta + 4;
            hue /= 6;
            if (hue < 0) hue += 1;
        }
        return new Hsb(hue, max == 0 ? 0 : delta / max, max);
    }

    public (double R, double G, double B) Rgb()
    {
        var h = (Hue % 1 + 1) % 1 * 6;
        var s = Math.Clamp(Saturation, 0, 1);
        var v = Math.Clamp(Brightness, 0, 1);
        var c = v * s;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return (r + m, g + m, b + m);
    }

    public string Hex
    {
        get
        {
            var (r, g, b) = Rgb();
            static int Byte(double component) => (int)Math.Round(Math.Clamp(component, 0, 1) * 255);
            return $"#{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
        }
    }

    public static string Mix(string a, string b, double t)
    {
        var (ar, ag, ab) = (FromHex(a) ?? default).Rgb();
        var (br, bg, bb) = (FromHex(b) ?? default).Rgb();
        t = Math.Clamp(t, 0, 1);
        return FromRgb(ar + (br - ar) * t, ag + (bg - ag) * t, ab + (bb - ab) * t).Hex;
    }

    /// How well two colors read on each other, from 1 (the same) to 21 (black on white): the
    /// contrast ratio of WCAG 2, which asks for 4.5 for small text.
    public static double Contrast(string a, string b)
    {
        static double Luminance(string hex)
        {
            static double Linear(double part) => part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
            var (r, g, blue) = (FromHex(hex) ?? default).Rgb();
            return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(blue);
        }
        var (first, second) = (Luminance(a), Luminance(b));
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }
}

public sealed record SpaceTheme(string[] Stops, ThemeMode Mode, string Base, double BaseOpacity, double Intensity, double Grain)
{
    public static readonly SpaceTheme None = Make(new[] { Palette.Hex("gray") }, ThemeMode.Auto, 0, 0);

    public static SpaceTheme Make(IReadOnlyList<string> colors, ThemeMode mode, double intensity, double grain)
    {
        if (colors.Count == 0) colors = new[] { Palette.Hex("gray") };
        var stops = colors.Count switch
        {
            1 => new[] { colors[0], colors[0], colors[0] },
            2 => new[] { colors[0], Hsb.Mix(colors[0], colors[1], 0.5), colors[1] },
            _ => colors.Take(3).ToArray(),
        };
        var (baseColor, opacity) = mode switch
        {
            ThemeMode.Light => ("#F6F6F6", 1.0),
            ThemeMode.Dark => ("#212121", 1.0),
            _ => ("#808080", 0.0),
        };
        return new SpaceTheme(stops, mode, baseColor, opacity, intensity, grain);
    }

    public static SpaceTheme Of(Project? project) => project is null
        ? None
        : Make(Colors(project), project.ThemeMode, Math.Clamp(project.ThemeIntensity, 0, 100) / 100.0,
            Math.Clamp(project.ThemeGrain, 0, 100) / 100.0);

    public static List<string> Colors(Project project)
    {
        var colors = project.ThemeColors.Where(color => Hsb.FromHex(color) is not null).ToList();
        return colors.Count > 0 ? colors : new List<string> { Palette.Hex(project.Color) };
    }

    public SpaceTheme MixedWith(SpaceTheme other, double fraction)
    {
        var t = Math.Clamp(fraction, 0, 1);
        if (t == 0) return this;
        if (t == 1) return other;
        return new SpaceTheme(
            Stops.Zip(other.Stops, (a, b) => Hsb.Mix(a, b, t)).ToArray(),
            t < 0.5 ? Mode : other.Mode,
            Hsb.Mix(Base, other.Base, t),
            BaseOpacity + (other.BaseOpacity - BaseOpacity) * t,
            Intensity + (other.Intensity - Intensity) * t,
            Grain + (other.Grain - Grain) * t);
    }

    public double Strength(bool isWash, bool isDark) => isWash
        ? Intensity * (isDark ? 0.55 : 0.7) * 0.22
        : (0.25 + 0.55 * Intensity) * (isDark ? 0.8 : 1);

    /// How much of the gradient's strength the backdrop draws over the base.
    public const double GradientShare = 0.75;

    /// The colors small text in the sidebar can lie on: each stop over the base at the gradient's
    /// strength, and the same under a white card of opacity `card` (the Up next card) when there
    /// is one. `under` is what shows through a base that isn't opaque: the window's own gray.
    public IEnumerable<string> SidebarGrounds(bool isDark, string under, double card = 0)
    {
        var ground = Hsb.Mix(under, Base, BaseOpacity);
        foreach (var stop in Stops)
        {
            var tinted = Hsb.Mix(ground, stop, Strength(isWash: false, isDark) * GradientShare);
            yield return tinted;
            if (card > 0) yield return Hsb.Mix(tinted, "#FFFFFF", card);
        }
    }

    /// The opacity, `least` or more, at which black ink (white on a dark sidebar) reads at 4.5 to 1
    /// on every one of `SidebarGrounds`: the sidebar's small titles take it, so a strong tint
    /// doesn't leave them faint (OB-36). 1 where a tint is too strong for that ink at any opacity.
    public double InkOpacity(bool isDark, double least, string under, double card = 0)
    {
        var ink = isDark ? "#FFFFFF" : "#000000";
        var opacity = least;
        foreach (var ground in SidebarGrounds(isDark, under, card))
        {
            while (opacity < 1 && Hsb.Contrast(Hsb.Mix(ground, ink, opacity), ground) < 4.5) opacity = Math.Min(1, opacity + 0.01);
        }
        return opacity;
    }
}

/// Which of a row's chips show when not all of them fit beside the title.
public static class ChipFit
{
    /// How long a List row keeps each chip as it narrows; the higher outlasts the lower. A chip
    /// for a value the item doesn't have goes first, then the status in a list that is grouped by
    /// status already; a due date that has passed, and who is working on or made the item, go last.
    public const int Empty = 0, GroupedStatus = 10, Labels = 20, Module = 30, Dates = 40, Priority = 50, Status = 60,
        AgentMarks = 70, AgentClaim = 80, Overdue = 90;

    /// `chips` in the order they are drawn, each with its width and its `Keep`. Says, per chip,
    /// whether it shows: whole chips only, taken from the highest `Keep` down (the one drawn first
    /// of two equals) until one doesn't fit in `room`, with `spacing` between two that show. Chips
    /// below the first that doesn't fit stay out, so a lesser chip never shows in place of a greater one.
    public static bool[] Shown(IReadOnlyList<(double Width, int Keep)> chips, double room, double spacing)
    {
        var shown = new bool[chips.Count];
        double used = 0;
        foreach (var index in Enumerable.Range(0, chips.Count).OrderByDescending(index => chips[index].Keep))
        {
            var width = chips[index].Width + (used > 0 ? spacing : 0);
            if (used + width > room) break;
            used += width;
            shown[index] = true;
        }
        return shown;
    }
}

public static class McpCommand
{
    public static string Windows(string executablePath) =>
        $"claude mcp add openboard -- \"{executablePath}\" mcp";

    public static string WslPath(string windowsPath)
    {
        var normalized = windowsPath.Replace('\\', '/');
        if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
        {
            var drive = char.ToLowerInvariant(normalized[0]);
            var rest = normalized.Length > 2 ? normalized[2..].TrimStart('/') : "";
            return rest.Length == 0 ? $"/mnt/{drive}" : $"/mnt/{drive}/{rest}";
        }
        return normalized;
    }

    public static string Wsl(string executablePath)
    {
        var path = WslPath(executablePath);
        var formatted = path.Contains(' ') ? $"\"{path}\"" : path;
        return $"claude mcp add openboard -- {formatted} mcp";
    }
}
