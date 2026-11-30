using System.Text.Json;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

public sealed record SettingOption(string Value, string Title);

public sealed record SettingDef(
    string Id,
    string Section,
    string Title,
    string Kind,
    IReadOnlyList<SettingOption>? Options = null,
    string? Detail = null,
    string? Keywords = null,
    string? Placeholder = null,
    string? Button = null,
    string? ShowWhen = null);

/// <summary>
/// What the Settings page shows, and how a change is applied. Every change writes settings.json and
/// takes effect at once, with no restart.
/// </summary>
public static class SettingsCatalog
{
    public static readonly IReadOnlyList<(string Id, string Title)> Sections =
    [
        ("general", "General"),
        ("tabs", "Tabs"),
        ("engine", "Search engine"),
        ("shield", "Shield"),
        ("appearance", "Appearance"),
        ("extensions", "Extensions"),
    ];

    public static readonly IReadOnlyList<SettingDef> All =
    [
        new("general.defaultBrowser", "general", "Default browser", "action",
            Detail: "Links from other apps open in a new tab in the front window.",
            Keywords: "links open handler http https", Button: "Make Pane the default browser…"),
        new("organizing.bookmarks", "general", "Bookmarks", "toggle",
            Detail: "Ctrl+Shift+B bookmarks the page. Bookmarks also appear in the address field's suggestions.",
            Keywords: "favorites bookmark folders panel"),
        new("organizing.bookmarksBar", "general", "Bookmarks bar", "toggle",
            Detail: "A row of your bookmarks under the title bar.", Keywords: "bookmark bar favorites"),
        new("organizing.historyPage", "general", "History page", "toggle",
            Detail: "Ctrl+Y opens History, grouped by day.", Keywords: "visited recall past"),
        new("organizing.downloads", "general", "Downloads list", "toggle",
            Detail: "Ctrl+Shift+J lists downloads, with progress, pause and Show in folder.",
            Keywords: "downloading files fetch"),

        new("tabs.position", "tabs", "Tab position", "select",
            [new("Sidebar", "Down the left"), new("Top", "Across the top")],
            Keywords: "sidebar column strip layout side top"),
        new("tabs.sleep", "tabs", "How soon tabs sleep", "select",
            [new("Later", "Later"), new("Normal", "Normal"), new("Sooner", "Sooner")],
            Keywords: "memory suspend idle background"),
        new("tabs.memory", "tabs", "Memory", "memory",
            Detail: "Private memory of Pane and every page process, which Task Manager lists as many msedgewebview2.exe lines. Tabs that share a page process split its memory.",
            Keywords: "ram usage processes task manager msedgewebview2"),
        new("extras.shareProcess", "tabs", "Share one page process for all tabs", "toggle",
            Detail: "Fewer processes and less memory, but one bad page can freeze or crash every tab, and sites lose Chromium's isolation from each other. Takes effect after restarting Pane.",
            Keywords: "renderer process memory isolation site per-site single"),
        new("organizing.spaces", "tabs", "Spaces", "toggle",
            Detail: "Separate sets of tabs and pins, each with its own color. Ctrl+Alt+1 to 9 switch.",
            Keywords: "profiles workspaces contexts"),
        new("organizing.tabGroups", "tabs", "Tab groups", "toggle",
            Detail: "Gather tabs into named, colored groups that fold away.", Keywords: "folders collapse color"),
        new("organizing.pinFolders", "tabs", "Folders in pinned tabs", "toggle",
            Detail: "Pins can go in folders, which fold away.", Keywords: "pins folder collapse"),
        new("organizing.splitView", "tabs", "Split View", "toggle",
            Detail: "Ctrl+Alt+N shows the tab beside the next one. Up to four pages.", Keywords: "side by side panes"),
        new("organizing.peek", "tabs", "Peek", "toggle",
            Detail: "Shift-click a link to preview it over the page.", Keywords: "preview link panel"),
        new("organizing.privateTabs", "tabs", "Private tabs", "toggle",
            Detail: "Ctrl+Shift+N opens a tab that keeps nothing: no history, no sign-ins.", Keywords: "incognito inprivate"),

        new("engine.name", "engine", "Search engine", "select",
            Enum.GetValues<SearchEngine>().Select(e => new SettingOption(e.ToString(), e.GetTitle())).ToList(),
            Keywords: "google duckduckgo bing address field"),
        new("engine.custom", "engine", "Custom search address", "text",
            Detail: "Use %s where the words go.", Placeholder: "https://example.com/search?q=%s",
            Keywords: "template url"),

        new("shield.enabled", "shield", "Block ads and trackers", "toggle",
            Detail: "No counter, no badge. The page is simply lighter.", Keywords: "adblock blocker tracker"),

        new("appearance", "appearance", "Appearance", "select",
            [new("System", "System"), new("Light", "Light"), new("Dark", "Dark")],
            Keywords: "theme dark light mode color"),

        // Phase 4. Each is off until turned on, except the site card and the updater.
        new("extras.siteCard", "general", "Site card", "toggle",
            Detail: "Click a tab's icon for the site, whether the connection is secure, zoom, and what the site may use.",
            Keywords: "permissions camera microphone location notifications zoom secure"),
        new("extras.updater", "general", "Check for updates", "toggle",
            Detail: "Once a day, asks GitHub for the newest Pane release, with nothing about you in the request. When there is one, Pane tells you; it downloads and installs it only when you press Update and restart.",
            Keywords: "updates version release auto update"),
        new("extras.floatVideo", "general", "Float video", "toggle",
            Detail: "Ctrl+Shift+P puts the largest playing video in a small window above other apps.", Keywords: "picture in picture pip"),
        new("extras.dusk", "general", "Darken this site", "toggle",
            Detail: "Ctrl+Shift+D darkens a light page with its own colors. Remembered per site.", Keywords: "dark mode night"),
        new("extras.siteStyles", "general", "Site styles", "toggle",
            Detail: "Your own CSS for a site, from the site menu, applied on every visit.", Keywords: "css stylesheet custom"),
        new("extras.capture", "general", "Capture", "toggle",
            Detail: "Pictures of the page, the whole page or a region, copied to the clipboard.", Keywords: "screenshot snap"),
        new("extras.blockedPopups", "general", "Show blocked pop-ups", "toggle",
            Detail: "A page's window that was refused is noted beside its title, to open or always allow.", Keywords: "popup windows"),
        new("extras.passwords", "general", "Passwords", "toggle",
            Detail: "Saved in Windows Credential Manager. Offered under a sign-in field for that site only; nothing is filled until you pick one.",
            Keywords: "logins sign in credentials autofill"),
        new("passwords.import", "general", "Import passwords", "action",
            Detail: "From a Chrome or Edge CSV export.", Button: "Choose a CSV file…", ShowWhen: "extras.passwords"),
        new("passwords.list", "general", "Saved passwords", "list",
            Detail: "Copying a password asks for Windows Hello.", ShowWhen: "extras.passwords"),
        new("import.chrome", "general", "Bring things over: Chrome", "action",
            Detail: "Bookmarks, history and open tabs. Running it again adds nothing twice.", Button: "Bring over", Keywords: "import"),
        new("import.edge", "general", "Bring things over: Edge", "action",
            Detail: "Bookmarks, history and open tabs.", Button: "Bring over", Keywords: "import"),
        new("import.firefox", "general", "Bring things over: Firefox", "action",
            Detail: "Bookmarks.", Button: "Bring over", Keywords: "import"),
        new("import.arc", "general", "Bring things over: Arc", "action",
            Detail: "Spaces and pins, if Arc's StorableSidebar.json is on this computer.", Button: "Bring over", Keywords: "import"),
        new("extras.liveFolders", "tabs", "Live folders", "toggle",
            Detail: "A folder of pins can follow an RSS or Atom feed, from its menu. Needs Folders in pinned tabs.", Keywords: "rss atom feed"),
        new("extras.spaceRoutes", "tabs", "Send links to a space", "toggle",
            Detail: "Links to chosen sites from other apps open in a chosen space. Needs Spaces.", Keywords: "route links spaces"),
        new("routes.list", "tabs", "Sites and their spaces", "list", Placeholder: "notion.so", Button: "Add", ShowWhen: "extras.spaceRoutes"),

        new("extras.extensions", "extensions", "Chrome extensions", "toggle",
            Detail: "Restart Pane after turning this on or off.", Keywords: "add-ons plugins crx"),
        new("extensions.list", "extensions", "Installed", "list",
            Detail: "Paste a Chrome Web Store link to add one.", Placeholder: "https://chromewebstore.google.com/detail/…", Button: "Add",
            ShowWhen: "extras.extensions"),
        new("extensions.unpacked", "extensions", "Load unpacked", "action",
            Detail: "A folder of your own, for development. Its row has a Reload button.", Button: "Choose a folder…", ShowWhen: "extras.extensions"),
    ];

    public static SettingDef? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    public static IReadOnlyDictionary<string, object?> Values(Browser b) => SettingsExtras.WithExtras(b, new Dictionary<string, object?>
    {
        ["tabs.position"] = b.IsSidebar ? "Sidebar" : "Top",
        ["tabs.sleep"] = b.Settings.TabSleep.ToString(),
        ["engine.name"] = b.Settings.Engine.ToString(),
        ["engine.custom"] = b.Settings.CustomEngine,
        ["shield.enabled"] = b.Blocker.Enabled,
        ["appearance"] = b.Appearance.ToString(),
        ["organizing.spaces"] = b.GetOrganizing("spaces"),
        ["organizing.tabGroups"] = b.GetOrganizing("tabGroups"),
        ["organizing.pinFolders"] = b.GetOrganizing("pinFolders"),
        ["organizing.splitView"] = b.GetOrganizing("splitView"),
        ["organizing.bookmarks"] = b.GetOrganizing("bookmarks"),
        ["organizing.bookmarksBar"] = b.GetOrganizing("bookmarksBar"),
        ["organizing.historyPage"] = b.GetOrganizing("historyPage"),
        ["organizing.downloads"] = b.GetOrganizing("downloads"),
        ["organizing.peek"] = b.GetOrganizing("peek"),
        ["organizing.privateTabs"] = b.GetOrganizing("privateTabs"),
    });

    public static string SnapshotJson(Browser b)
    {
        var state = new
        {
            sections = Sections.Select(s => new { id = s.Id, title = s.Title }),
            items = All.Select(d => new
            {
                id = d.Id, section = d.Section, title = d.Title, kind = d.Kind, options = d.Options,
                detail = d.Detail, keywords = d.Keywords, placeholder = d.Placeholder, button = d.Button,
                showWhen = d.Id == "engine.custom" ? new { id = "engine.name", value = (object)"Custom" }
                    : d.Id == "organizing.bookmarksBar" ? new { id = "organizing.bookmarks", value = (object)true }
                    : d.ShowWhen is { } when ? new { id = when, value = (object)true }
                    : null
            }),
            values = Values(b),
            paused = b.Blocker.Paused,
            sleepDetail = SleepPolicy.Detail(b.Settings.TabSleep),
            lists = SettingsExtras.Lists(b),
            choices = SettingsExtras.Choices(b),
            notices = SettingsExtras.Notices(b),
            busy = b.ExtensionBusy,
            memory = b.LastMemory is { } memory ? MemoryReport.PageData(memory) : null,
        };
        return JsonSerializer.Serialize(state, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    /// <summary>Applies a change. Returns false for an unknown id or a value that doesn't fit.</summary>
    public static bool Apply(Browser b, string id, JsonElement value)
    {
        switch (id)
        {
            case "tabs.position" when value.ValueKind == JsonValueKind.String:
                var side = value.GetString();
                if (side is not ("Sidebar" or "Top")) return false;
                b.SetSidebar(side == "Sidebar");
                return true;
            case "tabs.sleep" when value.ValueKind == JsonValueKind.String:
                if (!Enum.TryParse<SleepPace>(value.GetString(), out var pace)) return false;
                b.SetTabSleep(pace);
                return true;
            case "engine.name" when value.ValueKind == JsonValueKind.String:
                if (!Enum.TryParse<SearchEngine>(value.GetString(), out var engine)) return false;
                b.SetSearchEngine(engine);
                return true;
            case "engine.custom" when value.ValueKind == JsonValueKind.String:
                b.SetSearchEngine(b.Settings.Engine, value.GetString() ?? "");
                return true;
            case "shield.enabled" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                b.SetShieldEnabled(value.GetBoolean());
                return true;
            case "appearance" when value.ValueKind == JsonValueKind.String:
                if (!Enum.TryParse<AppearanceMode>(value.GetString(), out var mode)) return false;
                b.SetAppearance(mode);
                return true;
            case var _ when id.StartsWith("extras.", StringComparison.Ordinal) &&
                            value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return b.SetExtra(id["extras.".Length..], value.GetBoolean());
            case var _ when id.StartsWith("organizing.", StringComparison.Ordinal) &&
                            value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return b.SetOrganizing(id["organizing.".Length..], value.GetBoolean());
            default:
                return false;
        }
    }

    public static bool Act(Browser b, string id, JsonElement value)
    {
        switch (id)
        {
            case "general.defaultBrowser":
                DefaultBrowser.RegisterCurrentUser();
                DefaultBrowser.OpenSystemDefaultAppsPage();
                return true;
            case "shield.unpause" when value.ValueKind == JsonValueKind.String:
                b.Blocker.Pause(value.GetString() ?? "", false);
                return true;
            default:
                return SettingsExtras.Act(b, id, value);
        }
    }
}
