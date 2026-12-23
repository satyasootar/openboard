using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.System;
using Windows.UI.Core;

namespace OpenBoard.App;

// Editing a canvas (OB-44, step 4): the pointer and the keys of the open canvas, its toolbar, the
// text box over a node, and the list's own actions. What an edit is, and Undo, is `CanvasEditor`
// in Core; what a press lands on is `CanvasEdits`. This file turns a gesture into one of their
// calls and shows the drag while it lasts.
public sealed partial class ProjectView
{
    private enum CanvasDragKind { Pan, Move, Resize, Connect, Marquee }

    /// One press on the canvas, from the button going down to it coming up.
    private sealed class CanvasDragging
    {
        public CanvasDragKind Kind;
        public Point Start;
        public CanvasView View;
        public bool Moved;
        /// A press that didn't move is a click on nothing: it clears the selection.
        public bool Click = true;
        /// Move: the nodes that move, and by how much so far.
        public HashSet<string> Ids = new();
        public double Dx, Dy;
        /// A press on one of several selected nodes selects it alone, unless it becomes a drag.
        public string? PressedId;
        /// Resize and Connect: the node, the side an arrow leaves by, and where the pointer is.
        public string NodeId = "";
        public string Side = "";
        public CanvasPoint At;
        /// Resize: the node's box so far. Marquee: the dragged box.
        public CanvasBox Box;
    }

    private CanvasEditor CanvasEdit => Model.Canvases.Editor;

    /// The one selected node, for what works on one: Tab, a comment, the resize corner.
    private string? canvasSelectedId
    {
        get => CanvasEdit.Selection.Count == 1 ? CanvasEdit.Selection.First() : null;
        set => CanvasEdit.Select(value is null ? Array.Empty<string>() : new[] { value });
    }

    private CanvasDragging? canvasDrag;
    private Canvas canvasSelectionLayer = null!;
    // In the page's own space, over the canvas: the text box doesn't scale with the zoom.
    private Canvas canvasOverlay = null!;
    private TextBox canvasTextBox = null!;
    private (string Id, bool Arrow)? canvasEditing;
    private Border canvasTools = null!;
    private Button canvasUndo = null!, canvasRedo = null!, canvasDelete = null!, canvasDuplicate = null!;
    private Button canvasColor = null!, canvasShape = null!, canvasAlign = null!, canvasGroup = null!;
    private bool canvasShowArchived;
    private double canvasSelectionScale;
    private TextBlock canvasHint = null!;

    private static bool CtrlIsDown() => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);

    private void CanvasSetupEditing()
    {
        canvasSelectionLayer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(canvasSelectionLayer, 300);
        canvasWorld.Children.Add(canvasSelectionLayer);

        canvasTextBox = new TextBox { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed }.Id("canvas-text-input", "Text");
        // A click elsewhere saves; Esc leaves it as it was; Ctrl+Enter saves (Enter alone on an arrow's one line).
        canvasTextBox.LostFocus += (_, _) => CanvasEndText(save: true);
        canvasTextBox.PreviewKeyDown += (_, e) =>
        {
            var saves = e.Key == VirtualKey.Enter && (CtrlIsDown() || !canvasTextBox.AcceptsReturn);
            if (!saves && e.Key != VirtualKey.Escape) return;
            CanvasEndText(saves);
            canvasFocus.Focus(FocusState.Programmatic);
            e.Handled = true;
        };
        canvasOverlay = new Canvas();
        canvasOverlay.Children.Add(canvasTextBox);
        canvasSurface.Children.Add(canvasOverlay);
        // An empty canvas says how to start.
        canvasHint = Ui.Text("Double-click to add a box, or use Add. Drag from a selected box's edge to draw an arrow.", 14, null, Ui.TextSecondary, wrap: true)
            .Center().Id("canvas-hint");
        canvasHint.IsHitTestVisible = false;
        canvasHint.MaxWidth = 360;
        canvasHint.TextAlignment = TextAlignment.Center;
        canvasHint.Visibility = Visibility.Collapsed;
        canvasSurface.Children.Add(canvasHint);

        canvasTools = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12),
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
        }.Id("canvas-tools", "Canvas tools");
        CanvasBuildTools();
    }

    // MARK: The toolbar

    /// The toolbar's buttons, built again when the theme changes: they hold its colors.
    private void CanvasBuildTools()
    {
        canvasTools.Background = Ui.Solid(CanvasBase());
        canvasTools.BorderBrush = Ui.CardStroke;
        Button Menu(string text, string id, Func<MenuFlyout> build, string? glyph = null)
        {
            var button = Ui.Button(text, () => { }, glyph: glyph);
            button.Flyout = Ui.LazyMenu(build);
            return button.Id(id, text);
        }
        Button Icon(string glyph, string tip, string id, Action click) => Ui.IconButton(glyph, tip, click, 14).Id(id, tip);
        MenuFlyoutItem Pick(string text, string id, Func<bool> edit) => Ui.Item(text, () => CanvasDo(edit), id: id);
        static string Title(string word) => char.ToUpperInvariant(word[0]) + word[1..];

        var add = Menu("Add", "canvas-add", () => Ui.Menu(
            Ui.Item("Box", () => CanvasAdd("shape"), id: "canvas-add-box"),
            Ui.Item("Rounded box", () => CanvasAdd("shape", "rounded"), id: "canvas-add-rounded"),
            Ui.Item("Ellipse", () => CanvasAdd("shape", "ellipse"), id: "canvas-add-ellipse"),
            Ui.Item("Diamond", () => CanvasAdd("shape", "diamond"), id: "canvas-add-diamond"),
            Ui.Separator(),
            Ui.Item("Text", () => CanvasAdd("text"), id: "canvas-add-text"),
            Ui.Item("Table", () => CanvasAdd("table"), id: "canvas-add-table"),
            Ui.Item("Group", () => CanvasAdd("group"), id: "canvas-add-group"),
            Ui.Item("Image…", () => _ = CanvasPickImage(), id: "canvas-add-image"),
            Ui.Separator(),
            Ui.Item("Paste", () => _ = CanvasPaste(), id: "canvas-paste")), "\uE710");
        canvasUndo = Icon("\uE7A7", "Undo (Ctrl+Z)", "canvas-undo", () => CanvasDo(CanvasEdit.Undo));
        canvasRedo = Icon("\uE7A6", "Redo (Ctrl+Y)", "canvas-redo", () => CanvasDo(CanvasEdit.Redo));
        canvasColor = Menu("Color", "canvas-color", () =>
        {
            var menu = Ui.Menu(Pick("None", "canvas-color-none", () => CanvasEdit.SetColor("")), Ui.Separator());
            foreach (var color in new[] { "indigo", "blue", "teal", "green", "yellow", "orange", "red", "pink", "purple", "gray" })
            {
                var item = Pick(Title(color), $"canvas-color-{color}", () => CanvasEdit.SetColor(color));
                item.Foreground = Ui.Solid(Ui.Token(color));
                menu.Items.Add(item);
            }
            return menu;
        });
        canvasShape = Menu("Shape", "canvas-shape", () => Ui.Menu(new[] { "rectangle", "rounded", "ellipse", "diamond" }
            .Select(shape => (MenuFlyoutItemBase)Pick(Title(shape), $"canvas-shape-{shape}", () => CanvasEdit.SetShape(shape))).ToArray()));
        canvasAlign = Menu("Align", "canvas-align", () => Ui.Menu(CanvasEdits.Alignments
            .Select(how => (MenuFlyoutItemBase)Pick(Title(how), $"canvas-align-{how}", () => CanvasEdit.Align(how))).ToArray()));
        canvasGroup = Ui.Button("Group", () => CanvasDo(CanvasEdit.Group)).Tip("Put a group around the selected nodes (Ctrl+G)").Id("canvas-group", "Group");
        canvasDuplicate = Icon("\uE8C8", "Duplicate (Ctrl+D)", "canvas-duplicate", () => CanvasDo(CanvasEdit.Duplicate));
        canvasDelete = Icon("\uE74D", "Delete (Del)", "canvas-delete", () => CanvasDo(CanvasEdit.Delete));
        canvasTools.Child = Ui.Row(2, add, canvasUndo, canvasRedo, canvasColor, canvasShape, canvasAlign, canvasGroup, canvasDuplicate, canvasDelete);
        CanvasRefreshTools();
    }

    /// Each button is on when there is something for it to work on.
    private void CanvasRefreshTools()
    {
        var editor = CanvasEdit;
        var nodes = editor.Selected();
        var arrow = editor.SelectedEdge is not null;
        canvasUndo.IsEnabled = editor.UndoName is not null;
        canvasUndo.Tip(editor.UndoName is { } undo ? $"Undo {undo} (Ctrl+Z)" : "Undo (Ctrl+Z)");
        canvasRedo.IsEnabled = editor.RedoName is not null;
        canvasRedo.Tip(editor.RedoName is { } redo ? $"Redo {redo} (Ctrl+Y)" : "Redo (Ctrl+Y)");
        canvasColor.IsEnabled = nodes.Count > 0 || arrow;
        canvasShape.IsEnabled = nodes.Any(node => node.Kind == "shape");
        canvasAlign.IsEnabled = nodes.Count > 1;
        canvasGroup.IsEnabled = nodes.Count > 0;
        canvasDuplicate.IsEnabled = nodes.Count > 0;
        canvasDelete.IsEnabled = nodes.Count > 0 || arrow;
    }

    /// Runs an edit and shows what the canvas is after it.
    private void CanvasDo(Func<bool> edit)
    {
        edit();
        CanvasAfterEdit();
    }

    /// After the app's own edit the canvas is read and drawn at once, not a frame later, so a
    /// dropped node doesn't show at its old place in between.
    private void CanvasAfterEdit()
    {
        if (Model.Canvases.Open is { } board) CanvasShow(board);
        CanvasShowSelection();
        CanvasShowCommentTarget();
    }

    // The middle of the page, a step further for each node that already starts there.
    private CanvasPoint CanvasFreeSpot()
    {
        var middle = canvasView.ToCanvas(canvasSurface.ActualWidth / 2, canvasSurface.ActualHeight / 2);
        var (x, y) = (Math.Round(middle.X - 80), Math.Round(middle.Y - 32));
        while (canvasBoard?.Nodes.Any(node => node.X == x && node.Y == y) == true)
        {
            x += 24;
            y += 24;
        }
        return new CanvasPoint(x, y);
    }

    /// A new node at a point, or in the middle of the page; a box or a text opens for typing.
    /// "Group" with nodes selected puts the group around them.
    private void CanvasAdd(string kind, string shape = "", CanvasPoint? at = null)
    {
        if (kind == "group" && CanvasEdit.Selection.Count > 0)
        {
            CanvasDo(CanvasEdit.Group);
            return;
        }
        var spot = at ?? CanvasFreeSpot();
        var id = CanvasEdit.AddAt(kind, spot.X, spot.Y, shape);
        CanvasAfterEdit();
        if (id is not null && kind is "shape" or "text") CanvasBeginText(id!);
    }

    /// Add › Image…: a picked picture as an image node. A test run names the file in APP_PICK_FILE.
    private async Task CanvasPickImage()
    {
        try
        {
            var path = shell.Launch.IsTest ? Environment.GetEnvironmentVariable("APP_PICK_FILE") : null;
            if (path is null && !shell.Launch.IsTest)
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary };
                foreach (var type in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp" }) picker.FileTypeFilter.Add(type);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, shell.Handle);
                path = (await picker.PickSingleFileAsync())?.Path;
            }
            if (path is null) return;
            var spot = CanvasFreeSpot();
            // The core checks that it is an image, and keeps one copy however often it is used.
            CanvasEdit.AddImage(path, spot.X, spot.Y);
            CanvasAfterEdit();
        }
        catch (Exception error)
        {
            Model.ErrorMessage = error.Message;
        }
    }

    /// Ctrl+V: a picture on the clipboard becomes an image node, Mermaid text a diagram, other text a text node.
    private async Task CanvasPaste()
    {
        try
        {
            var clipboard = Clipboard.GetContent();
            var spot = CanvasFreeSpot();
            if (clipboard.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await clipboard.GetBitmapAsync();
                using var source = await reference.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(source);
                using var bitmap = await decoder.GetSoftwareBitmapAsync();
                // The core takes a picture as a file: this one lives until it has its copy.
                var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"openboard-paste-{Guid.NewGuid():N}.png");
                try
                {
                    using (var stream = System.IO.File.Create(file))
                    using (var output = stream.AsRandomAccessStream())
                    {
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                        encoder.SetSoftwareBitmap(bitmap);
                        await encoder.FlushAsync();
                    }
                    CanvasEdit.AddImage(file, spot.X, spot.Y);
                }
                finally
                {
                    System.IO.File.Delete(file);
                }
            }
            else if (clipboard.Contains(StandardDataFormats.Text))
            {
                var text = (await clipboard.GetTextAsync()).Trim();
                if (text.Length == 0) return;
                // Mermaid text becomes the diagram it describes; any other text a text node.
                if (CanvasEdit.IsMermaid(text)) CanvasEdit.AddMermaid(text);
                else CanvasEdit.Add("Paste", new Dictionary<string, object?> { ["type"] = "text", ["text"] = text, ["x"] = CanvasEdits.Whole(spot.X), ["y"] = CanvasEdits.Whole(spot.Y) });
            }
            else return;
            CanvasAfterEdit();
        }
        catch (Exception error)
        {
            Model.ErrorMessage = error.Message;
        }
    }

    // MARK: The text box

    private void CanvasBeginText(string id)
    {
        if (!canvasById.TryGetValue(id, out var node) || CanvasEdits.Text(node) is not { } text) return;
        var at = canvasView.ToScreen(node.X, node.Y);
        CanvasOpenText((id, false), text, at.X, at.Y,
            Math.Max(node.Width * canvasView.Scale, 220), Math.Max(node.Height * canvasView.Scale, node.Kind == "table" ? 140 : 64));
    }

    private void CanvasBeginLabel(CanvasEdge edge)
    {
        if (!canvasById.TryGetValue(edge.From, out var from) || !canvasById.TryGetValue(edge.To, out var to)) return;
        var middle = CanvasPlan.Middle(CanvasPlan.Route(edge, from.Box, to.Box));
        var at = canvasView.ToScreen(middle.X, middle.Y);
        CanvasOpenText((edge.Id, true), edge.Label, at.X - 90, at.Y - 18, 180, 36);
    }

    private void CanvasOpenText((string Id, bool Arrow) what, string text, double x, double y, double width, double height)
    {
        CanvasEndText(save: true);
        width = Math.Min(width, Math.Max(canvasSurface.ActualWidth - 16, 120));
        canvasEditing = what;
        canvasTextBox.AcceptsReturn = !what.Arrow;
        canvasTextBox.PlaceholderText = what.Arrow ? "Label" : "";
        canvasTextBox.Text = text;
        canvasTextBox.Width = width;
        canvasTextBox.MinHeight = height;
        canvasTextBox.MaxHeight = Math.Max(height, 320);
        Canvas.SetLeft(canvasTextBox, Math.Clamp(x, 8, Math.Max(8, canvasSurface.ActualWidth - width - 8)));
        Canvas.SetTop(canvasTextBox, Math.Clamp(y, 8, Math.Max(8, canvasSurface.ActualHeight - height - 8)));
        canvasTextBox.Visibility = Visibility.Visible;
        // It takes the caret once it is laid out.
        canvasTextBox.DispatcherQueue.TryEnqueue(() =>
        {
            if (canvasEditing is null) return;
            canvasTextBox.Focus(FocusState.Programmatic);
            canvasTextBox.SelectAll();
        });
    }

    private void CanvasEndText(bool save)
    {
        if (canvasEditing is not { } editing) return;
        canvasEditing = null;
        var text = canvasTextBox.Text;
        canvasTextBox.Visibility = Visibility.Collapsed;
        if (save)
        {
            if (editing.Arrow)
            {
                CanvasEdit.Select(Array.Empty<string>());
                CanvasEdit.SelectedEdge = editing.Id;
                CanvasEdit.SetEdgeLabel(text);
            }
            else CanvasEdit.SetText(editing.Id, text);
        }
        CanvasAfterEdit();
    }

    // MARK: The pointer

    /// A node's box as it is drawn now: where a drag has it so far.
    private CanvasBox CanvasBoxNow(CanvasNode node)
    {
        if (canvasDrag is not { Moved: true } drag) return node.Box;
        if (drag.Kind == CanvasDragKind.Move && drag.Ids.Contains(node.Id)) return node.Box with { X = node.X + drag.Dx, Y = node.Y + drag.Dy };
        return drag.Kind == CanvasDragKind.Resize && drag.NodeId == node.Id ? drag.Box : node.Box;
    }

    private void CanvasPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(canvasSurface);
        var middle = point.Properties.IsMiddleButtonPressed;
        if ((!point.Properties.IsLeftButtonPressed && !middle) || canvasBoard is not { } board) return;
        // A press in the text box over a node places its caret.
        for (var source = e.OriginalSource as DependencyObject; canvasEditing is not null && source is not null; source = VisualTreeHelper.GetParent(source))
        {
            if (ReferenceEquals(source, canvasTextBox)) return;
        }
        // Takes the focus from the text box, which saves it.
        canvasFocus.Focus(FocusState.Pointer);
        if (!canvasSurface.CapturePointer(e.Pointer)) return;
        var drag = new CanvasDragging { Start = point.Position, View = canvasView };
        canvasDrag = drag;
        e.Handled = true;
        // The middle button pans wherever it is pressed.
        if (middle)
        {
            drag.Click = false;
            return;
        }
        var at = canvasView.ToCanvas(point.Position.X, point.Position.Y);
        var reach = 8 / canvasView.Scale;
        var shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        var editor = CanvasEdit;
        var selected = editor.Selected();
        if (!shift && selected.Count == 1)
        {
            // The one selected node shows its corner and its sides: they win over what lies under them.
            var (grip, side) = CanvasEdits.Grip(selected[0].Box, at.X, at.Y, reach);
            if (grip is CanvasGrip.Corner or CanvasGrip.Edge)
            {
                drag.Kind = grip == CanvasGrip.Corner ? CanvasDragKind.Resize : CanvasDragKind.Connect;
                drag.NodeId = selected[0].Id;
                drag.Side = side;
                drag.Box = selected[0].Box;
                drag.At = at;
                return;
            }
        }
        if (CanvasPlan.Hit(board.Nodes, at.X, at.Y) is { } node)
        {
            editor.SelectedEdge = null;
            if (shift)
            {
                // Shift+click adds a node to the selection, or takes it out.
                if (!editor.Selection.Remove(node.Id)) editor.Selection.Add(node.Id);
                drag.Click = false;
            }
            else
            {
                if (editor.Selection.Contains(node.Id)) drag.PressedId = node.Id;
                else editor.Select(new[] { node.Id });
                drag.Kind = CanvasDragKind.Move;
                drag.Ids = CanvasEdits.WithInside(board.Nodes, editor.Selection);
            }
        }
        else if (CanvasEdits.EdgeAt(board, canvasById, at.X, at.Y, 6 / canvasView.Scale) is { } edge)
        {
            editor.Select(Array.Empty<string>());
            editor.SelectedEdge = edge.Id;
            drag.Click = false;
        }
        else if (shift) drag.Kind = CanvasDragKind.Marquee;
        canvasCommentSpot = null;
        CanvasShowSelection();
        CanvasShowCommentTarget();
    }

    private void CanvasMoved(object sender, PointerRoutedEventArgs e)
    {
        if (canvasDrag is not { } drag || canvasBoard is not { } board) return;
        var screen = e.GetCurrentPoint(canvasSurface).Position;
        var dx = screen.X - drag.Start.X;
        var dy = screen.Y - drag.Start.Y;
        // A press that barely moves is a click, not a drag.
        if (!drag.Moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
        drag.Moved = true;
        var at = canvasView.ToCanvas(screen.X, screen.Y);
        switch (drag.Kind)
        {
            case CanvasDragKind.Pan:
                canvasView = drag.View.Moved(dx, dy);
                CanvasApplyView();
                return;
            case CanvasDragKind.Move:
                drag.Dx = Math.Round(dx / canvasView.Scale);
                drag.Dy = Math.Round(dy / canvasView.Scale);
                foreach (var id in drag.Ids)
                {
                    if (!canvasShown.TryGetValue(id, out var moving)) continue;
                    Canvas.SetLeft(moving.Element, moving.Node.X + drag.Dx);
                    Canvas.SetTop(moving.Element, moving.Node.Y + drag.Dy);
                }
                break;
            case CanvasDragKind.Resize:
                if (!canvasById.TryGetValue(drag.NodeId, out var node)) return;
                drag.Box = CanvasEdits.Resized(node.Box, at.X, at.Y);
                if (canvasShown.TryGetValue(node.Id, out var sized))
                {
                    sized.Element.Width = drag.Box.Width;
                    sized.Element.Height = drag.Box.Height;
                }
                break;
            case CanvasDragKind.Connect:
                drag.At = at;
                break;
            case CanvasDragKind.Marquee:
                var start = drag.View.ToCanvas(drag.Start.X, drag.Start.Y);
                drag.Box = new CanvasBox(Math.Min(start.X, at.X), Math.Min(start.Y, at.Y), Math.Abs(at.X - start.X), Math.Abs(at.Y - start.Y));
                break;
        }
        // The arrows follow their nodes while they move.
        // ponytail: all arrows in view are drawn again on every move; only the moved nodes' arrows if a big canvas drags slowly.
        if (drag.Kind is CanvasDragKind.Move or CanvasDragKind.Resize && canvasRealized is { } box) CanvasDrawEdges(board, box);
        CanvasShowSelection();
    }

    private void CanvasReleased(object sender, PointerRoutedEventArgs e)
    {
        if (canvasDrag is not { } drag) return;
        CanvasEndDrag();
        canvasSurface.ReleasePointerCapture(e.Pointer);
        var editor = CanvasEdit;
        if (!drag.Moved)
        {
            if (drag.PressedId is { } pressed) editor.Select(new[] { pressed });
            else if (drag.Click && drag.Kind == CanvasDragKind.Pan) editor.Select(Array.Empty<string>());
        }
        else if (canvasBoard is { } board)
        {
            switch (drag.Kind)
            {
                case CanvasDragKind.Pan:
                    return;
                case CanvasDragKind.Move:
                    editor.Move(drag.Ids.Where(canvasById.ContainsKey).ToDictionary(id => id, id => new CanvasPoint(canvasById[id].X + drag.Dx, canvasById[id].Y + drag.Dy)));
                    break;
                case CanvasDragKind.Resize:
                    editor.Resize(drag.NodeId, drag.Box);
                    break;
                case CanvasDragKind.Connect:
                    if (CanvasPlan.Hit(board.Nodes, drag.At.X, drag.At.Y) is { } to && to.Id != drag.NodeId) editor.Connect(drag.NodeId, to.Id, drag.Side);
                    break;
                case CanvasDragKind.Marquee:
                    editor.Select(CanvasEdits.Marquee(board.Nodes, drag.Box));
                    break;
            }
        }
        CanvasAfterEdit();
        // An edit that changed nothing leaves the arrows as the drag drew them.
        if (drag.Moved && canvasBoard is { } now && canvasRealized is { } box) CanvasDrawEdges(now, box);
    }

    /// Ends a drag and puts what it moved back where the canvas has it: the edit, if there is one,
    /// then draws it at its new place.
    private void CanvasEndDrag()
    {
        if (canvasDrag is not { } drag) return;
        canvasDrag = null;
        foreach (var id in drag.Ids.Append(drag.NodeId))
        {
            if (!canvasShown.TryGetValue(id, out var shown)) continue;
            Canvas.SetLeft(shown.Element, shown.Node.X);
            Canvas.SetTop(shown.Element, shown.Node.Y);
            shown.Element.Width = shown.Node.Width;
            shown.Element.Height = shown.Node.Height;
        }
    }

    /// The pointer went elsewhere mid-drag (another window took it): nothing is changed.
    private void CanvasCancelDrag()
    {
        if (canvasDrag is not { } drag) return;
        CanvasEndDrag();
        if (drag.Moved && canvasBoard is { } board && canvasRealized is { } box) CanvasDrawEdges(board, box);
        CanvasShowSelection();
    }

    /// A double-click edits what it is on: a node's text, an arrow's label, a work item in its
    /// panel. On empty space it adds a box there.
    private void CanvasDoubleTapped(Point screen)
    {
        if (canvasBoard is not { } board) return;
        var at = canvasView.ToCanvas(screen.X, screen.Y);
        if (CanvasPlan.Hit(board.Nodes, at.X, at.Y) is { } node)
        {
            if (node.Kind != "task") CanvasBeginText(node.Id);
            else if (!node.Missing && Model.Tasks.FirstOrDefault(task => task.Id == node.TaskId) is { } task) Model.Open(task);
        }
        else if (CanvasEdits.EdgeAt(board, canvasById, at.X, at.Y, 6 / canvasView.Scale) is { } edge) CanvasBeginLabel(edge);
        else CanvasAdd("shape", "", new CanvasPoint(Math.Round(at.X - 80), Math.Round(at.Y - 32)));
    }

    // MARK: Keys

    /// The keys that edit. True when the key was one of them.
    private bool CanvasEditKey(VirtualKey key)
    {
        if (canvasBoard is not { } board) return false;
        var editor = CanvasEdit;
        var ctrl = CtrlIsDown();
        var shift = MainWindow.ShiftIsDown();
        var has = editor.Selection.Count > 0;
        var step = shift ? 1 : 8;
        switch (key)
        {
            case VirtualKey.Z when ctrl && !shift: editor.Undo(); return true;
            case VirtualKey.Y when ctrl:
            case VirtualKey.Z when ctrl && shift: editor.Redo(); return true;
            case VirtualKey.D when ctrl && !shift: editor.Duplicate(); return true;
            case VirtualKey.G when ctrl && !shift: editor.Group(); return true;
            case VirtualKey.A when ctrl && !shift: editor.Select(board.Nodes.Select(node => node.Id)); return true;
            case VirtualKey.V when ctrl && !shift: _ = CanvasPaste(); return true;
            case VirtualKey.Delete or VirtualKey.Back when !ctrl && (has || editor.SelectedEdge is not null): editor.Delete(); return true;
            case VirtualKey.Left when !ctrl && has: editor.Nudge(-step, 0); return true;
            case VirtualKey.Right when !ctrl && has: editor.Nudge(step, 0); return true;
            case VirtualKey.Up when !ctrl && has: editor.Nudge(0, -step); return true;
            case VirtualKey.Down when !ctrl && has: editor.Nudge(0, step); return true;
            case VirtualKey.Escape when has || editor.SelectedEdge is not null: editor.Select(Array.Empty<string>()); return true;
            case VirtualKey.Enter or VirtualKey.F2 when !ctrl && canvasSelectedId is { } id:
                CanvasBeginText(id);
                return true;
            case VirtualKey.Enter or VirtualKey.F2 when !ctrl && editor.SelectedEdge is { } edgeId && board.Edges.FirstOrDefault(edge => edge.Id == edgeId) is { } arrow:
                CanvasBeginLabel(arrow);
                return true;
            default: return false;
        }
    }

    // MARK: Selection

    /// The frames around the selected nodes, the one node's corner and sides, the selected arrow,
    /// and what a drag is drawing. Sizes are in page pixels whatever the zoom.
    private void CanvasShowSelection()
    {
        canvasSelectionLayer.Children.Clear();
        if (canvasBoard is not { } board) return;
        var pixel = 1 / canvasView.Scale;
        var nodes = CanvasEdit.Selected();
        void Place(FrameworkElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            canvasSelectionLayer.Children.Add(element);
        }
        foreach (var node in nodes)
        {
            var around = CanvasBoxNow(node).Grown(4 * pixel);
            Place(new Border
            {
                Width = around.Width,
                Height = around.Height,
                BorderBrush = Ui.Accent,
                BorderThickness = new Thickness(2 * pixel),
                CornerRadius = new CornerRadius(6 * pixel),
            }, around.X, around.Y);
        }
        if (nodes.Count == 1 && canvasDrag?.Kind is not CanvasDragKind.Move)
        {
            var box = CanvasBoxNow(nodes[0]);
            // The sides an arrow is dragged from.
            foreach (var side in new[] { "top", "right", "bottom", "left" })
            {
                var anchor = CanvasPlan.Anchor(box, side);
                Place(new Ellipse { Width = 9 * pixel, Height = 9 * pixel, Fill = Ui.Solid(CanvasBase()), Stroke = Ui.Accent, StrokeThickness = 1.5 * pixel },
                    anchor.X - 4.5 * pixel, anchor.Y - 4.5 * pixel);
            }
            // The corner that resizes.
            Place(new Border { Width = 10 * pixel, Height = 10 * pixel, Background = Ui.Accent, BorderBrush = Ui.Solid(CanvasBase()), BorderThickness = new Thickness(1.5 * pixel), CornerRadius = new CornerRadius(2 * pixel) },
                box.Right - 5 * pixel, box.Bottom - 5 * pixel);
        }
        if (CanvasEdit.SelectedEdge is { } edgeId && board.Edges.FirstOrDefault(edge => edge.Id == edgeId) is { } arrow
            && canvasById.TryGetValue(arrow.From, out var from) && canvasById.TryGetValue(arrow.To, out var to))
        {
            var corners = new PointCollection();
            foreach (var corner in CanvasPlan.Route(arrow, CanvasBoxNow(from), CanvasBoxNow(to))) corners.Add(new Point(corner.X, corner.Y));
            canvasSelectionLayer.Children.Add(new Polyline { Points = corners, Stroke = Ui.Accent, StrokeThickness = 4 * pixel, Opacity = 0.55, StrokeLineJoin = PenLineJoin.Round });
        }
        if (canvasDrag is { Kind: CanvasDragKind.Connect, Moved: true } connecting && canvasById.TryGetValue(connecting.NodeId, out var start))
        {
            var leaves = CanvasPlan.Anchor(start.Box, connecting.Side);
            canvasSelectionLayer.Children.Add(new Line
            {
                X1 = leaves.X, Y1 = leaves.Y, X2 = connecting.At.X, Y2 = connecting.At.Y,
                Stroke = Ui.Accent, StrokeThickness = 2 * pixel, StrokeDashArray = new DoubleCollection { 4, 3 },
            });
        }
        if (canvasDrag is { Kind: CanvasDragKind.Marquee, Moved: true } marquee)
        {
            Place(new Border
            {
                Width = marquee.Box.Width,
                Height = marquee.Box.Height,
                BorderBrush = Ui.Accent,
                BorderThickness = new Thickness(pixel),
                Background = Ui.Solid(Ui.Token("blue", 0.10)),
            }, marquee.Box.X, marquee.Box.Y);
        }
        CanvasRefreshTools();
    }

    // MARK: The list's actions

    /// What the header shows over the list: New canvas, and the archived ones.
    private void CanvasListActions(StackPanel actions, bool compact)
    {
        if (Model.SelectedProject is not { } project) return;
        var archived = compact
            ? Ui.IconButton("\uE7B8", canvasShowArchived ? "Back to the canvases" : "Archived canvases", CanvasToggleArchived, 14)
            : Ui.Button(canvasShowArchived ? "Back to canvases" : "Archived", CanvasToggleArchived, glyph: "\uE7B8");
        actions.Children.Add(archived.Id("canvas-archived", canvasShowArchived ? "Back to the canvases" : "Archived canvases"));
        actions.Children.Add(Ui.Button("New canvas", () => CanvasNew(project), accent: true, glyph: "\uE710").Id("canvas-new", "New canvas"));
    }

    private void CanvasToggleArchived()
    {
        canvasShowArchived = !canvasShowArchived;
        shell.Invalidate();
    }

    private void CanvasNew(Project project)
    {
        canvasShowArchived = false;
        Model.Canvases.Create(project);
    }

    /// A card's menu: rename, copy, archive.
    private Button CanvasCardMenu(CanvasInfo canvas)
    {
        var button = Ui.IconButton("\uE712", "More", () => { }, 14);
        button.Flyout = Ui.LazyMenu(() => Ui.Menu(
            // Once the menu has closed: a flyout opened under it would close with it.
            Ui.Item("Rename…", () => button.DispatcherQueue.TryEnqueue(() => CanvasRename(button, canvas)), id: $"canvas-rename-{canvas.Id}"),
            Ui.Item("Duplicate", () => Model.Canvases.Duplicate(canvas.Id), id: $"canvas-duplicate-{canvas.Id}"),
            Ui.Separator(),
            Ui.Item("Archive", () => Model.Canvases.Archive(canvas.Id), id: $"canvas-archive-{canvas.Id}")));
        return button.Id($"canvas-menu-{canvas.Id}", $"More for {canvas.Name}");
    }

    private void CanvasRename(FrameworkElement anchor, CanvasInfo canvas)
    {
        var name = new TextBox { Text = canvas.Name, Width = 240 }.Id("canvas-rename-name", "Canvas name");
        Flyout? flyout = null;
        void Save()
        {
            Model.Canvases.Rename(canvas.Id, name.Text);
            flyout?.Hide();
        }
        name.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            Save();
            e.Handled = true;
        };
        var content = Ui.Column(8, name, Ui.Button("Rename", Save, accent: true).Id("canvas-rename-save", "Rename"));
        flyout = new Flyout { Content = content };
        Cursors.Watch(content);
        flyout.Opened += (_, _) => { name.Focus(FocusState.Programmatic); name.SelectAll(); };
        flyout.ShowAt(anchor);
    }

    /// The archived canvases, each with Restore and Delete.
    private FrameworkElement CanvasArchivedList(Project project)
    {
        var canvases = Model.Canvases.Archived(project);
        if (canvases.Count == 0)
        {
            return Ui.Unavailable("\uE7B8", "No Archived Canvases", "An archived canvas leaves the list and keeps everything. It can be restored from here.")
                .Margin(0, 80, 0, 0).Id("canvas-archived-empty", "No archived canvases");
        }
        var cards = new List<FrameworkElement>();
        foreach (var canvas in canvases)
        {
            var name = Ui.BodyStrong(canvas.Name);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            // Deleting has no Undo: it is asked once more, in a flyout on the button.
            var delete = Ui.Button("Delete…", () => { });
            delete.Id($"canvas-delete-{canvas.Id}", $"Delete {canvas.Name}");
            var ask = new Flyout();
            var sure = Ui.Text($"Delete '{canvas.Name}' for good, with its comments and History? This can't be undone.", 13, null, null, wrap: true);
            sure.MaxWidth = 260;
            ask.Content = Ui.Column(8, sure, Ui.Button("Delete", () =>
            {
                ask.Hide();
                Model.Canvases.Delete(canvas.Id);
            }, accent: true).Id($"canvas-delete-yes-{canvas.Id}", "Delete for good"));
            Cursors.Watch((UIElement)ask.Content);
            delete.Flyout = ask;
            var card = Ui.Card(Ui.Column(10,
                Ui.Columns("*,auto", name, Ui.Caption(canvas.Id).Margin(8, 0, 0, 0)),
                Ui.Caption(CanvasPlan.Counts(canvas)),
                Ui.Row(8, Ui.Button("Restore", () => Model.Canvases.Archive(canvas.Id, archived: false)).Id($"canvas-restore-{canvas.Id}", $"Restore {canvas.Name}"), delete)));
            cards.Add(card.Id($"canvas-card-{canvas.Id}", $"{canvas.Name}, archived"));
        }
        return CardGrid(cards, 260).Id("canvas-archived-page", "Archived canvases");
    }
}
