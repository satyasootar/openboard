using System.Text.Json;

namespace OpenBoard.Core;

// Editing a canvas in the app (OB-44, step 4). Every edit is one `update_canvas` call with
// operations by id, the same call an agent makes, so an edit here and an agent's edit of another
// node are both kept. The inverse of each edit is kept for Undo. Geometry a control would
// otherwise decide (what a press lands on, what a drag selects, where aligned nodes go) is in
// `CanvasEdits`, without a control.

/// Where a press on a selected node lands.
public enum CanvasGrip { None, Body, Corner, Edge }

public static class CanvasEdits
{
    public const double MinWidth = 40;
    public const double MinHeight = 24;

    /// The ids given and every node inside one of them, however deep: what moves with a group.
    public static HashSet<string> WithInside(IReadOnlyList<CanvasNode> nodes, IEnumerable<string> ids)
    {
        var all = new HashSet<string>(ids);
        // A node's group is before it in no particular order, so go around until nothing is added.
        for (var added = true; added;)
        {
            added = false;
            foreach (var node in nodes)
            {
                if (node.Group.Length > 0 && all.Contains(node.Group) && all.Add(node.Id)) added = true;
            }
        }
        return all;
    }

    /// The side of a box a point is on when it is within `band` of the border, or null: a drag
    /// from there draws an arrow, a drag from further in moves the node.
    public static string? Border(CanvasBox box, double x, double y, double band)
    {
        if (!box.Grown(band).Holds(x, y)) return null;
        var sides = new (string Side, double Away)[]
        {
            ("left", Math.Abs(x - box.X)), ("right", Math.Abs(x - box.Right)),
            ("top", Math.Abs(y - box.Y)), ("bottom", Math.Abs(y - box.Bottom)),
        };
        var nearest = sides.MinBy(side => side.Away);
        return nearest.Away <= band ? nearest.Side : null;
    }

    /// Whether a point is on the resize corner of a box: its bottom right, within `reach`.
    public static bool Corner(CanvasBox box, double x, double y, double reach) =>
        Math.Abs(x - box.Right) <= reach && Math.Abs(y - box.Bottom) <= reach;

    /// What a press at a point of a selected node starts. The corner wins over the edge it is on.
    public static (CanvasGrip Grip, string Side) Grip(CanvasBox box, double x, double y, double reach)
    {
        if (Corner(box, x, y, reach)) return (CanvasGrip.Corner, "");
        if (Border(box, x, y, reach) is { } side) return (CanvasGrip.Edge, side);
        return box.Holds(x, y) ? (CanvasGrip.Body, "") : (CanvasGrip.None, "");
    }

    /// A box with its bottom right corner dragged to a point; never smaller than a node can be.
    public static CanvasBox Resized(CanvasBox box, double x, double y) =>
        box with { Width = Math.Max(MinWidth, Math.Round(x - box.X)), Height = Math.Max(MinHeight, Math.Round(y - box.Y)) };

    /// The nodes a dragged box selects: those it touches, and a group only when it is wholly inside.
    public static List<string> Marquee(IReadOnlyList<CanvasNode> nodes, CanvasBox box) =>
        nodes.Where(node => node.Kind == "group"
                ? node.X >= box.X && node.Y >= box.Y && node.Box.Right <= box.Right && node.Box.Bottom <= box.Bottom
                : node.Box.Touches(box))
            .Select(node => node.Id).ToList();

    public static readonly string[] Alignments = { "left", "center", "right", "top", "middle", "bottom" };

    /// Where each node goes when they are aligned: on the outermost edge of them all, or on the
    /// middle of their bounds. Only the nodes that move are in the answer.
    public static Dictionary<string, CanvasPoint> Align(IReadOnlyList<CanvasNode> nodes, string how)
    {
        var moved = new Dictionary<string, CanvasPoint>();
        if (CanvasPlan.Bounds(nodes) is not { } all) return moved;
        foreach (var node in nodes)
        {
            var to = how switch
            {
                "left" => new CanvasPoint(all.X, node.Y),
                "right" => new CanvasPoint(all.Right - node.Width, node.Y),
                "center" => new CanvasPoint(Math.Round(all.MidX - node.Width / 2), node.Y),
                "top" => new CanvasPoint(node.X, all.Y),
                "bottom" => new CanvasPoint(node.X, all.Bottom - node.Height),
                "middle" => new CanvasPoint(node.X, Math.Round(all.MidY - node.Height / 2)),
                _ => new CanvasPoint(node.X, node.Y),
            };
            if (to.X != node.X || to.Y != node.Y) moved[node.Id] = to;
        }
        return moved;
    }

    /// The arrow a point is on, within `reach` of its line, or null. The last drawn wins.
    public static CanvasEdge? EdgeAt(CanvasBoard board, IReadOnlyDictionary<string, CanvasNode> byId, double x, double y, double reach)
    {
        CanvasEdge? found = null;
        foreach (var edge in board.Edges)
        {
            if (!byId.TryGetValue(edge.From, out var from) || !byId.TryGetValue(edge.To, out var to)) continue;
            var route = CanvasPlan.Route(edge, from.Box, to.Box);
            for (var index = 1; index < route.Count; index++)
            {
                if (Away(route[index - 1], route[index], x, y) <= reach) found = edge;
            }
        }
        return found;
    }

    // How far a point is from a line between two points.
    private static double Away(CanvasPoint a, CanvasPoint b, double x, double y)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = dx * dx + dy * dy;
        var along = length == 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / length, 0, 1);
        return Math.Sqrt(Math.Pow(x - (a.X + along * dx), 2) + Math.Pow(y - (a.Y + along * dy), 2));
    }

    /// A node's words as one text to edit: a shape's or a text's text, a group's or an image's
    /// label, and a table as its name on the first line and a row a line after it, cells parted
    /// by " | ", a key row starting with "* ". A work item node has none: it shows the item.
    public static string? Text(CanvasNode node) => node.Kind switch
    {
        "text" or "shape" => node.Text,
        "group" or "image" => node.Label,
        "table" => string.Join("\n", new[] { node.Label }.Concat(
            CanvasPlan.Rows(node).Select(row => (row.Key ? "* " : "") + string.Join(" | ", row.Cells)))),
        _ => null,
    };

    /// The fields an edited text sets on its node, for `update_nodes`; null when the node has no
    /// text to edit, or when nothing changed (unless `same` asks for the fields anyway).
    public static Dictionary<string, object?>? TextFields(CanvasNode node, string text, bool same = false)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (Text(node) is not { } before || (before == text && !same)) return null;
        var fields = new Dictionary<string, object?> { ["id"] = node.Id };
        if (node.Kind is "text" or "shape") fields["text"] = text;
        else if (node.Kind is "group" or "image") fields["label"] = text;
        else
        {
            var lines = text.Split('\n');
            fields["label"] = lines[0].Trim();
            fields["rows"] = lines.Skip(1).Where(line => line.Trim().Length > 0).Select(line =>
            {
                var key = line.TrimStart().StartsWith("* ", StringComparison.Ordinal);
                var cells = (key ? line.TrimStart()[2..] : line).Split('|').Select(cell => cell.Trim()).ToArray();
                return key ? new Dictionary<string, object?> { ["cells"] = cells, ["key"] = true } : (object)cells;
            }).ToList();
        }
        return fields;
    }

    /// A node as `add_nodes` takes it, to put a removed node back as it was.
    public static Dictionary<string, object?> Fields(CanvasNode node)
    {
        var fields = new Dictionary<string, object?>
        {
            ["id"] = node.Id, ["type"] = node.Kind,
            ["x"] = Whole(node.X), ["y"] = Whole(node.Y), ["width"] = Whole(node.Width), ["height"] = Whole(node.Height),
        };
        void Add(string key, string value) { if (value.Length > 0) fields[key] = value; }
        Add("text", node.Text);
        Add("label", node.Label);
        Add("color", node.Color);
        Add("shape", node.Shape);
        Add("image", node.Image);
        Add("task", node.Task);
        Add("group", node.Group);
        if (node.Rows is { Count: > 0 } rows) fields["rows"] = rows;
        return fields;
    }

    /// An arrow as `add_edges` takes it.
    public static Dictionary<string, object?> Fields(CanvasEdge edge)
    {
        var fields = new Dictionary<string, object?> { ["id"] = edge.Id, ["fromNode"] = edge.From, ["toNode"] = edge.To };
        void Add(string key, string value) { if (value.Length > 0) fields[key] = value; }
        Add("fromSide", edge.FromSide);
        Add("toSide", edge.ToSide);
        Add("fromEnd", edge.FromEnd);
        Add("toEnd", edge.ToEnd);
        Add("label", edge.Label);
        Add("color", edge.Color);
        Add("line", edge.Line);
        return fields;
    }

    /// The core keeps places and sizes as whole numbers.
    public static long Whole(double value) => (long)Math.Round(value);
}

/// What `update_canvas` answers with, as far as an edit reads it.
public sealed record CanvasWritten
{
    public List<string> AddedNodes { get; set; } = new();
    public List<string> AddedEdges { get; set; } = new();
}

/// The open canvas's selection, its edits, and Undo. `model.Canvases.Editor`.
public sealed class CanvasEditor
{
    private readonly AppModel model;
    private readonly List<Step> done = new();
    private readonly List<Step> undone = new();
    private string? canvasId;

    /// One edit: the call that takes it back and the call that makes it again.
    private sealed record Step(string Name, Dictionary<string, object?> Undo, Dictionary<string, object?> Redo);

    public CanvasEditor(AppModel model) => this.model = model;

    /// The selected nodes' ids.
    public HashSet<string> Selection { get; } = new();
    /// The selected arrow's id: an arrow is selected alone.
    public string? SelectedEdge { get; set; }

    public string? UndoName => Fresh() && done.Count > 0 ? done[^1].Name : null;
    public string? RedoName => Fresh() && undone.Count > 0 ? undone[^1].Name : null;

    private CanvasBoard? Board => model.Canvases.Open;

    /// Undo belongs to one canvas: opening another starts over, with nothing selected.
    private bool Fresh()
    {
        if (canvasId == model.OpenCanvasId) return true;
        canvasId = model.OpenCanvasId;
        done.Clear();
        undone.Clear();
        Selection.Clear();
        SelectedEdge = null;
        return true;
    }

    public void Select(IEnumerable<string> ids)
    {
        Fresh();
        Selection.Clear();
        SelectedEdge = null;
        foreach (var id in ids) Selection.Add(id);
    }

    /// The selected nodes as the canvas has them now: an agent may have removed one since.
    public List<CanvasNode> Selected()
    {
        Fresh();
        return Board?.Nodes.Where(node => Selection.Contains(node.Id)).ToList() ?? new();
    }

    private static Dictionary<string, object?> Call(params (string Key, object? Value)[] parts) =>
        parts.ToDictionary(part => part.Key, part => part.Value);

    // Sends one call for the open canvas. A refusal is shown by the model and nothing changes.
    private CanvasWritten? Send(Dictionary<string, object?> call)
    {
        if (model.OpenCanvasId is not { } id) return null;
        var args = new Dictionary<string, object?>(call) { ["canvas"] = id };
        var written = model.Attempt(() => model.Store.Canvas<CanvasWritten>("update_canvas", args));
        if (written is not null) model.ReloadTasks();
        return written;
    }

    private CanvasWritten? Do(string name, Dictionary<string, object?> redo, Func<CanvasWritten, Dictionary<string, object?>> undo)
    {
        Fresh();
        if (Send(redo) is not { } written) return null;
        done.Add(new Step(name, undo(written), redo));
        if (done.Count > 100) done.RemoveAt(0);
        undone.Clear();
        return written;
    }

    public bool Undo()
    {
        if (UndoName is null) return false;
        var step = done[^1];
        done.RemoveAt(done.Count - 1);
        // A step that is refused (an agent removed its node since) is dropped, not tried again.
        if (Send(step.Undo) is null) return false;
        undone.Add(step);
        Keep();
        return true;
    }

    public bool Redo()
    {
        if (RedoName is null) return false;
        var step = undone[^1];
        undone.RemoveAt(undone.Count - 1);
        if (Send(step.Redo) is null) return false;
        done.Add(step);
        Keep();
        return true;
    }

    // After a change, the selection is what of it is still there.
    private void Keep()
    {
        var there = Board?.Nodes.Select(node => node.Id).ToHashSet() ?? new();
        Selection.IntersectWith(there);
        if (SelectedEdge is { } edge && Board?.Edges.Any(e => e.Id == edge) != true) SelectedEdge = null;
    }

    /// Adds nodes and selects them. They are given as `add_nodes` takes them, without ids.
    public List<string> Add(string name, params Dictionary<string, object?>[] nodes)
    {
        var written = Do(name, Call(("add_nodes", nodes)), made => Call(("remove_nodes", made.AddedNodes)));
        if (written is null) return new();
        // To make it again, add the nodes as the core saved them: with their ids, sizes, and picture.
        var added = Board?.Nodes.Where(node => written.AddedNodes.Contains(node.Id)).Select(CanvasEdits.Fields).ToList();
        if (added is { Count: > 0 }) done[^1] = done[^1] with { Redo = Call(("add_nodes", added)) };
        Select(written.AddedNodes);
        return written.AddedNodes;
    }

    /// A new node of a kind with its top left at a point, with words to start from.
    public string? AddAt(string kind, double x, double y, string shape = "")
    {
        var node = new Dictionary<string, object?> { ["type"] = kind, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y) };
        switch (kind)
        {
            case "shape":
                node["text"] = "";
                node["width"] = 160L;
                node["height"] = shape == "diamond" ? 96L : 64L;
                if (shape.Length > 0) node["shape"] = shape;
                break;
            case "text":
                node["text"] = "Text";
                break;
            case "table":
                node["label"] = "table";
                node["rows"] = new object[] { new Dictionary<string, object?> { ["cells"] = new[] { "id", "uuid" }, ["key"] = true } };
                break;
            case "group":
                node["label"] = "Group";
                node["width"] = 360L;
                node["height"] = 240L;
                break;
        }
        return Add($"Add {kind}", node).FirstOrDefault();
    }

    /// A picture from a file, as an image node.
    public string? AddImage(string file, double x, double y) =>
        Add("Add image", new Dictionary<string, object?> { ["type"] = "image", ["file"] = file, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y) }).FirstOrDefault();

    /// Whether text is Mermaid the core takes in (a flowchart or an erDiagram): the core's answer.
    public bool IsMermaid(string text) => model.Attempt(() => model.Store.Canvas<bool>("is_mermaid", new { text }));

    /// Mermaid text as nodes and arrows, placed by the core inside one group, which is selected.
    public bool AddMermaid(string text)
    {
        var written = Do("Paste diagram", Call(("mermaid", text)), made => Call(("remove_nodes", made.AddedNodes)));
        if (written is null) return false;
        Select(written.AddedNodes.Take(1));
        return true;
    }

    /// Moves nodes to new places. The core folds moves of the same nodes within a minute into one History entry.
    public bool Move(IReadOnlyDictionary<string, CanvasPoint> to, string name = "Move")
    {
        if (Board is not { } board) return false;
        var byId = CanvasPlan.ById(board.Nodes);
        var moved = to.Where(move => byId.TryGetValue(move.Key, out var node) && (CanvasEdits.Whole(move.Value.X) != CanvasEdits.Whole(node.X) || CanvasEdits.Whole(move.Value.Y) != CanvasEdits.Whole(node.Y))).ToList();
        if (moved.Count == 0) return false;
        Dictionary<string, object?> Place(string id, double x, double y) => new() { ["id"] = id, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y) };
        var back = moved.Select(move => Place(move.Key, byId[move.Key].X, byId[move.Key].Y)).ToList();
        return Do(name, Call(("update_nodes", moved.Select(move => Place(move.Key, move.Value.X, move.Value.Y)).ToList())), _ => Call(("update_nodes", back))) is not null;
    }

    /// Moves the selection, and what is inside its groups, by a step.
    public bool Nudge(double dx, double dy)
    {
        if (Board is not { } board) return false;
        var ids = CanvasEdits.WithInside(board.Nodes, Selection);
        return Move(board.Nodes.Where(node => ids.Contains(node.Id)).ToDictionary(node => node.Id, node => new CanvasPoint(node.X + dx, node.Y + dy)), "Move");
    }

    public bool Align(string how) => Move(CanvasEdits.Align(Selected(), how), "Align");

    public bool Resize(string id, CanvasBox box)
    {
        if (Board?.Nodes.FirstOrDefault(node => node.Id == id) is not { } node) return false;
        Dictionary<string, object?> Size(CanvasBox to) => new() { ["id"] = id, ["width"] = CanvasEdits.Whole(to.Width), ["height"] = CanvasEdits.Whole(to.Height) };
        if (CanvasEdits.Whole(box.Width) == CanvasEdits.Whole(node.Width) && CanvasEdits.Whole(box.Height) == CanvasEdits.Whole(node.Height)) return false;
        return Do("Resize", Call(("update_nodes", new[] { Size(box) })), _ => Call(("update_nodes", new[] { Size(node.Box) }))) is not null;
    }

    /// Sets a node's words from its edited text (see `CanvasEdits.Text`).
    public bool SetText(string id, string text)
    {
        if (Board?.Nodes.FirstOrDefault(node => node.Id == id) is not { } node) return false;
        if (CanvasEdits.TextFields(node, text) is not { } fields) return false;
        var back = CanvasEdits.TextFields(node, CanvasEdits.Text(node)!, same: true)!;
        return Do("Edit text", Call(("update_nodes", new[] { fields })), _ => Call(("update_nodes", new[] { back }))) is not null;
    }

    /// Sets the color of the selected nodes, or of the selected arrow; "" is none.
    public bool SetColor(string color)
    {
        if (SelectedEdge is { } edgeId && Board?.Edges.FirstOrDefault(edge => edge.Id == edgeId) is { } arrow)
        {
            if (arrow.Color == color) return false;
            Dictionary<string, object?> Of(string value) => new() { ["id"] = edgeId, ["color"] = value };
            return Do("Color", Call(("update_edges", new[] { Of(color) })), _ => Call(("update_edges", new[] { Of(arrow.Color) }))) is not null;
        }
        return Set("color", color, node => node.Color, _ => true);
    }

    /// Sets the shape of the selected shape nodes.
    public bool SetShape(string shape) => Set("shape", shape, node => node.Shape.Length > 0 ? node.Shape : "rectangle", node => node.Kind == "shape");

    private bool Set(string field, string value, Func<CanvasNode, string> now, Func<CanvasNode, bool> takes)
    {
        var nodes = Selected().Where(node => takes(node) && now(node) != value).ToList();
        if (nodes.Count == 0) return false;
        Dictionary<string, object?> Of(CanvasNode node, string to) => new() { ["id"] = node.Id, [field] = to };
        var back = nodes.Select(node => Of(node, now(node))).ToList();
        return Do(field == "color" ? "Color" : "Shape", Call(("update_nodes", nodes.Select(node => Of(node, value)).ToList())), _ => Call(("update_nodes", back))) is not null;
    }

    /// Draws an arrow between two nodes and selects it.
    public string? Connect(string from, string to, string fromSide = "")
    {
        if (from == to) return null;
        var arrow = new Dictionary<string, object?> { ["fromNode"] = from, ["toNode"] = to };
        if (fromSide.Length > 0) arrow["fromSide"] = fromSide;
        var written = Do("Add arrow", Call(("add_edges", new[] { arrow })), made => Call(("remove_edges", made.AddedEdges)));
        if (written?.AddedEdges.FirstOrDefault() is not { } id) return null;
        // Made again after an Undo, it keeps its id.
        arrow["id"] = id;
        Selection.Clear();
        SelectedEdge = id;
        return id;
    }

    /// Sets the selected arrow's label.
    public bool SetEdgeLabel(string label)
    {
        if (SelectedEdge is not { } id || Board?.Edges.FirstOrDefault(edge => edge.Id == id) is not { } arrow || arrow.Label == label.Trim()) return false;
        Dictionary<string, object?> Of(string value) => new() { ["id"] = id, ["label"] = value };
        return Do("Edit label", Call(("update_edges", new[] { Of(label.Trim()) })), _ => Call(("update_edges", new[] { Of(arrow.Label) }))) is not null;
    }

    /// Removes the selected nodes with their arrows, or the selected arrow. Undo puts back the
    /// nodes, their arrows, and the group of what was in a removed group.
    public bool Delete()
    {
        if (Board is not { } board) return false;
        Fresh();
        if (SelectedEdge is { } edgeId)
        {
            if (board.Edges.FirstOrDefault(edge => edge.Id == edgeId) is not { } arrow) return false;
            SelectedEdge = null;
            return Do("Delete arrow", Call(("remove_edges", new[] { edgeId })), _ => Call(("add_edges", new[] { CanvasEdits.Fields(arrow) }))) is not null;
        }
        var nodes = Selected();
        if (nodes.Count == 0) return false;
        var ids = nodes.Select(node => node.Id).ToHashSet();
        var arrows = board.Edges.Where(edge => ids.Contains(edge.From) || ids.Contains(edge.To)).Select(CanvasEdits.Fields).ToList();
        var inside = board.Nodes.Where(node => ids.Contains(node.Group) && !ids.Contains(node.Id))
            .Select(node => new Dictionary<string, object?> { ["id"] = node.Id, ["group"] = node.Group }).ToList();
        var back = Call(("add_nodes", nodes.Select(CanvasEdits.Fields).ToList()), ("add_edges", arrows));
        if (inside.Count > 0) back["update_nodes"] = inside;
        var removed = Do(nodes.Count == 1 ? "Delete" : $"Delete {nodes.Count} nodes", Call(("remove_nodes", ids.ToList())), _ => back) is not null;
        if (removed) Selection.Clear();
        return removed;
    }

    /// Copies the selected nodes a step down and right, and selects the copies.
    // ponytail: a copy stays in its original's group and arrows are not copied; map ids when that is missed.
    public bool Duplicate()
    {
        var copies = Selected().Select(node =>
        {
            var fields = CanvasEdits.Fields(node with { X = node.X + 24, Y = node.Y + 24 });
            fields.Remove("id");
            return fields;
        }).ToArray();
        return copies.Length > 0 && Add("Duplicate", copies).Count > 0;
    }

    /// Puts a new group around the selected nodes.
    public bool Group()
    {
        if (Board is not { } board) return false;
        var nodes = Selected();
        if (nodes.Count == 0 || CanvasPlan.Bounds(nodes) is not { } around) return false;
        var taken = board.Nodes.Select(node => node.Id).Concat(board.Edges.Select(edge => edge.Id)).ToHashSet();
        var id = Enumerable.Range(1, int.MaxValue).Select(number => $"g{number}").First(name => !taken.Contains(name));
        var group = new Dictionary<string, object?>
        {
            ["id"] = id, ["type"] = "group", ["label"] = "Group",
            ["x"] = CanvasEdits.Whole(around.X - 24), ["y"] = CanvasEdits.Whole(around.Y - 48),
            ["width"] = CanvasEdits.Whole(around.Width + 48), ["height"] = CanvasEdits.Whole(around.Height + 72),
        };
        // The new group takes the place of the nodes in the group they shared, if they did.
        if (nodes.Select(node => node.Group).Distinct().ToList() is [{ Length: > 0 } shared]) group["group"] = shared;
        // Only the outermost of the selection join it: what is inside a selected group stays there.
        var ids = nodes.Select(node => node.Id).ToHashSet();
        var outer = nodes.Where(node => !ids.Contains(node.Group)).ToList();
        Dictionary<string, object?> In(CanvasNode node, string to) => new() { ["id"] = node.Id, ["group"] = to };
        var back = Call(("update_nodes", outer.Select(node => In(node, node.Group)).ToList()), ("remove_nodes", new[] { id }));
        if (Do("Group", Call(("add_nodes", new[] { group }), ("update_nodes", outer.Select(node => In(node, id)).ToList())), _ => back) is null) return false;
        Select(new[] { id });
        return true;
    }
}
