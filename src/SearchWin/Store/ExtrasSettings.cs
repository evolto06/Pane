using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchWin.Store;

/// <summary>One rule of "Send links to a space": a site (its subdomains with it) and the space its links open in.</summary>
public sealed class SpaceRouteRule
{
    public string Site { get; set; } = "";
    public Guid Space { get; set; }
}

/// <summary>
/// Phase 4's features, each independent of the others. Every one is off until it is turned on in Settings,
/// except the site card and the updater, which are on. With all of them off the app is the Phase 3 app.
/// </summary>
public sealed class ExtrasSettings
{
    public bool Extensions { get; set; }
    public bool Passwords { get; set; }
    public bool FloatVideo { get; set; }
    public bool Dusk { get; set; }
    public bool SiteStyles { get; set; }
    public bool Capture { get; set; }
    public bool SiteCard { get; set; } = true;
    public bool BlockedPopups { get; set; }
    public bool LiveFolders { get; set; }
    public bool SpaceRoutes { get; set; }
    public bool Updater { get; set; } = true;

    /// <summary>All pages in one renderer process: less memory, no isolation between sites. Read when the app starts.</summary>
    public bool ShareProcess { get; set; }

    /// <summary>The extensions pinned next to the puzzle button are kept in extensions.json; these are rules.</summary>
    public List<SpaceRouteRule> Routes { get; set; } = [];

    /// <summary>When the updater last asked (UTC). Written only by the updater.</summary>
    public DateTimeOffset? LastUpdateCheck { get; set; }

    /// <summary>The newer release the last check found, so it is shown at the next launch without asking again.</summary>
    public SearchWin.Updater.AvailableUpdate? AvailableUpdate { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static readonly IReadOnlyList<string> Keys =
        ["extensions", "passwords", "floatVideo", "dusk", "siteStyles", "capture", "siteCard", "blockedPopups", "liveFolders", "spaceRoutes", "updater", "shareProcess"];

    public bool Get(string key) => key switch
    {
        "extensions" => Extensions,
        "passwords" => Passwords,
        "floatVideo" => FloatVideo,
        "dusk" => Dusk,
        "siteStyles" => SiteStyles,
        "capture" => Capture,
        "siteCard" => SiteCard,
        "blockedPopups" => BlockedPopups,
        "liveFolders" => LiveFolders,
        "spaceRoutes" => SpaceRoutes,
        "updater" => Updater,
        "shareProcess" => ShareProcess,
        _ => false
    };

    public bool Set(string key, bool on)
    {
        switch (key)
        {
            case "extensions": Extensions = on; break;
            case "passwords": Passwords = on; break;
            case "floatVideo": FloatVideo = on; break;
            case "dusk": Dusk = on; break;
            case "siteStyles": SiteStyles = on; break;
            case "capture": Capture = on; break;
            case "siteCard": SiteCard = on; break;
            case "blockedPopups": BlockedPopups = on; break;
            case "liveFolders": LiveFolders = on; break;
            case "spaceRoutes": SpaceRoutes = on; break;
            case "updater": Updater = on; break;
            case "shareProcess": ShareProcess = on; break;
            default: return false;
        }
        return true;
    }
}
