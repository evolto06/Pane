using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SearchWin.Design;

namespace SearchWin.Store;

/// <summary>
/// SPEC §3 Space = { id, name, colour:int, icon?, sharesSignIns?, downloads?, profile? }.
/// Unknown fields from a newer version are kept in <see cref="ExtensionData"/>.
/// </summary>
public sealed class Space
{
    public static readonly Guid FirstId = SessionStore.FirstSpaceId;
    public const string FirstName = "Personal";

    public Guid Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Which of the six space colours its icon wears; 0 is none.</summary>
    public int Colour { get; set; }

    public string? Icon { get; set; }

    /// <summary>
    /// Signed in wherever the first space is (the same cookies), only the tabs its own. Chosen when the
    /// space is made; nil, for a space from before the choice, is a profile of its own.
    /// </summary>
    public bool? SharesSignIns { get; set; }

    /// <summary>Where this space's downloads go; nil for the Downloads folder.</summary>
    public string? Downloads { get; set; }

    /// <summary>The profile it belongs to, for a later phase; nil for Personal.</summary>
    public Guid? Profile { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    [JsonIgnore]
    public bool IsFirst => Id == FirstId;

    public static Space Personal() => new() { Id = FirstId, Name = FirstName, Colour = 0 };
}

/// <summary>
/// Reads and atomically writes spaces.json. The first space always exists: with id …0001, named
/// "Personal", first in the list.
/// </summary>
public sealed class SpacesStore
{
    public const int MostNameLength = 40;
    private readonly string _filePath;

    public SpacesStore(string? rootFolder = null)
    {
        _filePath = StorePaths.FilePath(rootFolder ?? StorePaths.DefaultRootFolder(), "spaces.json");
    }

    public string FilePath => _filePath;

    public List<Space> Read()
    {
        var list = new List<Space>();
        if (File.Exists(_filePath))
        {
            try
            {
                var json = File.ReadAllText(_filePath);
                list = JsonSerializer.Deserialize<List<Space>>(json, StorePaths.JsonOptions) ?? [];
            }
            catch
            {
                StorePaths.Quarantine(_filePath);
                list = [];
            }
        }
        return Sanitized(list);
    }

    public void Write(IEnumerable<Space> spaces) => AtomicFile.WriteJson(_filePath, Sanitized(spaces.ToList()));

    /// <summary>Personal present and first, no id twice, every colour in range, every name usable.</summary>
    public static List<Space> Sanitized(List<Space> spaces)
    {
        var seen = new HashSet<Guid>();
        var result = new List<Space>();
        foreach (var space in spaces)
        {
            if (space.Id == Guid.Empty || !seen.Add(space.Id)) continue;
            space.Colour = Palette.ClampSpaceColour(space.Colour);
            if (string.IsNullOrWhiteSpace(space.Name))
                space.Name = space.IsFirst ? Space.FirstName : "Space";
            result.Add(space);
        }

        var first = result.FirstOrDefault(s => s.IsFirst);
        if (first is null)
        {
            result.Insert(0, Space.Personal());
        }
        else if (result[0] != first)
        {
            result.Remove(first);
            result.Insert(0, first);
        }
        return result;
    }

    public static string CleanName(string? name, string fallback)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length > MostNameLength) clean = clean[..MostNameLength].TrimEnd();
        return clean.Length == 0 ? fallback : clean;
    }
}
