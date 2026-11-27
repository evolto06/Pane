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
    public bool EngineSuggests { get; set; } = false;
    public List<KeywordEntry> Keywords { get; set; } = [];
    public WindowBounds? Window { get; set; }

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
