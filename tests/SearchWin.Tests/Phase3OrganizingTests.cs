using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using SearchWin.Assets.Scripts;
using SearchWin.Curtain;
using SearchWin.Downloads;
using SearchWin.Omnibox;
using SearchWin.Shell;
using SearchWin.Shield;
using SearchWin.Store;
using SearchWin.Tabs;
using Xunit;

namespace SearchWin.Tests;

internal sealed class FakeDownload : IDownloadOperation
{
    public string Url { get; init; } = "https://files.example/archive.zip";
    public string ResultFilePath { get; set; } = "";
    public long BytesReceived { get; set; }
    public long? TotalBytes { get; set; } = 1000;
    public DownloadState State { get; set; } = DownloadState.InProgress;
    public bool CanResume => true;
    public int Paused { get; private set; }
    public int Resumed { get; private set; }
    public int Cancelled { get; private set; }
    public void Pause() => Paused++;
    public void Resume() => Resumed++;
    public void Cancel() => Cancelled++;
    public event Action? Changed;
    public void Raise() => Changed?.Invoke();
}

public sealed class Phase3OrganizingTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public Phase3OrganizingTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private static readonly Uri Personal1 = new("https://personal.example/a");

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static JsonElement ReadFile(string folder, string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, name)));
        return doc.RootElement.Clone();
    }

    /// <summary>A browser with the given features on and its session restored (one blank tab).</summary>
    private static Browser Open(TempStoreFolder temp, MockTabHostFactory factory, params string[] on)
    {
        var browser = new Browser(factory, temp.Path);
        foreach (var key in on) Assert.True(browser.SetOrganizing(key, true));
        browser.RestoreSession();
        return browser;
    }

    // ---------------------------------------------------------------- 3.1 Spaces

    [Fact]
    public void P3_01_SpacesJsonRoundTripsAndPersonalAlwaysExistsFirst()
    {
        using var temp = new TempStoreFolder();
        var store = new SpacesStore(temp.Path);

        var fresh = store.Read();
        var only = Assert.Single(fresh);
        Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000001"), only.Id);
        Assert.Equal("Personal", only.Name);

        var work = new Space
        {
            Id = Guid.NewGuid(), Name = "Work", Colour = 2, Icon = "briefcase",
            SharesSignIns = false, Downloads = @"C:\Work\Files", Profile = Guid.NewGuid()
        };
        store.Write([only, work]);

        // SPEC §3 field names: id, name, colour, icon, sharesSignIns, downloads, profile
        var written = ReadFile(temp.Path, "spaces.json")[1];
        foreach (var field in new[] { "id", "name", "colour", "icon", "sharesSignIns", "downloads", "profile" })
            Assert.True(written.TryGetProperty(field, out _), field);

        var back = new SpacesStore(temp.Path).Read();
        Assert.Equal(2, back.Count);
        Assert.Equal(work.Id, back[1].Id);
        Assert.Equal("Work", back[1].Name);
        Assert.Equal(2, back[1].Colour);
        Assert.Equal("briefcase", back[1].Icon);
        Assert.False(back[1].SharesSignIns);
        Assert.Equal(@"C:\Work\Files", back[1].Downloads);
        Assert.Equal(work.Profile, back[1].Profile);

        // A file without Personal (or with it in the wrong place) still reads with it first.
        File.WriteAllText(store.FilePath, JsonSerializer.Serialize(new[] { work }, StorePaths.JsonOptions));
        var repaired = store.Read();
        Assert.Equal(Space.FirstId, repaired[0].Id);
        Assert.Equal("Personal", repaired[0].Name);
        Assert.Equal(work.Id, repaired[1].Id);

        // A field a newer version wrote survives a rewrite.
        File.WriteAllText(store.FilePath, """[{"id":"00000000-0000-0000-0000-000000000001","name":"Personal","colour":0,"gradient":{"a":1}}]""");
        store.Write(store.Read());
        Assert.True(ReadFile(temp.Path, "spaces.json")[0].TryGetProperty("gradient", out _));
    }

    [Fact]
    public void P3_01_EachSpaceHasItsOwnSessionFileAndPinsAndSwitchingSwapsTheColumn()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        Guid work;
        using (var b = Open(temp, factory, "spaces"))
        {
            var home = b.NewTab(Personal1);
            b.PinTab(home);
            b.NewTab(new Uri("https://personal.example/b"));

            var space = b.AddSpace("Work", colour: 2, sharesSignIns: false);
            work = space.Id;
            Assert.True(b.SwitchSpace(work));
            Assert.Equal(work, b.CurrentSpaceId);
            // The column is the other space's now: Personal's tabs are gone from it, and one blank is there.
            Assert.DoesNotContain(b.Tabs, t => t.Url?.Host == "personal.example");
            Assert.Single(b.Tabs);
            Assert.True(b.Tabs[0].IsBlank);

            var pinned = b.NewTab(new Uri("https://work.example/one"));
            b.PinTab(pinned);
            b.NewTab(new Uri("https://work.example/two"));
            b.FlushSession();

            Assert.True(File.Exists(Path.Combine(temp.Path, $"session-{work}.json")));

            Assert.True(b.SwitchSpace(Space.FirstId));
            Assert.Contains(b.Tabs, t => t.Url?.Host == "personal.example");
            Assert.DoesNotContain(b.Tabs, t => t.Url?.Host == "work.example");
            Assert.Equal(2, b.Tabs.Count(t => t.Url?.Host == "personal.example"));

            // Switching back puts the other column back, its pin first.
            Assert.True(b.SwitchSpace(work));
            Assert.Equal(["work.example", "work.example"], b.Tabs.Where(t => !t.IsBlank).Select(t => t.Url!.Host));
            Assert.True(b.Tabs[0].IsPinned);
        }

        // Separate files, separate pins.
        var sessions = new SessionStore(temp.Path);
        Assert.All(sessions.Read(Space.FirstId).Tabs, e => Assert.Equal("personal.example", new Uri(e.Url).Host));
        Assert.All(sessions.Read(work).Tabs, e => Assert.Equal("work.example", new Uri(e.Url).Host));
        Assert.Equal(2, sessions.Read(work).Tabs.Count);

        var pins = new PinsStore(temp.Path).Read();
        Assert.Equal("https://personal.example/a", Assert.Single(pins.BySpace[Space.FirstId]).Home);
        Assert.Equal("https://work.example/one", Assert.Single(pins.BySpace[work]).Home);

        // The next launch opens the space that was in front.
        using var next = new Browser(new MockTabHostFactory(), temp.Path);
        Assert.Equal(work, next.CurrentSpaceId);
    }

    [Fact]
    public void P3_01_OnlyTheSelectedTabOfASpaceGetsAPageWhenItIsSwitchedTo()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = Open(temp, factory, "spaces");
        var space = b.AddSpace("Many");
        b.SwitchSpace(space.Id);
        for (var i = 0; i < 30; i++) b.NewTab(new Uri($"https://many.example/{i}"));
        b.Select(b.Tabs[^1]);
        b.SwitchSpace(Space.FirstId);
        var before = factory.CreatedCount;

        b.SwitchSpace(space.Id);
        Assert.Equal(before + 1, factory.CreatedCount); // restored tabs are free: one page for the selected one
        Assert.Equal(1, b.AwakeTabCount);
    }

    [Fact]
    public void P3_01_ASpaceSharesPersonalSignInsOrGetsAProfileOfItsOwn()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = Open(temp, factory, "spaces");
        var shared = b.AddSpace("Shared", sharesSignIns: true);
        var own = b.AddSpace("Own", sharesSignIns: false);
        var other = b.AddSpace("Other", sharesSignIns: false);

        Assert.True(ProfilePolicy.For(Space.Personal(), false).IsDefault);
        Assert.True(ProfilePolicy.For(shared, false).IsDefault);
        var ownProfile = ProfilePolicy.For(own, false);
        Assert.False(ownProfile.InPrivate);
        Assert.Matches("^[A-Za-z0-9_-]+$", ownProfile.Name!);
        Assert.NotEqual(ownProfile.Name, ProfilePolicy.For(other, false).Name);
        Assert.True(ProfilePolicy.For(own, true).InPrivate);

        // What the page of a tab is given, as the host factory receives it.
        b.NewTab(new Uri("https://cookies.example/"));
        Assert.Null(factory.CreatedHosts[^1].ProfileName);

        b.SwitchSpace(shared.Id);
        b.NewTab(new Uri("https://cookies.example/"));
        Assert.Null(factory.CreatedHosts[^1].ProfileName); // the same cookies as Personal

        b.SwitchSpace(own.Id);
        b.NewTab(new Uri("https://cookies.example/"));
        Assert.Equal(ProfilePolicy.NameFor(own), factory.CreatedHosts[^1].ProfileName);

        b.SwitchSpace(other.Id);
        b.NewTab(new Uri("https://cookies.example/"));
        Assert.Equal(ProfilePolicy.NameFor(other), factory.CreatedHosts[^1].ProfileName);
        Assert.NotEqual(ProfilePolicy.NameFor(own), factory.CreatedHosts[^1].ProfileName);
    }

    [Fact]
    public void P3_01_DeletingASpaceClosesItsTabsAndRemovesItsFilesAndProfile()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = Open(temp, factory, "spaces");
        var space = b.AddSpace("Doomed", sharesSignIns: false);
        b.SwitchSpace(space.Id);
        var pin = b.NewTab(new Uri("https://doomed.example/"));
        b.PinTab(pin);
        b.NewTab(new Uri("https://doomed.example/two"));
        b.FlushSession();
        var sessionFile = Path.Combine(temp.Path, $"session-{space.Id}.json");
        Assert.True(File.Exists(sessionFile));

        var removed = new List<string>();
        b.ProfileRemoved += removed.Add;

        Assert.False(b.DeleteSpace(Space.FirstId)); // Personal stays
        Assert.True(b.DeleteSpace(space.Id));

        Assert.Equal(Space.FirstId, b.CurrentSpaceId);
        Assert.False(File.Exists(sessionFile));
        Assert.DoesNotContain(b.Tabs, t => t.Url?.Host == "doomed.example");
        Assert.False(new PinsStore(temp.Path).Read().BySpace.ContainsKey(space.Id));
        Assert.DoesNotContain(new SpacesStore(temp.Path).Read(), s => s.Id == space.Id);
        Assert.Equal([ProfilePolicy.NameFor(space)], factory.DeletedProfiles);
        Assert.Equal([ProfilePolicy.NameFor(space)], removed);
    }

    [Fact]
    public void P3_01_SpaceNumberAndStepSwitchingStopsAtTheEnds()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "spaces");
        var second = b.AddSpace("Two");
        var third = b.AddSpace("Three");

        Assert.True(b.SwitchSpaceNumber(3));
        Assert.Equal(third.Id, b.CurrentSpaceId);
        Assert.False(b.StepSpace(1)); // no wrap
        Assert.True(b.StepSpace(-1));
        Assert.Equal(second.Id, b.CurrentSpaceId);
        Assert.False(b.SwitchSpaceNumber(9)); // there is no space 9
        Assert.True(b.SwitchSpaceNumber(1));
        Assert.Equal(Space.FirstId, b.CurrentSpaceId);

        Assert.Equal("spaces.1", Commands.Match(new KeyCombo("1", Alt: true))!.Id);
        Assert.Equal("spaces.9", Commands.Match(new KeyCombo("9", Alt: true))!.Id);
    }

    [Fact]
    public void P3_01_ASpacesColorIsAFaintWashAndNoneWashesNothing()
    {
        Assert.Equal(Palette_Transparent(), Design.Palette.SpaceWash(0));
        for (var colour = 1; colour < Design.Palette.SpaceColourCount; colour++)
        {
            var wash = Design.Palette.SpaceWash(colour);
            Assert.InRange(wash.Light.A, 1, 40); // faint
            Assert.InRange(wash.Dark.A, 1, 60);
            Assert.Equal(255, Design.Palette.SpaceTint(colour).Light.A);
        }
        // Out-of-range colours are clamped, never thrown on.
        Assert.Equal(Design.Palette.SpaceTint(5), Design.Palette.SpaceTint(99));
    }

    private static Design.ColorPair Palette_Transparent() => Design.Palette.Transparent;

    // ---------------------------------------------------------------- 3.2 Groups and pin folders

    [Fact]
    public void P3_02_GroupsSurviveARelaunchThroughSessionJsonGroups()
    {
        using var temp = new TempStoreFolder();
        Guid groupId;
        using (var b = Open(temp, new MockTabHostFactory(), "tabGroups"))
        {
            var t1 = b.NewTab(new Uri("https://one.example/"));
            var t2 = b.NewTab(new Uri("https://two.example/"));
            var t3 = b.NewTab(new Uri("https://three.example/"));

            var group = b.CreateGroup([t1, t3], "Reading");
            Assert.NotNull(group);
            groupId = group!.Id;

            // Its tabs are gathered next to each other.
            var order = b.Tabs.ToList();
            Assert.Equal(1, Math.Abs(order.IndexOf(t1) - order.IndexOf(t3)));
            Assert.Equal(group.Id, t1.GroupId);
            Assert.Null(t2.GroupId);

            b.SetGroupColour(group, 3);
            b.SetGroupCollapsed(group, true);
            b.RenameGroup(group, "Reading list");
            b.FlushSession();

            var written = ReadFile(temp.Path, "session.json");
            var saved = written.GetProperty("groups")[0];
            Assert.Equal("Reading list", saved.GetProperty("name").GetString());
            Assert.True(saved.GetProperty("collapsed").GetBoolean());
            Assert.Equal(3, saved.GetProperty("colour").GetInt32());
            Assert.Equal(2, written.GetProperty("tabs").EnumerateArray().Count(e => e.TryGetProperty("groupID", out _)));
        }

        using var next = new Browser(new MockTabHostFactory(), temp.Path);
        next.SetOrganizing("tabGroups", true);
        next.RestoreSession();
        var restored = Assert.Single(next.Groups);
        Assert.Equal(groupId, restored.Id);
        Assert.Equal("Reading list", restored.Name);
        Assert.True(restored.Collapsed);
        Assert.Equal(3, restored.Colour);
        Assert.Equal(["one.example", "three.example"], next.TabsIn(restored).Select(t => t.Url!.Host));
    }

    [Fact]
    public void P3_02_AGroupCanBeRenamedColoredCollapsedAndUngrouped()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "tabGroups");
        var t1 = b.NewTab(new Uri("https://one.example/"));
        var t2 = b.NewTab(new Uri("https://two.example/"));
        var group = b.CreateGroup([t1, t2])!;
        Assert.Equal("Group", group.Name);

        b.RenameGroup(group, "Docs");
        b.SetGroupColour(group, 4);
        b.ToggleGroupCollapsed(group);
        Assert.Equal(("Docs", 4, true), (group.Name, group.Colour!.Value, group.Collapsed));
        b.ToggleGroupCollapsed(group);
        Assert.False(group.Collapsed);

        b.RemoveFromGroup(t2);
        Assert.Null(t2.GroupId);
        Assert.Equal(t1.GroupId, group.Id);

        b.Ungroup(group);
        Assert.Empty(b.Groups);
        Assert.All(b.Tabs, t => Assert.Null(t.GroupId));

        // A group of the last tab is gone with it.
        var g2 = b.CreateGroup([t1])!;
        b.CloseTab(t1);
        Assert.DoesNotContain(g2, b.Groups);
    }

    [Fact]
    public void P3_02_PinFoldersSurviveARelaunchThroughPinDefFolder()
    {
        using var temp = new TempStoreFolder();
        Guid folderId, pinId;
        using (var b = Open(temp, new MockTabHostFactory(), "pinFolders"))
        {
            var p1 = b.NewTab(new Uri("https://one.example/"));
            var p2 = b.NewTab(new Uri("https://two.example/"));
            b.PinTab(p1);
            b.PinTab(p2);

            var folder = b.CreatePinFolder("Dev")!;
            folderId = folder.Id;
            pinId = p1.PinId!.Value;
            Assert.True(b.MovePinToFolder(p1, folder.Id));
            b.SetPinFolderCollapsed(folder, true);

            var pins = ReadFile(temp.Path, "pins.json").GetProperty(Space.FirstId.ToString());
            var withFolder = pins.EnumerateArray().Single(p => p.TryGetProperty("folder", out _));
            Assert.Equal(folderId, withFolder.GetProperty("folder").GetGuid());
            Assert.Equal(pinId, withFolder.GetProperty("id").GetGuid());
        }

        using var next = new Browser(new MockTabHostFactory(), temp.Path);
        next.SetOrganizing("pinFolders", true);
        next.RestoreSession();
        var restoredFolder = Assert.Single(next.PinFolders);
        Assert.Equal(folderId, restoredFolder.Id);
        Assert.Equal("Dev", restoredFolder.Name);
        Assert.True(restoredFolder.Collapsed);
        Assert.Equal(folderId, next.Tabs.Single(t => t.PinId == pinId).PinFolderId);
        Assert.Single(next.PinsIn(restoredFolder));
        Assert.Single(next.PinsIn(null)); // the other pin is still loose
    }

    [Fact]
    public void P3_02_APinGoesInAndOutOfAFolderAndDeletingTheFolderKeepsItsPins()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "pinFolders");
        var pin = b.NewTab(new Uri("https://one.example/"));
        b.PinTab(pin);
        var folder = b.CreatePinFolder("F")!;

        Assert.True(b.MovePinToFolder(pin, folder.Id));
        Assert.Equal(folder.Id, pin.PinFolderId);
        Assert.True(b.MovePinToFolder(pin, null));
        Assert.Null(pin.PinFolderId);
        Assert.False(b.MovePinToFolder(pin, Guid.NewGuid())); // no such folder
        Assert.False(b.MovePinToFolder(b.NewTab(new Uri("https://loose.example/")), folder.Id)); // not a pin

        b.MovePinToFolder(pin, folder.Id);
        b.DeletePinFolder(folder);
        Assert.Empty(b.PinFolders);
        Assert.Null(pin.PinFolderId);
        Assert.True(pin.IsPinned);

        b.UnpinTab(pin);
        Assert.Null(pin.PinFolderId);
    }

    // ---------------------------------------------------------------- 3.3 Split View

    [Fact]
    public void P3_03_ASplitIsSavedWithItsAxisSizesAndFocusedPaneAndComesBackAfterARelaunch()
    {
        using var temp = new TempStoreFolder();
        using (var b = Open(temp, new MockTabHostFactory(), "splitView"))
        {
            var a = b.NewTab(new Uri("https://a.example/"));
            var second = b.NewTab(new Uri("https://b.example/"));
            b.NewTab(new Uri("https://c.example/"));
            b.Select(a);

            Assert.True(b.SplitWithNext());
            var split = b.ActiveSplit!;
            Assert.Equal([a.Id, second.Id], split.Tabs);
            b.ResizeSplit(split, 0, 0.2);
            Assert.True(b.FocusPane(1));
            Assert.Equal(second.Id, b.ActiveTabId);
            b.FlushSession();

            var saved = ReadFile(temp.Path, "session.json");
            var written = saved.GetProperty("splits")[0];
            Assert.Equal([0, 1], written.GetProperty("tabs").EnumerateArray().Select(e => e.GetInt32()));
            Assert.Equal("horizontal", written.GetProperty("axis").GetString());
            var sizes = written.GetProperty("sizes").EnumerateArray().Select(e => e.GetDouble()).ToArray();
            Assert.Equal(0.7, sizes[0], 3);
            Assert.Equal(0.3, sizes[1], 3);
            Assert.Equal(1, written.GetProperty("focused").GetInt32());
        }

        using var next = new Browser(new MockTabHostFactory(), temp.Path);
        next.SetOrganizing("splitView", true);
        next.RestoreSession();
        var restored = Assert.Single(next.Splits);
        Assert.Equal(["a.example", "b.example"], restored.Tabs.Select(id => next.Tabs.Single(t => t.Id == id).Url!.Host));
        Assert.Equal(SplitAxis.Horizontal, restored.Axis);
        Assert.Equal(0.7, restored.Sizes[0], 3);
        Assert.Equal("b.example", next.Tabs.Single(t => t.Id == restored.Focused).Url!.Host);
        Assert.Same(restored, next.ActiveSplit);
        Assert.Equal(2, next.PanesOnScreen.Count);
    }

    [Fact]
    public void P3_03_AVerticalSplitKeepsItsAxis()
    {
        using var temp = new TempStoreFolder();
        using (var b = Open(temp, new MockTabHostFactory(), "splitView"))
        {
            var a = b.NewTab(new Uri("https://a.example/"));
            var other = b.NewTab(new Uri("https://b.example/"));
            b.Select(a);
            Assert.True(b.SplitDrop(other, SplitEdge.Bottom));
            Assert.Equal(SplitAxis.Vertical, b.ActiveSplit!.Axis);
            Assert.Equal([a.Id, other.Id], b.ActiveSplit.Tabs); // dropped below: second
        }
        using var next = new Browser(new MockTabHostFactory(), temp.Path);
        next.SetOrganizing("splitView", true);
        next.RestoreSession();
        Assert.Equal(SplitAxis.Vertical, Assert.Single(next.Splits).Axis);
    }

    [Fact]
    public void P3_03_DroppingATabOnAnEdgeSplitsThePageThere()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "splitView");
        var a = b.NewTab(new Uri("https://a.example/"));
        var c1 = b.NewTab(new Uri("https://c1.example/"));
        var c2 = b.NewTab(new Uri("https://c2.example/"));
        var c3 = b.NewTab(new Uri("https://c3.example/"));

        b.Select(a);
        Assert.True(b.SplitDrop(c1, SplitEdge.Left));
        Assert.Equal([c1.Id, a.Id], b.ActiveSplit!.Tabs);
        Assert.Equal(SplitAxis.Horizontal, b.ActiveSplit.Axis);

        Assert.True(b.SplitDrop(c2, SplitEdge.Right));
        Assert.Equal([c1.Id, a.Id, c2.Id], b.ActiveSplit!.Tabs);

        // The other axis can't join a split that is the other way.
        Assert.False(b.SplitDrop(c3, SplitEdge.Top));
        Assert.True(b.SplitDrop(c3, SplitEdge.Right));
        Assert.Equal(4, b.ActiveSplit!.Tabs.Count);
        Assert.Equal(1.0, b.ActiveSplit.Sizes.Sum(), 6);
        Assert.True(b.ActiveSplit.IsFull);

        // Four panes is the most.
        var fifth = b.NewTab(new Uri("https://c4.example/"));
        b.Select(a);
        Assert.False(b.SplitDrop(fifth, SplitEdge.Right));
        Assert.False(b.SplitWithNext());
    }

    [Fact]
    public void P3_03_CtrlAltNSplitsWithTheNextTabAndFocusMovesBetweenPanes()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "splitView");
        var a = b.NewTab(new Uri("https://a.example/"));
        var second = b.NewTab(new Uri("https://b.example/"), foreground: false);
        var third = b.NewTab(new Uri("https://c.example/"), foreground: false);
        b.Select(a);
        Assert.False(second.IsAwake);

        Commands.Match(new KeyCombo("n", Alt: true))!.Execute(b);
        Assert.Equal([a.Id, second.Id], b.ActiveSplit!.Tabs);

        // Both pages are on screen; focus moves with Ctrl+Alt+Right and Ctrl+Alt+Left, stopping at the ends.
        Assert.True(a.IsAwake);
        Assert.True(second.IsAwake);
        Assert.False(third.IsAwake);
        Commands.Match(new KeyCombo("right", Alt: true))!.Execute(b);
        Assert.Equal(second.Id, b.ActiveTabId);
        Assert.False(b.FocusPane(1));
        Commands.Match(new KeyCombo("left", Alt: true))!.Execute(b);
        Assert.Equal(a.Id, b.ActiveTabId);
        Assert.False(b.FocusPane(-1));

        // Page commands act on the focused pane: it is the front tab.
        b.FocusPane(1);
        b.Reload();
        var hosts = b.Tabs.Select(t => t.Host).OfType<MockTabHost>().ToDictionary(h => h.Tab.Id);
        Assert.Equal(1, hosts[second.Id].ReloadCount);
        Assert.Equal(0, hosts[a.Id].ReloadCount);

        // A third page can join, then the split is full at four.
        Assert.True(b.SplitWithNext());
        Assert.Equal(3, b.ActiveSplit!.Tabs.Count);
    }

    [Fact]
    public void P3_03_CtrlWClosesTheFocusedPaneAndTheOtherTakesItsSpace()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "splitView");
        var a = b.NewTab(new Uri("https://a.example/"));
        var second = b.NewTab(new Uri("https://b.example/"));
        b.Select(a);
        b.SplitWithNext();
        b.FocusPane(1);

        b.CloseFront(); // Ctrl+W
        Assert.DoesNotContain(second, b.Tabs);
        Assert.Empty(b.Splits);
        Assert.Null(b.ActiveSplit);
        Assert.Equal(a.Id, b.ActiveTabId);

        // With three panes the rest keep splitting the stage.
        var c = b.NewTab(new Uri("https://c.example/"));
        var d = b.NewTab(new Uri("https://d.example/"));
        b.Select(a);
        b.SplitDrop(c, SplitEdge.Right);
        b.SplitDrop(d, SplitEdge.Right);
        b.Select(c);
        b.CloseFront();
        Assert.Equal([a.Id, d.Id], b.ActiveSplit?.Tabs ?? b.Splits[0].Tabs);
        Assert.Equal(1.0, b.Splits[0].Sizes.Sum(), 6);
    }

    [Fact]
    public void P3_03_SeparateSplitTabsKeepsBothAsNormalTabs()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "splitView");
        var a = b.NewTab(new Uri("https://a.example/"));
        var second = b.NewTab(new Uri("https://b.example/"));
        b.Select(a);
        b.SplitWithNext();

        Commands.Named("tabs.separateSplit")!.Execute(b);
        Assert.Empty(b.Splits);
        Assert.Contains(a, b.Tabs);
        Assert.Contains(second, b.Tabs);
        Assert.Null(b.ActiveSplit);
    }

    [Fact]
    public async Task P3_03_PagesOfASplitOnScreenNeverSleep()
    {
        using var temp = new TempStoreFolder();
        var clock = new FakeClock();
        var browser = new Browser(new MockTabHostFactory(), temp.Path, clock: () => clock.Now);
        browser.SetOrganizing("splitView", true);
        browser.RestoreSession();
        var a = browser.NewTab(new Uri("https://a.example/"));
        var second = browser.NewTab(new Uri("https://b.example/"));
        var third = browser.NewTab(new Uri("https://c.example/"));
        browser.Select(a);
        browser.SplitWithNext();
        browser.Select(third);
        browser.Select(a);
        foreach (var tab in browser.Tabs) tab.Touch(clock.Now);
        clock.Advance(TimeSpan.FromHours(3));

        await browser.SleepTickAsync();
        Assert.True(a.IsAwake);
        Assert.True(second.IsAwake); // on screen beside the front one
        Assert.False(third.IsAwake);
        browser.Dispose();
    }

    // ---------------------------------------------------------------- 3.4 Bookmarks

    [Fact]
    public void P3_04_BookmarksJsonRoundTripsWithTheTreeShapeOfSpec3()
    {
        using var temp = new TempStoreFolder();
        var store = new BookmarksStore(temp.Path);
        var folder = store.AddFolder("Reading");
        var inside = store.Add(new Uri("https://example.com/x"), "X", folder.Id);
        var top = store.Add(new Uri("https://example.org/"), "Org");

        var tree = ReadFile(temp.Path, "bookmarks.json");
        Assert.Equal(2, tree.GetArrayLength());
        var folderJson = tree[0];
        Assert.Equal(folder.Id, folderJson.GetProperty("id").GetGuid());
        Assert.Equal("Reading", folderJson.GetProperty("title").GetString());
        Assert.False(folderJson.TryGetProperty("url", out _)); // a folder has no url
        var child = folderJson.GetProperty("children")[0];
        Assert.Equal("https://example.com/x", child.GetProperty("url").GetString());
        Assert.False(child.TryGetProperty("children", out _));
        Assert.Equal("https://example.org", tree[1].GetProperty("url").GetString()!.TrimEnd('/'));

        var back = new BookmarksStore(temp.Path);
        Assert.Equal(2, back.Roots.Count);
        Assert.True(back.Roots[0].IsFolder);
        Assert.Equal(inside.Id, back.Roots[0].Children![0].Id);
        Assert.Equal(top.Id, back.Roots[1].Id);
        Assert.Equal(folder.Id, back.ParentOf(inside.Id));
        Assert.Null(back.ParentOf(top.Id));
    }

    [Fact]
    public void P3_04_BookmarksCanBeSearchedMovedRenamedAndRemoved()
    {
        using var temp = new TempStoreFolder();
        var store = new BookmarksStore(temp.Path);
        var a = store.Folders().FirstOrDefault() ?? store.AddFolder("A");
        var b = store.AddFolder("B");
        var site = store.Add(new Uri("https://docs.example/guide"), "Field Guide", a.Id);
        store.Add(new Uri("https://other.example/"), "Other");

        Assert.Equal([site.Id], store.Search("guide field").Select(x => x.Id));
        Assert.Equal([site.Id], store.Search("docs.example").Select(x => x.Id));
        Assert.Empty(store.Search("nothing here"));

        // Adding the same page twice keeps one.
        Assert.Same(site, store.Add(new Uri("https://docs.example/guide#part"), "again"));
        Assert.Equal(2, store.Sites().Count());

        Assert.True(store.Move(site.Id, b.Id));
        Assert.Equal(b.Id, store.ParentOf(site.Id));
        Assert.True(store.Move(site.Id, null, 0));
        Assert.Equal(site.Id, store.Roots[0].Id);

        // A folder cannot go into itself or one of its own folders.
        var inner = store.AddFolder("Inner", b.Id);
        Assert.False(store.Move(b.Id, b.Id));
        Assert.False(store.Move(b.Id, inner.Id));
        Assert.False(store.Rename(b.Id, "  ")); // a folder always has a name
        Assert.True(store.Rename(b.Id, "Renamed"));

        Assert.True(store.Remove(site.Id));
        Assert.Null(store.FindByUrl(new Uri("https://docs.example/guide")));
        Assert.False(store.Remove(site.Id));
    }

    [Fact]
    public void P3_04_BookmarksAppearInTheFieldsSuggestions()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "bookmarks");
        b.Bookmarks.Add(new Uri("https://recipes.example/pasta"), "Pasta recipes");
        var current = b.NewTab(new Uri("https://current.example/"));
        b.Select(current);

        b.EditAddress();
        b.UpdateTypedText("pasta");
        var offer = Assert.Single(b.Offers, o => o.Kind == SuggestionKind.Bookmark);
        Assert.Equal("recipes.example", offer.Url.Host);
        Assert.Equal("Pasta recipes", offer.Title);

        // Typing the address finds it too, and it is only listed once even if it is also in history.
        b.History.RecordVisit(new Uri("https://recipes.example/pasta"), "Pasta recipes", persist: false);
        b.UpdateTypedText("recipes.example");
        Assert.Single(b.Offers, o => o.Url.Host == "recipes.example");

        // Off, they are not offered.
        b.SetOrganizing("bookmarks", false);
        b.UpdateTypedText("pasta");
        Assert.DoesNotContain(b.Offers, o => o.Kind == SuggestionKind.Bookmark);
    }

    [Fact]
    public void P3_04_CtrlShiftBBookmarksThePageAndTheConfirmationLetsYouPickAFolderOrRemoveIt()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "bookmarks");
        var tab = b.NewTab(new Uri("https://news.example/story"));
        tab.Title = "The Story";
        var folder = b.NewBookmarkFolder("Later")!;

        Commands.Match(new KeyCombo("b", Shift: true))!.Execute(b);
        var mark = b.BookmarkConfirmation;
        Assert.NotNull(mark);
        Assert.Equal("The Story", mark!.Title);
        Assert.True(b.IsActiveBookmarked);

        // Again: no second bookmark, the confirmation shows again.
        b.DismissBookmarkConfirmation();
        b.BookmarkActive();
        Assert.Equal(mark.Id, b.BookmarkConfirmation!.Id);
        Assert.Single(b.Bookmarks.Sites());

        Assert.True(b.MoveBookmark(mark, folder.Id));
        Assert.Equal(folder.Id, b.Bookmarks.ParentOf(mark.Id));

        Assert.True(b.RemoveBookmark(mark));
        Assert.Null(b.BookmarkConfirmation);
        Assert.False(b.IsActiveBookmarked);
        Assert.Empty(b.Bookmarks.Sites());

        // The bar is optional and off.
        Assert.False(b.BookmarksBarShown);
        b.ToggleBookmarksBar();
        Assert.True(b.BookmarksBarShown);
    }

    [Fact]
    public void P3_04_TheBookmarksPageTakesSearchMoveRenameAndRemoveMessages()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "bookmarks");
        var folder = b.Bookmarks.AddFolder("F");
        var site = b.Bookmarks.Add(new Uri("https://a.example/"), "Alpha");

        var moved = Json($$"""{"type":"bookmarks","op":"move","id":"{{site.Id}}","folder":"{{folder.Id}}"}""");
        var state = JsonDocument.Parse(b.HandleBookmarksMessage(moved)).RootElement;
        Assert.Equal(folder.Id, b.Bookmarks.ParentOf(site.Id));
        Assert.Equal("Alpha", state.GetProperty("roots")[0].GetProperty("children")[0].GetProperty("title").GetString());

        b.HandleBookmarksMessage(Json($$"""{"type":"bookmarks","op":"rename","id":"{{site.Id}}","title":"Beta"}"""));
        Assert.Equal("Beta", b.Bookmarks.Find(site.Id)!.Title);

        var found = JsonDocument.Parse(b.HandleBookmarksMessage(Json("""{"type":"bookmarks","op":"get","query":"beta"}"""))).RootElement;
        Assert.Equal(1, found.GetProperty("found").GetArrayLength());

        b.HandleBookmarksMessage(Json($$"""{"type":"bookmarks","op":"remove","id":"{{site.Id}}"}"""));
        Assert.Empty(b.Bookmarks.Sites());

        b.OpenBookmarks();
        Assert.Equal(Browser.BookmarksUrl, b.ActiveTab!.Url);
        var count = b.Tabs.Count;
        b.OpenBookmarks();
        Assert.Equal(count, b.Tabs.Count); // switches to the open one
    }

    // ---------------------------------------------------------------- 3.5 History

    [Fact]
    public void P3_05_EachNavigationRecordsOrUpdatesAVisitAndAPrivateTabRecordsNothing()
    {
        using var temp = new TempStoreFolder();
        using (var b = Open(temp, new MockTabHostFactory(), "privateTabs"))
        {
            var tab = b.NewTab(new Uri("https://visited.example/page"));
            tab.Title = "A Page";
            b.OnNavigationCommitted(tab, new Uri("https://visited.example/page#again"));
            b.OnNavigationCommitted(tab, new Uri("https://visited.example/page"));
            b.OnTitleChanged(tab, "A Better Title");

            var visit = Assert.Single(b.History.Entries(), v => v.Url.Contains("visited.example"));
            Assert.True(visit.Count >= 2); // the commits update the one visit
            Assert.Equal("A Better Title", visit.Title);
            Assert.Equal(HistoryStore.Identity(new Uri("https://visited.example/page")), visit.Key);

            var secret = b.NewPrivateTab()!;
            b.OnNavigationCommitted(secret, new Uri("https://secret.example/in-private"));
            b.OnTitleChanged(secret, "Private page");
            Assert.DoesNotContain(b.History.Entries(), v => v.Url.Contains("secret.example"));
        }

        // SPEC §3: Visit = { url, key, title, count, last }
        var written = ReadFile(temp.Path, "history.json");
        var first = written.EnumerateArray().First(v => v.GetProperty("url").GetString()!.Contains("visited.example"));
        foreach (var field in new[] { "url", "key", "title", "count", "last" })
            Assert.True(first.TryGetProperty(field, out _), field);
        Assert.DoesNotContain("secret.example", File.ReadAllText(Path.Combine(temp.Path, "history.json")));
    }

    [Fact]
    public async Task P3_05_Loading50000VisitsTakesUnder300msOffTheCallersThread()
    {
        using var temp = new TempStoreFolder();
        var epoch = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var visits = Enumerable.Range(0, 50_000).Select(i =>
        {
            var url = $"https://site{i % 997}.example/section/{i}/page?id={i}";
            return new VisitRecord { Url = url, Key = url, Title = $"Page number {i}", Count = 1 + i % 7, Last = epoch.AddMinutes(-i) };
        }).ToList();
        File.WriteAllText(Path.Combine(temp.Path, "history.json"), JsonSerializer.Serialize(visits, StorePaths.CompactJsonOptions)); // as the app writes it

        // Warm the serializer on a small file so the measure is the work and not first-use setup.
        using var small = new TempStoreFolder();
        File.WriteAllText(Path.Combine(small.Path, "history.json"), JsonSerializer.Serialize(visits.Take(50), StorePaths.JsonOptions));
        using (var warm = new HistoryStore(small.Path, deferLoad: true))
            await warm.Loaded;

        var callerThread = Environment.CurrentManagedThreadId;
        var clock = Stopwatch.StartNew();
        using var store = new HistoryStore(temp.Path, deferLoad: true);
        var returned = clock.Elapsed;
        await store.Loaded;
        var total = clock.Elapsed;

        _output.WriteLine($"50,000 visits: opened in {returned.TotalMilliseconds:0.0} ms, loaded in {total.TotalMilliseconds:0.0} ms");
        Assert.True(total < TimeSpan.FromMilliseconds(300), $"loading took {total.TotalMilliseconds:0} ms");
        Assert.True(returned < TimeSpan.FromMilliseconds(100), $"opening held the caller for {returned.TotalMilliseconds:0} ms");
        Assert.NotEqual(callerThread, store.LoadedOnThread);
        Assert.Equal(50_000, store.Count);
    }

    [Fact]
    public void P3_05_HistoryCanBeGroupedByDaySearchedAndDeletedOneByOneOrAll()
    {
        using var temp = new TempStoreFolder();
        using var store = new HistoryStore(temp.Path);
        var now = new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);
        store.RecordVisit(new Uri("https://today.example/a"), "Today A", now.AddHours(-1), persist: false);
        store.RecordVisit(new Uri("https://today.example/b"), "Today B", now.AddHours(-2), persist: false);
        store.RecordVisit(new Uri("https://yesterday.example/"), "Yesterday", now.AddDays(-1), persist: false);
        store.RecordVisit(new Uri("https://old.example/"), "Long ago", now.AddDays(-9), persist: false);

        var days = store.Days(null, 100, now, TimeZoneInfo.Utc);
        Assert.Equal(["Today", "Yesterday", "Wednesday, 18 November 2026"], days.Select(d => d.Label));
        Assert.Equal(["Today A", "Today B"], days[0].Visits.Select(v => v.Title)); // newest first

        Assert.Equal("Yesterday", Assert.Single(store.Entries("yesterday")).Title);
        Assert.Single(store.Days("today b", 100, now, TimeZoneInfo.Utc).SelectMany(d => d.Visits));

        var key = store.Entries("old")[0].Key;
        Assert.True(store.Remove(key));
        Assert.False(store.Remove(key));
        Assert.Equal(3, store.Count);
        // A place that was removed is not suggested any more.
        Assert.DoesNotContain(store.Suggestions("old.example"), s => s.Url.Host == "old.example");

        store.Clear();
        Assert.Equal(0, store.Count);
        using var again = new HistoryStore(temp.Path);
        Assert.Equal(0, again.Count);
    }

    [Fact]
    public void P3_05_CtrlYOpensHistoryAsAnInternalPageThatAnswersItsOwnMessagesOnly()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "historyPage");
        b.History.RecordVisit(new Uri("https://seen.example/page"), "Seen", persist: false);

        Commands.Match(new KeyCombo("y"))!.Execute(b);
        Assert.Equal(Browser.HistoryUrl, b.ActiveTab!.Url);
        Assert.Equal("search://history", Address.Format(Browser.HistoryUrl));
        var count = b.Tabs.Count;
        b.OpenHistory();
        Assert.Equal(count, b.Tabs.Count);

        var state = JsonDocument.Parse(b.HandleHistoryMessage(Json("""{"type":"history","op":"get","query":""}"""))).RootElement;
        var visit = state.GetProperty("days")[0].GetProperty("visits")[0];
        Assert.Equal("Seen", visit.GetProperty("title").GetString());
        Assert.Equal("Today", state.GetProperty("days")[0].GetProperty("label").GetString());

        var key = visit.GetProperty("key").GetString();
        var after = JsonDocument.Parse(b.HandleHistoryMessage(Json($$"""{"type":"history","op":"remove","key":"{{key}}"}"""))).RootElement;
        Assert.Equal(0, after.GetProperty("days").GetArrayLength());

        b.History.RecordVisit(new Uri("https://seen.example/again"), "Again", persist: false);
        b.HandleHistoryMessage(Json("""{"type":"history","op":"clear"}"""));
        Assert.Equal(0, b.History.Count);

        // Only the History page may talk as the History page.
        Assert.True(InternalPagePolicy.MayTalkAs("history", new Uri("search://history")));
        Assert.False(InternalPagePolicy.MayTalkAs("history", new Uri("search://settings")));
        Assert.False(InternalPagePolicy.MayTalkAs("history", new Uri("https://evil.example/")));
        Assert.False(InternalPagePolicy.MayTalkAs("bookmarks", new Uri("search://history")));
    }

    [Fact]
    public void P3_05_HistoryAndBookmarksPagesAreServedFromAppAssetsWithTheirOwnScriptsOnly()
    {
        foreach (var host in new[] { "history", "bookmarks" })
        {
            var page = InternalPageServer.TryGet(new Uri($"search://{host}/"));
            Assert.NotNull(page);
            Assert.StartsWith("text/html", page!.ContentType);
            var html = System.Text.Encoding.UTF8.GetString(page.Body);
            Assert.Contains("id=\"find\"", html);
            Assert.Contains("--ground", html);
            Assert.DoesNotContain("__PALETTE__", html);
            Assert.NotNull(InternalPageServer.TryGet(new Uri($"search://{host}/{host}.js")));
            Assert.NotNull(InternalPageServer.TryGet(new Uri($"search://{host}/pages.css")));
            Assert.Null(InternalPageServer.TryGet(new Uri($"search://{host}/secret.txt")));
            Assert.Null(InternalPageServer.TryGet(new Uri($"search://{host}/settings.js")));
            Assert.Contains($"script-src search://{host};", InternalPageServer.PolicyFor(new Uri($"search://{host}/")));
        }
        // One page cannot be handed another's script.
        Assert.Null(InternalPageServer.TryGet(new Uri("search://history/bookmarks.js")));
        Assert.Null(InternalPageServer.TryGet(new Uri("search://downloads/")));
    }

    // ---------------------------------------------------------------- 3.6 Downloads

    [Fact]
    public void P3_06_ADownloadThatStopsReceivingDataShowsStalledAndRecovers()
    {
        var clock = new FakeClock();
        var manager = new DownloadsManager(() => clock.Now, TimeSpan.FromSeconds(10));
        var op = new FakeDownload { ResultFilePath = @"C:\Downloads\archive.zip" };
        var item = manager.Track(op, op.ResultFilePath);
        Assert.Equal(DownloadState.InProgress, item.State);

        op.BytesReceived = 100;
        clock.Advance(TimeSpan.FromSeconds(4));
        op.Raise();
        Assert.Equal(0, manager.Tick());

        clock.Advance(TimeSpan.FromSeconds(11)); // no data for 11 s
        Assert.Equal(1, manager.Tick());
        Assert.Equal(DownloadState.Stalled, item.State);
        Assert.StartsWith("Stalled", item.StatusText);

        op.BytesReceived = 400;
        op.Raise();
        Assert.Equal(DownloadState.InProgress, item.State);
        Assert.Equal(0.4, item.Progress!.Value, 3);

        op.BytesReceived = 1000;
        op.State = DownloadState.Completed;
        op.Raise();
        Assert.True(item.IsFinished);
        Assert.Equal(1.0, item.Progress!.Value);
        Assert.Equal(0, manager.Tick());
    }

    [Fact]
    public void P3_06_PauseResumeAndCancelReachTheDownloadAndClearingKeepsRunningOnes()
    {
        var manager = new DownloadsManager();
        var running = new FakeDownload();
        var done = new FakeDownload { State = DownloadState.Completed, BytesReceived = 1000 };
        var runningItem = manager.Track(running, @"C:\Downloads\one.zip");
        var doneItem = manager.Track(done, @"C:\Downloads\two.zip");

        manager.Pause(runningItem);
        Assert.Equal(1, running.Paused);
        Assert.Equal(DownloadState.Paused, runningItem.State);
        manager.Resume(runningItem);
        Assert.Equal(1, running.Resumed);
        manager.Cancel(runningItem);
        Assert.Equal(1, running.Cancelled);
        Assert.Equal(DownloadState.Cancelled, runningItem.State);

        manager.Pause(doneItem); // nothing to pause
        Assert.Equal(0, done.Paused);

        var second = manager.Track(new FakeDownload(), @"C:\Downloads\three.zip");
        manager.ClearFinished();
        Assert.Equal([second], manager.Items);
    }

    [Fact]
    public void P3_06_FilesGoToTheDownloadsFolderOrTheSpacesOwnWithUniqueNames()
    {
        using var temp = new TempStoreFolder();
        var own = Path.Combine(temp.Path, "work-downloads");
        using var b = Open(temp, new MockTabHostFactory(), "spaces", "downloads");

        var space = b.AddSpace("Work");
        b.SetSpaceDownloads(space.Id, own);
        b.SwitchSpace(space.Id);
        var tab = b.NewTab(new Uri("https://files.example/"));

        var first = b.DownloadPathFor(tab, "report.pdf");
        Assert.Equal(Path.Combine(own, "report.pdf"), first);
        File.WriteAllText(first, "x");
        Assert.Equal(Path.Combine(own, "report (1).pdf"), b.DownloadPathFor(tab, "report.pdf"));
        Assert.Equal(Path.Combine(own, "a_b.txt"), b.DownloadPathFor(tab, "a:b.txt")); // no characters Windows refuses

        b.SwitchSpace(Space.FirstId);
        var personal = b.NewTab(new Uri("https://files.example/other"));
        Assert.Equal(DownloadsManager.DefaultFolder(), Path.GetDirectoryName(b.DownloadPathFor(personal, "x.bin")));

        // A folder that cannot be made falls back on Downloads.
        var blocker = Path.Combine(temp.Path, "blocker.txt");
        File.WriteAllText(blocker, "a file, not a folder");
        Assert.Equal(DownloadsManager.DefaultFolder(), DownloadsManager.FolderFor(Path.Combine(blocker, "sub"), DownloadsManager.DefaultFolder()));
    }

    [Fact]
    public void P3_06_CtrlShiftJTogglesTheListAndADownloadOpensItButAPrivateTabsIsNotListed()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "downloads", "privateTabs");

        Commands.Match(new KeyCombo("j", Shift: true))!.Execute(b);
        Assert.True(b.DownloadsPanelOpen);
        b.HandleEscape();
        Assert.False(b.DownloadsPanelOpen);

        var tab = b.NewTab(new Uri("https://files.example/"));
        var item = b.TrackDownload(tab, new FakeDownload(), @"C:\Downloads\f.zip");
        Assert.NotNull(item);
        Assert.True(b.DownloadsPanelOpen);

        var secret = b.NewPrivateTab()!;
        Assert.Null(b.TrackDownload(secret, new FakeDownload(), @"C:\Downloads\p.zip"));
        Assert.Single(b.Downloads.Items);
    }

    // ---------------------------------------------------------------- 3.7 Peek

    [Fact]
    public void P3_07_ShiftClickOpensALinkInAPanelOverTheCurrentPageWhichStaysAsItWas()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = Open(temp, factory, "peek");
        var page = b.NewTab(new Uri("https://page.example/"));
        var tabsBefore = b.Tabs.ToList();

        // What peek.js posts, as the host receives it.
        b.HandlePageMessage(page, Json("""{"type":"peek","url":"https://linked.example/article"}"""));

        Assert.True(b.IsPeekOpen);
        Assert.Equal("linked.example", b.PeekTab!.Url!.Host);
        Assert.Equal(tabsBefore, b.Tabs); // the panel is not a tab
        Assert.Same(page, b.ActiveTab);   // and the page under it is untouched
        Assert.Contains(new Uri("https://linked.example/article"), ((MockTabHost)b.PeekTab.Host!).NavigatedUrls);

        // Not for anything but web addresses.
        b.ClosePeek();
        b.HandlePageMessage(page, Json("""{"type":"peek","url":"search://settings"}"""));
        b.HandlePageMessage(page, Json("""{"type":"peek","url":"javascript:alert(1)"}"""));
        Assert.False(b.IsPeekOpen);
    }

    [Fact]
    public void P3_07_EscTheCloseButtonOrAnotherTabClosesThePeek()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = Open(temp, factory, "peek");
        var page = b.NewTab(new Uri("https://page.example/"));
        var other = b.NewTab(new Uri("https://other.example/"));
        b.Select(page);

        b.OpenPeek(new Uri("https://linked.example/"), page);
        var host = (MockTabHost)b.PeekTab!.Host!;
        b.HandleEscape();
        Assert.False(b.IsPeekOpen);
        Assert.True(host.Disposed);

        b.OpenPeek(new Uri("https://linked.example/"), page);
        b.ClosePeek();
        Assert.False(b.IsPeekOpen);

        b.OpenPeek(new Uri("https://linked.example/"), page);
        b.Select(other); // a click elsewhere in the column
        Assert.False(b.IsPeekOpen);

        b.OpenPeek(new Uri("https://linked.example/"), other);
        b.CloseFront(); // Ctrl+W closes the panel, not the page under it
        Assert.False(b.IsPeekOpen);
        Assert.Contains(other, b.Tabs);
    }

    [Fact]
    public void P3_07_KeepTurnsThePeekIntoARealTabRightAfterTheCurrentOneWithoutReloadingIt()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = Open(temp, factory, "peek");
        var first = b.NewTab(new Uri("https://first.example/"));
        var page = b.NewTab(new Uri("https://page.example/"));
        var last = b.NewTab(new Uri("https://last.example/"));
        b.Select(page);

        var peek = b.OpenPeek(new Uri("https://linked.example/"), page)!;
        var host = (MockTabHost)peek.Host!;
        var created = factory.CreatedCount;

        var kept = b.KeepPeek();
        Assert.Same(peek, kept);
        Assert.False(b.IsPeekOpen);
        Assert.Equal(b.Tabs.IndexOf(page) + 1, b.Tabs.IndexOf(kept!));
        Assert.Same(kept, b.ActiveTab);
        Assert.Equal(created, factory.CreatedCount); // no new page
        Assert.Same(host, kept!.Host);
        Assert.Single(host.NavigatedUrls);           // loaded once, never again
        Assert.False(host.Disposed);
        Assert.Equal([first, page, kept, last], b.Tabs.Where(t => !t.IsBlank));
    }

    [Fact]
    public async Task P3_07_PeekScriptIsRegisteredOnlyWhileTheSettingIsOn()
    {
        using var temp = new TempStoreFolder();
        var policy = new ShieldPolicy(new AppSettings(), () => { });
        var curtain = new CurtainStore(temp.Path);
        var set = new PageScriptSet();
        var sink = new RecordingScriptSink();

        await set.InstallAllAsync(sink, policy, curtain); // off
        Assert.DoesNotContain(sink.Added, s => s.Contains("type: \"peek\""));

        await set.RefreshAsync(sink, policy, curtain, peek: true);
        var peek = Assert.Single(sink.Added, s => s.Contains("type: \"peek\""));
        Assert.Contains($"\"{set.Nonce}\"", peek);
        Assert.DoesNotContain("__NONCE__", peek);
        Assert.Contains("\"peek\"", peek);

        var removedBefore = sink.Removed.Count;
        await set.RefreshAsync(sink, policy, curtain, peek: false);
        Assert.Equal(removedBefore + 1, sink.Removed.Count); // taken away again, nothing new added
        Assert.Single(sink.Added, s => s.Contains("type: \"peek\""));
    }

    [Fact]
    public void P3_07_TurningPeekOnOrOffRefreshesEveryOpenPage()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = Open(temp, factory);
        b.NewTab(new Uri("https://page.example/"));
        var host = factory.CreatedHosts[^1];
        var before = host.RefreshScriptsCount;

        b.SetOrganizing("peek", true);
        Assert.Equal(before + 1, host.RefreshScriptsCount);
        b.SetOrganizing("peek", false);
        Assert.Equal(before + 2, host.RefreshScriptsCount);
    }

    // ---------------------------------------------------------------- 3.8 Private tabs

    [Fact]
    public void P3_08_APrivateTabNeverAppearsInSessionHistoryOrReopenAndTheLastOneClosingWipesCookies()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using (var b = Open(temp, factory, "privateTabs"))
        {
            var normal = b.NewTab(new Uri("https://normal.example/"));
            b.OnNavigationCommitted(normal, new Uri("https://normal.example/"));

            var one = b.NewPrivateTab()!;
            Assert.True(one.IsPrivate);
            b.NavigateTab(one, new Uri("https://secret.example/one"));
            b.OnNavigationCommitted(one, new Uri("https://secret.example/one"));
            var two = b.NewPrivateTab(new Uri("https://secret.example/two"))!;
            b.OnNavigationCommitted(two, new Uri("https://secret.example/two"));

            // They have the InPrivate profile.
            var privateHosts = factory.CreatedHosts.Where(h => h.Tab.IsPrivate).ToList();
            Assert.Equal(2, privateHosts.Count);
            Assert.All(privateHosts, h => { Assert.True(h.IsPrivate); Assert.Equal(ProfilePolicy.PrivateName, h.ProfileName); });
            Assert.True(ProfilePolicy.For(null, true).InPrivate);

            b.FlushSession();
            var sessionText = File.ReadAllText(Path.Combine(temp.Path, "session.json"));
            Assert.DoesNotContain("secret.example", sessionText);
            Assert.Contains("normal.example", sessionText);
            Assert.DoesNotContain(b.History.Entries(), v => v.Url.Contains("secret.example"));
            Assert.Contains(b.History.Entries(), v => v.Url.Contains("normal.example"));

            // Closing the first leaves the second's cookies; closing the last wipes them.
            b.CloseTab(one);
            Assert.Equal(0, privateHosts.Sum(h => h.WipeCount));
            Assert.Equal(0, b.ClosedTabCount); // Ctrl+Shift+T has nothing to bring back
            b.CloseTab(two);
            Assert.Equal(1, privateHosts.Sum(h => h.WipeCount));
            Assert.Equal(0, b.ClosedTabCount);
            Assert.False(b.Reopen());
            Assert.False(b.HasPrivateTabs);
        }

        Assert.DoesNotContain("secret.example", File.ReadAllText(Path.Combine(temp.Path, "session.json")));
        Assert.DoesNotContain("secret.example", File.ReadAllText(Path.Combine(temp.Path, "history.json")));
    }

    [Fact]
    public void P3_08_APrivateTabIsNeverPinnedNorReusedAsANewTabAndItsLinksStayPrivate()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "privateTabs");
        var secret = b.NewPrivateTab(new Uri("https://secret.example/"))!;
        b.PinTab(secret);
        Assert.False(secret.IsPinned);

        var blankPrivate = b.NewPrivateTab()!;
        Assert.True(blankPrivate.IsBlank);
        Assert.NotSame(blankPrivate, b.NewTab()); // Ctrl+T never hands out a private tab

        var child = b.HandleNewWindowRequest(secret, "https://secret.example/more", isUserInitiated: true)!;
        Assert.True(child.IsPrivate);

        b.CloseTab(child);
        Assert.Equal(0, b.ClosedTabCount);
    }

    [Fact]
    public void P3_08_CtrlShiftNOpensAPrivateTabOnlyWhenPrivateTabsAreOn()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory());
        Commands.Match(new KeyCombo("n", Shift: true))!.Execute(b);
        Assert.DoesNotContain(b.Tabs, t => t.IsPrivate);

        b.SetOrganizing("privateTabs", true);
        Commands.Match(new KeyCombo("n", Shift: true))!.Execute(b);
        Assert.Single(b.Tabs, t => t.IsPrivate);
        Assert.True(b.ActiveTab!.IsPrivate);
    }

    [Fact]
    public void P3_08_PrivateTabsComeAlongWhenSpacesAreSwitchedAndNeverLandInASessionFile()
    {
        using var temp = new TempStoreFolder();
        using var b = Open(temp, new MockTabHostFactory(), "spaces", "privateTabs");
        var secret = b.NewPrivateTab(new Uri("https://secret.example/"))!;
        var space = b.AddSpace("Other");
        b.SwitchSpace(space.Id);
        Assert.Contains(secret, b.Tabs);
        b.FlushSession();
        Assert.DoesNotContain("secret.example", File.ReadAllText(Path.Combine(temp.Path, $"session-{space.Id}.json")));
    }

    // ---------------------------------------------------------------- off by default, shortcuts, settings

    [Fact]
    public void P3_Off_EveryFeatureIsOffByDefaultAndWithAllOffNothingChangesFromPhase2()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var b = new Browser(factory, temp.Path);
        b.RestoreSession();
        var o = b.Settings.Organizing;
        Assert.False(o.AnyOn);
        Assert.All(Browser.OrganizingKeys, key => Assert.False(b.GetOrganizing(key), key));

        // Every command does nothing.
        var a = b.NewTab(new Uri("https://a.example/"));
        var second = b.NewTab(new Uri("https://b.example/"));
        b.Select(a);
        var tabs = b.Tabs.ToList();
        foreach (var id in new[]
        {
            "spaces.2", "spaces.next", "tabs.split", "tabs.focusLeftPane", "tabs.focusRightPane", "tabs.swapSplit",
            "tabs.separateSplit", "bookmarks.add", "bookmarks.show", "bookmarks.bar", "history.show",
            "history.downloads", "history.clear", "file.newPrivateTab"
        })
            Commands.Named(id)!.Execute(b);

        Assert.Equal(tabs, b.Tabs);
        Assert.Equal(Space.FirstId, b.CurrentSpaceId);
        Assert.Empty(b.Splits);
        Assert.Null(b.BookmarkConfirmation);
        Assert.False(b.DownloadsPanelOpen);
        Assert.False(b.BookmarksBarShown);
        Assert.Null(b.CreateGroup([a, second]));
        Assert.Null(b.CreatePinFolder("x"));
        Assert.Null(b.OpenPeek(new Uri("https://x.example/"), a));
        Assert.Null(b.NewPrivateTab());
        Assert.False(b.SwitchSpace(Guid.NewGuid()));
        Assert.False(b.DownloadsEnabled);
        Assert.False(b.PeekEnabled);

        // The saved session is the Phase 2 shape: no groups, no splits.
        b.FlushSession();
        var session = ReadFile(temp.Path, "session.json");
        Assert.False(session.TryGetProperty("groups", out _));
        Assert.Equal(0, session.GetProperty("splits").GetArrayLength());
        Assert.False(File.Exists(Path.Combine(temp.Path, "spaces.json")));
        Assert.Empty(Directory.GetFiles(temp.Path, "session-*.json"));

        // And no page is given the peek script.
        Assert.False(PageScriptSetHasPeek(temp.Path));
    }

    private static bool PageScriptSetHasPeek(string root)
    {
        var sink = new RecordingScriptSink();
        new PageScriptSet().InstallAllAsync(sink, new ShieldPolicy(new AppSettings(), () => { }), new CurtainStore(root)).GetAwaiter().GetResult();
        return sink.Added.Any(s => s.Contains("type: \"peek\""));
    }

    [Fact]
    public async Task P3_Off_KeysOfFeaturesThatAreOffAreLeftToThePageAndComeBackWhenTheyAreOn()
    {
        var phase3 = new[]
        {
            "ctrl+y", "ctrl+shift+j", "ctrl+shift+b", "ctrl+shift+n", "ctrl+alt+n",
            "ctrl+alt+left", "ctrl+alt+right", "ctrl+alt+1", "ctrl+alt+9"
        };

        var off = Commands.BridgeNames(_ => false);
        foreach (var name in phase3) Assert.DoesNotContain(name, off);
        // What Phase 2 reported is still reported.
        foreach (var name in new[] { "ctrl+t", "ctrl+w", "ctrl+shift+r", "ctrl+alt+r", "alt+left", "alt+right", "escape", "ctrl+9" })
            Assert.Contains(name, off);

        var splitOnly = Commands.BridgeNames(k => k == "splitView");
        Assert.Contains("ctrl+alt+n", splitOnly);
        Assert.Contains("ctrl+alt+left", splitOnly);
        Assert.DoesNotContain("ctrl+y", splitOnly);
        Assert.DoesNotContain("ctrl+alt+1", splitOnly);

        var on = Commands.BridgeNames(_ => true);
        foreach (var name in phase3) Assert.Contains(name, on);

        // The script a page is given follows the settings, and is replaced when they change.
        using var temp = new TempStoreFolder();
        var policy = new ShieldPolicy(new AppSettings(), () => { });
        var curtain = new CurtainStore(temp.Path);
        var set = new PageScriptSet();
        var sink = new RecordingScriptSink();

        await set.InstallAllAsync(sink, policy, curtain, peek: false, features: _ => false);
        var first = KeyTable(Assert.Single(sink.Added, a => a.Contains("const table = new Set(")));
        Assert.DoesNotContain("ctrl+y", first);
        Assert.Contains("ctrl+t", first);

        await set.RefreshAsync(sink, policy, curtain, peek: false, features: k => k == "historyPage");
        var second = KeyTable(sink.Added.Last(a => a.Contains("const table = new Set(")));
        Assert.Contains("ctrl+y", second);
        Assert.DoesNotContain("ctrl+shift+j", second);
        Assert.Single(sink.Removed); // the old one was taken away
    }

    /// <summary>The key names a page's key script was given, read back from its JSON table.</summary>
    private static List<string> KeyTable(string script)
    {
        var start = script.IndexOf("new Set(", StringComparison.Ordinal) + "new Set(".Length;
        var end = script.IndexOf(");", start, StringComparison.Ordinal);
        return JsonSerializer.Deserialize<List<string>>(script[start..end])!;
    }

    [Fact]
    public void P3_Off_DefaultSettingsJsonHasEverySwitchOff()
    {
        var json = JsonSerializer.SerializeToElement(new AppSettings(), StorePaths.JsonOptions);
        var organizing = json.GetProperty("organizing");
        foreach (var key in new[] { "spaces", "tabGroups", "pinFolders", "splitView", "bookmarks", "bookmarksBar", "historyPage", "downloads", "peek", "privateTabs" })
            Assert.False(organizing.GetProperty(key).GetBoolean(), key);
    }

    [Fact]
    public void P3_Shortcuts_NewKeysAreUniqueAndReachTheCommandTableFromAPage()
    {
        var keys = Commands.All.Where(c => c.DefaultKey.HasValue).Select(c => c.DefaultKey!.Value.Normalize()).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Equal(Commands.All.Count, Commands.All.Select(c => c.Id).Distinct().Count());

        var expected = new Dictionary<string, KeyCombo>
        {
            ["file.newPrivateTab"] = new("n", Shift: true),
            ["tabs.split"] = new("n", Alt: true),
            ["tabs.focusLeftPane"] = new("left", Alt: true),
            ["tabs.focusRightPane"] = new("right", Alt: true),
            ["bookmarks.add"] = new("b", Shift: true),
            ["history.show"] = new("y"),
            ["history.downloads"] = new("j", Shift: true),
        };
        foreach (var (id, key) in expected)
        {
            Assert.Equal(id, Commands.Match(key)!.Id);
            Assert.Equal(id, Commands.MatchBridgeName(key.BridgeName)!.Id);
        }
        foreach (var n in Enumerable.Range(1, 9))
            Assert.Equal($"spaces.{n}", Commands.MatchBridgeName($"ctrl+alt+{n}")!.Id);

        // Earlier keys are still where they were.
        Assert.Equal("view.reader", Commands.Match(new KeyCombo("r", Shift: true))!.Id);
        Assert.Equal("view.reloadOrigin", Commands.Match(new KeyCombo("r", Alt: true))!.Id);
        Assert.Equal("tabs.select1", Commands.Match(new KeyCombo("1"))!.Id);
        Assert.Equal("tabs.backAlt", Commands.Match(new KeyCombo("left", Ctrl: false, Alt: true))!.Id);
        foreach (var name in expected.Values.Select(k => k.BridgeName))
            Assert.Contains(name, Commands.BridgeNames());
    }

    [Fact]
    public void P3_Settings_EachSwitchIsInTheSettingsPageAndWritesSettingsJsonAtOnce()
    {
        using var temp = new TempStoreFolder();
        using var b = new Browser(new MockTabHostFactory(), temp.Path);

        foreach (var key in Browser.OrganizingKeys)
        {
            var id = "organizing." + key;
            var def = SettingsCatalog.Find(id);
            Assert.NotNull(def);
            Assert.Equal("toggle", def!.Kind);
            Assert.False((bool)SettingsCatalog.Values(b)[id]!);

            Assert.True(SettingsCatalog.Apply(b, id, Json("true")), id);
            Assert.True(b.GetOrganizing(key));
            Assert.True(ReadFile(temp.Path, "settings.json").GetProperty("organizing").GetProperty(key).GetBoolean(), key);
        }

        Assert.False(SettingsCatalog.Apply(b, "organizing.nonsense", Json("true")));
        Assert.False(SettingsCatalog.Apply(b, "organizing.peek", Json("\"yes\"")));

        // The bookmarks bar is shown in Settings only when bookmarks are on.
        var state = JsonDocument.Parse(SettingsCatalog.SnapshotJson(b)).RootElement;
        var bar = state.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "organizing.bookmarksBar");
        Assert.Equal("organizing.bookmarks", bar.GetProperty("showWhen").GetProperty("id").GetString());
        Assert.True(bar.GetProperty("showWhen").GetProperty("value").GetBoolean());

        // The next launch reads them back.
        using var next = new Browser(new MockTabHostFactory(), temp.Path);
        Assert.All(Browser.OrganizingKeys, key => Assert.True(next.GetOrganizing(key), key));

        // Turning spaces off while in another space returns to Personal.
        var space = b.AddSpace("Other");
        b.SwitchSpace(space.Id);
        Assert.True(SettingsCatalog.Apply(b, "organizing.spaces", Json("false")));
        Assert.Equal(Space.FirstId, b.CurrentSpaceId);
    }

    [Fact]
    public void P3_Scripts_PeekAndPageAssetsAreEmbeddedFilesWithNoColorLiterals()
    {
        foreach (var name in new[] { "peek.js", "history.js", "history.html", "bookmarks.js", "bookmarks.html", "pages.css" })
        {
            var text = ScriptLoader.Load(name);
            Assert.False(string.IsNullOrWhiteSpace(text), name);
            Assert.False(Regex.IsMatch(text, @"#[0-9a-fA-F]{6}\b|rgba?\("), "color literal in " + name);
        }
        Assert.Contains("__NONCE__", ScriptLoader.Load("peek.js"));
        Assert.Contains("/*__PALETTE__*/", ScriptLoader.Load("history.html"));
        Assert.Contains("/*__PALETTE__*/", ScriptLoader.Load("bookmarks.html"));
    }

    [Fact]
    public void P3_Models_SplitSizesAlwaysAddUpToOneAndNeverGoBelowTheLeastShare()
    {
        var split = new TabSplit([Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]);
        Assert.Equal(1.0, split.Sizes.Sum(), 9);

        split.MoveDivider(0, 5.0); // far past the end
        Assert.True(split.Sizes.All(s => s >= TabSplit.LeastShare - 1e-9));
        Assert.Equal(1.0, split.Sizes.Sum(), 9);

        split.MoveDivider(1, -5.0);
        Assert.True(split.Sizes.All(s => s >= TabSplit.LeastShare - 1e-9));

        // Bad sizes from a file are repaired, not trusted.
        var repaired = new TabSplit([Guid.NewGuid(), Guid.NewGuid()], sizes: [double.NaN, -3]);
        Assert.Equal(1.0, repaired.Sizes.Sum(), 9);
        Assert.True(repaired.Sizes.All(s => s > 0));
        Assert.Equal([0.5, 0.5], new TabSplit([Guid.NewGuid(), Guid.NewGuid()], sizes: [1, 2, 3]).Sizes); // wrong count: even
    }
}
