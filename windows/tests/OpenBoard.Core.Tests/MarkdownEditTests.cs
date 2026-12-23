using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

/// <summary>
/// The editing commands of the notes editor (OB-26). A `|` in a test's text is the caret, and two
/// of them are the ends of the selection: `Edit("make |bold|")` selects "bold".
/// </summary>
public class MarkdownEditTests
{
    private static (string Text, int Start, int Length) At(string marked)
    {
        var first = marked.IndexOf('|');
        var rest = marked.Remove(first, 1);
        var second = rest.IndexOf('|');
        return second < 0 ? (rest, first, 0) : (rest.Remove(second, 1), first, second - first);
    }

    private static string Show(MdEdit edit) =>
        edit.Text.Insert(edit.Start + edit.Length, edit.Length > 0 ? "|" : "").Insert(edit.Start, "|");

    private static string Show(MdEdit? edit) => edit is { } made ? Show(made) : "(the box deletes)";

    private static string Mark(string marked, MdMark mark)
    {
        var (text, start, length) = At(marked);
        return Show(MarkdownEdit.Mark(text, start, length, mark));
    }

    private static string Block(string marked, MdBlock block)
    {
        var (text, start, length) = At(marked);
        return Show(MarkdownEdit.Block(text, start, length, block));
    }

    private static string Enter(string marked)
    {
        var (text, start, length) = At(marked);
        return Show(MarkdownEdit.Enter(text, start, length));
    }

    private static string Backspace(string marked)
    {
        var (text, start, length) = At(marked);
        return Show(MarkdownEdit.Backspace(text, start, length));
    }

    private static string Delete(string marked)
    {
        var (text, start, length) = At(marked);
        return Show(MarkdownEdit.Delete(text, start, length));
    }

    private static string Link(string marked, string address)
    {
        var (text, start, length) = At(marked);
        return Show(MarkdownEdit.Link(text, start, length, address));
    }

    private static MdFormats Formats(string marked)
    {
        var (text, start, length) = At(marked);
        return MarkdownEdit.Formats(text, start, length);
    }

    /// What the formatted view shows of a text: its markers hidden.
    private static string Shown(string text)
    {
        var hidden = new bool[text.Length];
        foreach (var span in MarkdownStyler.Style(text, null).Spans.Where(span => span.Style.HasFlag(MdStyle.Hidden)))
        {
            for (var i = span.Start; i < span.Start + span.Length; i++) hidden[i] = true;
        }
        return new string(text.Where((_, index) => !hidden[index]).ToArray());
    }

    [Fact]
    public void BoldGoesOnASelectionAndComesOffAgain()
    {
        Assert.Equal("make **|bold|**", Mark("make |bold|", MdMark.Bold));
        // The selection can be the text alone or reach over its hidden markers: both are "in" the run.
        Assert.Equal("make |bold|", Mark("make **|bold|**", MdMark.Bold));
        Assert.Equal("make |bold|", Mark("make |**bold**|", MdMark.Bold));
        Assert.Equal("make bo|ld", Mark("make **bo|ld**", MdMark.Bold));
        Assert.Equal("*|it|* ~~|s|~~ `|c|`", string.Join(" ", Mark("|it|", MdMark.Italic), Mark("|s|", MdMark.Strike), Mark("|c|", MdMark.Code)));
    }

    [Fact]
    public void AMarkWithNothingSelectedTakesTheWordOrLeavesAPairToTypeIn()
    {
        Assert.Equal("a **wo|rd** here", Mark("a wo|rd here", MdMark.Bold));
        Assert.Equal("a **word|** here", Mark("a word| here", MdMark.Bold));
        Assert.Equal("## Toolbar **line|**", Mark("## Toolbar line|", MdMark.Bold));
        Assert.Equal("a **|** here", Mark("a | here", MdMark.Bold));
        Assert.Equal("**|**", Mark("|", MdMark.Bold));
    }

    [Fact]
    public void MarkersHugTheTextAndJoinRunsTheyReach()
    {
        Assert.Equal("a **|b c|** d", Mark("a| b c |d", MdMark.Bold));
        Assert.Equal("**ab** **|cd|**", Mark("**ab** |cd|", MdMark.Bold));
        Assert.Equal("**|ab c|**d e", Mark("**a|b** c|d e", MdMark.Bold));
    }

    [Fact]
    public void MarksNestAroundAWholeRun()
    {
        // Italic on bold text, whichever side of the hidden markers the selection ends on.
        foreach (var marked in new[] { "**|x|**", "|**x**|", "|**x|**", "**|x**|" })
        {
            var edit = Mark(marked, MdMark.Italic).Replace("|", "");
            Assert.Equal("***x***", edit);
        }
        Assert.Equal("x", Shown("***x***"));
        Assert.Equal(MdFormats.Bold | MdFormats.Italic, Formats("***|x***"));
        // Each comes off on its own.
        Assert.Equal("*|x|*", Mark("***|x|***", MdMark.Bold));
        Assert.Equal("**|x|**", Mark("***|x|***", MdMark.Italic));
        Assert.Equal("~~|**x**|~~", Mark("**|x|**", MdMark.Strike));
        Assert.Equal("x", Shown("~~**x**~~"));
        Assert.Equal("x", Shown("**_x_**"));
        Assert.Equal("x", Shown("_**x**_"));
    }

    [Fact]
    public void AMarkOnSeveralLinesMarksEachLine()
    {
        Assert.Equal("**|one**\n\n**two|**", Mark("|one\n\ntwo|", MdMark.Bold));
        Assert.Equal("|one\n\ntwo|", Mark("**|one**\n\n**two|**", MdMark.Bold));
        Assert.Equal("- **|a**\n- **b|**", Mark("- |a\n- b|", MdMark.Bold));
    }

    [Fact]
    public void FormatsNameTheCaretsFormatting()
    {
        Assert.Equal(MdFormats.Heading2 | MdFormats.Bold, Formats("## a **b|c**"));
        Assert.Equal(MdFormats.Heading2, Formats("## a| **bc**"));
        Assert.Equal(MdFormats.Bullet, Formats("  - x|"));
        Assert.Equal(MdFormats.Check | MdFormats.Code, Formats("- [x] `a|b`"));
        Assert.Equal(MdFormats.Numbered | MdFormats.Link, Formats("1. [te|xt](https://example.com)"));
        Assert.Equal(MdFormats.Quote | MdFormats.Strike | MdFormats.Italic, Formats("> ~~*a|*~~"));
        Assert.Equal(MdFormats.CodeBlock, Formats("```\n**x|**\n```"));
        Assert.Equal(MdFormats.None, Formats("```\nx\n```\n**y**| z"));
    }

    [Fact]
    public void ABlockButtonSetsItsLinesAndPressedAgainClearsThem()
    {
        Assert.Equal("# |Title", Block("|Title", MdBlock.Heading1));
        Assert.Equal("## Ti|tle", Block("# Ti|tle", MdBlock.Heading2));
        Assert.Equal("Ti|tle", Block("## Ti|tle", MdBlock.Heading2));
        Assert.Equal("Ti|tle", Block("### Ti|tle", MdBlock.Paragraph));
        Assert.Equal("- |", Block("|", MdBlock.Bullet));
        Assert.Equal("> a|", Block("- a|", MdBlock.Quote));
        Assert.Equal("- [ ] a|", Block("- a|", MdBlock.Check));
        Assert.Equal("- a|", Block("- [x] a|", MdBlock.Bullet));
        // The caret was in the marker: it stays at the start of the text.
        Assert.Equal("|a", Block("|- a", MdBlock.Bullet));
    }

    [Fact]
    public void ABlockButtonOnSeveralLinesSkipsBlankOnesAndCode()
    {
        Assert.Equal("- |a\n\n- b\n- c|\nd", Block("|a\n\nb\nc|\nd", MdBlock.Bullet));
        // The selection stops at the start of "d": that line is not taken.
        Assert.Equal("- |a\n- b\n|d", Block("|a\nb\n|d", MdBlock.Bullet));
        // One line is a bullet already: all become bullets; all are: the markers go.
        Assert.Equal("- |a\n- b|", Block("|a\n- b|", MdBlock.Bullet));
        Assert.Equal("|a\nb|", Block("- |a\n- b|", MdBlock.Bullet));
        Assert.Equal("# |a\n```\nb\n```\n# c|", Block("|a\n```\nb\n```\nc|", MdBlock.Heading1));
        Assert.Equal("```\na|\n```", Block("```\na|\n```", MdBlock.Bullet));
    }

    [Fact]
    public void ANumberedListCountsOnAndKeepsItsIndent()
    {
        Assert.Equal("1. |a\n2. b\n3. c|", Block("|a\nb\nc|", MdBlock.Numbered));
        Assert.Equal("1. x\n2. a|\n3. y", Block("1. x\na|\n2. y", MdBlock.Numbered));
        Assert.Equal("  1. a|", Block("  - a|", MdBlock.Numbered));
        Assert.Equal("- [x] a\n- [ ] |b|", Block("- [x] a\n|b|", MdBlock.Check));
    }

    [Fact]
    public void EnterStartsTheNextItem()
    {
        Assert.Equal("- a\n- |", Enter("- a|"));
        Assert.Equal("* a\n* |b", Enter("* a|b"));
        Assert.Equal("  - a\n  - |", Enter("  - a|"));
        Assert.Equal("- [x] a\n- [ ] |", Enter("- [x] a|"));
        Assert.Equal("> a\n> |", Enter("> a|"));
        Assert.Equal("1. a\n2. |\n3. b\n4. c\n\n3. d", Enter("1. a|\n2. b\n3. c\n\n3. d"));
        Assert.Equal("9) a\n10) |", Enter("9) a|"));
        // At the start of an item, the new one goes above it.
        Assert.Equal("- \n- |a", Enter("- |a"));
    }

    [Fact]
    public void EnterOnAnEmptyItemEndsTheList()
    {
        Assert.Equal("- a\n|", Enter("- a\n- |"));
        Assert.Equal("|", Enter("- [ ] |"));
        Assert.Equal("|", Enter("> |"));
        Assert.Equal("|", Enter("1. |"));
        Assert.Equal("|", Enter("## |"));
    }

    [Fact]
    public void EnterElsewhereIsALineBreak()
    {
        Assert.Equal("a\n|b", Enter("a|b"));
        Assert.Equal("a\n|c", Enter("a|b|c"));
        Assert.Equal("# Title\n|", Enter("# Title|"));
        // At the start of a heading the line goes above, and the heading keeps its text.
        Assert.Equal("\n# |Title", Enter("# |Title"));
        Assert.Equal("```\n- a\n|\n```", Enter("```\n- a|\n```"));
    }

    [Fact]
    public void EnterInsideARunClosesAndOpensIt()
    {
        // The space at the break stays outside the markers, which sit against the text.
        Assert.Equal("**bold** \n**|text**", Enter("**bold |text**"));
        Assert.Equal("- **a**\n- **|b**", Enter("- **a|b**"));
        Assert.Equal("***a***\n***|b***", Enter("***a|b***"));
        Assert.Equal("[a](https://x.y)\n[|b](https://x.y)", Enter("[a|b](https://x.y)"));
        // Beside a marker, the break goes outside the run.
        Assert.Equal("**ab**\n|", Enter("**ab|**"));
        Assert.Equal("\n|**ab**", Enter("**|ab**"));
    }

    [Fact]
    public void BackspaceAtTheStartOfALineTakesItsMarkerAway()
    {
        Assert.Equal("|Title", Backspace("# |Title"));
        Assert.Equal("|Title", Backspace("|## Title"));
        Assert.Equal("|a", Backspace("- |a"));
        Assert.Equal("|a", Backspace("- [x] |a"));
        Assert.Equal("|a", Backspace("12. |a"));
        Assert.Equal("|a", Backspace("> |a"));
        // A nested item goes out one level first.
        Assert.Equal("  - |a", Backspace("    - |a"));
        Assert.Equal("- |a", Backspace("  - |a"));
        Assert.Equal("1. |a", Backspace("\t1. |a"));
        // Nothing hidden before the caret: the box deletes as it always does.
        Assert.Equal("(the box deletes)", Backspace("# Ti|tle"));
        Assert.Equal("(the box deletes)", Backspace("a\n|b"));
        Assert.Equal("(the box deletes)", Backspace("```\n- |a\n```"));
    }

    [Fact]
    public void BackspaceSkipsHiddenMarkers()
    {
        Assert.Equal("**bol|**", Backspace("**bold**|"));
        Assert.Equal("(the box deletes)", Backspace("**bold|** x"));
        Assert.Equal("a|**bold**", Backspace("a **|bold**"));
        Assert.Equal("[lin|](https://x.y)", Backspace("[link](https://x.y)|"));
        Assert.Equal("`cod|`", Backspace("`code`|"));
        Assert.Equal("***bol|***", Backspace("***bold***|"));
        // The last letter: the run goes with it, and no `****` is left.
        Assert.Equal("a |", Backspace("a **b**|"));
        Assert.Equal("a |", Backspace("a **b|**"));
        Assert.Equal("a | c", Backspace("a ***b***| c"));
        Assert.Equal("|", Backspace("[x](https://x.y)|"));
        // A run at the start of a line: the line joins the one above.
        Assert.Equal("a|**b**", Backspace("a\n**|b**"));
        Assert.Equal("|**b**", Backspace("**|b**"));
    }

    [Fact]
    public void DeleteSkipsHiddenMarkersAndJoinsWithoutTheNextLinesMarker()
    {
        Assert.Equal("|**old**", Delete("|**bold**"));
        Assert.Equal("**bold|**x", Delete("**bold|** x"));
        Assert.Equal("|", Delete("|**b**"));
        Assert.Equal("a|Title", Delete("a|\n# Title"));
        Assert.Equal("- a|b", Delete("- a|\n- [ ] b"));
        Assert.Equal("(the box deletes)", Delete("a|\nb"));
        Assert.Equal("(the box deletes)", Delete("a|b"));
        Assert.Equal("(the box deletes)", Delete("ab|"));
    }

    [Fact]
    public void RemovingASelectionKeepsTheMarkersOfWhatIsLeft()
    {
        static string Remove(string marked)
        {
            var (text, start, length) = At(marked);
            return Show(MarkdownEdit.Remove(text, start, length));
        }
        Assert.Equal("**bo|**in", Remove("**bo|ld** pla|in"));
        Assert.Equal("a|**ld**", Remove("a| **bo|ld**"));
        Assert.Equal("a | c", Remove("a |**b**| c"));
        Assert.Equal("a | c", Remove("a **|b|** c"));
        Assert.Equal("a | c", Remove("a ***|b|*** c"));
        Assert.Equal("[li|](https://x.y) c", Remove("[li|nk](https://x.y)| c"));
        // Lines: one joined onto another loses its marker; whole lines keep the next one's.
        Assert.Equal("# on|wo", Remove("# on|e\n## t|wo"));
        Assert.Equal("- a|b", Remove("- a|\n|- b"));
        Assert.Equal("|- b", Remove("|- a\n|- b"));
        Assert.Equal("|", Remove("|# a\n- **b**|"));
        Assert.Equal("```\n**a|\n```", Remove("```\n**a|b**|\n```"));
    }

    [Fact]
    public void PastingReplacesTheSelection()
    {
        var (text, start, length) = At("a **b|c** d|e");
        Assert.Equal("a **bX|**e", Show(MarkdownEdit.Insert(text, start, length, "X")));
        Assert.Equal("aX|", Show(MarkdownEdit.Insert("a", 1, 0, "X")));
    }

    [Fact]
    public void LinksAreMadeChangedAndRemoved()
    {
        Assert.Equal("see [|docs|](https://example.com) now", Link("see |docs| now", "example.com"));
        Assert.Equal("see [|docs|](https://example.com) now", Link("see do|cs now", "https://example.com"));
        Assert.Equal("[|https://a.b/c%20d|](https://a.b/c%20d)", Link("|", " https://a.b/c d "));
        Assert.Equal("[|a|](mailto:x@y.z) [|b|](#top) [|c|](/docs)", string.Join(" ", Link("|a|", "mailto:x@y.z"), Link("|b|", "#top"), Link("|c|", "/docs")));
        Assert.Equal("[|docs|](https://new.example)", Link("[do|cs](https://old.example)", "https://new.example"));
        Assert.Equal("|docs|", Link("[do|cs](https://old.example)", ""));
        Assert.Equal("do|cs", Link("do|cs", "  "));
        Assert.Equal("[|**docs**|](https://example.com)", Link("**|docs|**", "https://example.com"));

        var (text, start, length) = At("a [do|cs](https://example.com/x) b");
        Assert.Equal((2, 29, "https://example.com/x"), MarkdownEdit.LinkAt(text, start, length));
        Assert.Null(MarkdownEdit.LinkAt("a| [docs](https://example.com)", 1, 0));
    }

    [Fact]
    public void ACodeBlockWrapsLinesAndUnwrapsThem()
    {
        static string Code(string marked)
        {
            var (text, start, length) = At(marked);
            return Show(MarkdownEdit.CodeBlock(text, start, length));
        }
        Assert.Equal("```\n|\n```", Code("|"));
        Assert.Equal("a\n```\n|b\nc|\n```\nd", Code("a\n|b\nc|\nd"));
        Assert.Equal("a\nb|\nd", Code("a\n```\nb|\n```\nd"));
        Assert.Equal("a\n|b", Code("a\n```yaml|\nb\n```"));
        Assert.Equal("a\nb|", Code("a\n```\nb\n```|"));
        // The second of two blocks, and one that was never closed.
        Assert.Equal("```\na\n```\nb|", Code("```\na\n```\n```\nb|\n```"));
        Assert.Equal("a\nb|", Code("a\n```\nb|"));
    }

    [Fact]
    public void ARuleGoesOnItsOwnLine()
    {
        static string Rule(string marked)
        {
            var (text, start, length) = At(marked);
            return Show(MarkdownEdit.Rule(text, start, length));
        }
        Assert.Equal("---\n|", Rule("|"));
        Assert.Equal("a\n\n---\n|", Rule("a|"));
        Assert.Equal("a\n\n---\n|\nb", Rule("a|\nb"));
        Assert.Equal("a\n\n---\n|\nb", Rule("a\n|\nb"));
        Assert.Equal("a\n\n---\n|", Rule("a\n\n|"));
    }

    [Fact]
    public void TheCaretStaysOutOfALinesMarker()
    {
        Assert.Equal((0, 3), MarkdownEdit.ContentStart("## Title", 1));
        Assert.Equal((2, 8), MarkdownEdit.ContentStart("a\n- [ ] b", 4));
        Assert.Equal((0, 5), MarkdownEdit.ContentStart("  1. a", 6));
        Assert.Equal((0, 2), MarkdownEdit.ContentStart("> a", 0));
        Assert.Equal((0, 0), MarkdownEdit.ContentStart("plain", 3));
        Assert.Equal((4, 4), MarkdownEdit.ContentStart("```\n- a\n```", 5));
        Assert.Equal((0, 0), MarkdownEdit.ContentStart("", 0));
    }

    [Fact]
    public void AClickInAChecklistMarkerFindsItsBox()
    {
        const string text = "a\n  - [ ] b\n- c";
        Assert.Equal((2, 5), MarkdownEdit.CheckAt(text, 4));
        Assert.Equal((2, 5), MarkdownEdit.CheckAt(text, 9));
        Assert.Null(MarkdownEdit.CheckAt(text, 10));
        Assert.Null(MarkdownEdit.CheckAt(text, 2));
        Assert.Null(MarkdownEdit.CheckAt(text, 13));
        Assert.Equal("a\n  - [x] b\n- c", MarkdownStyler.ToggleCheck(text, 2, 5));
    }

    /// Every command leaves text the styler reads without a marker showing: what the user sees
    /// after a button is formatted text, never a stray `**`.
    [Fact]
    public void CommandsLeaveNoMarkerShowing()
    {
        const string text = "# Head\nplain **bold** and *it* and ~~gone~~ `code` [link](https://x.y)\n- item one\n1. first\n> quote";
        var visible = Shown(text);
        Assert.Equal("Head\nplain bold and it and gone code link\nitem one\n1. first\nquote", visible);
        for (var start = 0; start < text.Length; start++)
        {
            foreach (var length in new[] { 0, 1, 3 })
            {
                if (start + length > text.Length) continue;
                foreach (var edit in new MdEdit?[]
                {
                    MarkdownEdit.Backspace(text, start, length), MarkdownEdit.Delete(text, start, length),
                    MarkdownEdit.Enter(text, start, length), MarkdownEdit.Remove(text, start, length),
                })
                {
                    if (edit is not { } made) continue;
                    var shown = Shown(made.Text);
                    Assert.False(shown.Contains("**") || shown.Contains("~~") || shown.Contains('`') || shown.Contains("]("),
                        $"start {start}, length {length}: {made.Text}");
                    Assert.InRange(made.Start, 0, made.Text.Length);
                }
            }
        }
    }
}
