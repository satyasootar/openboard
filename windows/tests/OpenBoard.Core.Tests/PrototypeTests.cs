using System.Diagnostics;
using System.Text.Json;
using OpenBoard.Core;
using Xunit;
using Xunit.Abstractions;

namespace OpenBoard.Core.Tests;

public sealed class PrototypeTests(ITestOutputHelper output)
{
    private static ProjectStore.PrototypeSource[] Three() =>
    [
        new("index.html", "<link rel=stylesheet href=style.css><button id=go>Next</button><script src=app.js></script>"),
        new("app.js", "go.onclick = () => document.body.dataset.screen = 2;"),
        new("style.css", "body { margin: 0 }"),
    ];

    [Fact]
    public void TheStoreKeepsPrototypesVersionsAndWhatTheUserDecides()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var other = temp.Store.CreateProject("Reading");
        var made = temp.Store.CreatePrototype(web.Id, "Checkout, three steps", Three());
        Assert.Equal((1, "draft", 1), ((int)made.Number, made.State, (int)made.Version));
        Assert.Equal("Draft", made.StateTitle);
        Assert.Single(temp.Store.Prototypes(web.Id));
        Assert.Empty(temp.Store.Prototypes(other.Id));

        // A new version with one file changed; the folder it runs from holds every file under its name.
        var version = temp.Store.SavePrototypeVersion(made.Id, [new("app.js", "go.onclick = () => document.body.dataset.screen = 3;")], note: "Skips a step");
        Assert.Equal((2, 3), ((int)version.Number, version.Files.Count));
        var folder = temp.Store.PrototypeFolder(made.Id);
        Assert.EndsWith(Path.Combine("run", "2A"), folder);
        Assert.Contains("screen = 3", File.ReadAllText(PrototypeSite.FileIn(folder, "app.js")!));
        Assert.Contains("screen = 2", File.ReadAllText(Path.Combine(temp.Store.PrototypeFolder(made.Id, 1), "app.js")));
        Assert.Equal(2, temp.Store.PrototypeVersions(made.Id).Count);
        // What the core refuses comes back with its reason, and nothing of it is saved.
        var refused = Assert.Throws<CoreException>(() => temp.Store.SavePrototypeVersion(made.Id, [new("..\\outside.html", "x")]));
        Assert.Contains("not a file name a prototype can have", refused.Message);
        Assert.Throws<CoreException>(() => temp.Store.SavePrototypeVersion(made.Id, [new("tool.exe", "MZ")]));
        Assert.Equal(2L, temp.Store.Prototype(made.Id).Version);

        // The app's own part: a comment on an element, the errors of a run, the tweak values, the state.
        var comment = temp.Store.AddPrototypeComment(made.Id, "Make it green", 2, "A", "#go", "Next", "{\"x\":1,\"y\":2,\"width\":3,\"height\":4}");
        Assert.Equal((1, "open", "#go"), ((int)comment.Number, comment.State, comment.Selector));
        temp.Store.SetPrototypeErrors(made.Id, 2, "A", ["ReferenceError: nope is not defined (app.js:3)"]);
        temp.Store.SetPrototypeTweaks(made.Id, new Dictionary<string, object> { ["Spacing"] = 12, ["Dense"] = true });
        var read = temp.Store.Prototype(made.Id);
        Assert.Equal(1L, read.OpenComments);
        Assert.Equal("ReferenceError: nope is not defined (app.js:3)", Assert.Single(read.ErrorMessages));
        Assert.Equal(12, read.Tweaks.GetProperty("Spacing").GetInt32());
        Assert.Equal("resolved", temp.Store.ResolvePrototypeComment(made.Id, 1, true, "Done").State);
        Assert.Equal("Done", Assert.Single(temp.Store.PrototypeComments(made.Id)).Reply);
        var approved = temp.Store.SetPrototypeState(made.Id, "approved");
        Assert.Equal(("approved", 2L, "Approved"), (approved.State, approved.ApprovedVersion ?? 0, approved.StateTitle));
        temp.Store.SetPrototypeErrors(made.Id, 2, "A", []);
        Assert.Empty(temp.Store.Prototype(made.Id).ErrorMessages);

        var task = temp.Store.CreateTask(temp.Store.Lanes(web.Id)[1].Id, "Build the checkout", atTop: false);
        Assert.Equal(task.Id, temp.Store.SetPrototypeTask(made.Id, task.Id).TaskId);
        Assert.Null(temp.Store.SetPrototypeTask(made.Id, null).TaskId);
        Assert.Equal("Checkout", temp.Store.UpdatePrototype(made.Id, name: "Checkout").Name);
        Assert.True(temp.Store.PrototypesSize(web.Id) > 0);
        temp.Store.SetPrototypeArchived(made.Id, true);
        Assert.Empty(temp.Store.Prototypes(web.Id));
        Assert.Single(temp.Store.Prototypes(web.Id, archived: true));
    }

    [Fact]
    public void APageMayAskOnlyForItsOwnFiles()
    {
        var host = PrototypeSite.Host("3782BAC3-85b0-4680-a1b2-cdd262b7568f")!;
        Assert.Equal("3782bac3-85b0-4680-a1b2-cdd262b7568f.prototype.example", host);
        Assert.Equal($"https://{host}/index.html", PrototypeSite.Start(host));
        // An id that could not be a host name never becomes one.
        foreach (var bad in new[] { "", "a.b", "a/b", "-a", "a-", "a b", "é", new string('a', 61), "a:8080", "a@b" })
            Assert.Null(PrototypeSite.Host(bad));

        foreach (var allowed in new[]
        {
            $"https://{host}/index.html", $"https://{host}/css/site.css?x=1#top", $"HTTPS://{host.ToUpperInvariant()}/app.js",
            "data:image/png;base64,iVBORw0KGgo=", $"blob:https://{host}/0b8ee1ab-7c54-4a2a-a1b0-0e3d5d1a3c11",
        })
            Assert.True(PrototypeSite.Allows(allowed, host), allowed);
        foreach (var refused in new[]
        {
            "https://example.com/", "https://cdn.jsdelivr.net/npm/react", $"http://{host}/index.html", $"https://{host}:8443/index.html",
            $"https://evil.{host}/x.js", $"https://{host}.evil.com/x.js", $"https://user@{host}/x.js", $"https://other{PrototypeSite.Suffix}/app.js",
            "file:///C:/Windows/win.ini", "ws://example.com/socket", $"wss://{host}/socket", "ftp://example.com/x", "about:blank",
            "blob:https://example.com/0b8ee1ab", "blob:null/0b8ee1ab", "javascript:alert(1)", "ms-settings:privacy", "mailto:a@b.c", "edge://settings",
            "//example.com/x.js", "index.html", "", null,
        })
            Assert.False(PrototypeSite.Allows(refused, host), refused);

        // The page itself goes nowhere but its own files; a frame in it may also be empty.
        Assert.True(PrototypeSite.AllowsNavigation($"https://{host}/second.html", host, frame: false));
        Assert.True(PrototypeSite.AllowsNavigation("about:blank", host, frame: true));
        Assert.True(PrototypeSite.AllowsNavigation("about:srcdoc", host, frame: true));
        foreach (var refused in new[] { "about:blank", "https://example.com/", "file:///C:/Windows/win.ini", "data:text/html,<p>x", "edge://settings", "about:settings" })
            Assert.False(PrototypeSite.AllowsNavigation(refused, host, frame: false), refused);
        foreach (var refused in new[] { "https://example.com/", "file:///C:/Windows/win.ini", "data:text/html,<p>x", "about:settings", "javascript:alert(1)" })
            Assert.False(PrototypeSite.AllowsNavigation(refused, host, frame: true), refused);
    }

    [Fact]
    public void TheWebViewsDataIsNeverBesideTheRealStoreAndAFileStaysInItsFolder()
    {
        var local = Path.Combine("C:", "Users", "me", "AppData", "Local");
        var real = Path.Combine("C:", "Users", "me", "AppData", "Roaming", "OpenBoard", "OpenBoard.sqlite");
        Assert.Equal(Path.Combine(local, "OpenBoard", "WebView"), PrototypeSite.DataFolder(real, isTest: false, local));
        // A test run keeps it with the test store.
        var test = Path.Combine(Path.GetTempPath(), "openboard-ui", "OpenBoard.sqlite");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "openboard-ui", "WebView"), PrototypeSite.DataFolder(test, isTest: true, local));

        var folder = Path.Combine(Path.GetTempPath(), "run", "2A");
        Assert.Equal(Path.Combine(folder, "css", "site.css"), PrototypeSite.FileIn(folder, "css/site.css"));
        Assert.Null(PrototypeSite.FileIn(folder, "../1A/app.js"));
        Assert.Null(PrototypeSite.FileIn(folder, "..\\..\\files\\abc"));
        Assert.Null(PrototypeSite.FileIn(folder, Path.Combine(Path.GetTempPath(), "elsewhere.js")));
        Assert.Null(PrototypeSite.FileIn(folder, ""));
        Assert.True(PrototypeSite.IsText("css/Site.CSS") && PrototypeSite.IsText("index.html") && !PrototypeSite.IsText("logo.png") && !PrototypeSite.IsText("font.woff2"));
        Assert.Equal(("512 B", "1.5 KB", "2 MB"), (PrototypeSite.Size(512), PrototypeSite.Size(1536), PrototypeSite.Size(2 * 1024 * 1024)));
        Assert.Null(PrototypeWidth.Desktop.Pixels());
        Assert.Equal((768.0, 375.0), (PrototypeWidth.Tablet.Pixels() ?? 0, PrototypeWidth.Mobile.Pixels() ?? 0));
    }

    [Fact]
    public void TheWebViewIsMadeOnTheFirstOpenSuspendedOffThePageAndClosedAfterAMinute()
    {
        var original = Day.Now;
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        try
        {
            Day.Now = () => start;
            var life = new WebViewLifetime();
            // Nothing exists at launch, on the list, or while time passes: there is nothing to do.
            Assert.False(life.Exists);
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: false, visible: true));
            Day.Now = () => start.AddHours(1);
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: false, visible: true));

            // The first open makes it; the second prototype reuses it.
            Assert.True(life.Open());
            Assert.False(life.Open());
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: true, visible: true));

            // The window is minimized with the page open: suspended once, and it stays however long.
            Assert.Equal(WebViewStep.Suspend, life.Next(onPage: true, visible: false));
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: true, visible: false));
            Day.Now = () => start.AddHours(3);
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: true, visible: false));
            Assert.True(life.Exists && life.IsSuspended);
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: true, visible: true));
            Assert.False(life.IsSuspended);

            // Another tab: suspended at once, closed a minute after leaving.
            var left = start.AddHours(3);
            Assert.Equal(WebViewStep.Suspend, life.Next(onPage: false, visible: true));
            Day.Now = () => left.AddSeconds(59);
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: false, visible: true));
            // Back within the minute: the same web view, and the minute starts again the next time.
            Assert.False(life.Open());
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: true, visible: true));
            Day.Now = () => left.AddSeconds(90);
            Assert.Equal(WebViewStep.Suspend, life.Next(onPage: false, visible: true));
            Day.Now = () => left.AddSeconds(149);
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: false, visible: true));
            Day.Now = () => left.AddSeconds(150);
            Assert.Equal(WebViewStep.Close, life.Next(onPage: false, visible: true));
            Assert.False(life.Exists);
            Assert.Equal(WebViewStep.Nothing, life.Next(onPage: false, visible: true));
            // Opened again later, it is made again.
            Assert.True(life.Open());
            // Its process ended by itself: the next open makes a new one.
            life.Closed();
            Assert.True(life.Open());
        }
        finally
        {
            Day.Now = original;
        }
    }

    [Fact]
    public void TheModelShowsAProjectsPrototypesAndOpensOne()
    {
        using var temp = new TempStore();
        var web = temp.Store.UpdateProject(temp.Store.CreateProject("Website") with { Key = "WEB" });
        var other = temp.Store.CreateProject("Reading");
        var made = temp.Store.CreatePrototype(web.Id, "Checkout", Three());
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        Assert.Equal("Prototypes", ProjectTab.Prototypes.Title());
        // After Work Items, before Modules (Canvas, when it is there, comes before it).
        var tabs = ProjectTabs.All.ToList();
        Assert.True(tabs.IndexOf(ProjectTab.WorkItems) < tabs.IndexOf(ProjectTab.Prototypes) && tabs.IndexOf(ProjectTab.Prototypes) < tabs.IndexOf(ProjectTab.Modules));
        Assert.Equal("WEB-P1", model.Identifier(Assert.Single(model.Prototypes)));
        Assert.Equal((1, 0), (model.PrototypeCount(web.Id), model.PrototypeCount(other.Id)));

        // The list shows until one is opened; only then is a prototype's page what the window shows.
        model.ProjectTab = ProjectTab.Prototypes;
        Assert.False(model.ShowsPrototype);
        var opens = model.PrototypeOpens;
        model.ShowPrototype(made);
        Assert.True(model.ShowsPrototype);
        Assert.Equal(made.Id, model.OpenPrototype?.Id);
        Assert.Equal(opens + 1, model.PrototypeOpens);
        // Another tab, and back: the list again.
        model.ProjectTab = ProjectTab.WorkItems;
        Assert.False(model.ShowsPrototype);
        model.ProjectTab = ProjectTab.Prototypes;
        Assert.Null(model.OpenPrototypeId);

        // A change made outside (an agent's new version, an archive) shows after the reload.
        model.ShowPrototype(made);
        temp.Store.SavePrototypeVersion(made.Id, [new("app.js", "// next")]);
        model.Reload();
        Assert.Equal(2L, model.OpenPrototype?.Version);
        temp.Store.SetPrototypeArchived(made.Id, true);
        model.Reload();
        Assert.Null(model.OpenPrototypeId);
        Assert.Equal(0, model.PrototypeCount(web.Id));
        // From Home, opening one goes to its project and page.
        temp.Store.SetPrototypeArchived(made.Id, false);
        model.Destination = Destination.Home;
        model.ShowPrototype(made);
        Assert.Equal((web.Id, ProjectTab.Prototypes, true), (model.Destination.ProjectId, model.ProjectTab, model.ShowsPrototype));

        // Ctrl K finds a prototype of any project by the words of its name or by its id, and opens it from another project.
        var far = temp.Store.CreatePrototype(other.Id, "Reading list", [new("index.html", "<p>list</p>")]);
        model.Reload();
        Assert.Equal(far.Id, Assert.Single(model.FindPrototypes("list READ")).Id);
        Assert.Equal(made.Id, Assert.Single(model.FindPrototypes("web-p1")).Id);
        Assert.Empty(model.FindPrototypes("nothing like it"));
        Assert.Empty(model.FindPrototypes("  "));
        model.ShowPrototype(far);
        Assert.Equal((other.Id, far.Id, true), (model.Destination.ProjectId, model.OpenPrototype?.Id, model.ShowsPrototype));
    }

    [Fact]
    public void APrototypeIsSavedAsAZipItsPicturesAreACacheAndAWorkItemMadeFromItLinksToIt()
    {
        // (the work item's side of the link is checked at the end)
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var made = temp.Store.CreatePrototype(web.Id, "Checkout", Three());

        // The zip holds the version's files under their own paths, and saving again replaces it.
        var zip = Path.Combine(temp.Folder, "checkout.zip");
        for (var round = 0; round < 2; round++) PrototypeSite.Zip(temp.Store.PrototypeFolder(made.Id), zip);
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
        {
            Assert.Equal(["app.js", "index.html", "style.css"], archive.Entries.Select(entry => entry.FullName).Order());
        }
        Assert.False(File.Exists(zip + ".tmp"));

        // Pictures sit beside the web view's data, never beside the real store, one file per prototype.
        var pictures = PrototypeSite.PicturesFolder(@"C:\Users\me\AppData\Roaming\OpenBoard\OpenBoard.sqlite", false, @"C:\Users\me\AppData\Local");
        Assert.Equal(@"C:\Users\me\AppData\Local\OpenBoard\PrototypePictures", pictures);
        Assert.Equal(Path.Combine(temp.Folder, "PrototypePictures"), PrototypeSite.PicturesFolder(temp.Path, true, @"C:\Users\me\AppData\Local"));
        Assert.Equal(Path.Combine(pictures, made.Id.ToLowerInvariant() + ".jpg"), PrototypeSite.PictureFile(pictures, made.Id));
        Assert.Null(PrototypeSite.PictureFile(pictures, @"..\outside"));
        // The cache goes in one call, read-only files and a missing folder included.
        var cache = Path.Combine(temp.Folder, "PrototypePictures");
        Directory.CreateDirectory(Path.Combine(cache, "deep"));
        File.WriteAllText(Path.Combine(cache, "deep", "one.jpg"), "picture");
        File.SetAttributes(Path.Combine(cache, "deep", "one.jpg"), FileAttributes.ReadOnly);
        PrototypeSite.Clear(cache);
        PrototypeSite.Clear(cache);
        Assert.False(Directory.Exists(cache));

        // New work item from this: the sheet is written about the prototype, and the item it makes is the prototype's.
        var model = temp.Model();
        model.Reload();
        model.Destination = Destination.Project(web.Id);
        model.BeginTaskFromPrototype(model.Prototypes.Single());
        var draft = Assert.IsType<TaskDraft>(model.TaskDraft);
        Assert.Equal(("Checkout", made.Id), (draft.Title, draft.PrototypeId));
        Assert.Contains("openboard prototype-handoff WEB-P1", draft.Notes);
        Assert.True(model.Create(draft));
        var item = Assert.Single(model.Tasks, task => task.Title == "Checkout");
        Assert.Equal(item.Id, model.Prototypes.Single().TaskId);
        // A second item made from it leaves the first as the prototype's.
        model.BeginTaskFromPrototype(model.Prototypes.Single());
        Assert.True(model.Create(model.TaskDraft! with { Title = "Checkout, part two" }));
        Assert.Equal(item.Id, model.Prototypes.Single().TaskId);
        // The work item's Links show it, and no other item's.
        Assert.Equal("Checkout", Assert.Single(model.PrototypesFor(item)).Name);
        Assert.Empty(model.PrototypesFor(model.Tasks.Single(task => task.Title == "Checkout, part two")));
        // Opening it from the item's panel closes the panel.
        model.Open(item);
        model.ShowPrototype(model.PrototypesFor(item).Single());
        Assert.Null(model.SelectedTaskId);
        Assert.True(model.ShowsPrototype);
    }

    [Fact]
    public void WhatAPageSendsIsReadAsAStrangersText()
    {
        Assert.Equal(new PageMessage(PageMessage.Escape), PageMessage.Read("{\"kind\":\"escape\",\"more\":[1,2]}"));
        Assert.Equal(new PageMessage(PageMessage.Error, "x is not defined (app.js:3)"),
            PageMessage.Read("{\"kind\":\"error\",\"message\":\"x is not defined\\n(app.js:3)\"}"));
        // A long message is cut, a line break in it is a space, and one without text is nothing.
        Assert.Equal(500, PageMessage.Read(JsonSerializer.Serialize(new { kind = "error", message = new string('e', 5000) }))!.Text.Length);
        Assert.Null(PageMessage.Read("{\"kind\":\"error\",\"message\":\"  \"}"));
        Assert.Null(PageMessage.Read("{\"kind\":\"error\",\"message\":7}"));

        var picked = PageMessage.Read("{\"kind\":\"picked\",\"selector\":\"#pay\",\"text\":\" Pay now \",\"place\":{\"x\":12.4,\"y\":300,\"width\":96,\"height\":32,\"run\":\"this\"}}");
        Assert.Equal(new PageMessage(PageMessage.Picked, "", "#pay", "Pay now", "{\"x\":12,\"y\":300,\"width\":96,\"height\":32}"), picked);
        // A place that is not four numbers is left out; a pick without a selector is nothing.
        Assert.Equal("", PageMessage.Read("{\"kind\":\"picked\",\"selector\":\"p\",\"place\":{\"x\":\"1\",\"y\":2,\"width\":3,\"height\":4}}")!.Place);
        Assert.Equal("", PageMessage.Read("{\"kind\":\"picked\",\"selector\":\"p\",\"place\":{\"x\":1e300,\"y\":2,\"width\":3,\"height\":4}}")!.Place);
        Assert.Null(PageMessage.Read("{\"kind\":\"picked\",\"text\":\"Pay\"}"));

        // Anything else is dropped: other kinds, other shapes, text that is not JSON, and a message too long to be one of ours.
        foreach (var other in new[] { "{\"kind\":\"approve\"}", "{\"kind\":[\"escape\"]}", "[\"escape\"]", "\"escape\"", "null", "", "{", "{\"Kind\":\"escape\"}" })
            Assert.Null(PageMessage.Read(other));
        Assert.Null(PageMessage.Read("{\"kind\":\"escape\",\"pad\":\"" + new string('p', PageMessage.MaxLength) + "\"}"));
    }

    [Fact]
    public void TweaksAreReadFromTheFileAndGivenToThePageAsCssVariables()
    {
        var knobs = PrototypeTweaks.Read("""
            [{"name":"Spacing","kind":"number","var":"--space","min":4,"max":32,"step":2,"unit":"px","value":12},
             {"name":"Accent","kind":"color","var":"--accent","value":"#2563EB"},
             {"name":"Dense","kind":"switch","var":"--dense","on":"dense","off":"roomy"},
             {"name":"Corner","kind":"choice","var":"--radius","options":["0px","6px","url(https://example.com/x)"],"value":"6px"},
             {"name":"Bad variable","kind":"number","var":"space; background: url(x)","min":0,"max":1},
             {"name":"Bad kind","kind":"script","var":"--x"},
             {"name":"spacing","kind":"switch","var":"--again"},
             {"name":"No room","kind":"number","var":"--none","min":5,"max":5},
             "not a knob"]
            """);
        Assert.Equal(["Spacing", "Accent", "Dense", "Corner"], knobs.Select(knob => knob.Name));
        // An option that is not a plain word is not offered.
        Assert.Equal(["0px", "6px"], knobs[3].Options);

        // Nothing saved yet: where the file starts each, or the kind's own start.
        var none = new Dictionary<string, object>();
        Assert.Equal(
            new Dictionary<string, string> { ["--space"] = "12px", ["--accent"] = "#2563eb", ["--dense"] = "roomy", ["--radius"] = "6px" },
            PrototypeTweaks.Variables(knobs, none));
        // What the user left them at wins, brought to what the knob allows: on a step, inside min and max, one of the options, a color.
        var saved = PrototypeTweaks.Saved(JsonDocument.Parse("{\"Spacing\":17.2,\"Accent\":\"red; x\",\"Dense\":true,\"Corner\":\"12px\",\"Gone\":3,\"List\":[1]}").RootElement);
        Assert.Equal(["Spacing", "Accent", "Dense", "Corner", "Gone"], saved.Keys);
        Assert.Equal(
            new Dictionary<string, string> { ["--space"] = "18px", ["--accent"] = "#2563eb", ["--dense"] = "dense", ["--radius"] = "6px" },
            PrototypeTweaks.Variables(knobs, saved));
        Assert.Equal(32d, PrototypeTweaks.Value(knobs[0], new Dictionary<string, object> { ["Spacing"] = 400d }));
        // A value that is no number at all falls back to where the file starts the knob.
        Assert.Equal(12d, PrototypeTweaks.Value(knobs[0], new Dictionary<string, object> { ["Spacing"] = double.NaN }));
        Assert.Equal("0.5rem", PrototypeTweaks.Css(new TweakKnob("Gap", "number", "--gap") { Step = 0.25, Unit = "rem" }, 0.5));
        Assert.True(PrototypeTweaks.IsColor("#fff") && PrototypeTweaks.IsColor("#12ab9F") && !PrototypeTweaks.IsColor("#12345") && !PrototypeTweaks.IsColor("red"));

        // A file that is not a list of knobs has none.
        foreach (var other in new[] { "", "{", "{\"name\":\"x\"}", "null", "[[1]]" }) Assert.Empty(PrototypeTweaks.Read(other));
    }

    [Fact]
    public void AHundredPrototypesAreListedInOneShortRead()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        for (var number = 1; number <= 100; number++)
            temp.Store.CreatePrototype(web.Id, $"Checkout step {number}", [new("index.html", $"<p>{number}</p>")]);
        temp.Store.Prototypes(web.Id);
        var watch = Stopwatch.StartNew();
        const int rounds = 20;
        for (var round = 0; round < rounds; round++) Assert.Equal(100, temp.Store.Prototypes(web.Id).Count);
        var each = watch.Elapsed.TotalMilliseconds / rounds;
        output.WriteLine($"PROTOTYPES list of 100: {each:0.00} ms a read");
        // The list page has 50 ms in all; the read is a small part of it.
        Assert.True(each < 25, $"{each:0.00} ms");
    }
}
