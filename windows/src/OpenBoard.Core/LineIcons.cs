namespace OpenBoard.Core;

/// <summary>
/// The app's own line icons: one family for the sidebar and the Work Items header, so they share
/// a weight. Drawn for this app (no font, no licensed set): each is an outline on a 16 px grid,
/// stroked 1.5 px with round ends and joins in the text color. The Windows app draws them
/// (<c>Icons.cs</c>); the outlines are here so a test reads every one.
/// </summary>
public enum LineIcon
{
    Home, Overview, WorkItems, Modules, Labels, Pin, Search, Sidebar, Plus, More, Settings,
    ChevronDown, ChevronUpDown, ArrowUpRight, List, Kanban, Calendar, Spreadsheet, Gantt, Canvas, Prototypes,
}

/// <summary>
/// One step of an outline: <c>M</c> starts a stroke at a point, <c>L</c> draws a line to one,
/// <c>A</c> an arc of a circle to one, and <c>Z</c> closes the stroke back to its start.
/// </summary>
public readonly record struct IconStep(char Kind, double X = 0, double Y = 0, double Radius = 0, bool Large = false, bool Clockwise = false);

public static class LineIcons
{
    public const double Grid = 16;
    public const double Stroke = 1.5;

    public static LineIcon Icon(this ProjectTab tab) => tab switch
    {
        ProjectTab.Overview => LineIcon.Overview,
        ProjectTab.WorkItems => LineIcon.WorkItems,
        ProjectTab.Canvas => LineIcon.Canvas,
        ProjectTab.Prototypes => LineIcon.Prototypes,
        ProjectTab.Modules => LineIcon.Modules,
        _ => LineIcon.Labels,
    };

    public static LineIcon Icon(this WorkLayout layout) => layout switch
    {
        WorkLayout.List => LineIcon.List,
        WorkLayout.Calendar => LineIcon.Calendar,
        WorkLayout.Spreadsheet => LineIcon.Spreadsheet,
        WorkLayout.Gantt => LineIcon.Gantt,
        _ => LineIcon.Kanban,
    };

    /// <summary>
    /// An icon's outline in the letters of an SVG path, absolute coordinates only: M, L, H, V,
    /// A (circles only: both radii the same, no rotation), Z. Lines sit on quarter pixels, so a
    /// 1.5 px stroke has one edge on a pixel boundary at 100 % scale.
    /// </summary>
    public static string Outline(this LineIcon icon) => icon switch
    {
        LineIcon.Home => "M2.5,7.25 L8,2.5 L13.5,7.25 M4,6.25 V13.25 H12 V6.25 M6.75,13.25 V9.75 H9.25 V13.25",
        LineIcon.Overview => "M3.75,2.75 H5.75 A1,1 0 0 1 6.75,3.75 V5.75 A1,1 0 0 1 5.75,6.75 H3.75 A1,1 0 0 1 2.75,5.75 V3.75 A1,1 0 0 1 3.75,2.75 Z M10.25,2.75 H12.25 A1,1 0 0 1 13.25,3.75 V5.75 A1,1 0 0 1 12.25,6.75 H10.25 A1,1 0 0 1 9.25,5.75 V3.75 A1,1 0 0 1 10.25,2.75 Z M3.75,9.25 H5.75 A1,1 0 0 1 6.75,10.25 V12.25 A1,1 0 0 1 5.75,13.25 H3.75 A1,1 0 0 1 2.75,12.25 V10.25 A1,1 0 0 1 3.75,9.25 Z M10.25,9.25 H12.25 A1,1 0 0 1 13.25,10.25 V12.25 A1,1 0 0 1 12.25,13.25 H10.25 A1,1 0 0 1 9.25,12.25 V10.25 A1,1 0 0 1 10.25,9.25 Z",
        LineIcon.WorkItems => "M5.25,2.75 H10.75 A2.5,2.5 0 0 1 13.25,5.25 V10.75 A2.5,2.5 0 0 1 10.75,13.25 H5.25 A2.5,2.5 0 0 1 2.75,10.75 V5.25 A2.5,2.5 0 0 1 5.25,2.75 Z M5.5,8.25 L7.25,10 L10.5,6.25",
        LineIcon.Canvas => "M2.75,2.75 H6.75 V6.25 H2.75 Z M9.25,9.75 H13.25 V13.25 H9.25 Z M6.75,4.5 H11.25 V9.75",
        LineIcon.Modules => "M8,2.5 L13.5,5.5 L8,8.5 L2.5,5.5 Z M2.5,8.25 L8,11.25 L13.5,8.25 M2.5,11 L8,14 L13.5,11",
        LineIcon.Labels => "M2.75,3.75 A1,1 0 0 1 3.75,2.75 H7.35 A1,1 0 0 1 8.05,3.05 L13.2,8.2 A1,1 0 0 1 13.2,9.6 L9.6,13.2 A1,1 0 0 1 8.2,13.2 L3.05,8.05 A1,1 0 0 1 2.75,7.35 Z M5.25,5.5 A0.25,0.25 0 1 0 5.75,5.5 A0.25,0.25 0 1 0 5.25,5.5 Z",
        LineIcon.Pin => "M5.5,2.75 H10.5 M6.5,2.75 V6.75 L4.5,9.75 H11.5 L9.5,6.75 V2.75 M8,9.75 V13.5",
        LineIcon.Search => "M2.75,7 A4.25,4.25 0 1 0 11.25,7 A4.25,4.25 0 1 0 2.75,7 Z M10.25,10.25 L13.5,13.5",
        LineIcon.Sidebar => "M4.25,3.25 H11.75 A2,2 0 0 1 13.75,5.25 V10.75 A2,2 0 0 1 11.75,12.75 H4.25 A2,2 0 0 1 2.25,10.75 V5.25 A2,2 0 0 1 4.25,3.25 Z M6.25,3.25 V12.75",
        LineIcon.Plus => "M8,3.25 V12.75 M3.25,8 H12.75",
        LineIcon.More => "M3.25,8 A0.25,0.25 0 1 0 3.75,8 A0.25,0.25 0 1 0 3.25,8 Z M7.75,8 A0.25,0.25 0 1 0 8.25,8 A0.25,0.25 0 1 0 7.75,8 Z M12.25,8 A0.25,0.25 0 1 0 12.75,8 A0.25,0.25 0 1 0 12.25,8 Z",
        LineIcon.Settings => "M2.75,5 H7.5 M11,5 H13.25 M7.5,5 A1.75,1.75 0 1 0 11,5 A1.75,1.75 0 1 0 7.5,5 Z M2.75,11 H5 M8.5,11 H13.25 M5,11 A1.75,1.75 0 1 0 8.5,11 A1.75,1.75 0 1 0 5,11 Z",
        // A window with its title bar and a play mark: a page that runs.
        LineIcon.Prototypes => "M4.75,2.75 H11.25 A2,2 0 0 1 13.25,4.75 V11.25 A2,2 0 0 1 11.25,13.25 H4.75 A2,2 0 0 1 2.75,11.25 V4.75 A2,2 0 0 1 4.75,2.75 Z M2.75,6 H13.25 M7,8.25 L9.5,9.75 L7,11.25 Z",
        LineIcon.ChevronDown => "M4.25,6.25 L8,10 L11.75,6.25",
        LineIcon.ChevronUpDown => "M5,6.25 L8,3.25 L11,6.25 M5,9.75 L8,12.75 L11,9.75",
        LineIcon.ArrowUpRight => "M4.75,11.25 L11.25,4.75 M6,4.75 H11.25 V10",
        LineIcon.List => "M3,4.25 A0.25,0.25 0 1 0 3.5,4.25 A0.25,0.25 0 1 0 3,4.25 Z M3,8 A0.25,0.25 0 1 0 3.5,8 A0.25,0.25 0 1 0 3,8 Z M3,11.75 A0.25,0.25 0 1 0 3.5,11.75 A0.25,0.25 0 1 0 3,11.75 Z M6.25,4.25 H13.25 M6.25,8 H13.25 M6.25,11.75 H13.25",
        LineIcon.Kanban => "M5.25,2.75 H10.75 A2.5,2.5 0 0 1 13.25,5.25 V10.75 A2.5,2.5 0 0 1 10.75,13.25 H5.25 A2.5,2.5 0 0 1 2.75,10.75 V5.25 A2.5,2.5 0 0 1 5.25,2.75 Z M6.25,5.75 V10.25 M9.75,5.75 V8",
        LineIcon.Calendar => "M4.75,3.5 H11.25 A2,2 0 0 1 13.25,5.5 V11.25 A2,2 0 0 1 11.25,13.25 H4.75 A2,2 0 0 1 2.75,11.25 V5.5 A2,2 0 0 1 4.75,3.5 Z M2.75,7 H13.25 M5.5,2.25 V4.5 M10.5,2.25 V4.5",
        LineIcon.Spreadsheet => "M4.75,2.75 H11.25 A2,2 0 0 1 13.25,4.75 V11.25 A2,2 0 0 1 11.25,13.25 H4.75 A2,2 0 0 1 2.75,11.25 V4.75 A2,2 0 0 1 4.75,2.75 Z M2.75,6.5 H13.25 M2.75,9.75 H13.25 M6.5,6.5 V13.25",
        _ => "M2.75,4.25 H8 M5.5,8 H11.5 M9,11.75 H13.25",
    };

    public static IReadOnlyList<IconStep> Steps(this LineIcon icon) => Parse(icon.Outline());

    /// <summary>Reads an outline into steps; H and V become lines. Anything else it meets is a mistake in the outline, and it says where.</summary>
    public static List<IconStep> Parse(string outline)
    {
        var steps = new List<IconStep>();
        var at = 0;
        double x = 0, y = 0;
        double Number()
        {
            while (at < outline.Length && (outline[at] == ' ' || outline[at] == ',')) at++;
            var start = at;
            while (at < outline.Length && (char.IsDigit(outline[at]) || outline[at] is '.' or '-')) at++;
            if (start == at) throw new FormatException($"A number is missing at {start} in \"{outline}\".");
            return double.Parse(outline.AsSpan(start, at - start), System.Globalization.CultureInfo.InvariantCulture);
        }
        while (at < outline.Length)
        {
            var letter = outline[at++];
            switch (letter)
            {
                case ' ':
                    break;
                case 'M':
                case 'L':
                    (x, y) = (Number(), Number());
                    steps.Add(new IconStep(letter, x, y));
                    break;
                case 'H':
                    x = Number();
                    steps.Add(new IconStep('L', x, y));
                    break;
                case 'V':
                    y = Number();
                    steps.Add(new IconStep('L', x, y));
                    break;
                case 'A':
                    var (radius, other, turn) = (Number(), Number(), Number());
                    if (radius != other || turn != 0) throw new FormatException($"Only arcs of a circle are drawn, in \"{outline}\".");
                    var (large, clockwise) = (Number() != 0, Number() != 0);
                    (x, y) = (Number(), Number());
                    steps.Add(new IconStep('A', x, y, radius, large, clockwise));
                    break;
                case 'Z':
                    steps.Add(new IconStep('Z'));
                    break;
                default:
                    throw new FormatException($"\"{letter}\" at {at - 1} is not a step, in \"{outline}\".");
            }
        }
        return steps;
    }
}
