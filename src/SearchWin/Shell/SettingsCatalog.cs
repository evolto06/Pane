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
    string? Button = null);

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
    ];

    public static readonly IReadOnlyList<SettingDef> All =
    [
        new("general.defaultBrowser", "general", "Default browser", "action",
            Detail: "Links from other apps open in a new tab in the front window.",
            Keywords: "links open handler http https", Button: "Make SearchWin the default browser…"),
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
    ];

    public static SettingDef? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    public static IReadOnlyDictionary<string, object?> Values(Browser b) => new Dictionary<string, object?>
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
    };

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
                    : null
            }),
            values = Values(b),
            paused = b.Blocker.Paused,
            sleepDetail = SleepPolicy.Detail(b.Settings.TabSleep),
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
                return false;
        }
    }
}
