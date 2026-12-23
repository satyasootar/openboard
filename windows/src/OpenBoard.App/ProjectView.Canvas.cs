using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenBoard.App;

// The Canvas tab (OB-44): the project's canvases as cards, and one canvas drawn with pan and zoom.
// `CanvasPlan` and `CanvasView` in Core decide the geometry (what is in view, where an arrow runs,
// what is under the pointer, where a comment's marker sits); this file only draws. Nodes are
// read-only so far; comments are written here.
public sealed partial class ProjectView
{
    // The open canvas's page is kept between renders, so pan and zoom survive a reload, and a
    // reload builds again only the nodes that changed.
    private Grid? canvasRoot;
    /// What takes the keyboard for the canvas itself: the surface's host, beside the comments panel.
    private ContentControl canvasFocus = null!;
    private Grid canvasSurface = null!;
    private Canvas canvasWorld = null!;
    private Canvas canvasEdgeLayer = null!;
    private Border canvasSelection = null!;
    private readonly CompositeTransform canvasTransform = new();
    private CanvasView canvasView = new(1, 0, 0);
    private CanvasBoard? canvasBoard;
    private Dictionary<string, CanvasNode> canvasById = new();
    /// The nodes that have an element, with the read of the node it was built from.
    private readonly Dictionary<string, (CanvasNode Node, FrameworkElement Element)> canvasShown = new();
    /// The canvas units whose nodes have elements: a pan inside it moves one transform and builds nothing.
    private CanvasBox? canvasRealized;
    private CanvasDetail canvasDetail;
    private bool canvasDark;
    private bool canvasFitPending;
    private string? canvasSelectedId;
    private TextBlock? canvasZoomText;
    private (Point Start, CanvasView View, bool Moved)? canvasDrag;
    // Comments: markers on the canvas, and a panel beside it whose text box is kept, so a reload
    // while typing changes the list under it and not the box.
    private Canvas canvasMarkerLayer = null!;
    private Border canvasCommentsPanel = null!;
    private StackPanel canvasCommentsList = null!;
    private TextBox canvasCommentBox = null!;
    private TextBlock canvasCommentsTitle = null!;
    private TextBlock canvasCommentTarget = null!;
    private bool canvasCommentsShown;
    private bool canvasShowResolved;
    /// A spot picked with a right-click, for the next comment; null is the selected node, or the whole canvas.
    private CanvasPoint? canvasCommentSpot;

    private void RenderCanvas(Project project, bool keepScroll)
    {
        if (Model.Canvases.Open is not { } board)
        {
            canvasBoard = null;
            Show(CanvasList(project), keepScroll);
            return;
        }
        if (canvasRoot is null) CanvasSetup();
        if (!ReferenceEquals(content.Content, canvasRoot)) content.Content = canvasRoot;
        CanvasShow(board);
    }

    // MARK: The list

    private FrameworkElement CanvasList(Project project)
    {
        var canvases = Model.Canvases.List(project);
        if (canvases.Count == 0)
        {
            return Ui.Unavailable("\uF003", "No Canvases Yet",
                "A canvas is a board of boxes, tables, notes, and arrows: an ER diagram, a user flow, a sketch of the architecture. "
                + "An agent makes one with create_canvas, the command line with openboard canvas-add.").Margin(0, 80, 0, 0).Id("canvas-empty", "No canvases yet");
        }
        var cards = new List<FrameworkElement>();
        foreach (var canvas in canvases)
        {
            var open = Ui.Button("Open", () => Model.OpenCanvasId = canvas.Id);
            open.HorizontalAlignment = HorizontalAlignment.Stretch;
            open.Id($"canvas-open-{canvas.Id}", $"Open {canvas.Name}");
            var name = Ui.BodyStrong(canvas.Name);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var made = Ui.Row(6, AgentMarks.Mark(Model, canvas.CreatedBy, 14, quiet: true), Ui.Caption($"Changed {Day.Relative(canvas.UpdatedAt)}"));
            made.VerticalAlignment = VerticalAlignment.Center;
            var card = Ui.Card(Ui.Column(10,
                Ui.Columns("auto,*,auto", Icons.Of(LineIcon.Canvas, Ui.TextSecondary).Margin(0, 0, 8, 0), name, Ui.Caption(canvas.Id).Margin(8, 0, 0, 0)),
                Ui.Caption(CanvasPlan.Counts(canvas)),
                canvas.OpenComments > 0
                    ? Ui.Text($"{canvas.OpenComments} open {(canvas.OpenComments == 1 ? "comment" : "comments")}", 13, FontWeights.SemiBold, Ui.AccentText)
                        .Id($"canvas-card-comments-{canvas.Id}")
                    : null,
                made,
                open));
            card.Id($"canvas-card-{canvas.Id}", canvas.Name);
            card.Tip($"Made by {(canvas.CreatedBy.Length > 0 ? canvas.CreatedBy : "you")}, changed {Day.Timestamp(canvas.UpdatedAt)}");
            cards.Add(card);
        }
        return CardGrid(cards, 260).Id("canvas-page", "Project canvases");
    }

    // MARK: The header

    /// The open canvas's name after the tab's, as the last part of the breadcrumb.
    private void CanvasCrumbs(CrumbPanel crumbs)
    {
        if (Model.OpenCanvasId is null || canvasBoard is not { } board) return;
        crumbs.Children.Add(Ui.Icon("\uE76C", 10, Ui.TextTertiary).Margin(8, 0, 8, 0));
        var name = Ui.Text(board.Name, 14, FontWeights.SemiBold).Id("canvas-title");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.MaxLines = 1;
        name.MaxWidth = 280;
        crumbs.Children.Add(name);
    }

    private void CanvasActions(StackPanel actions, bool compact)
    {
        canvasZoomText = null;
        if (Model.OpenCanvasId is null) return;
        var back = compact
            ? Ui.IconButton("\uE72B", "All canvases", () => Model.OpenCanvasId = null, 14)
            : Ui.Button("All canvases", () => Model.OpenCanvasId = null, glyph: "\uE72B");
        actions.Children.Add(back.Id("canvas-back", "All canvases"));
        var waiting = canvasBoard?.OpenComments ?? 0;
        var comments = compact
            ? Ui.IconButton("\uE90A", "Comments", CanvasToggleComments, 14)
            : Ui.Button(waiting > 0 ? $"Comments ({waiting})" : "Comments", CanvasToggleComments, glyph: "\uE90A");
        actions.Children.Add(comments.Tip(waiting > 0 ? $"{waiting} open {(waiting == 1 ? "comment" : "comments")}" : "Comments on this canvas")
            .Id("canvas-comments-toggle", waiting > 0 ? $"Comments, {waiting} open" : "Comments"));
        actions.Children.Add(Ui.IconButton("\uE71F", "Zoom out (-)", () => CanvasZoom(1 / CanvasView.Step), 14).Id("canvas-zoom-out", "Zoom out"));
        canvasZoomText = Ui.Text(CanvasZoomLabel(), 12.5, FontWeights.SemiBold).Id("canvas-zoom-text");
        var level = Ui.Subtle(canvasZoomText, () => CanvasZoom(1 / canvasView.Scale));
        level.MinWidth = 52;
        actions.Children.Add(level.Tip("Show at 100 % (1)").Id("canvas-zoom-level", "Zoom level"));
        actions.Children.Add(Ui.IconButton("\uE8A3", "Zoom in (+)", () => CanvasZoom(CanvasView.Step), 14).Id("canvas-zoom-in", "Zoom in"));
        actions.Children.Add(Ui.Button("Fit", CanvasFit, glyph: "\uE9A6").Tip("Fit the whole canvas in the page (Home)").Id("canvas-fit", "Fit to screen"));
    }

    private string CanvasZoomLabel() => $"{Math.Round(canvasView.Scale * 100)} %";

    // MARK: One canvas

    private void CanvasSetup()
    {
        canvasEdgeLayer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(canvasEdgeLayer, 100);
        canvasSelection = new Border
        {
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        Canvas.SetZIndex(canvasSelection, 300);
        canvasMarkerLayer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(canvasMarkerLayer, 400);
        canvasWorld = new Canvas { RenderTransform = canvasTransform, IsHitTestVisible = false };
        canvasWorld.Children.Add(canvasEdgeLayer);
        canvasWorld.Children.Add(canvasSelection);
        canvasWorld.Children.Add(canvasMarkerLayer);
        // A background, or the pointer passes through where no node is.
        canvasSurface = new Grid { Background = Ui.Transparent };
        canvasSurface.Children.Add(canvasWorld);
        canvasSurface.Id("canvas-view", "Canvas");
        canvasSurface.SizeChanged += (_, e) =>
        {
            canvasSurface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            if (canvasBoard is null) return;
            if (canvasFitPending) CanvasFit();
            else CanvasApplyView();
        };
        canvasSurface.PointerPressed += CanvasPressed;
        canvasSurface.PointerMoved += CanvasMoved;
        canvasSurface.PointerReleased += CanvasReleased;
        canvasSurface.PointerCaptureLost += (_, _) => canvasDrag = null;
        canvasSurface.PointerWheelChanged += CanvasWheel;
        canvasSurface.DoubleTapped += (_, e) =>
        {
            var at = e.GetPosition(canvasSurface);
            if (CanvasNodeAt(at) is { Kind: "task", Missing: false } node && Model.Tasks.FirstOrDefault(task => task.Id == node.TaskId) is { } task)
                Model.Open(task);
        };
        // A right-click picks what the next comment is on: the node under it, or that spot.
        canvasSurface.RightTapped += (_, e) =>
        {
            var at = e.GetPosition(canvasSurface);
            if (CanvasNodeAt(at) is { } node)
            {
                canvasSelectedId = node.Id;
                canvasCommentSpot = null;
            }
            else
            {
                canvasSelectedId = null;
                var spot = canvasView.ToCanvas(at.X, at.Y);
                canvasCommentSpot = new CanvasPoint(Math.Round(spot.X), Math.Round(spot.Y));
            }
            CanvasShowSelection();
            if (!canvasCommentsShown) CanvasToggleComments();
            else CanvasRenderComments();
            canvasCommentBox.Focus(FocusState.Programmatic);
            e.Handled = true;
        };
        // The page itself takes the keyboard: arrows pan, plus and minus zoom, Home fits.
        canvasFocus = new ContentControl
        {
            Content = canvasSurface,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        canvasFocus.KeyDown += CanvasKey;

        canvasCommentsTitle = Ui.BodyStrong("Comments");
        canvasCommentTarget = Ui.Caption("");
        canvasCommentTarget.TextTrimming = TextTrimming.CharacterEllipsis;
        canvasCommentBox = new TextBox
        {
            PlaceholderText = "What should change?",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 140,
        }.Id("canvas-comment-input", "New comment");
        // Ctrl+Enter sends it; Enter alone is a new line.
        canvasCommentBox.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            CanvasAddComment();
            e.Handled = true;
        };
        var add = Ui.Button("Comment", CanvasAddComment, accent: true).Tip("Add the comment (Ctrl+Enter)").Id("canvas-comment-add", "Add comment");
        var resolved = new CheckBox { Content = "Show resolved", MinWidth = 0 }.Id("canvas-comments-resolved");
        resolved.Checked += (_, _) => { canvasShowResolved = true; CanvasRenderComments(); };
        resolved.Unchecked += (_, _) => { canvasShowResolved = false; CanvasRenderComments(); };
        canvasCommentsList = new StackPanel { Spacing = 8 };
        var list = Ui.Scroll(canvasCommentsList);
        list.Margin = new Thickness(0, 10, 0, 0);
        var panel = Ui.Rows("auto,auto,auto,auto,*",
            canvasCommentsTitle,
            canvasCommentTarget.Margin(0, 8, 0, 4),
            canvasCommentBox,
            Ui.Columns("*,auto", resolved, add).Margin(0, 8, 0, 0),
            list);
        canvasCommentsPanel = new Border
        {
            Width = 300,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(14, 12, 14, 12),
            Visibility = Visibility.Collapsed,
            Child = panel,
        }.Id("canvas-comments", "Comments");
        Cursors.Watch(canvasCommentsPanel);

        canvasRoot = new Grid();
        canvasRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        canvasRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        canvasRoot.Children.Add(canvasFocus);
        Grid.SetColumn(canvasCommentsPanel, 1);
        canvasRoot.Children.Add(canvasCommentsPanel);
    }

    private void CanvasShow(CanvasBoard board)
    {
        var other = canvasBoard?.Id != board.Id;
        var reread = !ReferenceEquals(canvasBoard, board);
        canvasBoard = board;
        if (reread) canvasById = CanvasPlan.ById(board.Nodes);
        if (other)
        {
            CanvasForget();
            canvasSelectedId = null;
            canvasCommentSpot = null;
            canvasCommentBox.Text = "";
            canvasFitPending = true;
        }
        if (canvasDark != Ui.IsDark)
        {
            // Every element holds the colors of the theme it was built in.
            canvasDark = Ui.IsDark;
            CanvasForget();
        }
        if (canvasFitPending) CanvasFit();
        else if (reread || canvasRealized is null) CanvasApplyView(again: true);
        CanvasRenderComments();
        // The header was drawn before the canvas was read: its name, zoom, and comments are known now.
        if (other && Model.SelectedProject is { } project) RenderHeader(project);
    }

    private void CanvasForget()
    {
        foreach (var shown in canvasShown.Values) canvasWorld.Children.Remove(shown.Element);
        canvasShown.Clear();
        canvasEdgeLayer.Children.Clear();
        canvasRealized = null;
    }

    private void CanvasFit()
    {
        if (canvasBoard is null || canvasSurface.ActualWidth <= 0 || canvasSurface.ActualHeight <= 0)
        {
            canvasFitPending = true;
            return;
        }
        canvasFitPending = false;
        canvasView = CanvasView.Fit(CanvasPlan.Bounds(canvasBoard.Nodes), canvasSurface.ActualWidth, canvasSurface.ActualHeight);
        CanvasApplyView();
    }

    private void CanvasZoom(double factor)
    {
        if (canvasBoard is null) return;
        canvasView = canvasView.ZoomedAt(canvasSurface.ActualWidth / 2, canvasSurface.ActualHeight / 2, factor);
        CanvasApplyView();
    }

    /// Moves the one transform every element is under, and builds elements only when the view has
    /// left the part that has them, shows another level of detail, or the canvas was read again.
    private void CanvasApplyView(bool again = false)
    {
        if (canvasBoard is null) return;
        canvasTransform.ScaleX = canvasTransform.ScaleY = canvasView.Scale;
        canvasTransform.TranslateX = -canvasView.X * canvasView.Scale;
        canvasTransform.TranslateY = -canvasView.Y * canvasView.Scale;
        if (canvasZoomText is not null) canvasZoomText.Text = CanvasZoomLabel();
        var width = canvasSurface.ActualWidth;
        var height = canvasSurface.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var shown = canvasView.Shown(width, height);
        var detail = CanvasPlan.Detail(canvasView.Scale);
        if (detail != canvasDetail)
        {
            canvasDetail = detail;
            CanvasForget();
        }
        if (!again && canvasRealized is { } has && has.X <= shown.X && has.Y <= shown.Y && has.Right >= shown.Right && has.Bottom >= shown.Bottom) return;
        // Half a page more on every side, so a short pan stays inside it.
        var box = shown.Grown(Math.Max(shown.Width, shown.Height) / 2);
        canvasRealized = box;
        CanvasRealize(canvasBoard, box);
    }

    private void CanvasRealize(CanvasBoard board, CanvasBox box)
    {
        var wanted = CanvasPlan.InView(board.Nodes, box);
        var keep = new HashSet<string>(wanted.Count, StringComparer.Ordinal);
        foreach (var node in wanted) keep.Add(node.Id);
        foreach (var (id, shown) in canvasShown.ToList())
        {
            if (keep.Contains(id) && canvasById.TryGetValue(id, out var now) && CanvasPlan.Same(shown.Node, now)) continue;
            canvasWorld.Children.Remove(shown.Element);
            canvasShown.Remove(id);
        }
        foreach (var node in wanted)
        {
            if (canvasShown.ContainsKey(node.Id)) continue;
            var element = CanvasNodeElement(node, board);
            Canvas.SetLeft(element, node.X);
            Canvas.SetTop(element, node.Y);
            // Groups lie under the arrows, the outer under the inner; every other node over them.
            Canvas.SetZIndex(element, node.Kind == "group" ? CanvasPlan.Depth(node, canvasById) : 200);
            canvasWorld.Children.Add(element);
            canvasShown[node.Id] = (node, element);
        }
        CanvasDrawEdges(board, box);
        CanvasShowSelection();
    }

    /// All arrows in view as two paths a color (the lines, the heads) and a label each: a few
    /// elements however many arrows there are. They are drawn again whenever nodes are.
    private void CanvasDrawEdges(CanvasBoard board, CanvasBox box)
    {
        canvasEdgeLayer.Children.Clear();
        var lines = new Dictionary<string, (PathGeometry Lines, PathGeometry Heads)>(StringComparer.Ordinal);
        foreach (var edge in board.Edges)
        {
            if (!canvasById.TryGetValue(edge.From, out var from) || !canvasById.TryGetValue(edge.To, out var to)) continue;
            var route = CanvasPlan.Route(edge, from.Box, to.Box);
            if (!CanvasPlan.Around(route).Touches(box)) continue;
            if (!lines.TryGetValue(edge.Color, out var paths))
            {
                paths = (new PathGeometry(), new PathGeometry());
                lines[edge.Color] = paths;
            }
            var line = new PathFigure { StartPoint = new Point(route[0].X, route[0].Y), IsClosed = false, IsFilled = false };
            for (var index = 1; index < route.Count; index++) line.Segments.Add(new LineSegment { Point = new Point(route[index].X, route[index].Y) });
            paths.Lines.Figures.Add(line);
            if (canvasDetail != CanvasDetail.Boxes)
            {
                if (edge.ToEnd != "none") paths.Heads.Figures.Add(CanvasHead(route[^2], route[^1]));
                if (edge.FromEnd == "arrow") paths.Heads.Figures.Add(CanvasHead(route[1], route[0]));
            }
            if (edge.Label.Length > 0 && canvasDetail == CanvasDetail.Full)
            {
                var middle = CanvasPlan.Middle(route);
                var label = new Border
                {
                    Background = Ui.Solid(CanvasBase()),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 2),
                    Child = Ui.Text(edge.Label, 12, null, Ui.TextSecondary),
                }.Id($"canvas-edge-label-{edge.Id}", edge.Label);
                // Centered on the arrow's middle, whatever the label's length.
                label.SizeChanged += (_, e) =>
                {
                    Canvas.SetLeft(label, middle.X - e.NewSize.Width / 2);
                    Canvas.SetTop(label, middle.Y - e.NewSize.Height / 2);
                };
                Canvas.SetLeft(label, middle.X);
                Canvas.SetTop(label, middle.Y);
                Canvas.SetZIndex(label, 1);
                canvasEdgeLayer.Children.Add(label);
            }
        }
        foreach (var (color, paths) in lines)
        {
            var ink = color.Length > 0 ? Ui.Solid(Ui.Token(color)) : Ui.TextSecondary;
            canvasEdgeLayer.Children.Add(new Path { Data = paths.Lines, Stroke = ink, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round });
            if (paths.Heads.Figures.Count > 0) canvasEdgeLayer.Children.Add(new Path { Data = paths.Heads, Fill = ink });
        }
    }

    private static PathFigure CanvasHead(CanvasPoint before, CanvasPoint tip)
    {
        var corners = CanvasPlan.Head(before, tip);
        var head = new PathFigure { StartPoint = new Point(corners[0].X, corners[0].Y), IsClosed = true, IsFilled = true };
        head.Segments.Add(new LineSegment { Point = new Point(corners[1].X, corners[1].Y) });
        head.Segments.Add(new LineSegment { Point = new Point(corners[2].X, corners[2].Y) });
        return head;
    }

    // MARK: Nodes

    /// The page's own solid color under a node, so an arrow behind a node doesn't show through it.
    private static Color CanvasBase() => Ui.IsDark ? Ui.Argb(0xFF, 0x2B, 0x2B, 0x2B) : Ui.Argb(0xFF, 0xFF, 0xFF, 0xFF);

    private static Color CanvasMix(Color under, Color over, double amount) => Color.FromArgb(0xFF,
        (byte)(under.R + (over.R - under.R) * amount), (byte)(under.G + (over.G - under.G) * amount), (byte)(under.B + (over.B - under.B) * amount));

    /// A node's fill and outline: the page's card colors, or its own color as a light fill with a full outline.
    private static (Brush Fill, Brush Stroke) CanvasColors(string color, double fill = 0.16)
    {
        if (color.Length == 0) return (Ui.Solid(CanvasBase()), Ui.ControlStrong);
        var own = Ui.Token(color);
        return (Ui.Solid(CanvasMix(CanvasBase(), own, fill)), Ui.Solid(own));
    }

    private FrameworkElement CanvasNodeElement(CanvasNode node, CanvasBoard board)
    {
        var element = node.Kind switch
        {
            "group" => CanvasGroup(node),
            "table" => CanvasTable(node),
            "image" => CanvasImage(node, board),
            "task" => CanvasTask(node),
            "text" => CanvasText(node),
            _ => CanvasShape(node),
        };
        element.Width = node.Width;
        element.Height = node.Height;
        element.IsHitTestVisible = false;
        return element.Id($"canvas-node-{node.Id}", node.Spoken);
    }

    /// The words in a node at this zoom: all of them, one line, or none.
    private TextBlock? CanvasWords(string text, double size = 14, FontWeight? weight = null, Brush? brush = null)
    {
        if (canvasDetail == CanvasDetail.Boxes || text.Length == 0) return null;
        var words = Ui.Text(text, size, weight, brush, wrap: canvasDetail == CanvasDetail.Full);
        words.TextAlignment = TextAlignment.Center;
        words.TextTrimming = TextTrimming.CharacterEllipsis;
        if (canvasDetail != CanvasDetail.Full) words.MaxLines = 1;
        return words.Center();
    }

    private FrameworkElement CanvasShape(CanvasNode node)
    {
        var (fill, stroke) = CanvasColors(node.Color);
        var words = CanvasWords(node.Text);
        if (node.Shape is "ellipse" or "diamond")
        {
            var grid = new Grid();
            Shape outline = node.Shape == "ellipse"
                ? new Ellipse()
                : new Polygon
                {
                    Points = new PointCollection { new Point(node.Width / 2, 0), new Point(node.Width, node.Height / 2), new Point(node.Width / 2, node.Height), new Point(0, node.Height / 2) },
                };
            outline.Fill = fill;
            outline.Stroke = stroke;
            outline.StrokeThickness = 1.5;
            grid.Children.Add(outline);
            // The words keep to the middle, where both shapes are widest.
            if (words is not null) grid.Children.Add(words.Margin(node.Width * 0.16, node.Height * 0.16, node.Width * 0.16, node.Height * 0.16));
            return grid;
        }
        return new Border
        {
            Background = fill,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(node.Shape == "rounded" ? Math.Min(node.Height / 2, 16) : 4),
            Padding = new Thickness(10, 4, 10, 4),
            Child = words,
        };
    }

    private FrameworkElement CanvasText(CanvasNode node)
    {
        var box = new Border { Padding = new Thickness(4) };
        if (node.Color.Length > 0)
        {
            var (fill, stroke) = CanvasColors(node.Color);
            box.Background = fill;
            box.BorderBrush = stroke;
            box.BorderThickness = new Thickness(1);
            box.CornerRadius = new CornerRadius(4);
            box.Padding = new Thickness(10, 6, 10, 6);
        }
        if (canvasDetail == CanvasDetail.Boxes) return box;
        var lines = CanvasPlan.Lines(node.Text);
        if (canvasDetail == CanvasDetail.Titles) lines = lines.Take(1).ToList();
        var column = new StackPanel { Spacing = 2 };
        foreach (var (text, heading) in lines)
        {
            var line = Ui.Text(text, heading ? 17 : 14, heading ? FontWeights.SemiBold : null, null, wrap: true);
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            column.Children.Add(line);
        }
        box.Child = column;
        return box;
    }

    private FrameworkElement CanvasTable(CanvasNode node)
    {
        var (fill, stroke) = CanvasColors(node.Color, 0.22);
        var table = new Grid();
        table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var name = CanvasWords(node.Label, 13.5, FontWeights.SemiBold);
        table.Children.Add(new Border
        {
            Background = node.Color.Length > 0 ? fill : Ui.SubtleSecondary,
            BorderBrush = stroke,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 0, 10, 0),
            Child = name,
        });
        if (canvasDetail == CanvasDetail.Full)
        {
            var rows = new StackPanel();
            foreach (var (cells, key) in CanvasPlan.Rows(node))
            {
                var row = new Grid { Height = 28, Padding = new Thickness(10, 0, 10, 0), ColumnSpacing = 10 };
                for (var index = 0; index < cells.Count; index++)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    // The first cell names the column; the others say what it is.
                    var cell = Ui.Text(cells[index], 12.5, key ? FontWeights.SemiBold : null, index == 0 ? Ui.TextPrimary : Ui.TextSecondary);
                    cell.TextTrimming = TextTrimming.CharacterEllipsis;
                    cell.VerticalAlignment = VerticalAlignment.Center;
                    if (index > 0 && index == cells.Count - 1) cell.HorizontalAlignment = HorizontalAlignment.Right;
                    Grid.SetColumn(cell, index);
                    row.Children.Add(cell);
                }
                rows.Children.Add(row);
            }
            Grid.SetRow(rows, 1);
            table.Children.Add(rows);
        }
        return new Border
        {
            Background = Ui.Solid(CanvasBase()),
            BorderBrush = stroke,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6),
            Child = table,
        };
    }

    private FrameworkElement CanvasImage(CanvasNode node, CanvasBoard board)
    {
        var frame = new Border
        {
            Background = Ui.SubtleSecondary,
            BorderBrush = Ui.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
        };
        if (canvasDetail == CanvasDetail.Boxes) return frame;
        var file = board.ImageFolder.Length > 0 && node.Image.Length > 0 ? System.IO.Path.Combine(board.ImageFolder, node.Image) : "";
        if (file.Length > 0 && File.Exists(file))
        {
            // Decoded small: a picture on a canvas is never held at its full size.
            frame.Child = new Image
            {
                Source = new BitmapImage(new Uri(file)) { DecodePixelWidth = 512, DecodePixelType = DecodePixelType.Logical },
                Stretch = Stretch.Uniform,
            };
        }
        else
        {
            frame.Child = Ui.Column(6, Ui.Icon("\uEB9F", 22, Ui.TextTertiary).Center(), CanvasWords(node.Label.Length > 0 ? node.Label : "Picture not found", 12, null, Ui.TextSecondary)).Center();
        }
        return frame;
    }

    private FrameworkElement CanvasTask(CanvasNode node)
    {
        var card = new Border
        {
            Background = Ui.Solid(CanvasBase()),
            BorderBrush = node.Color.Length > 0 ? Ui.Solid(Ui.Token(node.Color)) : Ui.ControlStrong,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
        };
        if (canvasDetail == CanvasDetail.Boxes) return card;
        if (node.Missing)
        {
            card.Child = Ui.Text("Work item not found", 13, null, Ui.TextTertiary).Center();
            return card;
        }
        var id = Ui.Text(node.Task, 12, FontWeights.SemiBold, Ui.TextSecondary);
        var status = Ui.Text(node.Status switch { "todo" => "To Do", "doing" => "In Progress", "done" => "Done", _ => "Backlog" }, 12, null,
            node.Status == "done" ? Ui.Success : node.Status == "doing" ? Ui.AccentText : Ui.TextTertiary);
        var title = Ui.Text(node.Title, 13.5, null, null, wrap: canvasDetail == CanvasDetail.Full);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxLines = 2;
        card.Child = Ui.Column(4, Ui.Columns("*,auto", id, status), title);
        return card;
    }

    private FrameworkElement CanvasGroup(CanvasNode node)
    {
        var own = node.Color.Length > 0 ? Ui.Token(node.Color) : Ui.TextPrimaryColor;
        var label = canvasDetail == CanvasDetail.Boxes || node.Label.Length == 0 ? null : Ui.Text(node.Label, 12.5, FontWeights.SemiBold, Ui.TextSecondary);
        if (label is not null)
        {
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Margin = new Thickness(12, 8, 12, 0);
            label.VerticalAlignment = VerticalAlignment.Top;
        }
        return new Border
        {
            Background = Ui.Solid(CanvasMix(CanvasBase(), own, node.Color.Length > 0 ? 0.07 : 0.03)),
            BorderBrush = node.Color.Length > 0 ? Ui.Solid(own with { A = 0x90 }) : Ui.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = label,
        };
    }

    // MARK: Pointer and keys

    private CanvasNode? CanvasNodeAt(Point screen)
    {
        if (canvasBoard is null) return null;
        var at = canvasView.ToCanvas(screen.X, screen.Y);
        return CanvasPlan.Hit(canvasBoard.Nodes, at.X, at.Y);
    }

    private void CanvasPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(canvasSurface);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed) return;
        canvasFocus.Focus(FocusState.Pointer);
        if (!canvasSurface.CapturePointer(e.Pointer)) return;
        canvasDrag = (point.Position, canvasView, false);
        e.Handled = true;
    }

    private void CanvasMoved(object sender, PointerRoutedEventArgs e)
    {
        if (canvasDrag is not { } drag) return;
        var at = e.GetCurrentPoint(canvasSurface).Position;
        var dx = at.X - drag.Start.X;
        var dy = at.Y - drag.Start.Y;
        // A press that barely moves is a click, not a pan.
        if (!drag.Moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
        canvasDrag = drag with { Moved = true };
        canvasView = drag.View.Moved(dx, dy);
        CanvasApplyView();
    }

    private void CanvasReleased(object sender, PointerRoutedEventArgs e)
    {
        if (canvasDrag is not { } drag) return;
        canvasDrag = null;
        canvasSurface.ReleasePointerCapture(e.Pointer);
        if (drag.Moved) return;
        canvasSelectedId = CanvasNodeAt(e.GetCurrentPoint(canvasSurface).Position)?.Id;
        canvasCommentSpot = null;
        CanvasShowSelection();
        CanvasShowCommentTarget();
    }

    /// The wheel pans (Shift, or a tilted wheel, sideways); with Ctrl it zooms on the pointer, which
    /// is also what a pinch on a touchpad sends.
    private void CanvasWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(canvasSurface);
        var delta = point.Properties.MouseWheelDelta;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
            canvasView = canvasView.ZoomedAt(point.Position.X, point.Position.Y, Math.Pow(CanvasView.Step, delta / 120.0));
        else if (point.Properties.IsHorizontalMouseWheel) canvasView = canvasView.Moved(-delta, 0);
        else if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) canvasView = canvasView.Moved(delta, 0);
        else canvasView = canvasView.Moved(0, delta);
        CanvasApplyView();
        e.Handled = true;
    }

    private void CanvasKey(object sender, KeyRoutedEventArgs e)
    {
        const double step = 80;
        switch (e.Key)
        {
            case VirtualKey.Left: canvasView = canvasView.Moved(step, 0); break;
            case VirtualKey.Right: canvasView = canvasView.Moved(-step, 0); break;
            case VirtualKey.Up: canvasView = canvasView.Moved(0, step); break;
            case VirtualKey.Down: canvasView = canvasView.Moved(0, -step); break;
            case VirtualKey.Add or (VirtualKey)187: CanvasZoom(CanvasView.Step); break;
            case VirtualKey.Subtract or (VirtualKey)189: CanvasZoom(1 / CanvasView.Step); break;
            case VirtualKey.Number1 or VirtualKey.NumberPad1: CanvasZoom(1 / canvasView.Scale); break;
            case VirtualKey.Home: CanvasFit(); break;
            case VirtualKey.Tab:
                // Tab goes from node to node; past the last one it leaves the canvas.
                var back = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (canvasBoard is null || CanvasPlan.Next(canvasBoard.Nodes, canvasSelectedId, back ? -1 : 1) is not { } next)
                {
                    canvasSelectedId = null;
                    CanvasShowSelection();
                    return;
                }
                canvasSelectedId = next.Id;
                var page = canvasView.Shown(canvasSurface.ActualWidth, canvasSurface.ActualHeight);
                if (!(page.X <= next.X && page.Y <= next.Y && page.Right >= next.Box.Right && page.Bottom >= next.Box.Bottom))
                    canvasView = canvasView.CenteredOn(next.Box, canvasSurface.ActualWidth, canvasSurface.ActualHeight);
                CanvasShowSelection();
                break;
            case VirtualKey.Escape when canvasSelectedId is not null: canvasSelectedId = null; CanvasShowSelection(); break;
            default: return;
        }
        CanvasApplyView();
        e.Handled = true;
    }

    private void CanvasShowSelection()
    {
        if (canvasSelectedId is not { } id || !canvasById.TryGetValue(id, out var node))
        {
            canvasSelectedId = null;
            canvasSelection.Visibility = Visibility.Collapsed;
            return;
        }
        canvasSelection.BorderBrush = Ui.Accent;
        canvasSelection.Width = node.Width + 8;
        canvasSelection.Height = node.Height + 8;
        Canvas.SetLeft(canvasSelection, node.X - 4);
        Canvas.SetTop(canvasSelection, node.Y - 4);
        canvasSelection.Visibility = Visibility.Visible;
    }

    // MARK: Comments

    private void CanvasToggleComments()
    {
        if (canvasRoot is null) return;
        canvasCommentsShown = !canvasCommentsShown;
        canvasCommentsPanel.Visibility = canvasCommentsShown ? Visibility.Visible : Visibility.Collapsed;
        CanvasRenderComments();
    }

    /// What the next comment is on, in words, and as the core takes it.
    private (string On, CanvasPoint? Spot, string Says) CanvasCommentOn()
    {
        if (canvasCommentSpot is { } spot) return ("", spot, "On the spot you picked");
        if (canvasSelectedId is { } id && canvasById.TryGetValue(id, out var node)) return (id, null, $"On {node.Spoken}");
        return ("", null, "On the whole canvas. Select a node, or right-click a spot, to pin it.");
    }

    private void CanvasShowCommentTarget()
    {
        canvasCommentTarget.Text = CanvasCommentOn().Says;
        canvasCommentTarget.Foreground = Ui.TextSecondary;
    }

    private void CanvasAddComment()
    {
        var (on, spot, _) = CanvasCommentOn();
        if (!Model.Canvases.AddComment(canvasCommentBox.Text, on, spot)) return;
        canvasCommentBox.Text = "";
        canvasCommentSpot = null;
    }

    /// The markers on the canvas and the panel's list, from one read of the comments. They are read
    /// only when there is something to show: open comments, or the open panel.
    private void CanvasRenderComments()
    {
        if (canvasBoard is not { } board) return;
        canvasCommentsPanel.BorderBrush = Ui.Divider;
        canvasCommentsTitle.Foreground = Ui.TextPrimary;
        CanvasShowCommentTarget();
        var all = canvasCommentsShown || board.OpenComments > 0 ? Model.Canvases.Comments : Array.Empty<CanvasComment>();

        canvasMarkerLayer.Children.Clear();
        var open = all.Where(comment => !comment.Resolved).ToList();
        foreach (var group in open.Select(comment => (Comment: comment, At: CanvasPlan.Marker(comment, board, canvasById)))
            .Where(pinned => pinned.At is not null).GroupBy(pinned => pinned.At!.Value))
        {
            var count = group.Count();
            var marker = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = Ui.Accent,
                BorderBrush = Ui.Solid(CanvasBase()),
                BorderThickness = new Thickness(1.5),
                Child = Ui.Text(count.ToString(), 11, FontWeights.SemiBold, Ui.OnAccent).Center(),
            }.Id($"canvas-comment-marker-{group.First().Comment.Id}", $"{count} open {(count == 1 ? "comment" : "comments")}: {group.First().Comment.Text}");
            Canvas.SetLeft(marker, group.Key.X - 11);
            Canvas.SetTop(marker, group.Key.Y - 11);
            canvasMarkerLayer.Children.Add(marker);
        }

        if (!canvasCommentsShown) return;
        canvasCommentsTitle.Text = open.Count > 0 ? $"Comments ({open.Count} open)" : "Comments";
        canvasCommentsList.Children.Clear();
        var shown = canvasShowResolved ? open.Concat(all.Where(comment => comment.Resolved)).ToList() : open;
        if (shown.Count == 0)
        {
            canvasCommentsList.Children.Add(Ui.Text(all.Count > 0 ? "No open comments." : "No comments yet. A comment tells an agent what to change here; it answers by changing the canvas and resolving the comment.",
                13, null, Ui.TextSecondary, wrap: true).Id("canvas-comments-empty"));
            return;
        }
        foreach (var comment in shown) canvasCommentsList.Children.Add(CanvasCommentCard(comment, board));
    }

    private FrameworkElement CanvasCommentCard(CanvasComment comment, CanvasBoard board)
    {
        static string Who(string actor) => actor.Length > 0 ? actor : "You";
        var head = Ui.Columns("auto,*,auto",
            AgentMarks.Mark(Model, comment.Author, 14, quiet: true).Margin(0, 0, 6, 0),
            Ui.Text(Who(comment.Author), 12.5, FontWeights.SemiBold),
            Ui.Caption(Day.Relative(comment.CreatedAt)).Margin(8, 0, 0, 0));
        var about = Ui.Caption(CanvasPlan.About(comment, board, canvasById));
        about.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = Ui.Text(comment.Text, 13.5, null, null, wrap: true);
        text.IsTextSelectionEnabled = true;
        Border? reply = null;
        if (comment.Reply.Length > 0)
        {
            reply = new Border
            {
                BorderBrush = Ui.Accent,
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(8, 0, 0, 0),
                Child = Ui.Text($"{Who(comment.ResolvedBy)}: {comment.Reply}", 13, null, Ui.TextSecondary, wrap: true),
            };
        }
        var buttons = Ui.Row(6);
        buttons.Children.Add(comment.Resolved
            ? Ui.Button("Reopen", () => Model.Canvases.Resolve(comment.Id, reopen: true)).Id($"canvas-comment-reopen-{comment.Id}", "Reopen comment")
            : Ui.Button("Resolve", () => Model.Canvases.Resolve(comment.Id)).Id($"canvas-comment-resolve-{comment.Id}", "Resolve comment"));
        if (CanvasPlan.Marker(comment, board, canvasById) is { } at)
        {
            buttons.Children.Add(Ui.Button("Show", () =>
            {
                // Bring what it is on to the middle of the page, and select the node.
                canvasSelectedId = canvasById.ContainsKey(comment.On) ? comment.On : null;
                canvasCommentSpot = null;
                canvasView = canvasView.CenteredOn(new CanvasBox(at.X, at.Y, 0, 0), canvasSurface.ActualWidth, canvasSurface.ActualHeight);
                CanvasApplyView();
                CanvasShowSelection();
                CanvasShowCommentTarget();
            }).Id($"canvas-comment-show-{comment.Id}", "Show on the canvas"));
        }
        var card = Ui.Card(Ui.Column(6, head, about, text, reply, buttons), 10, 6);
        if (comment.Resolved) card.Opacity = 0.72;
        return card.Id($"canvas-comment-{comment.Id}", $"{(comment.Resolved ? "Resolved comment" : "Comment")} by {Who(comment.Author)}: {comment.Text}");
    }
}
