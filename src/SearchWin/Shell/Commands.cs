namespace SearchWin.Shell;

/// <summary>
/// A keyboard shortcut combination, using Ctrl on Windows where upstream uses Command.
/// </summary>
public readonly record struct KeyCombo(
    string Key,
    bool Ctrl = true,
    bool Shift = false,
    bool Alt = false)
{
    public string NormalizedKey => Key switch
    {
        "=" or "+" => "+",
        _ => Key.ToLowerInvariant()
    };

    public KeyCombo Normalize() => new(NormalizedKey, Ctrl, Shift, Key is "=" or "+" ? false : Alt);

    public string Display
    {
        get
        {
            var k = NormalizedKey switch
            {
                "left" => "←",
                "right" => "→",
                "up" => "↑",
                "down" => "↓",
                "return" => "Enter",
                "tab" => "Tab",
                "escape" => "Esc",
                _ => NormalizedKey.ToUpperInvariant()
            };
            return (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + k;
        }
    }

    /// <summary>
    /// The form the page key bridge (Assets/Scripts/page_keys.js) reports, such as "ctrl+shift+t".
    /// </summary>
    public string BridgeName
    {
        get
        {
            var n = Normalize();
            return (n.Ctrl ? "ctrl+" : "") + (n.Alt ? "alt+" : "") + (n.Shift ? "shift+" : "") + n.NormalizedKey;
        }
    }
}

public sealed record BrowserCommand(
    string Id,
    string Title,
    string Section,
    KeyCombo? DefaultKey,
    Action<Browser> Execute,
    string? Feature = null);

/// <summary>
/// Single unified command table matching upstream Shortcuts.swift IDs,
/// mapping Command to Ctrl for Windows.
/// </summary>
public static class Commands
{
    public static readonly IReadOnlyList<BrowserCommand> All =
    [
        new("app.settings", "Settings…", "SearchWin", new KeyCombo(","), b => b.OpenSettings()),
        new("app.escape", "Close Overlay or Stop Loading", "SearchWin", new KeyCombo("escape", Ctrl: false), b => b.HandleEscape()),

        new("file.newTab", "New Tab", "File", new KeyCombo("t"), b => b.NewTab()),
        new("file.closeTab", "Close Tab", "File", new KeyCombo("w"), b => b.CloseFront()),
        new("file.reopen", "Reopen Closed Tab", "File", new KeyCombo("t", Shift: true), b => b.Reopen()),
        new("file.openAddress", "Open Address…", "File", new KeyCombo("l"), b => b.EditAddress()),
        new("file.print", "Print…", "File", new KeyCombo("p"), b => b.PrintActive()),
        new("file.newPrivateTab", "New Private Tab", "File", new KeyCombo("n", Shift: true), b => b.NewPrivateTab(), "privateTabs"),

        new("edit.find", "Find on Page…", "Edit", new KeyCombo("f"), b => b.OpenFind()),

        new("view.fold", "Hide Sidebar or Tab Bar", "View", new KeyCombo("s"), b => b.ToggleFold()),
        new("view.sidebar", "Show Tabs in Sidebar", "View", new KeyCombo("s", Shift: true), b => b.ToggleSidebar()),
        new("view.reload", "Reload Page", "View", new KeyCombo("r"), b => b.Reload(bypassCache: false)),
        new("view.reloadOrigin", "Reload Page From Origin", "View", new KeyCombo("r", Alt: true), b => b.Reload(bypassCache: true)),
        new("view.reader", "Reading Mode", "View", new KeyCombo("r", Shift: true), b => b.ToggleReader()),
        new("view.hide", "Hide Elements…", "View", new KeyCombo("h", Shift: true), b => b.ToggleHiding()),
        new("view.hidden", "Hidden on This Site…", "View", new KeyCombo("u", Shift: true), b => b.ToggleHiddenPanel()),
        new("view.shieldSite", "Turn Off Blocker for This Site", "View", null, b => b.ToggleShieldForActiveSite()),

        new("tabs.back", "Back", "Tabs", new KeyCombo("["), b => b.Back()),
        new("tabs.forward", "Forward", "Tabs", new KeyCombo("]"), b => b.Forward()),
        new("tabs.backAlt", "Back (Alt+Left)", "Tabs", new KeyCombo("left", Ctrl: false, Alt: true), b => b.Back()),
        new("tabs.forwardAlt", "Forward (Alt+Right)", "Tabs", new KeyCombo("right", Ctrl: false, Alt: true), b => b.Forward()),
        new("tabs.previous", "Previous Tab", "Tabs", new KeyCombo("[", Shift: true), b => b.StepTab(-1)),
        new("tabs.next", "Next Tab", "Tabs", new KeyCombo("]", Shift: true), b => b.StepTab(1)),
        new("tabs.recent", "Next Tab (Ctrl+Tab)", "Tabs", new KeyCombo("tab"), b => b.StepTab(1)),
        new("tabs.recentPrevious", "Previous Tab (Ctrl+Shift+Tab)", "Tabs", new KeyCombo("tab", Shift: true), b => b.StepTab(-1)),
        new("tabs.search", "Search Tabs…", "Tabs", new KeyCombo("k"), b => b.SummonSwitcher()),
        new("tabs.duplicate", "Duplicate Tab", "Tabs", new KeyCombo("d"), b => b.DuplicateActive()),
        new("tabs.copyAddress", "Copy Address", "Tabs", new KeyCombo("c", Shift: true), b => b.CopyAddressRequested()),
        new("tabs.pasteAndGo", "Paste and Go", "Tabs", new KeyCombo("v", Shift: true), b => b.PasteAndGoRequested()),

        // Phase 3: Split View, spaces, bookmarks, history and downloads. Each does nothing until its feature is on.
        new("tabs.split", "Split Current Page", "Tabs", new KeyCombo("n", Alt: true), b => b.SplitWithNext(), "splitView"),
        new("tabs.focusLeftPane", "Focus Left Page", "Tabs", new KeyCombo("left", Alt: true), b => b.FocusPane(-1), "splitView"),
        new("tabs.focusRightPane", "Focus Right Page", "Tabs", new KeyCombo("right", Alt: true), b => b.FocusPane(1), "splitView"),
        new("tabs.swapSplit", "Swap Pages", "Tabs", null, b => b.SwapSplit(), "splitView"),
        new("tabs.separateSplit", "Separate Split Tabs", "Tabs", null, b => b.SeparateSplit(), "splitView"),

        new("spaces.1", "Space 1", "Spaces", new KeyCombo("1", Alt: true), b => b.SwitchSpaceNumber(1), "spaces"),
        new("spaces.2", "Space 2", "Spaces", new KeyCombo("2", Alt: true), b => b.SwitchSpaceNumber(2), "spaces"),
        new("spaces.3", "Space 3", "Spaces", new KeyCombo("3", Alt: true), b => b.SwitchSpaceNumber(3), "spaces"),
        new("spaces.4", "Space 4", "Spaces", new KeyCombo("4", Alt: true), b => b.SwitchSpaceNumber(4), "spaces"),
        new("spaces.5", "Space 5", "Spaces", new KeyCombo("5", Alt: true), b => b.SwitchSpaceNumber(5), "spaces"),
        new("spaces.6", "Space 6", "Spaces", new KeyCombo("6", Alt: true), b => b.SwitchSpaceNumber(6), "spaces"),
        new("spaces.7", "Space 7", "Spaces", new KeyCombo("7", Alt: true), b => b.SwitchSpaceNumber(7), "spaces"),
        new("spaces.8", "Space 8", "Spaces", new KeyCombo("8", Alt: true), b => b.SwitchSpaceNumber(8), "spaces"),
        new("spaces.9", "Space 9", "Spaces", new KeyCombo("9", Alt: true), b => b.SwitchSpaceNumber(9), "spaces"),
        new("spaces.next", "Next Space", "Spaces", null, b => b.StepSpace(1), "spaces"),
        new("spaces.previous", "Previous Space", "Spaces", null, b => b.StepSpace(-1), "spaces"),

        new("bookmarks.add", "Add This Page", "Bookmarks", new KeyCombo("b", Shift: true), b => b.BookmarkActive(), "bookmarks"),
        new("bookmarks.show", "Show Bookmarks…", "Bookmarks", null, b => b.OpenBookmarks(), "bookmarks"),
        new("bookmarks.bar", "Show Bookmarks Bar", "Bookmarks", null, b => b.ToggleBookmarksBar(), "bookmarks"),

        new("history.show", "Show History…", "History", new KeyCombo("y"), b => b.OpenHistory(), "historyPage"),
        new("history.downloads", "Downloads…", "History", new KeyCombo("j", Shift: true), b => b.ToggleDownloads(), "downloads"),
        new("history.clear", "Clear History", "History", null, b => { if (b.HistoryPageEnabled) b.ClearHistory(); }, "historyPage"),

        // Phase 4: each does nothing until its feature is on.
        new("view.float", "Float Video", "View", new KeyCombo("p", Shift: true), b => _ = b.ToggleFloatAsync(), "floatVideo"),
        new("view.dusk", "Darken This Site", "View", new KeyCombo("d", Shift: true), b => b.ToggleDusk(), "dusk"),
        new("view.siteStyle", "Edit Site Style…", "View", null, b => b.EditSiteStyle(), "siteStyles"),
        new("view.capture", "Capture…", "View", null, b => b.RequestCapture(SearchWin.Capture.CaptureMode.Visible), "capture"),
        new("view.captureWhole", "Capture Whole Page", "View", null, b => b.RequestCapture(SearchWin.Capture.CaptureMode.WholePage), "capture"),
        new("view.captureRegion", "Capture Region…", "View", null, b => b.RequestCapture(SearchWin.Capture.CaptureMode.Region), "capture"),
        new("view.siteCard", "Site Information", "View", null, b => b.RequestSiteCard(), "siteCard"),

        new("tabs.select1", "Select Tab 1", "Tabs", new KeyCombo("1"), b => b.SelectTabNumber(1)),
        new("tabs.select2", "Select Tab 2", "Tabs", new KeyCombo("2"), b => b.SelectTabNumber(2)),
        new("tabs.select3", "Select Tab 3", "Tabs", new KeyCombo("3"), b => b.SelectTabNumber(3)),
        new("tabs.select4", "Select Tab 4", "Tabs", new KeyCombo("4"), b => b.SelectTabNumber(4)),
        new("tabs.select5", "Select Tab 5", "Tabs", new KeyCombo("5"), b => b.SelectTabNumber(5)),
        new("tabs.select6", "Select Tab 6", "Tabs", new KeyCombo("6"), b => b.SelectTabNumber(6)),
        new("tabs.select7", "Select Tab 7", "Tabs", new KeyCombo("7"), b => b.SelectTabNumber(7)),
        new("tabs.select8", "Select Tab 8", "Tabs", new KeyCombo("8"), b => b.SelectTabNumber(8)),
        new("tabs.select9", "Select Last Tab", "Tabs", new KeyCombo("9"), b => b.SelectTabNumber(9)),
    ];

    private static readonly Dictionary<string, BrowserCommand> ById =
        All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    private static readonly Dictionary<KeyCombo, BrowserCommand> ByKey = BuildKeyMap();

    private static Dictionary<KeyCombo, BrowserCommand> BuildKeyMap()
    {
        var map = new Dictionary<KeyCombo, BrowserCommand>();
        foreach (var cmd in All)
        {
            if (cmd.DefaultKey is { } key)
                map[key.Normalize()] = cmd;
        }
        return map;
    }

    public static BrowserCommand? Named(string id) => ById.GetValueOrDefault(id);

    public static BrowserCommand? Match(KeyCombo combo) => ByKey.GetValueOrDefault(combo.Normalize());

    public static BrowserCommand? MatchBridgeName(string name) =>
        All.FirstOrDefault(c => c.DefaultKey is { } k && string.Equals(k.BridgeName, name, StringComparison.Ordinal));

    /// <summary>
    /// Every default key in bridge form, for the page key script. With <paramref name="featureOn"/>, the keys
    /// of a Phase 3 feature that is off are left out, so a page keeps them as it did in Phase 2.
    /// </summary>
    public static IReadOnlyList<string> BridgeNames(Func<string, bool>? featureOn = null) =>
        All.Where(c => c.DefaultKey is not null && (c.Feature is null || featureOn is null || featureOn(c.Feature)))
            .Select(c => c.DefaultKey!.Value.BridgeName).Distinct().ToList();
}
