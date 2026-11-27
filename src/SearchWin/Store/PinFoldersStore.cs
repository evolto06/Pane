using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchWin.Store;

/// <summary>
/// A folder among the pinned rows (upstream PinFolders.swift). Which folder a pin is in is the pin's own
/// (PinDef.folder in pins.json); the folders themselves, their names and whether they are folded are
/// kept here, by space, so pins.json stays what an older version can read.
/// </summary>
public sealed class PinFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>The folder that holds this one; nil at the top of the rows.</summary>
    public Guid? Parent { get; set; }

    public bool Collapsed { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>pin-folders.json: the folders of each space, keyed by the space's id.</summary>
public sealed class PinFoldersStore
{
    private readonly string _filePath;

    public PinFoldersStore(string? rootFolder = null)
    {
        _filePath = StorePaths.FilePath(rootFolder ?? StorePaths.DefaultRootFolder(), "pin-folders.json");
    }

    private Dictionary<string, List<PinFolder>> ReadAll()
    {
        if (!File.Exists(_filePath)) return [];
        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<Dictionary<string, List<PinFolder>>>(json, StorePaths.JsonOptions) ?? [];
        }
        catch
        {
            StorePaths.Quarantine(_filePath);
            return [];
        }
    }

    public List<PinFolder> Read(Guid space)
    {
        var all = ReadAll();
        return Sanitized(all.GetValueOrDefault(space.ToString()) ?? []);
    }

    public void Write(Guid space, IEnumerable<PinFolder> folders)
    {
        var all = ReadAll();
        var list = Sanitized(folders.ToList());
        if (list.Count > 0) all[space.ToString()] = list;
        else all.Remove(space.ToString());
        AtomicFile.WriteJson(_filePath, all);
    }

    public void Remove(Guid space)
    {
        var all = ReadAll();
        if (all.Remove(space.ToString()))
            AtomicFile.WriteJson(_filePath, all);
    }

    /// <summary>
    /// The folders as they can be trusted: no id twice, a parent that is gone or a folder that would hold
    /// itself puts the folder at the top, and folders go one level deep (a deeper one comes up a level).
    /// </summary>
    public static List<PinFolder> Sanitized(List<PinFolder> folders)
    {
        var seen = new HashSet<Guid>();
        var result = new List<PinFolder>();
        foreach (var f in folders)
        {
            if (f.Id == Guid.Empty || !seen.Add(f.Id)) continue;
            if (string.IsNullOrWhiteSpace(f.Name)) f.Name = "Folder";
            result.Add(f);
        }

        var byId = result.ToDictionary(f => f.Id);
        foreach (var f in result)
        {
            if (f.Parent is not { } parent) continue;
            if (parent == f.Id || !byId.TryGetValue(parent, out var holder) || holder.Parent is not null)
                f.Parent = null;
        }
        return result;
    }
}
