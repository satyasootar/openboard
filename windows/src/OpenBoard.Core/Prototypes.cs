using System.Text.Json;

namespace OpenBoard.Core;

/// One file of a prototype's version: the path the page asks for it by, the hash that names its
/// stored content, its size in bytes.
public sealed record PrototypeFile
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public long Size { get; set; }
}

/// A prototype as the core stores it (<c>core/src/prototype.rs</c>): a small clickable web page
/// that belongs to a project. The app only shows it and records what the user decides.
public sealed record Prototype
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    /// 3 in WEB-P3.
    public long Number { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// draft, review, or approved.
    public string State { get; set; } = "draft";
    public long? ApprovedVersion { get; set; }
    /// The values the user left the tweaks at, by knob name.
    public JsonElement Tweaks { get; set; }
    /// The variant picked of the newest version; empty when none was.
    public string Variant { get; set; } = "";
    public string? TaskId { get; set; }
    /// The JavaScript errors of the last run: version, variant, at, messages.
    public JsonElement Errors { get; set; }
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public long? ArchivedAt { get; set; }
    /// The newest version, its variants, and the comments still open.
    public long Version { get; set; }
    public List<string> Variants { get; set; } = new();
    public long OpenComments { get; set; }

    public string StateTitle => State switch
    {
        "review" => "In review",
        "approved" => "Approved",
        _ => "Draft",
    };

    /// The messages of the last run's errors; empty when it ran clean.
    public IReadOnlyList<string> ErrorMessages
    {
        get
        {
            if (Errors.ValueKind != JsonValueKind.Object || !Errors.TryGetProperty("messages", out var messages)
                || messages.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
            return messages.EnumerateArray().Where(message => message.ValueKind == JsonValueKind.String)
                .Select(message => message.GetString()!).ToList();
        }
    }
}

public sealed record PrototypeVersion
{
    public string PrototypeId { get; set; } = "";
    public long Number { get; set; }
    public string Variant { get; set; } = "A";
    public long At { get; set; }
    public string Actor { get; set; } = "";
    public string Note { get; set; } = "";
    public List<PrototypeFile> Files { get; set; } = new();
}

public sealed record PrototypeComment
{
    public string Id { get; set; } = "";
    public string PrototypeId { get; set; } = "";
    public long Number { get; set; }
    public long Version { get; set; }
    public string Variant { get; set; } = "A";
    public string Text { get; set; } = "";
    /// The element it points at; all empty for general feedback.
    public string Selector { get; set; } = "";
    public string ElementText { get; set; } = "";
    public string Place { get; set; } = "";
    /// open or resolved.
    public string State { get; set; } = "open";
    public string Reply { get; set; } = "";
    public long CreatedAt { get; set; }
    public string Actor { get; set; } = "";
    public long? ResolvedAt { get; set; }
    public string ResolvedBy { get; set; } = "";
}

/// The three widths a prototype is shown at.
public enum PrototypeWidth { Desktop, Tablet, Mobile }

public static class PrototypeWidths
{
    public static readonly PrototypeWidth[] All = { PrototypeWidth.Desktop, PrototypeWidth.Tablet, PrototypeWidth.Mobile };

    /// The page's width in pixels; null fills the room there is.
    public static double? Pixels(this PrototypeWidth width) => width switch
    {
        PrototypeWidth.Tablet => 768,
        PrototypeWidth.Mobile => 375,
        _ => null,
    };

    public static string Title(this PrototypeWidth width) => width switch
    {
        PrototypeWidth.Tablet => "Tablet (768)",
        PrototypeWidth.Mobile => "Mobile (375)",
        _ => "Desktop",
    };
}

/// <summary>
/// Where a prototype runs and what it may ask for. Each prototype has its own address, so the web
/// view keeps each one's stored data apart; the address never leaves the machine (<c>.example</c>
/// is reserved: no such site can exist). Everything a page asks for is checked here, and only its
/// own files and what it made itself (<c>data:</c>, <c>blob:</c>) pass.
/// </summary>
public static class PrototypeSite
{
    public const string Suffix = ".prototype.example";

    /// The host name for a prototype's id; null when the id is not one a host name can carry (ids
    /// are the core's: letters, digits, and dashes).
    public static string? Host(string prototypeId) =>
        prototypeId.Length is > 0 and <= 60 && prototypeId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            && prototypeId[0] != '-' && prototypeId[^1] != '-'
            ? prototypeId.ToLowerInvariant() + Suffix
            : null;

    public static string Origin(string host) => $"https://{host}";

    /// The page a prototype opens with.
    public static string Start(string host) => $"https://{host}/index.html";

    /// Whether a page of <paramref name="host"/> may load this address as a file of its own, an
    /// image, a script, a frame, a fetch: its own files over https, or data it holds itself.
    public static bool Allows(string? address, string host)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme switch
        {
            "https" => IsOwn(uri, host),
            "data" => true,
            // A blob belongs to the page that made it: blob:https://<host>/<id>.
            "blob" => Uri.TryCreate(uri.AbsolutePath, UriKind.Absolute, out var inner) && inner.Scheme == "https" && IsOwn(inner, host),
            _ => false,
        };
    }

    /// Whether the page itself, or a frame in it, may go to this address. A frame may also be
    /// empty (<c>about:blank</c>, <c>about:srcdoc</c>); the page itself may not.
    public static bool AllowsNavigation(string? address, string host, bool frame)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "https") return IsOwn(uri, host);
        return frame && uri.Scheme == "about" && uri.AbsolutePath is "blank" or "srcdoc";
    }

    private static bool IsOwn(Uri uri, string host) =>
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && string.Equals(uri.IdnHost, host, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The folder for the web view's own data (its cache, the pages' stored data): under the user's
    /// local app data, which is never synced or backed up, and never beside the store. A test run
    /// keeps it with its test store, so it never touches the real one.
    /// </summary>
    public static string DataFolder(string storePath, bool isTest, string localAppData) => isTest
        ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storePath))!, "WebView")
        : Path.Combine(localAppData, "OpenBoard", "WebView");

    /// A card's picture is at most this many bytes.
    public const int PictureLimit = 30 * 1024;

    /// Where the cards' pictures are kept, beside the web view's data: a cache, so the folder can
    /// be deleted at any time, and a prototype's picture is made again when it is next opened.
    public static string PicturesFolder(string storePath, bool isTest, string localAppData) =>
        Path.Combine(Path.GetDirectoryName(DataFolder(storePath, isTest, localAppData))!, "PrototypePictures");

    /// The picture of a prototype; null for an id that can't be a file name.
    public static string? PictureFile(string folder, string prototypeId) =>
        Host(prototypeId) is null ? null : Path.Combine(folder, prototypeId.ToLowerInvariant() + ".jpg");

    /// A version's folder as one zip file, written whole or not at all.
    public static void Zip(string folder, string destination)
    {
        var part = destination + ".tmp";
        File.Delete(part);
        System.IO.Compression.ZipFile.CreateFromDirectory(folder, part);
        File.Move(part, destination, true);
    }

    /// Deletes a folder of data that is made again when needed (the web view's, the pictures').
    /// A missing folder is fine; a file something still holds open throws, and nothing else is lost.
    public static void Clear(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    /// The file of a run folder a version's path names, or null when the path would leave the
    /// folder (the core never stores such a path; this is the second lock).
    public static string? FileIn(string folder, string path)
    {
        var root = Path.GetFullPath(folder);
        var full = Path.GetFullPath(Path.Combine(root, path));
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static readonly string[] TextKinds = { ".html", ".css", ".js", ".json", ".svg" };

    /// Whether Code shows a file as text (the others are pictures and fonts).
    public static bool IsText(string path) => TextKinds.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1048576.0:0.#} MB";
}

/// What to do with the web view now.
public enum WebViewStep { Nothing, Suspend, Close }

/// One knob of a prototype's <c>tweaks.json</c>: a value the user can move while the page runs.
public sealed record TweakKnob(string Name, string Kind, string Variable)
{
    public double Min { get; init; }
    public double Max { get; init; } = 1;
    public double Step { get; init; } = 1;
    /// Written after a number: px, rem, %.
    public string Unit { get; init; } = "";
    /// What a switch sets the variable to.
    public string On { get; init; } = "1";
    public string Off { get; init; } = "0";
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    /// Where the file starts it: a number, a word, or true or false; null for the kind's own start.
    public object? Start { get; init; }
}

/// <summary>
/// Reads a prototype's knobs and turns their values into what the page is given. A value is a
/// number (number), true or false (switch), or a word (color, choice); the page only ever gets a
/// CSS variable's name and a short text for it, both checked here.
/// </summary>
public static class PrototypeTweaks
{
    /// The knobs of a <c>tweaks.json</c>. The core checked the file when it was saved; one that
    /// doesn't read (or a knob that doesn't) is left out, not an error.
    public static List<TweakKnob> Read(string json)
    {
        var knobs = new List<TweakKnob>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return knobs;
            foreach (var item in document.RootElement.EnumerateArray().Take(24))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string Word(string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
                double? Number(string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : null;
                var (name, kind, variable) = (Word("name"), Word("kind"), Word("var"));
                if (name.Length is 0 or > 40 || !IsVariable(variable) || kind is not ("number" or "color" or "switch" or "choice")) continue;
                if (knobs.Any(knob => string.Equals(knob.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                var options = item.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(option => option.ValueKind == JsonValueKind.String).Select(option => option.GetString()!).Where(IsCssText).Take(12).ToList()
                    : new List<string>();
                var (min, max) = (Number("min") ?? 0, Number("max") ?? 1);
                if (kind == "number" && !(min < max)) continue;
                if (kind == "choice" && options.Count == 0) continue;
                object? start = !item.TryGetProperty("value", out var given) ? null : given.ValueKind switch
                {
                    JsonValueKind.Number when given.TryGetDouble(out var number) => number,
                    JsonValueKind.String => given.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                };
                var step = Number("step") is { } stride && stride > 0 ? stride : 1;
                var unit = Word("unit");
                knobs.Add(new TweakKnob(name, kind, variable)
                {
                    Min = min, Max = max, Step = step,
                    Unit = unit.Length <= 8 && unit.All(character => char.IsAsciiLetter(character) || character == '%') ? unit : "",
                    On = Word("on") is { Length: > 0 } on && IsCssText(on) ? on : "1",
                    Off = Word("off") is { Length: > 0 } off && IsCssText(off) ? off : "0",
                    Options = options,
                    Start = start,
                });
            }
        }
        catch (JsonException)
        {
            knobs.Clear();
        }
        return knobs;
    }

    /// A knob's value: what the user left it at (<paramref name="saved"/>, by knob name), else where
    /// the file starts it, else the kind's own start. Always one the knob allows.
    public static object Value(TweakKnob knob, IReadOnlyDictionary<string, object> saved) =>
        Allowed(knob, saved.GetValueOrDefault(knob.Name)) ?? Allowed(knob, knob.Start) ?? knob.Kind switch
        {
            "number" => knob.Min,
            "switch" => false,
            "choice" => knob.Options[0],
            _ => "#000000",
        };

    /// The saved values of a prototype (<see cref="Prototype.Tweaks"/>) as knob name and value.
    public static Dictionary<string, object> Saved(JsonElement tweaks)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        if (tweaks.ValueKind != JsonValueKind.Object) return values;
        foreach (var value in tweaks.EnumerateObject())
        {
            switch (value.Value.ValueKind)
            {
                case JsonValueKind.Number when value.Value.TryGetDouble(out var number): values[value.Name] = number; break;
                case JsonValueKind.String: values[value.Name] = value.Value.GetString()!; break;
                case JsonValueKind.True: values[value.Name] = true; break;
                case JsonValueKind.False: values[value.Name] = false; break;
            }
        }
        return values;
    }

    /// What the page's CSS variable is set to for a value.
    public static string Css(TweakKnob knob, object value) => Allowed(knob, value) switch
    {
        double number => number.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + knob.Unit,
        bool on => on ? knob.On : knob.Off,
        string word => word,
        _ => "",
    };

    /// Every knob's CSS variable and its text, for the page.
    public static Dictionary<string, string> Variables(IEnumerable<TweakKnob> knobs, IReadOnlyDictionary<string, object> values) =>
        knobs.GroupBy(knob => knob.Variable).ToDictionary(group => group.Key, group => Css(group.Last(), Value(group.Last(), values)));

    /// The value when the knob allows it (a number is brought into min to max, on a step), else null.
    private static object? Allowed(TweakKnob knob, object? value) => (knob.Kind, value) switch
    {
        ("number", double number) when double.IsFinite(number) =>
            Math.Clamp(Math.Round(knob.Min + Math.Round((number - knob.Min) / knob.Step) * knob.Step, 6), knob.Min, knob.Max),
        ("switch", bool on) => on,
        ("choice", string word) when knob.Options.Contains(word) => word,
        ("color", string word) when IsColor(word) => word.ToLowerInvariant(),
        _ => null,
    };

    /// #rgb or #rrggbb.
    public static bool IsColor(string word) => word.Length is 4 or 7 && word[0] == '#' && word.Skip(1).All(Uri.IsHexDigit);

    private static bool IsVariable(string name) =>
        name.Length is > 2 and <= 64 && name.StartsWith("--", StringComparison.Ordinal)
        && name.Skip(2).All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    /// A short value for a CSS variable: letters, digits, and the few signs sizes, colors, and
    /// font names use. Nothing that ends a declaration or opens a function or an address.
    private static bool IsCssText(string text) =>
        text.Length is > 0 and <= 60 && text.All(character => char.IsAsciiLetterOrDigit(character) || " .,#%-_/".Contains(character));
}

/// <summary>
/// What a prototype's page told the app (<c>WebMessageReceived</c>). Anything that runs in the page
/// can send these, so every one is a stranger's text: read here, cut to size, and never more than
/// the few kinds below. A message that is anything else is dropped.
/// </summary>
public sealed record PageMessage(string Kind, string Text = "", string Selector = "", string ElementText = "", string Place = "")
{
    public const int MaxLength = 16 * 1024;
    /// Esc that the page did not use.
    public const string Escape = "escape";
    /// A JavaScript error, or a file that did not load: <see cref="Text"/>.
    public const string Error = "error";
    /// In comment mode an element was picked: its selector, its own text, and where it is (JSON).
    public const string Picked = "picked";

    public static PageMessage? Read(string json)
    {
        if (json.Length > MaxLength) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string Field(string name, int most) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Cut(value.GetString()!, most) : "";
            switch (Field("kind", 16))
            {
                case Escape:
                    return new PageMessage(Escape);
                case Error:
                    var message = Field("message", 500);
                    return message.Length == 0 ? null : new PageMessage(Error, message);
                case Picked:
                    var selector = Field("selector", 500);
                    return selector.Length == 0 ? null : new PageMessage(Picked, "", selector, Field("text", 200), PlaceOf(root));
                default:
                    return null;
            }
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// Four whole numbers, written again by the app: nothing else of the page's object is kept.
    private static string PlaceOf(JsonElement root)
    {
        if (!root.TryGetProperty("place", out var place) || place.ValueKind != JsonValueKind.Object) return "";
        var numbers = new Dictionary<string, long>();
        foreach (var name in new[] { "x", "y", "width", "height" })
        {
            if (!place.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number
                || !value.TryGetDouble(out var number) || !double.IsFinite(number) || Math.Abs(number) > 10_000_000) return "";
            numbers[name] = (long)Math.Round(number);
        }
        return JsonSerializer.Serialize(numbers);
    }

    /// Without control characters (a message is shown and stored as one line) and at most so long.
    private static string Cut(string text, int most)
    {
        var line = string.Concat(text.Select(character => char.IsControl(character) ? ' ' : character)).Trim();
        if (line.Length <= most) return line;
        // Not in the middle of a pair.
        var end = char.IsHighSurrogate(line[most - 1]) ? most - 1 : most;
        return line[..end];
    }
}

/// <summary>
/// When the one web view exists. It is made the first time a prototype is opened, never at launch
/// or for the list, and reused for every prototype after that. While no prototype is on screen
/// (another tab, another project, the window minimized) it is suspended, and once the prototype
/// page has been left for a minute it is closed, which gives its memory back. Ask
/// <see cref="Next"/> often (the view does every second); it is only a comparison.
/// </summary>
public sealed class WebViewLifetime
{
    public static readonly TimeSpan CloseAfter = TimeSpan.FromSeconds(60);
    private DateTime? leftAt;

    public bool Exists { get; private set; }
    public bool IsSuspended { get; private set; }

    /// A prototype is about to show. True when the web view has to be made first.
    public bool Open()
    {
        leftAt = null;
        IsSuspended = false;
        if (Exists) return false;
        Exists = true;
        return true;
    }

    /// The web view is gone (closed here, or its process ended).
    public void Closed()
    {
        Exists = false;
        IsSuspended = false;
        leftAt = null;
    }

    /// <param name="onPage">A prototype's page is the page shown.</param>
    /// <param name="visible">The window is on screen (not minimized).</param>
    public WebViewStep Next(bool onPage, bool visible)
    {
        if (!Exists) return WebViewStep.Nothing;
        if (onPage)
        {
            leftAt = null;
            if (visible)
            {
                // Showing again resumes it by itself.
                IsSuspended = false;
                return WebViewStep.Nothing;
            }
        }
        else
        {
            leftAt ??= Day.Now();
            if (Day.Now() - leftAt >= CloseAfter)
            {
                Closed();
                return WebViewStep.Close;
            }
        }
        if (IsSuspended) return WebViewStep.Nothing;
        IsSuspended = true;
        return WebViewStep.Suspend;
    }
}

public sealed partial class AppModel
{
    /// The selected project's prototypes, newest change first (the core's order).
    public IReadOnlyList<Prototype> Prototypes { get; private set; } = Array.Empty<Prototype>();
    /// The other projects' prototypes, read when first asked for and until the next reload.
    private readonly Dictionary<string, IReadOnlyList<Prototype>> prototypesElsewhere = new(StringComparer.Ordinal);

    private string? openPrototypeId;
    /// The prototype whose page is open in the Prototypes tab; null shows the list.
    public string? OpenPrototypeId { get => openPrototypeId; set => Set(ref openPrototypeId, value); }

    public Prototype? OpenPrototype => openPrototypeId is { } id ? Prototypes.FirstOrDefault(prototype => prototype.Id == id) : null;

    /// Whether a prototype's page is what the window shows: the one time the web view is needed.
    public bool ShowsPrototype => !destination.IsHome && projectTab == ProjectTab.Prototypes && OpenPrototype is not null;

    /// WEB-P3: the id agents and the command use.
    public string Identifier(Prototype prototype) => $"{ProjectWithId(prototype.ProjectId)?.Key ?? ""}-P{prototype.Number}";

    /// How many prototypes a project has, for the sidebar; read once until the data changes.
    public int PrototypeCount(string projectId) => PrototypesOf(projectId).Count;

    /// The prototypes that say this work item is theirs, for the item's Links.
    public IReadOnlyList<Prototype> PrototypesFor(TaskItem task) =>
        PrototypesOf(task.ProjectId).Where(prototype => prototype.TaskId == task.Id).ToList();

    private IReadOnlyList<Prototype> PrototypesOf(string projectId)
    {
        if (projectId == destination.ProjectId) return Prototypes;
        if (!prototypesElsewhere.TryGetValue(projectId, out var list))
        {
            try { list = Store.Prototypes(projectId); }
            catch (CoreException) { list = Array.Empty<Prototype>(); }
            prototypesElsewhere[projectId] = list;
        }
        return list;
    }

    /// Ctrl K: the prototypes of every project whose name or id (WEB-P3) has every word of the query.
    public List<Prototype> FindPrototypes(string query, int limit = 8)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new List<Prototype>();
        return Projects.SelectMany(project => PrototypesOf(project.Id))
            .Where(prototype => words.All(word => prototype.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || Identifier(prototype).Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Take(limit).ToList();
    }

    /// Counts the opens: the view loads the newest version each time a prototype is opened, the
    /// one that was open before included.
    public int PrototypeOpens { get; private set; }

    public void ShowPrototype(Prototype prototype)
    {
        Destination = Destination.Project(prototype.ProjectId);
        ProjectTab = ProjectTab.Prototypes;
        // The page takes the room: a work item's panel it was opened from closes.
        SelectedTaskId = null;
        PrototypeOpens++;
        OpenPrototypeId = prototype.Id;
    }

    /// More › New work item from this: the new work item sheet, written about the prototype. The
    /// item links to the prototype once it is made (<see cref="LinkPrototype"/>).
    public void BeginTaskFromPrototype(Prototype prototype)
    {
        BeginNewTask();
        if (TaskDraft is not { EditingTaskId: null } draft || draft.ProjectId != prototype.ProjectId) return;
        var id = Identifier(prototype);
        draft.Title = prototype.Name;
        draft.Notes = $"Build what the prototype **{id} {prototype.Name}** shows.\n\n"
            + $"Its brief (the approved version's files, the picked variant, the tweak values, and the comments): `openboard prototype-handoff {id}`";
        draft.PrototypeId = prototype.Id;
    }

    /// A work item made from a prototype becomes the prototype's work item, unless it has one.
    private void LinkPrototype(TaskDraft draft, TaskItem task)
    {
        if (draft.PrototypeId is not { } id) return;
        if (Attempt(() => Store.Prototype(id)) is { TaskId: null }) Attempt(() => { Store.SetPrototypeTask(id, task.Id); });
    }

    /// After the app itself changed a prototype (a comment, its state, its errors): the list
    /// again, without reading the work items.
    public void PrototypesChanged()
    {
        ReloadPrototypes();
        Changed(nameof(Prototypes));
    }

    private void ReloadPrototypes()
    {
        prototypesElsewhere.Clear();
        Prototypes = destination.ProjectId is { } id ? Attempt(() => Store.Prototypes(id)) ?? new List<Prototype>() : Array.Empty<Prototype>();
        if (openPrototypeId is { } open && Prototypes.All(prototype => prototype.Id != open)) OpenPrototypeId = null;
    }
}
