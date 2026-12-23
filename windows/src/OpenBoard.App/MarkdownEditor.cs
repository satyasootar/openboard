using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace OpenBoard.App;

/// <summary>
/// A description field: Markdown text under a toolbar. While it has the focus the text is edited in
/// a <see cref="RichEditBox"/> that holds the Markdown itself with its markers hidden on every line
/// (so what is saved is what is in the box, and a field that is only opened saves nothing new);
/// otherwise the formatted view shows it, with its code panels, checkboxes, and links. What a
/// button or a key does to the text is <see cref="MarkdownEdit"/> in Core; this only applies it.
/// </summary>
public sealed class MarkdownEditor
{
    private const string BodyFont = "Segoe UI Variable Text, Segoe UI";
    private const double BodySize = 14;
    // The box takes its sizes in points and the formatted view in pixels (96 to the inch). Without
    // this the text grew by a third on the click that starts editing.
    private const float Points = 0.75f;
    private const float BulletTab = 12f;
    private const VirtualKey Period = (VirtualKey)190;
    private const MdFormats Blocks = MdFormats.Heading1 | MdFormats.Heading2 | MdFormats.Heading3 | MdFormats.Bullet
        | MdFormats.Numbered | MdFormats.Check | MdFormats.Quote | MdFormats.CodeBlock;

    private readonly MainWindow shell;
    private readonly string name;
    private readonly Grid root = new();
    private readonly Grid surface = new();
    // A click on a button leaves the focus, and so the selection, in the text; Tab reaches the bar
    // and the arrow keys move along it. Buttons that don't fit fold into its More menu by themselves.
    private readonly CommandBar bar = new()
    {
        DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Left,
        Background = Ui.Transparent,
    };
    private readonly List<(AppBarToggleButton Button, MdFormats On)> toggles = new();
    private readonly AppBarToggleButton paragraph;
    private readonly AppBarButton image;
    private Action? attachImage;
    private readonly RichEditBox box = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        IsSpellCheckEnabled = true,
        DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
        ClipboardCopyFormat = RichEditClipboardFormat.PlainText,
        Padding = new Thickness(10, 8, 10, 8),
    };
    private readonly Border preview = new() { Padding = new Thickness(11, 9, 11, 9), CornerRadius = new CornerRadius(4), MinHeight = 34 };
    private readonly List<(string Text, int Start, int Length)> undo = new();
    private readonly List<(string Text, int Start, int Length)> redo = new();
    /// The Markdown being edited; its lines end with \n.
    private string text = "";
    /// The text as it was set and what `text` was then: a field nobody typed in gives back exactly
    /// what it was given (CRLF line ends and all), so opening an item never changes its notes.
    private string given = "", givenText = "";
    /// What the box holds, as last read from it.
    private string shown = "";
    /// What each line of the box was last styled as: only lines that changed are styled again.
    private List<string> styled = new();
    private bool styling;
    private bool editing;
    private bool linking;
    private bool keyDown;
    /// Where a click put the caret inside a line's marker: on a checklist line, the click was on its box.
    private int clickedMarker = -1, clickedCaret = -1;
    private DateTime lastTyping;

    public event Action? Changed;
    public event Action? FocusLost;

    public FrameworkElement Element => root;
    /// The formatting bar. It is the first row of <see cref="Element"/> unless the editor was made
    /// with a detached toolbar, for a host that scrolls or folds the text under it.
    public FrameworkElement Toolbar => bar;
    /// True while the text or its toolbar has the focus: the host must not replace the text then.
    public bool IsFocused => editing;

    public string Placeholder
    {
        get => box.PlaceholderText;
        set => box.PlaceholderText = value;
    }

    public double MinEditorHeight
    {
        get => box.MinHeight;
        set
        {
            box.MinHeight = value;
            preview.MinHeight = value;
        }
    }

    /// Attaches an image to what this field describes. The Image button is there only when this is set.
    public Action? AttachImage
    {
        get => attachImage;
        set
        {
            attachImage = value;
            if (value is null) bar.PrimaryCommands.Remove(image);
            else if (!bar.PrimaryCommands.Contains(image)) bar.PrimaryCommands.Add(image);
        }
    }

    private void UseDescriptionStyle()
    {
        var inset = new Thickness(16, 12, 16, 12);
        preview.Padding = inset;
        preview.Background = Ui.Transparent;
        box.Padding = inset;
        box.FontSize = BodySize;
        box.BorderThickness = new Thickness(0);
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = Ui.Transparent;
            box.Resources["TextControlBorderBrush" + state] = Ui.Transparent;
        }
        box.Id("sheet-description-input", "Description");
    }

    public MarkdownEditor(MainWindow shell, bool framedDescription = false, string inputId = "notes-input", string inputName = "Notes", bool detachedToolbar = false)
    {
        this.shell = shell;
        if (framedDescription) (inputId, inputName) = ("sheet-description-input", "Description");
        name = inputId.EndsWith("-input", StringComparison.Ordinal) ? inputId[..^"-input".Length] : inputId;
        if (framedDescription) UseDescriptionStyle();
        else box.Id(inputId, inputName);

        bar.Id($"{name}-toolbar", $"{inputName} formatting");
        paragraph = Toggle("paragraph", "Paragraph", "Ctrl+Alt+0", Letters("¶"), MdFormats.None, () => Run((t, s, l) => MarkdownEdit.Block(t, s, l, MdBlock.Paragraph)));
        Block("heading-1", "Heading 1", "Ctrl+Alt+1", Letters("H1"), MdFormats.Heading1, MdBlock.Heading1);
        Block("heading-2", "Heading 2", "Ctrl+Alt+2", Letters("H2"), MdFormats.Heading2, MdBlock.Heading2);
        Block("heading-3", "Heading 3", "Ctrl+Alt+3", Letters("H3"), MdFormats.Heading3, MdBlock.Heading3);
        bar.PrimaryCommands.Add(new AppBarSeparator());
        Mark("bold", "Bold", "Ctrl+B", Ui.Icon("\uE8DD"), MdFormats.Bold, MdMark.Bold);
        Mark("italic", "Italic", "Ctrl+I", Ui.Icon("\uE8DB"), MdFormats.Italic, MdMark.Italic);
        Mark("strikethrough", "Strikethrough", "Ctrl+Shift+X", Ui.Icon("\uEDE0"), MdFormats.Strike, MdMark.Strike);
        bar.PrimaryCommands.Add(new AppBarSeparator());
        Block("bulleted-list", "Bulleted list", "Ctrl+Shift+8", Ui.Icon("\uE8FD"), MdFormats.Bullet, MdBlock.Bullet);
        Block("numbered-list", "Numbered list", "Ctrl+Shift+7", Letters("1."), MdFormats.Numbered, MdBlock.Numbered);
        Block("checklist", "Checklist", "Ctrl+Shift+9", Ui.Icon("\uE9D5"), MdFormats.Check, MdBlock.Check);
        Block("quote", "Quote", "Ctrl+Shift+.", Letters("\u201C"), MdFormats.Quote, MdBlock.Quote);
        bar.PrimaryCommands.Add(new AppBarSeparator());
        Toggle("link", "Link", "Ctrl+Shift+K", Ui.Icon("\uE71B"), MdFormats.Link, EditLink);
        image = new AppBarButton { Label = "Image", Icon = Ui.Icon("\uE8B9"), AllowFocusOnInteraction = false }
            .Id($"{name}-format-image", "Attach an image").Tip("Attach an image to this work item");
        image.Click += (_, _) => attachImage?.Invoke();
        More("code", "Inline code", "Ctrl+E", (t, s, l) => MarkdownEdit.Mark(t, s, l, MdMark.Code));
        More("code-block", "Code block", "", MarkdownEdit.CodeBlock);
        More("rule", "Horizontal rule", "", MarkdownEdit.Rule);

        surface.Children.Add(preview);
        surface.Children.Add(box);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        if (!detachedToolbar) root.Children.Add(bar);
        Grid.SetRow(surface, 1);
        root.Children.Add(surface);

        box.Document.UndoLimit = 0;
        box.TextChanged += (_, _) => SyncText();
        box.SelectionChanged += (_, _) => OnSelectionChanged();
        box.GotFocus += (_, _) =>
        {
            keyDown = false;
            if (!editing)
            {
                editing = true;
                ShowMode();
            }
            ShowFormats();
        };
        // The toolbar and its menus are part of the field: editing ends when the focus has left them too.
        box.LostFocus += (_, _) => EndEditingIfLeft();
        bar.LostFocus += (_, _) => EndEditingIfLeft();
        bar.Closed += (_, _) => EndEditingIfLeft();
        box.Paste += OnPaste;
        box.PreviewKeyDown += OnKeyDown;
        box.PreviewKeyUp += (_, _) => keyDown = false;
        box.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, _) => ToggleClickedCheck()), true);
        preview.Tapped += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && IsInteractive(source)) return;
            BeginEditing(e.GetPosition(box));
        };
        if (!framedDescription) preview.PointerEntered += (_, _) => preview.Background = Ui.SubtleSecondary;
        preview.PointerExited += (_, _) => preview.Background = Ui.Transparent;
        ShowMode();
    }

    public string Text
    {
        get => text == givenText ? given : text;
        set
        {
            var next = value ?? "";
            if (next == Text && (editing || preview.Child is not null)) return;
            given = next;
            text = givenText = next.Replace("\r\n", "\n").Replace('\r', '\n');
            undo.Clear();
            redo.Clear();
            styling = true;
            try
            {
                box.Document.SetText(TextSetOptions.None, text);
                box.Document.Selection.SetRange(text.Length, text.Length);
            }
            finally
            {
                styling = false;
            }
            shown = BoxText();
            styled.Clear();
            ShowMode();
        }
    }

    public void RefreshTheme()
    {
        if (editing || text.Length == 0) Restyle(all: true);
        else RenderPreview();
    }

    private void ShowMode()
    {
        var showsEditor = editing || text.Length == 0;
        box.Opacity = showsEditor ? 1 : 0;
        box.IsHitTestVisible = showsEditor;
        box.IsTabStop = true;
        // Keep the focusable hidden editor from setting the preview's scroll extent.
        box.MaxHeight = showsEditor ? double.PositiveInfinity : preview.MinHeight;
        preview.Visibility = showsEditor ? Visibility.Collapsed : Visibility.Visible;
        if (!showsEditor) RenderPreview();
        else Restyle(all: true);
        ShowFormats();
    }

    private void BeginEditing(Windows.Foundation.Point at)
    {
        editing = true;
        ShowMode();
        box.Focus(FocusState.Pointer);
        Select(text.Length, text.Length);
        // Put the caret where the click was, once the box has its full height. The two views lay
        // their lines out alike, not identically (a code block's panel is taller), so it lands near.
        box.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!editing) return;
            try
            {
                var caret = Math.Min(box.Document.GetRangeFromPoint(at, PointOptions.ClientCoordinates).StartPosition, text.Length);
                caret = Math.Max(caret, MarkdownEdit.ContentStart(text, caret).ContentStart);
                Select(caret, caret);
                ShowFormats();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // No layout to ask yet: the caret stays at the end.
            }
        });
    }

    private void EndEditingIfLeft() => root.DispatcherQueue.TryEnqueue(() =>
    {
        // An open More menu or link box holds the focus for the field.
        if (!editing || bar.IsOpen || linking || FocusIsInside()) return;
        editing = false;
        keyDown = false;
        ShowMode();
        FocusLost?.Invoke();
    });

    private bool FocusIsInside()
    {
        if (root.XamlRoot is null) return false;
        for (var node = FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, box) || ReferenceEquals(node, bar)) return true;
        }
        return false;
    }

    private static bool IsInteractive(DependencyObject source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or CheckBox) return true;
            if (node is Border { Tag: "preview" }) return false;
        }
        return false;
    }


    private static FontIcon Letters(string letters) => new()
    {
        Glyph = letters,
        FontFamily = new FontFamily(BodyFont),
        FontWeight = FontWeights.SemiBold,
    };

    private AppBarToggleButton Toggle(string key, string label, string shortcut, IconElement icon, MdFormats on, Action click)
    {
        var button = new AppBarToggleButton { Label = label, Icon = icon, AllowFocusOnInteraction = false, KeyboardAcceleratorTextOverride = shortcut }
            .Id($"{name}-format-{key}", label).Tip($"{label} ({shortcut})");
        button.Click += (_, _) => click();
        bar.PrimaryCommands.Add(button);
        if (on != MdFormats.None) toggles.Add((button, on));
        return button;
    }

    private void Block(string key, string label, string shortcut, IconElement icon, MdFormats on, MdBlock block) =>
        Toggle(key, label, shortcut, icon, on, () => Run((t, s, l) => MarkdownEdit.Block(t, s, l, block)));

    private void Mark(string key, string label, string shortcut, IconElement icon, MdFormats on, MdMark mark) =>
        Toggle(key, label, shortcut, icon, on, () => Run((t, s, l) => MarkdownEdit.Mark(t, s, l, mark)));

    private void More(string key, string label, string shortcut, Func<string, int, int, MdEdit> edit)
    {
        var button = new AppBarButton { Label = label, KeyboardAcceleratorTextOverride = shortcut }.Id($"{name}-format-{key}", label);
        button.Click += (_, _) => Run(edit);
        bar.SecondaryCommands.Add(button);
    }

    /// A toolbar button: the edit goes on the selection, and the focus goes (back) to the text.
    private void Run(Func<string, int, int, MdEdit> edit)
    {
        if (!editing)
        {
            editing = true;
            ShowMode();
        }
        var (start, length) = Selection();
        Apply(edit(text, start, length));
        box.Focus(FocusState.Programmatic);
    }

    /// The buttons show as on for the formatting the caret is in.
    private void ShowFormats()
    {
        var formats = MdFormats.None;
        if (editing)
        {
            var selection = box.Document.Selection;
            var start = Math.Min(selection.StartPosition, text.Length);
            formats = MarkdownEdit.Formats(text, start, Math.Min(selection.EndPosition, text.Length) - start);
        }
        foreach (var (button, on) in toggles) button.IsChecked = formats.HasFlag(on);
        paragraph.IsChecked = editing && (formats & Blocks) == 0;
    }

    /// A link's address is hidden in the text, so it is typed and changed here.
    private void EditLink()
    {
        if (!editing)
        {
            editing = true;
            ShowMode();
        }
        var (start, length) = Selection();
        var address = new TextBox
        {
            PlaceholderText = "https://",
            Width = 280,
            Text = MarkdownEdit.LinkAt(text, start, length)?.Address ?? "",
        }.Id($"{name}-link-address", "Link address");
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
        void Set(string value)
        {
            Apply(MarkdownEdit.Link(text, start, length, value));
            flyout.Hide();
        }
        var apply = Ui.Button("Apply", () => Set(address.Text), accent: true).Id($"{name}-link-apply");
        var remove = Ui.Button("Remove link", () => Set("")).Id($"{name}-link-remove");
        remove.IsEnabled = address.Text.Length > 0;
        address.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Set(address.Text);
        };
        var content = Ui.Column(8, address, Ui.Row(8, apply, remove));
        Cursors.Watch(content);
        flyout.Content = content;
        flyout.Closed += (_, _) =>
        {
            linking = false;
            box.Focus(FocusState.Programmatic);
            ShowFormats();
        };
        linking = true;
        // After the More menu, when the button was in it, has closed and given the focus back.
        root.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                flyout.ShowAt(bar);
            }
            catch (Exception)
            {
                // The bar is not on screen: without this the field would count as focused for good.
                linking = false;
                EndEditingIfLeft();
            }
        });
    }

    /// A click on a checklist line's `[ ]` put the caret in the line's marker: it toggles the box.
    private void ToggleClickedCheck()
    {
        var at = clickedMarker;
        clickedMarker = -1;
        if (at < 0 || MarkdownEdit.CheckAt(text, at) is not { } check) return;
        var (start, length) = Selection();
        Apply(new MdEdit(MarkdownStyler.ToggleCheck(text, check.LineStart, check.CheckIndex), start, length));
    }


    private string BoxText()
    {
        box.Document.GetText(TextGetOptions.None, out var raw);
        if (raw.EndsWith('\r')) raw = raw[..^1];
        return raw.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// The selection, in the text as the box has it now.
    private (int Start, int Length) Selection()
    {
        SyncText();
        var selection = box.Document.Selection;
        var start = Math.Min(selection.StartPosition, text.Length);
        return (start, Math.Min(selection.EndPosition, text.Length) - start);
    }

    /// Sets the selection without it counting as the user moving the caret. `active` is the end that moves.
    private void Select(int anchor, int active)
    {
        styling = true;
        try
        {
            box.Document.Selection.SetRange(anchor, active);
        }
        finally
        {
            styling = false;
        }
    }

    /// Puts new text in the box by replacing only the part that differs, so the rest keeps its
    /// layout and styling, then styles the lines that changed.
    private void SetBox(string value, int start, int length)
    {
        var (from, tail) = Difference(shown, value);
        styling = true;
        try
        {
            if (from < shown.Length - tail || from < value.Length - tail)
            {
                box.Document.GetRange(from, shown.Length - tail).SetText(TextSetOptions.None, value[from..(value.Length - tail)].Replace('\n', '\r'));
            }
            box.Document.Selection.SetRange(start, start + length);
        }
        finally
        {
            styling = false;
        }
        text = value;
        shown = BoxText();
        Restyle(changedFrom: from, changedTo: value.Length - tail);
        ShowFormats();
    }

    /// How two texts differ: the length of what they start with in common, and of what they end with.
    private static (int From, int Tail) Difference(string before, string after)
    {
        var from = 0;
        var limit = Math.Min(before.Length, after.Length);
        while (from < limit && before[from] == after[from]) from++;
        var tail = 0;
        while (tail < limit - from && before[^(tail + 1)] == after[^(tail + 1)]) tail++;
        // Never between the two halves of one character.
        if (from > 0 && char.IsHighSurrogate(before[from - 1])) from--;
        if (tail > 0 && char.IsLowSurrogate(before[^tail])) tail--;
        return (from, tail);
    }

    /// Takes what was typed in the box. Typing moves the caret before the box tells of its new
    /// text, so everything that reads the selection asks for this first.
    private void SyncText()
    {
        if (styling) return;
        var current = BoxText();
        if (current == shown) return;
        var now = DateTime.UtcNow;
        if (undo.Count == 0 || now - lastTyping > TimeSpan.FromSeconds(1)) Remember(undo, text);
        lastTyping = now;
        redo.Clear();
        var (from, tail) = Difference(shown, current);
        text = shown = current;
        Restyle(changedFrom: from, changedTo: current.Length - tail);
        Changed?.Invoke();
    }

    private void OnSelectionChanged()
    {
        if (styling) return;
        SyncText();
        var selection = box.Document.Selection;
        var start = Math.Min(selection.StartPosition, text.Length);
        var end = Math.Min(selection.EndPosition, text.Length);
        // Moving the caret below can itself come back here: only another selection forgets the click.
        if (start != end || start != clickedCaret) clickedMarker = -1;
        // A line's marker is hidden (or, as a number or a checkbox, not text to type in): the caret
        // and a selection inside one line start after it.
        // Not when everything is selected (Ctrl+A): deleting that empties the field, marker and all.
        var (_, contentStart) = MarkdownEdit.ContentStart(text, start);
        var lineEnd = text.IndexOf('\n', start);
        if (start < contentStart && end <= (lineEnd < 0 ? text.Length : lineEnd) && !(start == 0 && end == text.Length && end > contentStart))
        {
            if (start == end && !keyDown) (clickedMarker, clickedCaret) = (start, contentStart);
            end = Math.Max(end, contentStart);
            if (selection.Options.HasFlag(SelectionOptions.StartActive)) Select(end, contentStart);
            else Select(contentStart, end);
        }
        ShowFormats();
    }

    private void Remember(List<(string, int, int)> stack, string value)
    {
        var selection = box.Document.Selection;
        stack.Add((value, Math.Min(selection.StartPosition, value.Length), 0));
        if (stack.Count > 200) stack.RemoveAt(0);
    }

    /// An edit made by a key or a button, as one step to undo.
    private void Apply(MdEdit edit)
    {
        if (edit.Text == text)
        {
            Select(edit.Start, edit.Start + edit.Length);
            ShowFormats();
            return;
        }
        Remember(undo, text);
        redo.Clear();
        lastTyping = DateTime.MinValue;
        SetBox(edit.Text, edit.Start, edit.Length);
        Changed?.Invoke();
    }

    private void Step(List<(string Text, int Start, int Length)> from, List<(string Text, int Start, int Length)> to)
    {
        SyncText();
        if (from.Count == 0) return;
        var (value, start, length) = from[^1];
        from.RemoveAt(from.Count - 1);
        Remember(to, text);
        lastTyping = DateTime.MinValue;
        SetBox(value, Math.Min(start, value.Length), length);
        Changed?.Invoke();
    }

    private async void OnPaste(object sender, TextControlPasteEventArgs e)
    {
        e.Handled = true;
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text)) return;
        var pasted = (await content.GetTextAsync()).Replace("\r\n", "\n").Replace('\r', '\n');
        var (start, length) = Selection();
        Apply(MarkdownEdit.Insert(text, start, length, pasted));
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        keyDown = true;
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var alt = IsDown(VirtualKey.Menu);
        var (start, length) = Selection();
        MdEdit? edit = null;
        if (!ctrl && !alt)
        {
            // Enter, Backspace, and Delete know about the hidden markers; when they have nothing to
            // add (null), the box does what it always does.
            edit = e.Key switch
            {
                VirtualKey.Enter => MarkdownEdit.Enter(text, start, length),
                VirtualKey.Back => MarkdownEdit.Backspace(text, start, length),
                VirtualKey.Delete when !shift => MarkdownEdit.Delete(text, start, length),
                _ => null,
            };
            if (e.Key == VirtualKey.Left) e.Handled = LeaveLineLeftwards(shift);
        }
        else if (ctrl && alt)
        {
            // AltGr is Ctrl with the right Alt, and types characters: only the left Alt is a shortcut here.
            if (IsDown(VirtualKey.RightMenu)) return;
            MdBlock? block = e.Key switch
            {
                VirtualKey.Number0 => MdBlock.Paragraph,
                VirtualKey.Number1 => MdBlock.Heading1,
                VirtualKey.Number2 => MdBlock.Heading2,
                VirtualKey.Number3 => MdBlock.Heading3,
                _ => null,
            };
            if (block is { } kind) edit = MarkdownEdit.Block(text, start, length, kind);
        }
        else if (ctrl)
        {
            switch (e.Key)
            {
                case VirtualKey.B when !shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Bold);
                    break;
                case VirtualKey.I when !shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Italic);
                    break;
                case VirtualKey.X when shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Strike);
                    break;
                case VirtualKey.E when !shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Code);
                    break;
                case VirtualKey.Number7 when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Numbered);
                    break;
                case VirtualKey.Number8 when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Bullet);
                    break;
                case VirtualKey.Number9 when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Check);
                    break;
                case Period when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Quote);
                    break;
                case VirtualKey.K when shift:
                    EditLink();
                    e.Handled = true;
                    break;
                case VirtualKey.Z when !shift:
                    Step(undo, redo);
                    e.Handled = true;
                    break;
                case VirtualKey.Y:
                case VirtualKey.Z when shift:
                    Step(redo, undo);
                    e.Handled = true;
                    break;
                case VirtualKey.U:
                    e.Handled = true;
                    break;
                case VirtualKey.Left:
                    e.Handled = LeaveLineLeftwards(shift);
                    break;
            }
        }
        if (edit is not { } change) return;
        Apply(change);
        e.Handled = true;
    }

    /// Left from the start of a line's text goes to the end of the line above: the marker in
    /// between is not a place for the caret, and without this the caret would stop at it.
    private bool LeaveLineLeftwards(bool extend)
    {
        var selection = box.Document.Selection;
        var start = Math.Min(selection.StartPosition, text.Length);
        var end = Math.Min(selection.EndPosition, text.Length);
        // With a selection, only Shift+Left at its moving start end is this case.
        if (start != end && !(extend && selection.Options.HasFlag(SelectionOptions.StartActive))) return false;
        var (lineStart, contentStart) = MarkdownEdit.ContentStart(text, start);
        if (start > contentStart || contentStart == lineStart || lineStart == 0) return false;
        Select(extend ? end : lineStart - 1, lineStart - 1);
        ShowFormats();
        return true;
    }


    private static Color ColorOf(MdColor color) => color switch
    {
        MdColor.Secondary => ((SolidColorBrush)Ui.TextSecondary).Color,
        MdColor.Tertiary => ((SolidColorBrush)Ui.TextTertiary).Color,
        MdColor.Accent or MdColor.Link => ((SolidColorBrush)Ui.AccentText).Color,
        MdColor.Purple => Ui.Token("purple"),
        MdColor.Pink => Ui.Token("pink"),
        MdColor.Teal => Ui.Token("teal"),
        MdColor.Blue => Ui.Token("blue"),
        MdColor.Orange => Ui.Token("orange"),
        _ => Ui.Token("red"),
    };

    internal static Brush BrushOf(MdColor color) => Ui.Solid(ColorOf(color));

    /// Styles the box's lines from the Markdown in them, with every marker hidden. A line is styled
    /// again only when it changed (its text, or whether it is in a code block), or all of them are.
    /// `changedFrom` to `changedTo` is where the text was changed, when that is known.
    private void Restyle(bool all = false, int changedFrom = -1, int changedTo = -1)
    {
        var result = MarkdownStyler.Style(text, null);
        var lines = result.Lines;
        var keys = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            keys.Add($"{line.CodeBlock > 0}|{line.IsFence}|{line.Language}|{line.Start == 0}|{text.AsSpan(line.Start, line.Length)}");
        }
        var first = 0;
        var same = 0;
        if (!all && styled.Count > 0)
        {
            var limit = Math.Min(keys.Count, styled.Count);
            while (first < limit && keys[first] == styled[first]) first++;
            while (same < limit - first && keys[^(same + 1)] == styled[^(same + 1)]) same++;
        }
        styled = keys;
        var last = keys.Count - same;
        if (first >= last) (first, last) = (keys.Count, 0);
        // And the lines the change itself was in: among lines that read the same, the new
        // characters can be in another one than the comparison above picks.
        for (var index = 0; changedFrom >= 0 && index < lines.Count; index++)
        {
            if (lines[index].Start > changedTo || lines[index].Start + lines[index].Length < changedFrom) continue;
            (first, last) = (Math.Min(first, index), Math.Max(last, index + 1));
        }
        if (first >= last) return;

        // Each line's spans: the styler gives them in the order of the lines.
        var spans = new List<MdSpan>[lines.Count];
        var next = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            spans[index] = new List<MdSpan>();
            var limit = index + 1 < lines.Count ? lines[index + 1].Start : int.MaxValue;
            while (next < result.Spans.Count && result.Spans[next].Start < limit) spans[index].Add(result.Spans[next++]);
        }

        var document = box.Document;
        styling = true;
        try
        {
            document.BatchDisplayUpdates();
            try
            {
                for (var index = first; index < last; index++) StyleLine(document, lines[index], spans[index]);
            }
            finally
            {
                document.ApplyDisplayUpdates();
            }
            for (var index = first; index < last; index++) ApplyHangingIndent(document, lines[index]);
        }
        finally
        {
            styling = false;
        }
    }

    private void StyleLine(RichEditTextDocument document, MdLine line, List<MdSpan> spans)
    {
        var end = line.Start + line.Length;
        // With its paragraph mark, so an empty line has the right height and what is typed at its
        // end starts from plain text.
        var whole = document.GetRange(line.Start, Math.Min(end + 1, text.Length + 1));
        var format = whole.CharacterFormat;
        format.Name = BodyFont;
        format.Size = (float)BodySize * Points;
        format.Bold = FormatEffect.Off;
        format.Italic = FormatEffect.Off;
        format.Strikethrough = FormatEffect.Off;
        format.Hidden = FormatEffect.Off;
        format.Underline = UnderlineType.None;
        format.ForegroundColor = Ui.TextPrimaryColor;
        format.BackgroundColor = Microsoft.UI.Colors.Transparent;
        whole.ParagraphFormat.SpaceBefore = 0;
        whole.ParagraphFormat.SpaceAfter = 2 * Points;
        whole.ParagraphFormat.ListType = MarkerType.None;
        whole.ParagraphFormat.SetIndents(0, 0, 0);
        // Opaque grays: the rich edit control drops a color's alpha, so a faint black drew as
        // solid black in the light theme and a faint white as nothing in the dark one. These
        // are what the formatted view's shading comes to on the field's background.
        var codeBackground = Ui.IsDark ? Ui.Argb(0xFF, 0x46, 0x46, 0x46) : Ui.Argb(0xFF, 0xEE, 0xEE, 0xEE);

        var range = document.GetRange(line.Start, end);
        if (line.HeadingLevel > 0)
        {
            whole.CharacterFormat.Size = (float)MarkdownStyler.HeadingSizes[line.HeadingLevel - 1] * Points;
            whole.CharacterFormat.Weight = 600;
            whole.ParagraphFormat.SpaceBefore = line.Start == 0 ? 0 : 6 * Points;
            whole.ParagraphFormat.SpaceAfter = 4 * Points;
        }
        if (line.CodeBlock > 0)
        {
            whole.CharacterFormat.Name = Ui.MonoFont;
            whole.CharacterFormat.Size = 13 * Points;
            if (line.Length > 0) range.CharacterFormat.BackgroundColor = codeBackground;
        }
        if (line.IsQuote) range.CharacterFormat.ForegroundColor = ((SolidColorBrush)Ui.TextSecondary).Color;
        if (line.IsRule) range.CharacterFormat.ForegroundColor = ((SolidColorBrush)Ui.TextTertiary).Color;
        if (line.Symbol != MdSymbol.None)
        {
            var marker = document.GetRange(line.Start, line.Start + line.SymbolLength);
            marker.CharacterFormat.ForegroundColor = ((SolidColorBrush)Ui.AccentText).Color;
            marker.CharacterFormat.Bold = FormatEffect.On;
        }
        foreach (var span in spans)
        {
            if (span.Length <= 0) continue;
            var character = document.GetRange(span.Start, span.Start + span.Length).CharacterFormat;
            // A code block's ``` lines stay in sight while editing: they are how the block is seen and removed.
            if (span.Style.HasFlag(MdStyle.Hidden) && !line.IsFence) character.Hidden = FormatEffect.On;
            if (span.Style.HasFlag(MdStyle.Bold)) character.Weight = 600;
            if (span.Style.HasFlag(MdStyle.Italic)) character.Italic = FormatEffect.On;
            if (span.Style.HasFlag(MdStyle.Strike)) character.Strikethrough = FormatEffect.On;
            if (span.Style.HasFlag(MdStyle.Code))
            {
                character.Name = Ui.MonoFont;
                character.Size = 13 * Points;
                character.BackgroundColor = codeBackground;
                character.ForegroundColor = ColorOf(MdColor.Pink);
            }
            if (span.Style.HasFlag(MdStyle.Mono)) character.Name = Ui.MonoFont;
            if (span.Style.HasFlag(MdStyle.Small)) character.Size = 11 * Points;
            if (span.Color is { } color) character.ForegroundColor = ColorOf(color);
            if (span.Link is not null) character.Underline = UnderlineType.Single;
        }
        // The styler hides a list marker (the Mac app draws a bullet or a box in its place). Here
        // the box draws the bullet itself, and a checklist keeps its [ ], which a click toggles.
        if (line.Symbol == MdSymbol.Bullet)
        {
            document.GetRange(line.Start, line.Start + line.SymbolLength).CharacterFormat.Hidden = FormatEffect.On;
            var indent = text.Substring(line.Start, line.Length).TakeWhile(char.IsWhiteSpace).Count();
            range.ParagraphFormat.ListType = MarkerType.Bullet;
            range.ParagraphFormat.ListTab = BulletTab;
            range.ParagraphFormat.SetIndents(-BulletTab, indent * 6 * Points + 3 + BulletTab, 0);
        }
        else if (line.CheckIndex >= 0)
        {
            var mark = document.GetRange(line.Start + line.CheckIndex - 1, line.Start + line.SymbolLength);
            mark.CharacterFormat.Hidden = FormatEffect.Off;
            mark.CharacterFormat.Name = Ui.MonoFont;
            mark.CharacterFormat.Weight = 400;
        }
    }


    private void RenderPreview()
    {
        var result = MarkdownStyler.Style(text, null);
        var column = new StackPanel { Spacing = 2 };
        var lines = result.Lines;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.CodeBlock > 0)
            {
                var block = line.CodeBlock;
                var codeLines = new List<MdLine>();
                var language = line.Language;
                while (index < lines.Count && lines[index].CodeBlock == block)
                {
                    if (!lines[index].IsFence) codeLines.Add(lines[index]);
                    else if (lines[index].Language.Length > 0) language = lines[index].Language;
                    index++;
                }
                index--;
                column.Children.Add(CodePanel(result, codeLines, language, result.CodeBlocks.GetValueOrDefault(block, "")));
                continue;
            }
            if (line.IsRule)
            {
                column.Children.Add(new Border { Height = 1, Background = Ui.Divider, Margin = new Thickness(0, 8, 0, 8) });
                continue;
            }
            column.Children.Add(LineView(result, line));
        }
        preview.Tag = "preview";
        preview.Child = column;
        preview.Background = Ui.Transparent;
    }

    private FrameworkElement LineView(MdResult result, MdLine line)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = BodySize, Foreground = line.IsQuote ? Ui.TextSecondary : Ui.TextPrimary };
        if (line.HeadingLevel > 0)
        {
            block.FontSize = MarkdownStyler.HeadingSizes[line.HeadingLevel - 1];
            block.FontWeight = FontWeights.SemiBold;
            block.Margin = new Thickness(0, line.Start == 0 ? 0 : 6, 0, 2);
        }
        var from = line.Start + (line.Symbol != MdSymbol.None ? line.SymbolLength : line.IsNumbered ? line.HangLength : 0);
        AddRuns(block.Inlines, result, from, line.Start + line.Length);
        if (line.Length == 0) block.Text = " ";
        if (line.Symbol == MdSymbol.Checked) block.Foreground = Ui.TextSecondary;

        FrameworkElement content = block;
        if (line.Symbol is MdSymbol.Bullet)
        {
            var indent = text.Substring(line.Start, line.Length).TakeWhile(char.IsWhiteSpace).Count();
            content = Ui.Columns("auto,*", Ui.Text("•", BodySize, FontWeights.Bold, Ui.TextSecondary).Align(HorizontalAlignment.Left, VerticalAlignment.Top).Margin(indent * 6 + 4, 0, 10, 0), block);
        }
        else if (line.IsNumbered)
        {
            var rawPrefix = text.Substring(line.Start, line.HangLength);
            var indent = rawPrefix.TakeWhile(char.IsWhiteSpace).Count();
            var marker = rawPrefix.Trim();
            content = Ui.Columns("auto,*", Ui.Text(marker, BodySize, null, Ui.TextSecondary).Align(HorizontalAlignment.Left, VerticalAlignment.Top).Margin(indent * 6, 0, 6, 0), block);
        }
        else if (line.Symbol is MdSymbol.Unchecked or MdSymbol.Checked)
        {
            var indent = text.Substring(line.Start, line.Length).TakeWhile(char.IsWhiteSpace).Count();
            var check = new CheckBox
            {
                IsChecked = line.Symbol == MdSymbol.Checked,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Margin = new Thickness(indent * 6, -6, 4, -6),
                VerticalAlignment = VerticalAlignment.Top,
            }.Id($"notes-check-{line.Start}");
            var start = line.Start;
            var checkIndex = line.CheckIndex;
            check.Click += (_, _) =>
            {
                var toggled = MarkdownStyler.ToggleCheck(text, start, checkIndex);
                SetBox(toggled, toggled.Length, 0);
                RenderPreview();
                Changed?.Invoke();
                FocusLost?.Invoke();
            };
            content = Ui.Columns("auto,*", check, block);
        }
        if (line.IsQuote)
        {
            return new Border
            {
                Child = content,
                BorderBrush = Ui.ControlStrong,
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(10, 2, 0, 2),
                Margin = new Thickness(0, 2, 0, 2),
            };
        }
        return content;
    }

    /// A numbered item, a checklist item, and a quote hang their wrapped lines under their text.
    private void ApplyHangingIndent(RichEditTextDocument document, MdLine line)
    {
        if (line.HangLength <= 0 || line.Symbol == MdSymbol.Bullet) return;
        var markerWidth = HangingIndentPoints(document, line);
        var range = document.GetRange(line.Start, line.Start + line.Length);
        if (line.IsQuote) range.ParagraphFormat.SetIndents(0, markerWidth, 0);
        else range.ParagraphFormat.SetIndents(-markerWidth, markerWidth, 0);
    }

    private float HangingIndentPoints(RichEditTextDocument document, MdLine line)
    {
        var scale = (float)(BodySize / 14.0);
        if (line.IsQuote) return 12f * scale;
        var end = Math.Min(line.Start + line.HangLength, text.Length);
        if (editing && box.ActualWidth > 0 && end > line.Start)
        {
            try
            {
                var startRange = document.GetRange(line.Start, line.Start);
                var endRange = document.GetRange(end, end);
                startRange.GetRect(PointOptions.ClientCoordinates, out var startRect, out _);
                endRange.GetRect(PointOptions.ClientCoordinates, out var endRect, out _);
                var measuredDips = endRect.X - startRect.X;
                if (measuredDips > 1.0 && Math.Abs(endRect.Y - startRect.Y) < BodySize)
                {
                    return (float)(measuredDips * 72.0 / 96.0);
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // RichEditBox can throw before first layout; fall back to scaled character widths.
            }
        }
        var prefix = text.Substring(line.Start, Math.Min(line.HangLength, text.Length - line.Start));
        float width = 0f;
        foreach (var ch in prefix)
        {
            width += ch switch
            {
                '\t' => 14f,
                ' ' => 3.5f,
                '.' or ')' or '-' or '*' or '+' or '[' or ']' => 4.5f,
                _ => 6.5f,
            };
        }
        return Math.Max(width * scale, 12f * scale);
    }

    private void AddRuns(InlineCollection inlines, MdResult result, int from, int to)
    {
        if (to <= from) return;
        var styles = new MdStyle[to - from];
        var colors = new MdColor?[to - from];
        var links = new string?[to - from];
        foreach (var span in result.Spans)
        {
            var start = Math.Max(span.Start, from);
            var end = Math.Min(span.Start + span.Length, to);
            for (var i = start; i < end; i++)
            {
                styles[i - from] |= span.Style;
                if (span.Color is not null) colors[i - from] = span.Color;
                if (span.Link is not null) links[i - from] = span.Link;
            }
        }
        var position = from;
        while (position < to)
        {
            var style = styles[position - from];
            var color = colors[position - from];
            var link = links[position - from];
            var end = position + 1;
            while (end < to && styles[end - from] == style && colors[end - from] == color && links[end - from] == link) end++;
            if (!style.HasFlag(MdStyle.Hidden))
            {
                var run = new Run { Text = text[position..end] };
                if (style.HasFlag(MdStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
                if (style.HasFlag(MdStyle.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                if (style.HasFlag(MdStyle.Strike)) run.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
                if (style.HasFlag(MdStyle.Code) || style.HasFlag(MdStyle.Mono))
                {
                    run.FontFamily = Ui.Mono;
                    run.FontSize = 13;
                    if (style.HasFlag(MdStyle.Code) && color is null) run.Foreground = BrushOf(MdColor.Pink);
                }
                if (style.HasFlag(MdStyle.Small)) run.FontSize = 11;
                if (color is { } value) run.Foreground = BrushOf(value);
                if (link is not null && Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
                {
                    var hyperlink = new Hyperlink { NavigateUri = uri };
                    hyperlink.Inlines.Add(run);
                    inlines.Add(hyperlink);
                }
                else
                {
                    inlines.Add(run);
                }
            }
            position = end;
        }
    }

    private FrameworkElement CodePanel(MdResult result, List<MdLine> lines, string language, string code)
    {
        var body = new StackPanel();
        foreach (var line in lines)
        {
            var block = new TextBlock { FontFamily = Ui.Mono, FontSize = 13, Foreground = Ui.TextPrimary, TextWrapping = TextWrapping.Wrap };
            AddRuns(block.Inlines, result, line.Start, line.Start + line.Length);
            if (line.Length == 0) block.Text = " ";
            body.Children.Add(block);
        }
        var copy = new Button
        {
            Content = Ui.Row(6, Ui.Icon("", 12), Ui.Text("Copy", 12)),
            Padding = new Thickness(8, 3, 8, 3),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
        }.Tip("Copy code").Id("notes-copy-code");
        copy.Click += async (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(code);
            Clipboard.SetContent(package);
            copy.Content = Ui.Row(6, Ui.Icon("", 12), Ui.Text("Copied", 12));
            await Task.Delay(1500);
            copy.Content = Ui.Row(6, Ui.Icon("", 12), Ui.Text("Copy", 12));
        };
        var header = Ui.Columns("*,auto", Ui.Caption(language.Length == 0 ? "code" : language, Ui.TextTertiary).Align(vertical: VerticalAlignment.Center), copy);
        return new Border
        {
            Child = Ui.Column(4, header, body),
            Background = Ui.IsDark ? Ui.Solid(Ui.Argb(0x26, 0xFF, 0xFF, 0xFF)) : Ui.Solid(Ui.Argb(0x0B, 0, 0, 0)),
            BorderBrush = Ui.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(MarkdownStyler.CodePadding, 6, 6, MarkdownStyler.CodePadding),
            Margin = new Thickness(0, 4, 0, 4),
        };
    }
}
