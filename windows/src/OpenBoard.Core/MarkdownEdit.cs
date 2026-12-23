using System.Text;
using System.Text.RegularExpressions;

namespace OpenBoard.Core;

/// <summary>The text after an edit, and the selection to show in it.</summary>
public readonly record struct MdEdit(string Text, int Start, int Length = 0);

/// <summary>What a whole line is: the toolbar's paragraph, heading, list, and quote buttons.</summary>
public enum MdBlock { Paragraph, Heading1, Heading2, Heading3, Bullet, Numbered, Check, Quote }

/// <summary>Formatting of a run of text inside a line.</summary>
public enum MdMark { Bold, Italic, Strike, Code }

/// <summary>The formatting at the caret: which toolbar buttons show as on.</summary>
[Flags]
public enum MdFormats
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    Code = 8,
    Link = 16,
    Heading1 = 32,
    Heading2 = 64,
    Heading3 = 128,
    Bullet = 256,
    Numbered = 512,
    Check = 1024,
    Quote = 2048,
    CodeBlock = 4096,
}

/// <summary>
/// What a toolbar button or a key does to Markdown text whose markers are hidden while it is edited
/// (<c>MarkdownEditor</c> in the app). Every function takes the text and the selection and gives back
/// the new text and selection; none of them touches a control, so the rules are tested here.
/// Text uses <c>\n</c> between lines. Lines inside a fenced code block are left as they are.
/// </summary>
public static class MarkdownEdit
{
    private enum Kind { None, Heading, Bullet, Numbered, Check, Quote }

    /// <summary>
    /// A line's marker (<c>## </c>, <c>  - </c>, <c>3. </c>, <c>- [x] </c>, <c>&gt; </c>): its length
    /// with the indent, the indent, the heading level or list number, and the bullet or delimiter.
    /// </summary>
    private readonly record struct Marker(Kind Kind, int Length, int Indent, int Number, string Sign)
    {
        public bool IsList => Kind is Kind.Bullet or Kind.Numbered or Kind.Check;
    }

    // The same order as the styler reads a line in.
    private static Marker MarkerOf(string line)
    {
        if (MarkdownStyler.Heading.Match(line) is { Success: true } heading)
            return new(Kind.Heading, heading.Length, 0, heading.Groups[1].Length, "#");
        if (MarkdownStyler.Check.Match(line) is { Success: true } check)
            return new(Kind.Check, check.Length, check.Groups[1].Length, 0, check.Groups[2].Value);
        if (MarkdownStyler.Bullet.Match(line) is { Success: true } bullet)
            return new(Kind.Bullet, bullet.Length, bullet.Groups[1].Length, 0, bullet.Groups[2].Value);
        if (MarkdownStyler.Numbered.Match(line) is { Success: true } numbered)
            return new(Kind.Numbered, numbered.Length, numbered.Groups[1].Length,
                int.TryParse(numbered.Groups[2].Value, out var number) ? number : 1, numbered.Groups[3].Value);
        if (MarkdownStyler.Quote.Match(line) is { Success: true } quote)
            return new(Kind.Quote, quote.Length, 0, 0, ">");
        return default;
    }

    private static void Clamp(string text, ref int start, ref int length)
    {
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);
    }

    /// <summary>The line a position is in; End is before its line break.</summary>
    private static (int Start, int End) LineAt(string text, int at)
    {
        at = Math.Clamp(at, 0, text.Length);
        var start = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        var end = text.IndexOf('\n', at);
        return (start, end < 0 ? text.Length : end);
    }

    private static bool IsFence(ReadOnlySpan<char> line, bool inFence) =>
        (inFence || !MarkdownStyler.OneLineFence.IsMatch(line)) && MarkdownStyler.Fence.IsMatch(line);

    /// <summary>Whether the line starting here is a ``` line or between two of them.</summary>
    private static bool InCode(string text, int lineStart)
    {
        var inFence = false;
        var position = 0;
        while (true)
        {
            var end = text.IndexOf('\n', position);
            if (end < 0) end = text.Length;
            var fence = IsFence(text.AsSpan(position, end - position), inFence);
            if (position >= lineStart) return inFence || fence;
            if (fence) inFence = !inFence;
            if (end >= text.Length) return false;
            position = end + 1;
        }
    }

    /// <summary>The formatted runs of a line, as positions in the whole text.</summary>
    private static List<MdInline> RunsOf(string text, int lineStart, int lineEnd, out int contentStart)
    {
        var from = lineStart + MarkerOf(text[lineStart..lineEnd]).Length;
        contentStart = from;
        var runs = MarkdownStyler.Inlines(text[from..lineEnd]);
        for (var index = 0; index < runs.Count; index++)
        {
            runs[index] = runs[index] with { Start = runs[index].Start + from, BodyStart = runs[index].BodyStart + from };
        }
        return runs;
    }

    /// <summary>Takes ranges out of the text (none overlapping) and moves two positions with it.</summary>
    private static string Cut(string text, List<(int From, int To)> ranges, ref int start, ref int end)
    {
        int Moved(int position)
        {
            var moved = position;
            foreach (var (from, to) in ranges) moved -= Math.Clamp(position - from, 0, to - from);
            return moved;
        }
        var result = new StringBuilder(text);
        foreach (var (from, to) in ranges.OrderByDescending(range => range.From)) result.Remove(from, to - from);
        (start, end) = (Moved(start), Moved(end));
        return result.ToString();
    }

    private static List<(int From, int To)> MarkersOf(IEnumerable<MdInline> runs)
    {
        var ranges = new List<(int, int)>();
        foreach (var run in runs)
        {
            ranges.Add((run.Start, run.BodyStart));
            ranges.Add((run.BodyEnd, run.End));
        }
        return ranges;
    }

    /// <summary>
    /// Where a line's own text starts: after its marker, which is hidden (or, for a number or a
    /// checkbox, not text to type in). The caret is kept out of the part before it.
    /// </summary>
    public static (int LineStart, int ContentStart) ContentStart(string text, int at)
    {
        var (lineStart, lineEnd) = LineAt(text, at);
        if (InCode(text, lineStart)) return (lineStart, lineStart);
        return (lineStart, lineStart + MarkerOf(text[lineStart..lineEnd]).Length);
    }

    /// <summary>The checklist box whose marker a position is in, for <see cref="MarkdownStyler.ToggleCheck"/>.</summary>
    public static (int LineStart, int CheckIndex)? CheckAt(string text, int at)
    {
        var (lineStart, lineEnd) = LineAt(text, at);
        if (InCode(text, lineStart)) return null;
        var check = MarkdownStyler.Check.Match(text[lineStart..lineEnd]);
        if (!check.Success || at < lineStart + check.Groups[1].Length || at >= lineStart + check.Length) return null;
        return (lineStart, check.Groups[3].Index);
    }

    /// <summary>The formatting at a selection: its first line's kind and the runs the selection is inside.</summary>
    public static MdFormats Formats(string text, int start, int length)
    {
        Clamp(text, ref start, ref length);
        var (lineStart, lineEnd) = LineAt(text, start);
        if (InCode(text, lineStart)) return MdFormats.CodeBlock;
        var marker = MarkerOf(text[lineStart..lineEnd]);
        var formats = marker.Kind switch
        {
            Kind.Heading => marker.Number switch { 1 => MdFormats.Heading1, 2 => MdFormats.Heading2, 3 => MdFormats.Heading3, _ => MdFormats.None },
            Kind.Bullet => MdFormats.Bullet,
            Kind.Numbered => MdFormats.Numbered,
            Kind.Check => MdFormats.Check,
            Kind.Quote => MdFormats.Quote,
            _ => MdFormats.None,
        };
        var end = Math.Min(start + length, lineEnd);
        foreach (var run in RunsOf(text, lineStart, lineEnd, out _))
        {
            if (!Holds(run, start, end)) continue;
            formats |= run.Kind switch
            {
                MdInlineKind.Bold => MdFormats.Bold,
                MdInlineKind.Italic => MdFormats.Italic,
                MdInlineKind.Strike => MdFormats.Strike,
                MdInlineKind.Code => MdFormats.Code,
                _ => MdFormats.Link,
            };
        }
        return formats;
    }

    /// <summary>A caret is in a run between its markers; a selection is in it with or without them.</summary>
    private static bool Holds(MdInline run, int start, int end) =>
        start == end ? start >= run.BodyStart && start <= run.BodyEnd : start >= run.Start && end <= run.End;

    /// <summary>
    /// Removes a selection. The markers of a formatted run stay when only part of it goes, so none
    /// is left alone and showing; when everything between them goes, they go too. A line joined
    /// onto the end of another loses its marker.
    /// </summary>
    public static MdEdit Remove(string text, int start, int length) => Remove(text, start, length, start);

    /// <summary>`caret` is the position the caret is at now; it comes back as where it is afterwards.</summary>
    private static MdEdit Remove(string text, int start, int length, int caretAt)
    {
        Clamp(text, ref start, ref length);
        if (length == 0) return new(text, Math.Clamp(caretAt, 0, text.Length));
        var end = start + length;
        var gone = new bool[text.Length];
        Array.Fill(gone, true, start, length);

        var runs = new List<MdInline>();
        var first = LineAt(text, start);
        for (var line = first; ; line = LineAt(text, line.End + 1))
        {
            if (!InCode(text, line.Start))
            {
                runs.AddRange(RunsOf(text, line.Start, line.End, out var contentStart));
                if (line.Start > first.Start && end >= line.Start && end < contentStart && start > first.Start)
                    Array.Fill(gone, true, end, contentStart - end);
            }
            if (line.End >= end || line.End >= text.Length) break;
        }
        foreach (var (from, to) in MarkersOf(runs)) Array.Fill(gone, false, from, to - from);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var run in runs)
            {
                if (gone[run.Start] || gone.AsSpan(run.BodyStart, run.BodyLength).Contains(false)) continue;
                Array.Fill(gone, true, run.Start, run.Length);
                changed = true;
            }
        }

        var kept = new StringBuilder(text.Length);
        var caret = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (gone[index]) continue;
            kept.Append(text[index]);
            if (index < caretAt) caret++;
        }
        return new(kept.ToString(), caret);
    }

    /// <summary>Puts text in place of the selection (a paste).</summary>
    public static MdEdit Insert(string text, int start, int length, string inserted)
    {
        var cut = Remove(text, start, length);
        return new(cut.Text.Insert(cut.Start, inserted), cut.Start + inserted.Length);
    }

    /// <summary>
    /// Backspace. At the start of a heading, list item, or quote it takes the marker away (a nested
    /// item goes out one level first); after a run's hidden marker it deletes the letter before it.
    /// Null when nothing hidden is in the way and the text box can delete as it always does.
    /// </summary>
    public static MdEdit? Backspace(string text, int start, int length)
    {
        Clamp(text, ref start, ref length);
        if (length > 0) return Remove(text, start, length);
        var (lineStart, lineEnd) = LineAt(text, start);
        if (InCode(text, lineStart)) return null;
        var line = text[lineStart..lineEnd];
        var marker = MarkerOf(line);
        if (marker.Kind != Kind.None && start <= lineStart + marker.Length)
        {
            if (marker.IsList && marker.Indent > 0)
            {
                var cut = line[0] == '\t' ? 1 : Math.Min(2, marker.Indent);
                return new(text.Remove(lineStart, cut), lineStart + marker.Length - cut);
            }
            return new(text.Remove(lineStart, marker.Length), lineStart);
        }

        var runs = RunsOf(text, lineStart, lineEnd, out _);
        var at = start;
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var run in runs)
            {
                var before = at > run.Start && at <= run.BodyStart ? run.Start : at > run.BodyEnd && at <= run.End ? run.BodyEnd : at;
                if (before == at) continue;
                at = before;
                moved = true;
            }
        }
        if (at <= lineStart)
        {
            if (at == start) return null;
            return lineStart == 0 ? new(text, at) : new(text.Remove(lineStart - 1, 1), lineStart - 1);
        }
        var from = at - 1;
        if (char.IsLowSurrogate(text[from]) && from > lineStart && char.IsHighSurrogate(text[from - 1])) from--;
        var result = Remove(text, from, at - from);
        return at == start && result.Text.Length == text.Length - (at - from) ? null : result;
    }

    /// <summary>
    /// Delete, the other way: over a run's hidden marker to the next letter, and at the end of a
    /// line the next line joins without its marker. Null when the text box can delete as it does.
    /// </summary>
    public static MdEdit? Delete(string text, int start, int length)
    {
        Clamp(text, ref start, ref length);
        if (length > 0) return Remove(text, start, length);
        var (lineStart, lineEnd) = LineAt(text, start);
        if (InCode(text, lineStart)) return null;
        var runs = RunsOf(text, lineStart, lineEnd, out var contentStart);
        var at = Math.Max(start, contentStart);
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var run in runs)
            {
                var after = at >= run.Start && at < run.BodyStart ? run.BodyStart : at >= run.BodyEnd && at < run.End ? run.End : at;
                if (after == at) continue;
                at = after;
                moved = true;
            }
        }
        if (at >= lineEnd)
        {
            if (lineEnd >= text.Length) return at == start ? null : new(text, start);
            var next = LineAt(text, lineEnd + 1);
            var marker = InCode(text, next.Start) ? 0 : MarkerOf(text[next.Start..next.End]).Length;
            if (at == start && marker == 0) return null;
            return new(text.Remove(lineEnd, 1 + marker), start);
        }
        var to = at + 1;
        if (char.IsHighSurrogate(text[at]) && to < lineEnd && char.IsLowSurrogate(text[to])) to++;
        var result = Remove(text, at, to - at, start);
        return at == start && result.Text.Length == text.Length - (to - at) ? null : result;
    }

    /// <summary>
    /// Enter. In a list or a quote the next line starts with the next marker (numbers count on, and
    /// the numbers below move up); on an item with nothing in it the marker goes and the list ends.
    /// At the start of a heading the new line goes above it. A run the break falls in is closed
    /// before it and opened again after it.
    /// </summary>
    public static MdEdit Enter(string text, int start, int length)
    {
        var cut = Remove(text, start, length);
        (text, start) = (cut.Text, cut.Start);
        var (lineStart, lineEnd) = LineAt(text, start);
        var marker = InCode(text, lineStart) ? default : MarkerOf(text[lineStart..lineEnd]);
        var contentStart = lineStart + marker.Length;
        if (marker.Kind == Kind.None) return Break(text, start, "");
        if (string.IsNullOrWhiteSpace(text[contentStart..lineEnd])) return new(text.Remove(lineStart, marker.Length), lineStart);
        if (marker.Kind == Kind.Heading)
        {
            return start <= contentStart ? new(text.Insert(lineStart, "\n"), contentStart + 1) : Break(text, start, "");
        }
        var indent = text[lineStart..(lineStart + marker.Indent)];
        var lead = marker.Kind switch
        {
            Kind.Bullet => $"{indent}{marker.Sign} ",
            Kind.Check => $"{indent}{marker.Sign} [ ] ",
            Kind.Numbered => $"{indent}{marker.Number + 1}{marker.Sign} ",
            _ => "> ",
        };
        var result = Break(text, Math.Max(start, contentStart), lead);
        return marker.Kind == Kind.Numbered
            ? result with { Text = Renumber(result.Text, result.Start, marker.Indent, marker.Number + 2) }
            : result;
    }

    /// <summary>A line break, with `lead` starting the new line.</summary>
    private static MdEdit Break(string text, int at, string lead)
    {
        var (lineStart, lineEnd) = LineAt(text, at);
        var runs = InCode(text, lineStart) ? new List<MdInline>() : RunsOf(text, lineStart, lineEnd, out _);
        // Not between a run's marker and its text: the marker would be left alone on its line.
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var run in runs)
            {
                var outside = at > run.Start && at <= run.BodyStart ? run.Start : at >= run.BodyEnd && at < run.End ? run.End : at;
                if (outside == at) continue;
                at = outside;
                moved = true;
            }
        }
        var inside = runs.Where(run => at > run.BodyStart && at < run.BodyEnd).OrderBy(run => run.Start).ToList();
        if (inside.Count == 0) return new(text.Insert(at, "\n" + lead), at + 1 + lead.Length);
        var closing = string.Concat(inside.AsEnumerable().Reverse().Select(run => text[run.BodyEnd..run.End]));
        var opening = string.Concat(inside.Select(run => text[run.Start..run.BodyStart]));
        // Markers sit against the text, with the spaces around the break outside them.
        var left = at;
        while (left > lineStart && text[left - 1] is ' ' or '\t') left--;
        var right = at;
        while (right < lineEnd && text[right] is ' ' or '\t') right++;
        var head = text[..left] + closing + text[left..at] + "\n" + lead + text[at..right] + opening;
        return new(head + text[right..], head.Length);
    }

    /// <summary>Counts on through the numbered items below the line `from` is in.</summary>
    private static string Renumber(string text, int from, int indent, int number)
    {
        for (var position = LineAt(text, from).End + 1; position <= text.Length;)
        {
            var (lineStart, lineEnd) = LineAt(text, position);
            var item = MarkdownStyler.Numbered.Match(text[lineStart..lineEnd]);
            if (!item.Success || item.Groups[1].Length != indent) break;
            var digits = item.Groups[2];
            text = text[..(lineStart + digits.Index)] + number++ + text[(lineStart + digits.Index + digits.Length)..];
            position = LineAt(text, lineStart).End + 1;
        }
        return text;
    }

    /// <summary>
    /// Bold, italic, strikethrough, or inline code on the selection; pressed again inside such a run
    /// it takes the run's markers away. With nothing selected it takes the word at the caret, or
    /// puts down an empty pair to type in. Several lines are each marked on their own.
    /// </summary>
    public static MdEdit Mark(string text, int start, int length, MdMark mark)
    {
        Clamp(text, ref start, ref length);
        var end = start + length;
        if (end <= LineAt(text, start).End) return MarkLine(text, start, end, mark, null);

        var parts = new List<(int From, int To)>();
        for (var line = LineAt(text, start); ; line = LineAt(text, line.End + 1))
        {
            var (from, to) = (Math.Max(start, line.Start), Math.Min(end, line.End));
            if (!string.IsNullOrWhiteSpace(text[from..to]) && !InCode(text, line.Start)) parts.Add((from, to));
            if (line.End >= end || line.End >= text.Length) break;
        }
        if (parts.Count == 0) return new(text, start, length);
        // The first line decides between putting the mark on and taking it off.
        var flag = mark switch { MdMark.Bold => MdFormats.Bold, MdMark.Italic => MdFormats.Italic, MdMark.Strike => MdFormats.Strike, _ => MdFormats.Code };
        var add = !Formats(text, parts[0].From, parts[0].To - parts[0].From).HasFlag(flag);
        var (selectionStart, fromEnd) = (start, 0);
        for (var index = parts.Count - 1; index >= 0; index--)
        {
            var edit = MarkLine(text, parts[index].From, parts[index].To, mark, add);
            if (index == parts.Count - 1) fromEnd = edit.Text.Length - (edit.Start + edit.Length);
            text = edit.Text;
            selectionStart = edit.Start;
        }
        return new(text, selectionStart, text.Length - fromEnd - selectionStart);
    }

    private static MdEdit MarkLine(string text, int start, int end, MdMark mark, bool? add)
    {
        var (lineStart, lineEnd) = LineAt(text, start);
        if (InCode(text, lineStart)) return new(text, start, end - start);
        var runs = RunsOf(text, lineStart, lineEnd, out var contentStart);
        start = Math.Max(start, contentStart);
        end = Math.Clamp(end, start, lineEnd);
        var (kind, marker) = mark switch
        {
            MdMark.Bold => (MdInlineKind.Bold, "**"),
            MdMark.Italic => (MdInlineKind.Italic, "*"),
            MdMark.Strike => (MdInlineKind.Strike, "~~"),
            _ => (MdInlineKind.Code, "`"),
        };
        var same = runs.Where(run => run.Kind == kind).ToList();
        var holders = same.Where(run => Holds(run, start, end)).ToList();
        if (holders.Count > 0 && add == true) return new(text, start, end - start);
        if (holders.Count > 0 || add == false)
        {
            var off = holders.Count > 0 ? holders.Take(1) : same.Where(run => run.Start < end && run.End > start);
            return new(Cut(text, MarkersOf(off), ref start, ref end), start, end - start);
        }

        // With nothing selected it is the word at the caret, and the caret stays where it is in it.
        var caret = start == end ? start : -1;
        if (start == end)
        {
            while (start > contentStart && char.IsLetterOrDigit(text[start - 1])) start--;
            while (end < lineEnd && char.IsLetterOrDigit(text[end])) end++;
        }
        // Around a whole run whose edge it touches, so the markers nest.
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var run in runs)
            {
                if (start > run.Start && start <= run.BodyStart && end >= run.BodyEnd) (start, moved) = (run.Start, true);
                if (end >= run.BodyEnd && end < run.End && start <= run.BodyStart) (end, moved) = (run.End, true);
            }
        }
        // Runs of this kind that it reaches become part of it.
        var joined = same.Where(run => run.Start < end && run.End > start).ToList();
        foreach (var run in joined) (start, end) = (Math.Min(start, run.Start), Math.Max(end, run.End));
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if (start == end) return new(text.Insert(start, marker + marker), start + marker.Length);
        var markers = MarkersOf(joined);
        var (caretStart, caretEnd) = (caret, caret);
        if (caret >= 0) Cut(text, markers, ref caretStart, ref caretEnd);
        var result = Cut(text, markers, ref start, ref end).Insert(end, marker).Insert(start, marker);
        return caret >= 0 ? new(result, Math.Clamp(caretStart, start, end) + marker.Length) : new(result, start + marker.Length, end - start);
    }

    /// <summary>
    /// Makes the selection's lines a heading, list, checklist, or quote; pressed again when they all
    /// are one already, or as Paragraph, it takes their markers away. Blank lines among several are
    /// skipped, a list keeps its indent, and a numbered list counts on from the item above.
    /// </summary>
    public static MdEdit Block(string text, int start, int length, MdBlock block)
    {
        Clamp(text, ref start, ref length);
        var end = start + length;
        var first = LineAt(text, start).Start;
        // A selection that stops at a line's start doesn't take that line.
        var last = LineAt(text, length > 0 && end > first && text[end - 1] == '\n' ? end - 1 : end).End;
        var lines = text[first..last].Split('\n');
        var (kind, level) = block switch
        {
            MdBlock.Heading1 => (Kind.Heading, 1),
            MdBlock.Heading2 => (Kind.Heading, 2),
            MdBlock.Heading3 => (Kind.Heading, 3),
            MdBlock.Bullet => (Kind.Bullet, 0),
            MdBlock.Numbered => (Kind.Numbered, 0),
            MdBlock.Check => (Kind.Check, 0),
            MdBlock.Quote => (Kind.Quote, 0),
            _ => (Kind.None, 0),
        };

        var markers = new Marker[lines.Length];
        var skipped = new bool[lines.Length];
        var already = true;
        var any = false;
        for (int index = 0, position = first; index < lines.Length; position += lines[index].Length + 1, index++)
        {
            skipped[index] = InCode(text, position) || (lines.Length > 1 && string.IsNullOrWhiteSpace(lines[index]));
            if (skipped[index]) continue;
            markers[index] = MarkerOf(lines[index]);
            any = true;
            already &= markers[index].Kind == kind && (kind != Kind.Heading || markers[index].Number == level);
        }
        if (!any) return new(text, start, length);
        var remove = kind == Kind.None || already;

        var number = 1;
        if (!remove && kind == Kind.Numbered && first > 0)
        {
            var above = LineAt(text, first - 1);
            var item = MarkerOf(text[above.Start..above.End]);
            var own = markers[Array.IndexOf(skipped, false)];
            if (item.Kind == Kind.Numbered && item.Indent == (own.IsList ? own.Indent : 0)) number = item.Number + 1;
        }

        var built = new StringBuilder();
        var (newStart, newEnd) = (start, end);
        var listIndent = 0;
        for (int index = 0, position = first; index < lines.Length; position += lines[index].Length + 1, index++)
        {
            var line = lines[index];
            var marker = skipped[index] ? default : markers[index];
            var indent = marker.IsList ? line[..marker.Indent] : "";
            var lead = skipped[index] || remove ? "" : kind switch
            {
                Kind.Heading => new string('#', level) + " ",
                Kind.Bullet => indent + "- ",
                Kind.Check => marker.Kind == Kind.Check ? line[..marker.Length] : indent + "- [ ] ",
                Kind.Numbered => indent + number++ + ". ",
                _ => "> ",
            };
            if (!skipped[index]) listIndent = indent.Length;
            var lineStart = first + built.Length;
            int Moved(int at) => lineStart + lead.Length + Math.Max(0, at - position - marker.Length);
            if (start >= position && start <= position + line.Length) newStart = Moved(start);
            if (end >= position && end <= position + line.Length) newEnd = Moved(end);
            built.Append(lead).Append(line, marker.Length, line.Length - marker.Length);
            if (index < lines.Length - 1) built.Append('\n');
        }
        if (end > last) newEnd = end + built.Length - (last - first);
        var result = text[..first] + built + text[last..];
        if (!remove && kind == Kind.Numbered) result = Renumber(result, first + built.Length, listIndent, number);
        return new(result, newStart, Math.Max(0, newEnd - newStart));
    }

    /// <summary>The link a selection is in: where it is in the text, and its address.</summary>
    public static (int Start, int Length, string Address)? LinkAt(string text, int start, int length)
    {
        Clamp(text, ref start, ref length);
        var (lineStart, lineEnd) = LineAt(text, start);
        if (InCode(text, lineStart)) return null;
        var end = Math.Min(start + length, lineEnd);
        foreach (var run in RunsOf(text, lineStart, lineEnd, out _))
        {
            if (run.Kind == MdInlineKind.Link && start >= run.Start && end <= run.End) return (run.Start, run.Length, run.Target ?? "");
        }
        return null;
    }

    /// <summary>
    /// Makes the selection (or the word at the caret, or the address itself) a link to an address.
    /// In a link it changes the address, and an empty address takes the link away and keeps its text.
    /// </summary>
    public static MdEdit Link(string text, int start, int length, string address)
    {
        Clamp(text, ref start, ref length);
        address = CleanAddress(address);
        var (lineStart, lineEnd) = LineAt(text, start);
        if (InCode(text, lineStart)) return new(text, start, length);
        var runs = RunsOf(text, lineStart, lineEnd, out var contentStart);
        var from = Math.Max(start, contentStart);
        var to = Math.Clamp(start + length, from, lineEnd);
        foreach (var run in runs)
        {
            if (run.Kind != MdInlineKind.Link || from < run.Start || to > run.End) continue;
            var label = text[run.BodyStart..run.BodyEnd];
            var linked = address.Length == 0 ? label : $"[{label}]({address})";
            return new(text[..run.Start] + linked + text[run.End..], run.Start + (address.Length == 0 ? 0 : 1), label.Length);
        }
        if (address.Length == 0) return new(text, start, length);
        if (from == to)
        {
            while (from > contentStart && char.IsLetterOrDigit(text[from - 1])) from--;
            while (to < lineEnd && char.IsLetterOrDigit(text[to])) to++;
        }
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var run in runs)
            {
                if (from > run.Start && from <= run.BodyStart && to >= run.BodyEnd) (from, moved) = (run.Start, true);
                if (to >= run.BodyEnd && to < run.End && from <= run.BodyStart) (to, moved) = (run.End, true);
            }
        }
        while (from < to && char.IsWhiteSpace(text[from])) from++;
        while (to > from && char.IsWhiteSpace(text[to - 1])) to--;
        var shown = from == to ? address : text[from..to];
        return new(text[..from] + $"[{shown}]({address})" + text[to..], from + 1, shown.Length);
    }

    private static readonly Regex Scheme = new(@"^([A-Za-z][A-Za-z0-9+.-]*:|[#/.])", RegexOptions.CultureInvariant);

    /// <summary>An address a link can hold: no spaces or brackets, and `example.com` gets https.</summary>
    private static string CleanAddress(string address)
    {
        address = address.Trim().Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29");
        return address.Length == 0 || Scheme.IsMatch(address) ? address : "https://" + address;
    }

    /// <summary>
    /// Puts the selection's lines in a fenced code block; in a block already, it takes the block's
    /// two ``` lines away.
    /// </summary>
    public static MdEdit CodeBlock(string text, int start, int length)
    {
        Clamp(text, ref start, ref length);
        var end = start + length;
        var first = LineAt(text, start).Start;
        if (!InCode(text, first))
        {
            var last = LineAt(text, length > 0 && end > first && text[end - 1] == '\n' ? end - 1 : end).End;
            return new(text[..first] + "```\n" + text[first..last] + "\n```" + text[last..], start + 4, Math.Min(end, last) - start);
        }

        // The block around this line: its opening ``` line and, when it has one, its closing line.
        var (open, close) = (-1, -1);
        for (var line = LineAt(text, 0); ; line = LineAt(text, line.End + 1))
        {
            if (IsFence(text.AsSpan(line.Start, line.End - line.Start), open >= 0))
            {
                if (open < 0) open = line.Start;
                else if (line.Start >= first)
                {
                    close = line.Start;
                    break;
                }
                else open = -1;
            }
            if (line.End >= text.Length) break;
        }
        if (open < 0) return new(text, start, length);
        var openEnd = Math.Min(LineAt(text, open).End + 1, text.Length);
        var ranges = new List<(int From, int To)> { (open, openEnd) };
        if (close >= 0)
        {
            var closeEnd = LineAt(text, close).End;
            ranges.Add(closeEnd < text.Length ? (close, closeEnd + 1) : (Math.Max(close - 1, openEnd), closeEnd));
        }
        return new(Cut(text, ranges, ref start, ref end), start, end - start);
    }

    /// <summary>A horizontal rule on a line of its own below the caret, and the caret on the line after it.</summary>
    public static MdEdit Rule(string text, int start, int length)
    {
        Clamp(text, ref start, ref length);
        var (lineStart, lineEnd) = LineAt(text, start + length);
        if (InCode(text, lineStart)) return new(text, start, length);
        // A blank line above keeps `---` from reading as a heading underline in other Markdown readers.
        var blank = string.IsNullOrWhiteSpace(text[lineStart..lineEnd]);
        var above = !blank ? (Start: lineStart, End: lineEnd) : lineStart > 0 ? LineAt(text, lineStart - 1) : (Start: 0, End: 0);
        var lead = (blank ? "" : "\n") + (string.IsNullOrWhiteSpace(text[above.Start..above.End]) ? "" : "\n");
        var head = text[..(blank ? lineStart : lineEnd)] + lead + "---\n";
        return new(head + text[lineEnd..], head.Length);
    }
}
