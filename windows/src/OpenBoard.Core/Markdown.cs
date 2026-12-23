using System.Text.RegularExpressions;

namespace OpenBoard.Core;


public enum MdColor { Secondary, Tertiary, Accent, Link, Purple, Pink, Teal, Blue, Orange, Red }

/// The colors code is written in and the shading behind it, per theme. They are here, apart from
/// the app's other colors, so that a test holds each of them to 4.5 to 1 on the shading (OB-26,
/// OB-16): the palette's colors, the same in both themes, were 2.0 to 4.0 to 1 on it.
public static class CodeColors
{
    /// Behind inline code and a code block in a field that is being edited, and behind a code
    /// block in the formatted view. Opaque, because the rich edit control drops a color's alpha,
    /// and one color in both views, so the colors below are checked against what is drawn. Inline
    /// code in the formatted view has no shading: the field under it is darker than this in the
    /// dark theme and lighter in the light one, so the text only reads better there.
    public static string Shade(bool dark) => dark ? "#464646" : "#EEEEEE";

    /// The palette's color of that name, lighter in the dark theme and darker in the light one,
    /// by as little as 4.5 to 1 on the shading asks for (4.6, to be clear of rounding).
    public static string Hex(MdColor color, bool dark) => color switch
    {
        MdColor.Purple => dark ? "#C0AEDA" : "#7B5BA8",
        MdColor.Pink => dark ? "#F498D0" : "#CE007F",
        MdColor.Teal => dark ? "#37C7D0" : "#00767E",
        MdColor.Blue => dark ? "#80BCEA" : "#006CC0",
        MdColor.Orange => dark ? "#FAA06A" : "#B54909",
        MdColor.Red => dark ? "#F69DA4" : "#D51020",
        _ => throw new ArgumentOutOfRangeException(nameof(color), color, "A text color of the app, not a code color."),
    };
}

[Flags]
public enum MdStyle
{
    None = 0,
    Hidden = 1,
    Bold = 2,
    Italic = 4,
    Strike = 8,
    Code = 16,
    Mono = 32,
    Small = 64,
}

public sealed record MdSpan(int Start, int Length, MdStyle Style, MdColor? Color = null, string? Link = null);

public enum MdSymbol { None, Bullet, Unchecked, Checked }

internal enum MdInlineKind { Code, Bold, Italic, Strike, Link }

/// <summary>One formatted run in a line: its markers and what is between them, as offsets in the line's text.</summary>
internal readonly record struct MdInline(MdInlineKind Kind, int Start, int BodyStart, int BodyLength, int Length, string? Target = null)
{
    public int BodyEnd => BodyStart + BodyLength;
    public int End => Start + Length;
}

public sealed record MdLine(int Start, int Length, bool IsActive)
{
    public int HeadingLevel { get; init; }
    public MdSymbol Symbol { get; init; }
    public int SymbolLength { get; init; }
    public int HangLength { get; init; }
    public int CheckIndex { get; init; } = -1;
    public bool IsNumbered { get; init; }
    public bool IsQuote { get; init; }
    public bool IsRule { get; init; }
    public int CodeBlock { get; init; }
    public bool IsFence { get; init; }
    public string Language { get; init; } = "";
}

public sealed record MdResult(IReadOnlyList<MdLine> Lines, IReadOnlyList<MdSpan> Spans)
{
    public IReadOnlyDictionary<int, string> CodeBlocks { get; init; } = new Dictionary<int, string>();
}

public static class MarkdownStyler
{
    public const double CodePadding = 12;
    public static readonly double[] HeadingSizes = { 22, 18, 16, 15, 14, 14 };

    private static Regex R(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    internal static readonly Regex Heading = R(@"^(#{1,6})\s+");
    internal static readonly Regex Check = R(@"^(\s*)([-*+])\s+\[([ xX])\]\s+");
    internal static readonly Regex Bullet = R(@"^(\s*)([-*+])\s+");
    internal static readonly Regex Numbered = R(@"^(\s*)(\d+)([.)])\s+");
    internal static readonly Regex Quote = R(@"^>\s?");
    private static readonly Regex Rule = R(@"^\s*(-{3,}|\*{3,}|_{3,})\s*$");
    private static readonly Regex InlineCode = R(@"`([^`\n]+)`");
    internal static readonly Regex Fence = R(@"^\s*(```)");
    internal static readonly Regex OneLineFence = R(@"^\s*(```)(.+?)(```)\s*$");
    // The closing pair is the last one of a run of its character, so `***both***` is bold around italic.
    private static readonly Regex BoldPattern = R(@"(([*_])\2)(?=\S)(.+?)(?<=\S)\1(?!\2)");
    private static readonly Regex ItalicPattern = R(@"(?<![*_\w])([*_])(?=[^\s*_])(.+?)(?<=[^\s*_])\1(?![*_\w])");
    private static readonly Regex StrikePattern = R(@"~~(?=\S)(.+?)(?<=\S)~~");
    private static readonly Regex LinkPattern = R(@"\[([^\]\n]+)\]\(([^)\s]+)\)");

    public static List<(int Start, int Length)> Paragraphs(string text)
    {
        var lines = new List<(int, int)>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c != '\r' && c != '\n') continue;
            lines.Add((start, index - start));
            if (c == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            start = index + 1;
        }
        lines.Add((start, text.Length - start));
        return lines;
    }

    public static MdResult Style(string text, int? activeStart, int activeLength = 0)
    {
        var lines = new List<MdLine>();
        var spans = new List<MdSpan>();
        var blocks = new Dictionary<int, List<string>>();
        var inFence = false;
        var language = "";
        var block = 0;
        foreach (var (start, length) in Paragraphs(text))
        {
            var isActive = activeStart is { } a && (activeLength == 0
                ? a >= start && a <= start + length
                : a < start + length + 1 && a + activeLength > start);
            var raw = text.Substring(start, length);
            var line = new MdLine(start, length, isActive);

            if (!inFence && OneLineFence.Match(raw) is { Success: true } one)
            {
                spans.Add(new MdSpan(start + one.Groups[2].Index, one.Groups[2].Length, MdStyle.Code));
                foreach (var marker in new[] { one.Groups[1], one.Groups[3] })
                {
                    spans.Add(new MdSpan(start + marker.Index, marker.Length, MdStyle.Mono | (isActive ? 0 : MdStyle.Hidden), MdColor.Secondary));
                }
                lines.Add(line);
                continue;
            }
            if (Fence.Match(raw) is { Success: true } fence)
            {
                var label = raw[(fence.Groups[1].Index + fence.Groups[1].Length)..].Trim();
                if (!inFence)
                {
                    block++;
                    language = label.ToLowerInvariant();
                    blocks[block] = new List<string>();
                }
                inFence = !inFence;
                spans.Add(new MdSpan(start, length, MdStyle.Mono | (isActive || label.Length == 0 ? 0 : MdStyle.Small), MdColor.Secondary));
                if (!isActive) spans.Add(new MdSpan(start + fence.Groups[1].Index, fence.Groups[1].Length, MdStyle.Hidden));
                lines.Add(line with { CodeBlock = block, IsFence = true, Language = label });
                continue;
            }
            if (inFence)
            {
                spans.Add(new MdSpan(start, length, MdStyle.Mono));
                foreach (var (offset, count, color) in SyntaxHighlighter.Colors(raw, language))
                {
                    spans.Add(new MdSpan(start + offset, count, MdStyle.None, color));
                }
                blocks[block].Add(raw);
                lines.Add(line with { CodeBlock = block, Language = language });
                continue;
            }
            lines.Add(StyleLine(spans, raw, line));
        }
        return new MdResult(lines, spans)
        {
            CodeBlocks = blocks.ToDictionary(pair => pair.Key, pair => string.Join("\n", pair.Value)),
        };
    }

    private static MdLine StyleLine(List<MdSpan> spans, string raw, MdLine line)
    {
        var start = line.Start;
        var active = line.IsActive;
        void Hide(int offset, int length)
        {
            if (!active && length > 0) spans.Add(new MdSpan(start + offset, length, MdStyle.Hidden));
        }
        void Dim(int offset, int length) => spans.Add(new MdSpan(start + offset, length, MdStyle.None, MdColor.Secondary));
        var contentStart = 0;

        if (Heading.Match(raw) is { Success: true } heading)
        {
            Dim(0, heading.Length);
            Hide(0, heading.Length);
            contentStart = heading.Length;
            line = line with { HeadingLevel = heading.Groups[1].Length };
        }
        else if (Check.Match(raw) is { Success: true } check)
        {
            var isDone = check.Groups[3].Value != " ";
            var boxStart = check.Groups[2].Index;
            Dim(boxStart, check.Length - boxStart);
            Hide(boxStart, check.Length - boxStart);
            var rest = raw.Length - check.Length;
            if (isDone && rest > 0) spans.Add(new MdSpan(start + check.Length, rest, MdStyle.Strike, MdColor.Secondary));
            contentStart = check.Length;
            line = line with
            {
                Symbol = isDone ? MdSymbol.Checked : MdSymbol.Unchecked,
                SymbolLength = check.Length,
                HangLength = check.Length,
                CheckIndex = check.Groups[3].Index,
            };
        }
        else if (Bullet.Match(raw) is { Success: true } bullet)
        {
            Dim(bullet.Groups[2].Index, 1);
            Hide(bullet.Groups[2].Index, bullet.Length - bullet.Groups[2].Index);
            contentStart = bullet.Length;
            line = line with { Symbol = MdSymbol.Bullet, SymbolLength = bullet.Length, HangLength = bullet.Length };
        }
        else if (Numbered.Match(raw) is { Success: true } numbered)
        {
            Dim(0, numbered.Length);
            contentStart = numbered.Length;
            line = line with { IsNumbered = true, HangLength = numbered.Length };
        }
        else if (Quote.Match(raw) is { Success: true } quote)
        {
            Dim(0, quote.Length);
            Hide(0, quote.Length);
            spans.Add(new MdSpan(start + quote.Length, raw.Length - quote.Length, MdStyle.None, MdColor.Secondary));
            contentStart = quote.Length;
            line = line with { IsQuote = true, HangLength = quote.Length };
        }
        else if (Rule.IsMatch(raw))
        {
            spans.Add(new MdSpan(start, raw.Length, active ? MdStyle.None : MdStyle.Strike, MdColor.Tertiary));
            return line with { IsRule = true };
        }

        if (contentStart >= raw.Length) return line;
        var content = raw[contentStart..];

        foreach (var found in Inlines(content))
        {
            var at = contentStart + found.Start;
            var bodyAt = contentStart + found.BodyStart;
            spans.Add(found.Kind switch
            {
                MdInlineKind.Code => new MdSpan(start + bodyAt, found.BodyLength, MdStyle.Code),
                MdInlineKind.Bold => new MdSpan(start + bodyAt, found.BodyLength, MdStyle.Bold),
                MdInlineKind.Italic => new MdSpan(start + bodyAt, found.BodyLength, MdStyle.Italic),
                MdInlineKind.Strike => new MdSpan(start + bodyAt, found.BodyLength, MdStyle.Strike),
                _ => new MdSpan(start + bodyAt, found.BodyLength, MdStyle.None, MdColor.Link,
                    Uri.TryCreate(found.Target, UriKind.Absolute, out _) ? found.Target : null),
            });
            foreach (var (offset, count) in new[] { (at, bodyAt - at), (bodyAt + found.BodyLength, at + found.Length - bodyAt - found.BodyLength) })
            {
                Dim(offset, count);
                Hide(offset, count);
            }
        }
        return line;
    }

    /// <summary>
    /// The formatted runs of one line's text (after its heading or list marker): inline code first,
    /// then bold, italic, strikethrough, and links outside it. The styler and the editing commands
    /// (<see cref="MarkdownEdit"/>) both read a line with this, so a button changes what is shown.
    /// </summary>
    internal static List<MdInline> Inlines(string content)
    {
        var found = new List<MdInline>();
        foreach (Match match in InlineCode.Matches(content))
        {
            found.Add(new MdInline(MdInlineKind.Code, match.Index, match.Index + 1, match.Length - 2, match.Length));
        }
        var codes = found.Count;
        bool OutsideCode(Match match)
        {
            for (var index = 0; index < codes; index++)
            {
                if (match.Index < found[index].Start + found[index].Length && match.Index + match.Length > found[index].Start) return false;
            }
            return true;
        }
        void Add(MdInlineKind kind, Match match, Group body, string? target = null) =>
            found.Add(new MdInline(kind, match.Index, body.Index, body.Length, match.Length, target));

        // Italic is read with the bold markers blanked, so `**_both_**` and `***both***` find the
        // italic inside the bold.
        var withoutBold = content.ToCharArray();
        foreach (Match match in BoldPattern.Matches(content))
        {
            if (!OutsideCode(match)) continue;
            var body = match.Groups[3];
            Add(MdInlineKind.Bold, match, body);
            for (var index = match.Index; index < match.Index + match.Length; index++)
            {
                if (index < body.Index || index >= body.Index + body.Length) withoutBold[index] = '\u0001';
            }
        }
        foreach (Match match in ItalicPattern.Matches(new string(withoutBold)))
        {
            if (OutsideCode(match)) Add(MdInlineKind.Italic, match, match.Groups[2]);
        }
        foreach (Match match in StrikePattern.Matches(content))
        {
            if (OutsideCode(match)) Add(MdInlineKind.Strike, match, match.Groups[1]);
        }
        foreach (Match match in LinkPattern.Matches(content))
        {
            if (OutsideCode(match)) Add(MdInlineKind.Link, match, match.Groups[1], match.Groups[2].Value);
        }
        return found;
    }

    public static string ToggleCheck(string text, int lineStart, int checkIndex)
    {
        var at = lineStart + checkIndex;
        if (at < 0 || at >= text.Length) return text;
        var replacement = text[at] == ' ' ? 'x' : ' ';
        return string.Concat(text.AsSpan(0, at), replacement.ToString(), text.AsSpan(at + 1));
    }

    public static (string Text, int SelectionStart, int SelectionLength) Wrap(string text, int start, int length, string marker)
    {
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);
        var selected = text.Substring(start, length);
        var result = string.Concat(text.AsSpan(0, start), marker + selected + marker, text.AsSpan(start + length));
        return (result, start + marker.Length, length);
    }
}

public static class SyntaxHighlighter
{
    private sealed record Language(HashSet<string> Keywords, bool CaseInsensitive, string[] LineComments, Regex? Keys, bool Tags);

    private static HashSet<string> Words(string list) => list.Split(' ').ToHashSet();
    private static readonly string[] CLike = { "//" };

    private static readonly Dictionary<string, Language> Languages = BuildLanguages();

    private static Dictionary<string, Language> BuildLanguages()
    {
        Language L(string words, string[]? comments = null, bool insensitive = false, string? keys = null, bool tags = false) =>
            new(Words(words), insensitive, comments ?? Array.Empty<string>(), keys is null ? null : new Regex(keys), tags);
        var swift = L("let var func if else guard return struct class enum protocol extension import for in while repeat switch case default break continue true false nil self Self init deinit throw throws rethrows try catch async await static private public internal fileprivate open some any where as is inout mutating final override lazy weak defer do", CLike);
        var script = L("const let var function return if else for of in while do switch case default break continue new class extends import from export as async await try catch finally throw true false null undefined this typeof instanceof interface type enum implements readonly public private protected static yield delete void", CLike);
        var python = L("def class return if elif else for while in import from as with try except finally raise True False None and or not is lambda yield pass break continue async await global nonlocal assert del self", new[] { "#" });
        var go = L("func package import var const type struct interface map chan go defer return if else for range switch case default break continue fallthrough select nil true false", CLike);
        var rust = L("fn let mut pub struct enum impl trait use mod match if else for while loop return true false self Self as ref where async await crate super const static move dyn unsafe type in break continue", CLike);
        var jvm = L("public private protected class interface extends implements static final abstract void int long double float boolean char byte short new return if else for while do switch case default break continue try catch finally throw throws import package true false null this super fun val var object when is in out data sealed override open companion suspend", CLike);
        var c = L("int long short char float double void unsigned signed const static struct union enum typedef return if else for while do switch case default break continue sizeof include define class public private protected virtual template typename namespace using new delete true false nullptr auto", CLike);
        var ruby = L("def end class module if elsif else unless do while until for in return require require_relative true false nil self yield begin rescue ensure then case when attr_accessor", new[] { "#" });
        var shell = L("if then else elif fi for do done while until case esac function return export local in echo cd exit source set unset readonly", new[] { "#" });
        var sql = L("select from where insert into update set delete create table alter drop join left right inner outer full on as and or not null is in order by group having limit offset values primary key foreign references distinct union all case when then else end count sum avg min max", new[] { "--" }, insensitive: true);
        var yaml = L("true false null yes no on off", new[] { "#" }, keys: @"^\s*-?\s*([\w.-]+)\s*:");
        var json = L("true false null", keys: "(\"[^\"\\n]*\")\\s*:");
        var css = L("", keys: @"([\w-]+)\s*:");
        var html = L("", tags: true);
        return new Dictionary<string, Language>
        {
            ["swift"] = swift, ["js"] = script, ["javascript"] = script, ["ts"] = script, ["typescript"] = script, ["jsx"] = script, ["tsx"] = script,
            ["python"] = python, ["py"] = python, ["go"] = go, ["golang"] = go, ["rust"] = rust, ["rs"] = rust,
            ["java"] = jvm, ["kotlin"] = jvm, ["kt"] = jvm, ["scala"] = jvm, ["c"] = c, ["cpp"] = c, ["c++"] = c, ["h"] = c, ["objc"] = c, ["cs"] = jvm, ["csharp"] = jvm,
            ["ruby"] = ruby, ["rb"] = ruby, ["sh"] = shell, ["bash"] = shell, ["zsh"] = shell, ["shell"] = shell, ["console"] = shell,
            ["powershell"] = shell, ["ps1"] = shell,
            ["sql"] = sql, ["yaml"] = yaml, ["yml"] = yaml, ["json"] = json, ["css"] = css, ["scss"] = css,
            ["html"] = html, ["xml"] = html, ["svg"] = html, ["vue"] = html, ["xaml"] = html,
        };
    }

    private static readonly Regex StringPattern = new("\"(?:[^\"\\\\\\n]|\\\\.)*\"|'(?:[^'\\\\\\n]|\\\\.)*'|`[^`\\n]*`");
    private static readonly Regex NumberPattern = new(@"\b\d+(?:\.\d+)?\b");
    private static readonly Regex WordPattern = new(@"\b[A-Za-z_][A-Za-z0-9_]*\b");
    private static readonly Regex TagPattern = new(@"</?([\w:-]+)|/?>");
    private static readonly Regex AttributePattern = new(@"\s([\w:-]+)=");
    private static readonly Regex HtmlComment = new(@"<!--.*?(-->|$)");
    private static readonly Language Fallback = new(new HashSet<string>(), false, new[] { "//", "#" }, null, false);

    public static List<(int Offset, int Length, MdColor Color)> Colors(string line, string languageName)
    {
        var language = Languages.TryGetValue(languageName, out var known) ? known : Fallback;
        var colors = new List<(int, int, MdColor)>();
        foreach (Match match in NumberPattern.Matches(line)) colors.Add((match.Index, match.Length, MdColor.Purple));
        foreach (Match match in WordPattern.Matches(line))
        {
            var token = match.Value;
            if (language.Keywords.Contains(language.CaseInsensitive ? token.ToLowerInvariant() : token))
            {
                colors.Add((match.Index, match.Length, MdColor.Pink));
            }
            else if (char.IsUpper(token[0]) && !language.CaseInsensitive && !language.Tags)
            {
                colors.Add((match.Index, match.Length, MdColor.Teal));
            }
        }
        if (language.Tags)
        {
            foreach (Match match in TagPattern.Matches(line)) colors.Add((match.Index, match.Length, MdColor.Blue));
            foreach (Match match in AttributePattern.Matches(line)) colors.Add((match.Groups[1].Index, match.Groups[1].Length, MdColor.Orange));
        }
        if (language.Keys is { } keys)
        {
            foreach (Match match in keys.Matches(line)) colors.Add((match.Groups[1].Index, match.Groups[1].Length, MdColor.Teal));
        }
        var strings = StringPattern.Matches(line).Select(match => (match.Index, match.Length)).ToList();
        foreach (var (index, length) in strings) colors.Add((index, length, MdColor.Red));

        foreach (var marker in language.LineComments)
        {
            var from = 0;
            while (from <= line.Length)
            {
                var found = line.IndexOf(marker, from, StringComparison.Ordinal);
                if (found < 0) break;
                if (!strings.Any(range => found >= range.Index && found < range.Index + range.Length))
                {
                    colors.Add((found, line.Length - found, MdColor.Secondary));
                    break;
                }
                from = found + marker.Length;
            }
        }
        if (language.Tags)
        {
            foreach (Match match in HtmlComment.Matches(line)) colors.Add((match.Index, match.Length, MdColor.Secondary));
        }
        return colors;
    }
}
