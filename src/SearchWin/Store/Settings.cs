using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SearchWin.Design;
using SearchWin.Omnibox;

namespace SearchWin.Store;

public sealed class WindowBounds
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 820;
    public bool IsMaximized { get; set; }
}

public sealed class ShieldSettings
{
    /// <summary>Hosts (without www) the blocker is off for.</summary>
    public List<string> Paused { get; set; } = [];
}

/// <summary>
/// Phase 3's features, every one off until it is turned on in Settings, as upstream ships them. With all
/// of them off the app is the Phase 2 app.
/// </summary>
public sealed class OrganizingSettings
{
    public bool Spaces { get; set; }
    public bool TabGroups { get; set; }
    public bool PinFolders { get; set; }
    public bool SplitView { get; set; }
    public bool Bookmarks { get; set; }
    public bool BookmarksBar { get; set; }
    public bool HistoryPage { get; set; }
    public bool Downloads { get; set; }
    public bool Peek { get; set; }
    public bool PrivateTabs { get; set; }

    /// <summary>Whether any of them is on (nothing changes in the Phase 2 app while this is false).</summary>
    [JsonIgnore]
    public bool AnyOn => Spaces || TabGroups || PinFolders || SplitView || Bookmarks || BookmarksBar
                         || HistoryPage || Downloads || Peek || PrivateTabs;
}

public sealed class AppSettings
{
    public bool Sidebar { get; set; } = true;
    public double ColumnWidth { get; set; } = Metrics.ColumnDefaultWidth;
    public bool SidebarFolded { get; set; } = false;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppearanceMode Appearance { get; set; } = AppearanceMode.System;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SearchEngine Engine { get; set; } = SearchEngine.Google;

    public string CustomEngine { get; set; } = "";
    public bool Shielded { get; set; } = true;
    public ShieldSettings Shield { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public Tabs.SleepPace TabSleep { get; set; } = Tabs.SleepPace.Normal;

    /// <summary>Reading mode's look: System follows the window.</summary>
    public string ReaderLook { get; set; } = "system";
    public bool EngineSuggests { get; set; } = false;
    public List<KeywordEntry> Keywords { get; set; } = [];
    public WindowBounds? Window { get; set; }
    public OrganizingSettings Organizing { get; set; } = new();
    public ExtrasSettings Extras { get; set; } = new();

    /// <summary>The space that was in front when the app last closed (only read while Spaces is on).</summary>
    public Guid? ActiveSpace { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class SettingsStore
{
    private readonly string _filePath;
    public AppSettings Current { get; private set; }

    public SettingsStore(string? rootFolder = null)
    {
        var root = rootFolder ?? StorePaths.DefaultRootFolder();
        _filePath = StorePaths.FilePath(root, "settings.json");
        Current = Load();
    }

    private AppSettings Load()
    {
        if (!File.Exists(_filePath))
            return new AppSettings();

        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<AppSettings>(json, StorePaths.JsonOptions) ?? new AppSettings();
        }
        catch
        {
            StorePaths.Quarantine(_filePath);
            return new AppSettings();
        }
    }

    public void Save()
    {
        Current.ColumnWidth = Math.Clamp(Current.ColumnWidth, Metrics.ColumnMinWidth, Metrics.ColumnMaxWidth);
        AtomicFile.WriteJson(_filePath, Current);
    }
}
