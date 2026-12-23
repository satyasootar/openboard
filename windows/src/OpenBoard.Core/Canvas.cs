using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenBoard.Core;

// Canvas (OB-44): what the Canvas tab knows without a control. The records are the core's answers
// (`core/src/canvas/tools.rs`); `CanvasPlan` is the geometry the page draws by; `CanvasModel` is
// what the page and the sidebar read.

/// A canvas as lists show it: no document.
public sealed record CanvasInfo
{
    /// Its name for people and agents: `WEB-C1`.
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Nodes { get; set; }
    public int Edges { get; set; }
    public long UpdatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public int OpenComments { get; set; }
    public bool Archived { get; set; }
    /// Only in a search's answer: the project's key and id.
    public string Project { get; set; } = "";
    public string ProjectId { get; set; } = "";
}

public sealed record CanvasCounts
{
    public int Canvases { get; set; }
    public int OpenComments { get; set; }
}

public sealed record CanvasNode
{
    public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Kind { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string Text { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "";
    public string Shape { get; set; } = "";
    /// A table's rows: each a list of cells, or `{cells, key}` for a key row.
    public List<JsonElement>? Rows { get; set; }
    public string Image { get; set; } = "";
    /// A task node's work item as people name it (`WEB-12`), with what the core read for it.
    public string Task { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Missing { get; set; }
    /// The id of the group node it is in.
    public string Group { get; set; } = "";

    /// The node's kind in a word, as a person would name it.
    [JsonIgnore]
    public string KindName => Kind switch
    {
        "shape" => Shape switch { "diamond" => "Diamond", "ellipse" => "Ellipse", "rounded" => "Rounded box", _ => "Box" },
        "text" => "Text",
        "table" => "Table",
        "image" => "Picture",
        "group" => "Group",
        "task" => "Work item",
        _ => Kind,
    };

    /// What a screen reader says for the node: its kind, then its words on one line.
    [JsonIgnore]
    public string Spoken
    {
        get
        {
            var words = string.Join(' ', Says.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (words.Length > 120) words = words[..119] + "\u2026";
            return words.Length > 0 ? $"{KindName}: {words}" : KindName;
        }
    }

    [JsonIgnore] public CanvasBox Box => new(X, Y, Width, Height);

    /// What the node shows as its one line: a screen reader's name for it, and the text at low zoom.
    [JsonIgnore]
    public string Says => Kind switch
    {
        "text" or "shape" => Text,
        "task" => Missing ? "Work item not found" : $"{Task} {Title}",
        _ => Label,
    };
}

public sealed record CanvasEdge
{
    public string Id { get; set; } = "";
    [JsonPropertyName("fromNode")] public string From { get; set; } = "";
    [JsonPropertyName("toNode")] public string To { get; set; } = "";
    [JsonPropertyName("fromSide")] public string FromSide { get; set; } = "";
    [JsonPropertyName("toSide")] public string ToSide { get; set; } = "";
    /// "" is no head at the start; "arrow" is one.
    [JsonPropertyName("fromEnd")] public string FromEnd { get; set; } = "";
    /// "" is an arrow head at the end; "none" is a plain line.
    [JsonPropertyName("toEnd")] public string ToEnd { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "";
    /// "" is a straight line; "elbow" runs along the axes.
    public string Line { get; set; } = "";
}

/// One canvas with its document (the core's `get_canvas`).
public sealed record CanvasBoard
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long UpdatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public int OpenComments { get; set; }
    public bool Archived { get; set; }
    public List<CanvasNode> Nodes { get; set; } = new();
    public List<CanvasEdge> Edges { get; set; } = new();
    /// Where the pictures of its image nodes are, when it has any.
    public string ImageFolder { get; set; } = "";
}

/// A comment on a canvas: what a person asks an agent to change, open until resolved.
public sealed record CanvasComment
{
    public long Id { get; set; }
    public string Text { get; set; } = "";
    /// Who wrote it: an agent's name, or "" for the app.
    public string Author { get; set; } = "";
    public long CreatedAt { get; set; }
    /// The id of the node or arrow it is pinned to; "" for a spot or the whole canvas.
    public string On { get; set; } = "";
    public double? X { get; set; }
    public double? Y { get; set; }
    /// What it was pinned to has been removed since.
    public bool Gone { get; set; }
    public bool Resolved { get; set; }
    public string ResolvedBy { get; set; } = "";
    public string Reply { get; set; } = "";
}

/// The core's `list_canvas_comments`.
public sealed record CanvasCommentList
{
    public List<CanvasComment> Comments { get; set; } = new();
}

public readonly record struct CanvasPoint(double X, double Y);

public readonly record struct CanvasBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double MidX => X + Width / 2;
    public double MidY => Y + Height / 2;

    public bool Touches(CanvasBox other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
    public bool Holds(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
    public CanvasBox Grown(double by) => new(X - by, Y - by, Width + 2 * by, Height + 2 * by);

    public CanvasBox With(CanvasBox other)
    {
        var x = Math.Min(X, other.X);
        var y = Math.Min(Y, other.Y);
        return new(x, y, Math.Max(Right, other.Right) - x, Math.Max(Bottom, other.Bottom) - y);
    }
}

/// The part of a canvas the page shows: `Scale` screen pixels for one canvas unit, and the canvas
/// point at the page's top left corner.
public readonly record struct CanvasView(double Scale, double X, double Y)
{
    public const double Smallest = 0.02;
    public const double Largest = 4;
    /// One press of zoom in or out, and one notch of the wheel.
    public const double Step = 1.2;

    public CanvasPoint ToScreen(double x, double y) => new((x - X) * Scale, (y - Y) * Scale);
    public CanvasPoint ToCanvas(double screenX, double screenY) => new(X + screenX / Scale, Y + screenY / Scale);

    /// The canvas units a page of this size shows.
    public CanvasBox Shown(double width, double height) => new(X, Y, width / Scale, height / Scale);

    /// Dragged by this many screen pixels: the content follows the pointer.
    public CanvasView Moved(double dx, double dy) => this with { X = X - dx / Scale, Y = Y - dy / Scale };

    /// Zoomed by `factor` with the canvas point under a screen point staying under it.
    public CanvasView ZoomedAt(double screenX, double screenY, double factor)
    {
        var scale = Math.Clamp(Scale * factor, Smallest, Largest);
        var held = ToCanvas(screenX, screenY);
        return new(scale, held.X - screenX / scale, held.Y - screenY / scale);
    }

    /// The same scale with a box in the middle of a page of this size.
    public CanvasView CenteredOn(CanvasBox box, double width, double height) =>
        this with { X = box.MidX - width / Scale / 2, Y = box.MidY - height / Scale / 2 };

    /// The whole content in a page of this size, centered, never larger than life.
    public static CanvasView Fit(CanvasBox? content, double width, double height, double margin = 48)
    {
        if (content is not { } box || width <= 0 || height <= 0) return new(1, 0, 0);
        var roomX = Math.Max(width - 2 * margin, 1);
        var roomY = Math.Max(height - 2 * margin, 1);
        var scale = Math.Clamp(Math.Min(roomX / Math.Max(box.Width, 1), roomY / Math.Max(box.Height, 1)), Smallest, 1);
        return new(scale, box.MidX - width / scale / 2, box.MidY - height / scale / 2);
    }
}

/// How much of a node is worth drawing at a scale: all of it, its one line, or its box.
public enum CanvasDetail { Full, Titles, Boxes }

public static class CanvasPlan
{
    public static CanvasDetail Detail(double scale) => scale >= 0.45 ? CanvasDetail.Full : scale >= 0.18 ? CanvasDetail.Titles : CanvasDetail.Boxes;

    public static CanvasBox? Bounds(IEnumerable<CanvasNode> nodes)
    {
        CanvasBox? all = null;
        foreach (var node in nodes) all = all is { } so ? so.With(node.Box) : node.Box;
        return all;
    }

    /// The nodes that touch a box, in the order they are drawn.
    // ponytail: a scan of every node, 2,000 box tests a call; a grid of cells if canvases get far larger.
    public static List<CanvasNode> InView(IReadOnlyList<CanvasNode> nodes, CanvasBox box) =>
        nodes.Where(node => node.Box.Touches(box)).ToList();

    /// How deep a node sits in groups: 0 at the top.
    public static int Depth(CanvasNode node, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        var depth = 0;
        var at = node;
        while (at.Group.Length > 0 && byId.TryGetValue(at.Group, out var group) && depth < 64)
        {
            depth++;
            at = group;
        }
        return depth;
    }

    /// Back to front: groups first, the outer ones under the ones in them, then every other node
    /// in the document's order.
    public static List<CanvasNode> DrawOrder(IReadOnlyList<CanvasNode> nodes)
    {
        var byId = ById(nodes);
        var groups = nodes.Where(node => node.Kind == "group").OrderBy(node => Depth(node, byId));
        return groups.Concat(nodes.Where(node => node.Kind != "group")).ToList();
    }

    public static Dictionary<string, CanvasNode> ById(IReadOnlyList<CanvasNode> nodes)
    {
        var byId = new Dictionary<string, CanvasNode>(nodes.Count, StringComparer.Ordinal);
        foreach (var node in nodes) byId[node.Id] = node;
        return byId;
    }

    /// The node under a canvas point: the one drawn last there, a group only when nothing in it is.
    public static CanvasNode? Hit(IReadOnlyList<CanvasNode> nodes, double x, double y)
    {
        var order = DrawOrder(nodes);
        for (var index = order.Count - 1; index >= 0; index--)
        {
            if (Holds(order[index], x, y)) return order[index];
        }
        return null;
    }

    /// The node Tab goes to from the selected one (Shift+Tab is step -1), in the document's order;
    /// null past either end, where Tab leaves the canvas.
    public static CanvasNode? Next(IReadOnlyList<CanvasNode> nodes, string? selectedId, int step)
    {
        var at = -1;
        for (var index = 0; index < nodes.Count && at < 0; index++) if (nodes[index].Id == selectedId) at = index;
        var next = at < 0 ? (step > 0 ? 0 : nodes.Count - 1) : at + step;
        return next >= 0 && next < nodes.Count ? nodes[next] : null;
    }

    /// Whether a point is on the node's shape, not just in its box: an ellipse and a diamond leave their corners free.
    public static bool Holds(CanvasNode node, double x, double y)
    {
        var box = node.Box;
        if (!box.Holds(x, y) || box.Width <= 0 || box.Height <= 0) return false;
        var dx = (x - box.MidX) / (box.Width / 2);
        var dy = (y - box.MidY) / (box.Height / 2);
        return node.Shape switch
        {
            "ellipse" => dx * dx + dy * dy <= 1,
            "diamond" => Math.Abs(dx) + Math.Abs(dy) <= 1,
            _ => true,
        };
    }

    /// The middle of a side of a box. Every shape touches its box there.
    public static CanvasPoint Anchor(CanvasBox box, string side) => side switch
    {
        "top" => new(box.MidX, box.Y),
        "bottom" => new(box.MidX, box.Bottom),
        "left" => new(box.X, box.MidY),
        _ => new(box.Right, box.MidY),
    };

    /// The sides an arrow leaves and arrives at: the ones it names, else the pair that face each
    /// other along the longer way between the two boxes.
    public static (string From, string To) Sides(CanvasEdge edge, CanvasBox from, CanvasBox to)
    {
        var dx = to.MidX - from.MidX;
        var dy = to.MidY - from.MidY;
        // Boxes that overlap along one axis are joined along the other, whatever their centers say.
        var apartX = Math.Max(to.X - from.Right, from.X - to.Right);
        var apartY = Math.Max(to.Y - from.Bottom, from.Y - to.Bottom);
        var across = apartX >= 0 || apartY >= 0 ? apartX >= apartY : Math.Abs(dx) >= Math.Abs(dy);
        var (leave, arrive) = across
            ? (dx >= 0 ? ("right", "left") : ("left", "right"))
            : (dy >= 0 ? ("bottom", "top") : ("top", "bottom"));
        return (edge.FromSide.Length > 0 ? edge.FromSide : leave, edge.ToSide.Length > 0 ? edge.ToSide : arrive);
    }

    private static bool Sideways(string side) => side is "left" or "right";

    /// The points an arrow runs through, from its start to its end.
    public static List<CanvasPoint> Route(CanvasEdge edge, CanvasBox from, CanvasBox to)
    {
        var (leave, arrive) = Sides(edge, from, to);
        var a = Anchor(from, leave);
        var b = Anchor(to, arrive);
        if (edge.Line != "elbow") return new() { a, b };
        if (Sideways(leave) && Sideways(arrive))
        {
            if (a.Y == b.Y) return new() { a, b };
            var middle = (a.X + b.X) / 2;
            return new() { a, new(middle, a.Y), new(middle, b.Y), b };
        }
        if (!Sideways(leave) && !Sideways(arrive))
        {
            if (a.X == b.X) return new() { a, b };
            var middle = (a.Y + b.Y) / 2;
            return new() { a, new(a.X, middle), new(b.X, middle), b };
        }
        // One turn: along the leaving side's axis first.
        return Sideways(leave) ? new() { a, new(b.X, a.Y), b } : new() { a, new(a.X, b.Y), b };
    }

    /// The three corners of the head of an arrow that ends at `tip` coming from `before`.
    public static CanvasPoint[] Head(CanvasPoint before, CanvasPoint tip, double size = 10)
    {
        var dx = tip.X - before.X;
        var dy = tip.Y - before.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001) return new[] { tip, tip, tip };
        dx /= length;
        dy /= length;
        var backX = tip.X - dx * size;
        var backY = tip.Y - dy * size;
        var half = size * 0.45;
        return new[] { tip, new CanvasPoint(backX - dy * half, backY + dx * half), new CanvasPoint(backX + dy * half, backY - dx * half) };
    }

    /// The point half way along a route: where the arrow's label sits.
    public static CanvasPoint Middle(IReadOnlyList<CanvasPoint> route)
    {
        double total = 0;
        for (var index = 1; index < route.Count; index++) total += Length(route[index - 1], route[index]);
        var left = total / 2;
        for (var index = 1; index < route.Count; index++)
        {
            var part = Length(route[index - 1], route[index]);
            if (part >= left && part > 0)
            {
                var t = left / part;
                return new(route[index - 1].X + (route[index].X - route[index - 1].X) * t, route[index - 1].Y + (route[index].Y - route[index - 1].Y) * t);
            }
            left -= part;
        }
        return route.Count > 0 ? route[0] : default;
    }

    private static double Length(CanvasPoint a, CanvasPoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    /// The box an arrow's route lies in, for telling whether it is in view.
    public static CanvasBox Around(IReadOnlyList<CanvasPoint> route)
    {
        var box = new CanvasBox(route[0].X, route[0].Y, 0, 0);
        foreach (var point in route) box = box.With(new CanvasBox(point.X, point.Y, 0, 0));
        return box.Grown(12);
    }

    /// Where a comment's marker sits: the top right corner of its node, the middle of its arrow, or
    /// its spot. Null for a comment on the whole canvas and for one whose node or arrow is gone:
    /// those are in the list only.
    public static CanvasPoint? Marker(CanvasComment comment, CanvasBoard board, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        if (comment.On.Length == 0) return comment is { X: { } x, Y: { } y } ? new CanvasPoint(x, y) : null;
        if (byId.TryGetValue(comment.On, out var node)) return new CanvasPoint(node.Box.Right, node.Y);
        if (board.Edges.FirstOrDefault(edge => edge.Id == comment.On) is { } arrow
            && byId.TryGetValue(arrow.From, out var from) && byId.TryGetValue(arrow.To, out var to))
            return Middle(Route(arrow, from.Box, to.Box));
        return null;
    }

    /// What a comment is on, in words.
    public static string About(CanvasComment comment, CanvasBoard board, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        if (comment.On.Length == 0) return comment.X is not null && comment.Y is not null ? "On a spot" : "On the whole canvas";
        if (byId.TryGetValue(comment.On, out var node)) return $"On {node.Spoken}";
        if (board.Edges.FirstOrDefault(edge => edge.Id == comment.On) is { } arrow)
        {
            string End(string id) => byId.TryGetValue(id, out var end) && end.Says.Trim().Length > 0 ? end.Says.Trim() : id;
            return $"On the arrow from {End(arrow.From)} to {End(arrow.To)}";
        }
        return "On something removed since";
    }

    /// A table node's rows: the cells of each and whether it is a key row.
    public static List<(IReadOnlyList<string> Cells, bool Key)> Rows(CanvasNode node)
    {
        var rows = new List<(IReadOnlyList<string>, bool)>();
        foreach (var row in node.Rows ?? new())
        {
            var isKey = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.True;
            var cells = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("cells", out var inner) ? inner : row;
            if (cells.ValueKind != JsonValueKind.Array) continue;
            rows.Add((cells.EnumerateArray().Select(cell => cell.ValueKind == JsonValueKind.String ? cell.GetString() ?? "" : cell.ToString()).ToList(), isKey));
        }
        return rows;
    }

    /// Whether two reads of a node draw the same: the page builds again only the nodes that don't.
    public static bool Same(CanvasNode a, CanvasNode b) =>
        a with { Rows = null } == b with { Rows = null } && RowsText(a) == RowsText(b);

    private static string RowsText(CanvasNode node) => node.Rows is { Count: > 0 } rows ? JsonSerializer.Serialize(rows) : "";

    /// A text node's lines as the page shows them: a line that starts with `#` is a heading, shown without its marks.
    // ponytail: headings only; the Markdown styler when text nodes get the editor (step 4).
    public static List<(string Text, bool Heading)> Lines(string text) =>
        text.Replace("\r", "").Split('\n').Select(line =>
        {
            var marks = line.TakeWhile(letter => letter == '#').Count();
            var heading = marks is > 0 and <= 6 && line.Length > marks && line[marks] == ' ';
            return (heading ? line[(marks + 1)..].Trim() : line, heading);
        }).ToList();

    /// "3 nodes, 2 arrows" for a card.
    public static string Counts(CanvasInfo canvas) =>
        $"{canvas.Nodes} {(canvas.Nodes == 1 ? "node" : "nodes")}, {canvas.Edges} {(canvas.Edges == 1 ? "arrow" : "arrows")}";
}

/// What the Canvas tab and the sidebar read. Lists and counts read no document; the open canvas's
/// document is read once, and again only after the store changed.
public sealed class CanvasModel
{
    private readonly AppModel model;
    private Dictionary<string, CanvasCounts>? counts;
    private (string ProjectId, List<CanvasInfo> List)? listed;
    private CanvasBoard? board;
    private bool stale;
    private (string CanvasId, List<CanvasComment> List)? comments;

    /// How many documents were read: a list or a count reads none.
    public int DocumentReads { get; private set; }

    /// The open canvas's selection, edits, and Undo.
    public CanvasEditor Editor { get; }

    public CanvasModel(AppModel model)
    {
        this.model = model;
        Editor = new CanvasEditor(model);
        model.Reloaded += () =>
        {
            counts = null;
            listed = null;
            comments = null;
            stale = true;
        };
        // Another project has other canvases: its tab opens on the list.
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(AppModel.Destination)) model.OpenCanvasId = null;
        };
    }

    public CanvasCounts Counts(string projectId)
    {
        counts ??= Read(() => model.Store.Canvas<Dictionary<string, CanvasCounts>>("canvas_counts")) ?? new();
        return counts.TryGetValue(projectId, out var found) ? found : new CanvasCounts();
    }

    /// The project's canvases in the order they were made, so a card keeps its place.
    public IReadOnlyList<CanvasInfo> List(Project project)
    {
        if (listed is { } kept && kept.ProjectId == project.Id) return kept.List;
        var list = Read(() => model.Store.Canvas<List<CanvasInfo>>("list_canvases", new { project = project.Id })) ?? new();
        listed = (project.Id, list);
        return list;
    }

    /// The canvas the tab shows, or null for the list. One that is gone (deleted or archived by an
    /// agent) sends the tab back to the list.
    public CanvasBoard? Open
    {
        get
        {
            if (model.OpenCanvasId is not { } id) return board = null;
            if (board is not null && board.Id == id && !stale) return board;
            stale = false;
            DocumentReads++;
            board = Read(() => model.Store.Canvas<CanvasBoard>("get_canvas", new { canvas = id }));
            if (board is null || board.Archived) model.OpenCanvasId = null;
            return board is { Archived: false } ? board : board = null;
        }
    }

    /// The open canvas's comments, open and resolved, oldest first: one read, kept until the store changes.
    public IReadOnlyList<CanvasComment> Comments
    {
        get
        {
            if (model.OpenCanvasId is not { } id) return Array.Empty<CanvasComment>();
            if (comments is { } kept && kept.CanvasId == id) return kept.List;
            var list = Read(() => model.Store.Canvas<CanvasCommentList>("list_canvas_comments", new { canvas = id, resolved = true }))?.Comments ?? new();
            comments = (id, list);
            return list;
        }
    }

    /// Adds a comment to the open canvas: on a node or an arrow, on a spot, or on the canvas as a whole.
    public bool AddComment(string text, string on = "", CanvasPoint? spot = null)
    {
        if (model.OpenCanvasId is not { } id || text.Trim().Length == 0) return false;
        object args = spot is { } at ? new { canvas = id, text, x = at.X, y = at.Y }
            : on.Length > 0 ? new { canvas = id, text, on }
            : new { canvas = id, text };
        return Write(() => model.Store.Canvas<CanvasComment>("add_canvas_comment", args));
    }

    public bool Resolve(long comment, bool reopen = false) =>
        model.OpenCanvasId is { } id && Write(() => model.Store.Canvas<CanvasComment>("resolve_canvas_comment", new { canvas = id, comment, reopen }));

    /// A new, empty canvas in a project, opened at once. A name is found that the list doesn't have.
    public CanvasInfo? Create(Project project, string name = "Untitled canvas")
    {
        var taken = List(project).Select(canvas => canvas.Name).ToHashSet();
        var free = Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? name : $"{name} {number}").First(candidate => !taken.Contains(candidate));
        CanvasInfo? made = null;
        if (!Write(() => made = model.Store.Canvas<CanvasInfo>("create_canvas", new { project = project.Id, name = free }))) return null;
        Show(made! with { ProjectId = project.Id });
        return made;
    }

    public bool Rename(string canvas, string name) =>
        name.Trim().Length > 0 && Write(() => model.Store.Canvas<CanvasInfo>("update_canvas", new { canvas, name = name.Trim() }));

    public bool Duplicate(string canvas) => Write(() => model.Store.Canvas<CanvasInfo>("duplicate_canvas", new { canvas }));

    /// Archived, a canvas leaves the list and keeps everything; `Archived` lists those of a project.
    public bool Archive(string canvas, bool archived = true) =>
        Write(() => model.Store.Canvas<CanvasInfo>(archived ? "archive_canvas" : "restore_canvas", new { canvas }));

    public List<CanvasInfo> Archived(Project project) =>
        Read(() => model.Store.Canvas<List<CanvasInfo>>("list_canvases", new { project = project.Id, archived = true })) ?? new();

    /// Deletes a canvas for good, with its comments and History.
    public bool Delete(string canvas) => Write(() => model.Store.Canvas<Dictionary<string, string>>("delete_canvas", new { canvas }));

    // The app's own write: a refusal is shown, and the lists and counts are read again.
    private bool Write<T>(Func<T> write) where T : class
    {
        if (model.Attempt(write) is null) return false;
        model.ReloadTasks();
        return true;
    }

    public List<CanvasInfo> Search(string query, int limit = 8) =>
        query.Trim().Length == 0 ? new() : Read(() => model.Store.Canvas<List<CanvasInfo>>("search_canvases", new { query, limit = limit.ToString() })) ?? new();

    /// Opens a canvas found by a search, in its own project.
    public void Show(CanvasInfo canvas)
    {
        if (canvas.ProjectId.Length > 0) model.Destination = Destination.Project(canvas.ProjectId);
        model.ProjectTab = ProjectTab.Canvas;
        model.OpenCanvasId = canvas.Id;
    }

    // A read that fails (a canvas that is gone) is an empty answer, not an error dialog.
    private static T? Read<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (CoreException) { return null; }
    }
}
