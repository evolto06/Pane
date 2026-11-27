using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SearchWin.Store;

namespace SearchWin.Extensions;

/// <summary>One extension the app has been told about: from the Web Store, or an unpacked folder for development.</summary>
public sealed class InstalledExtension
{
    /// <summary>The Chrome id (store extensions) or an id made from the folder's path (unpacked ones).</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";

    /// <summary>The folder WebView2 loads it from.</summary>
    public string Folder { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>The id the WebView2 profile gave it when it was last loaded (used to find it again; may change).</summary>
    public string? RuntimeId { get; set; }

    /// <summary>Pinned next to the puzzle button.</summary>
    public bool Pinned { get; set; }

    /// <summary>Loaded from a folder of the person's own, with a Reload button, and never deleted by the app.</summary>
    public bool Unpacked { get; set; }

    /// <summary>The page its toolbar button opens (relative to the extension), from its manifest.</summary>
    public string? Popup { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>extensions.json: the extensions list, written atomically.</summary>
public sealed class ExtensionsStore
{
    private readonly string _filePath;
    private readonly List<InstalledExtension> _items;

    public event Action? Changed;

    public ExtensionsStore(string? rootFolder = null)
    {
        RootFolder = rootFolder ?? StorePaths.DefaultRootFolder();
        _filePath = StorePaths.FilePath(RootFolder, "extensions.json");
        _items = Load();
    }

    public string RootFolder { get; }

    /// <summary>Where store extensions are unpacked.</summary>
    public string FolderFor(string id) => Path.Combine(RootFolder, "Extensions", id);

    public IReadOnlyList<InstalledExtension> Items => _items;

    public InstalledExtension? Find(string id) => _items.FirstOrDefault(e => e.Id == id);

    /// <summary>Adds or replaces (the same id is one extension).</summary>
    public void Put(InstalledExtension extension)
    {
        var at = _items.FindIndex(e => e.Id == extension.Id);
        if (at >= 0)
        {
            extension.Pinned = _items[at].Pinned;
            _items[at] = extension;
        }
        else
        {
            _items.Add(extension);
        }
        Save();
    }

    public bool Remove(string id)
    {
        var removed = _items.RemoveAll(e => e.Id == id) > 0;
        if (removed) Save();
        return removed;
    }

    public bool SetEnabled(string id, bool enabled)
    {
        if (Find(id) is not { } e) return false;
        e.Enabled = enabled;
        Save();
        return true;
    }

    public bool SetPinned(string id, bool pinned)
    {
        if (Find(id) is not { } e) return false;
        e.Pinned = pinned;
        Save();
        return true;
    }

    private List<InstalledExtension> Load()
    {
        if (!File.Exists(_filePath)) return [];
        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<List<InstalledExtension>>(json, StorePaths.JsonOptions) ?? [];
        }
        catch
        {
            StorePaths.Quarantine(_filePath);
            return [];
        }
    }

    /// <summary>Writes the list after an extension in it was changed in place.</summary>
    public void Update() => Save();

    private void Save()
    {
        AtomicFile.WriteJson(_filePath, _items);
        Changed?.Invoke();
    }
}
