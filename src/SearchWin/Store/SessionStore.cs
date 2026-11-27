using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchWin.Store;

public sealed class SessionEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Pin { get; set; }
    public string? Name { get; set; }
    public string? Home { get; set; }

    [JsonPropertyName("groupID")]
    public Guid? GroupId { get; set; }

    [JsonPropertyName("pinID")]
    public Guid? PinId { get; set; }

    public DateTimeOffset? Touched { get; set; }
    public bool Muted { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class SessionGroup
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Collapsed { get; set; }

    /// <summary>Which space colour the group wears; nil for none.</summary>
    public int? Colour { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class SessionSplit
{
    public List<int> Tabs { get; set; } = [];
    public string Axis { get; set; } = "horizontal";
    public List<double> Sizes { get; set; } = [];
    public int? Focused { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class SessionShape
{
    public List<SessionEntry> Tabs { get; set; } = [];
    public int Active { get; set; }
    public List<SessionGroup>? Groups { get; set; }
    public List<SessionSplit> Splits { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>
/// Reads and atomically writes session.json (and session-&lt;spaceId&gt;.json),
/// quarantining corrupt files as session.unreadable-&lt;stamp&gt;.json.
/// </summary>
public sealed class SessionStore
{
    public static readonly Guid FirstSpaceId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private readonly string _rootFolder;

    public SessionStore(string? rootFolder = null)
    {
        _rootFolder = rootFolder ?? StorePaths.DefaultRootFolder();
    }

    public string GetSessionFilePath(Guid? spaceId = null)
    {
        var id = spaceId ?? FirstSpaceId;
        var name = id == FirstSpaceId ? "session.json" : $"session-{id}.json";
        return StorePaths.FilePath(_rootFolder, name);
    }

    public SessionShape Read(Guid? spaceId = null) => Read(spaceId, out _);

    public SessionShape Read(Guid? spaceId, out bool wasCorrupt)
    {
        wasCorrupt = false;
        var file = GetSessionFilePath(spaceId);
        if (!File.Exists(file))
            return new SessionShape();

        try
        {
            var bytes = File.ReadAllBytes(file);
            var shape = JsonSerializer.Deserialize<SessionShape>(bytes, StorePaths.JsonOptions);
            if (shape is null || shape.Tabs is null)
            {
                wasCorrupt = true;
                StorePaths.Quarantine(file);
                return new SessionShape();
            }
            return shape;
        }
        catch
        {
            wasCorrupt = true;
            StorePaths.Quarantine(file);
            return new SessionShape();
        }
    }

    public void Write(SessionShape shape, Guid? spaceId = null)
    {
        var file = GetSessionFilePath(spaceId);
        AtomicFile.WriteJson(file, shape);
    }

    /// <summary>Removes a space's session file (and any unreadable copies of it kept aside).</summary>
    public void Delete(Guid spaceId)
    {
        var file = GetSessionFilePath(spaceId);
        try { if (File.Exists(file)) File.Delete(file); } catch { }
    }
}
