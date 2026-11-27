using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchWin.Store;

/// <summary>
/// SPEC §3 PinDef shape: { id, letter, home, title, name?, listed?, folder?, pair?, titled? }.
/// Unknown fields from newer versions are preserved via <see cref="ExtensionData"/>.
/// </summary>
public sealed class PinDef : IEquatable<PinDef>
{
    public Guid Id { get; set; }
    public string Letter { get; set; } = "";
    public string Home { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Name { get; set; }
    public bool? Listed { get; set; }
    public Guid? Folder { get; set; }
    public Guid? Pair { get; set; }
    public bool? Titled { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public bool Equals(PinDef? other)
    {
        if (other is null) return false;
        return Id == other.Id
            && Letter == other.Letter
            && Home == other.Home
            && Title == other.Title
            && Name == other.Name
            && Listed == other.Listed
            && Folder == other.Folder
            && Pair == other.Pair
            && Titled == other.Titled;
    }

    public override bool Equals(object? obj) => Equals(obj as PinDef);
    public override int GetHashCode() => Id.GetHashCode();
}

/// <summary>
/// Reads and atomically writes pins.json, preserving unknown fields on PinDef
/// and unknown top-level keys (such as shared:&lt;profileId&gt;).
/// </summary>
public sealed class PinsStore
{
    public const string SharedKey = "shared";
    private readonly string _filePath;

    public PinsStore(string? rootFolder = null)
    {
        var root = rootFolder ?? StorePaths.DefaultRootFolder();
        _filePath = StorePaths.FilePath(root, "pins.json");
    }

    public sealed class PinsData
    {
        public Dictionary<Guid, List<PinDef>> BySpace { get; } = [];
        public List<PinDef> Shared { get; set; } = [];
        public Dictionary<string, JsonElement> UnknownTopLevel { get; } = [];
    }

    public PinsData Read()
    {
        var result = new PinsData();
        if (!File.Exists(_filePath))
            return result;

        try
        {
            var json = File.ReadAllText(_filePath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return result;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name == SharedKey)
                {
                    result.Shared = prop.Value.Deserialize<List<PinDef>>(StorePaths.JsonOptions) ?? [];
                }
                else if (Guid.TryParse(prop.Name, out var spaceId))
                {
                    result.BySpace[spaceId] = prop.Value.Deserialize<List<PinDef>>(StorePaths.JsonOptions) ?? [];
                }
                else
                {
                    result.UnknownTopLevel[prop.Name] = prop.Value.Clone();
                }
            }
        }
        catch
        {
            StorePaths.Quarantine(_filePath);
        }

        return result;
    }

    public void Write(PinsData data)
    {
        var raw = new Dictionary<string, object?>();
        foreach (var (space, defs) in data.BySpace)
        {
            raw[space.ToString()] = defs;
        }
        if (data.Shared.Count > 0)
        {
            raw[SharedKey] = data.Shared;
        }
        foreach (var (key, element) in data.UnknownTopLevel)
        {
            raw[key] = element;
        }

        AtomicFile.WriteJson(_filePath, raw);
    }
}
