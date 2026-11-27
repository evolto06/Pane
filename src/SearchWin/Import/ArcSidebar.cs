using System.IO;
using System.Text.Json;

namespace SearchWin.Import;

/// <summary>A pinned page of an Arc space.</summary>
public sealed record ArcItem(string Title, Uri Url);

/// <summary>A folder or a page, in Arc's order.</summary>
public sealed record ArcNode(ArcItem? Item, string? Folder, IReadOnlyList<ArcNode>? Children);

public sealed record ArcSpace(string Name, string Profile, IReadOnlyList<ArcNode> Pinned);

public sealed record ArcSidebarData(IReadOnlyList<ArcItem> Favorites, IReadOnlyList<ArcSpace> Spaces);

/// <summary>
/// Arc's sidebar, read (upstream ImportArc.swift): its spaces and what is pinned in each, and the favorites
/// above them, from StorableSidebar.json. The file keeps everything in flat lists of an id followed by its
/// object, joined by parentID and childrenIds. A folder is taken once and no deeper than 64, only http and
/// https addresses come, a password in one is dropped, and a file larger than any real sidebar isn't read.
/// </summary>
public static class ArcSidebar
{
    public const long MostBytes = 32 << 20;

    public static ArcSidebarData? Read(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MostBytes) return null;
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static ArcSidebarData? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("sidebar", out var sidebar) ||
                !sidebar.TryGetProperty("containers", out var containers) || containers.ValueKind != JsonValueKind.Array)
                return null;
            JsonElement? main = null;
            foreach (var c in containers.EnumerateArray())
                if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("spaces", out _)) { main = c; break; }
            if (main is not { } m) return null;

            var items = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (m.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.GetString() is { } key)
                        items[key] = item.Clone();

            var taken = new HashSet<string>(StringComparer.Ordinal);
            var total = 0;

            List<ArcNode> Nodes(string parent, int depth)
            {
                var result = new List<ArcNode>();
                if (depth >= 64 || !items.TryGetValue(parent, out var p) ||
                    !p.TryGetProperty("childrenIds", out var kids) || kids.ValueKind != JsonValueKind.Array) return result;
                foreach (var kid in kids.EnumerateArray())
                {
                    if (kid.ValueKind != JsonValueKind.String || total >= 5000) continue;
                    var childId = kid.GetString()!;
                    if (!taken.Add(childId) || !items.TryGetValue(childId, out var item) ||
                        !item.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) continue;
                    if (data.TryGetProperty("tab", out var tab) && tab.ValueKind == JsonValueKind.Object)
                    {
                        if (ImportSources.WebAddress(Str(tab, "savedURL")) is not { } url) continue;
                        total++;
                        var title = Named(Str(item, "title")) ?? Named(Str(tab, "savedTitle")) ?? url.Host;
                        result.Add(new ArcNode(new ArcItem(title, url), null, null));
                    }
                    else if (data.TryGetProperty("list", out _))
                    {
                        var inside = Nodes(childId, depth + 1);
                        if (inside.Count > 0) result.Add(new ArcNode(null, Named(Str(item, "title")) ?? "Folder", inside));
                    }
                }
                return result;
            }

            var spaces = new List<ArcSpace>();
            if (m.TryGetProperty("spaces", out var spaceList) && spaceList.ValueKind == JsonValueKind.Array)
            {
                foreach (var space in spaceList.EnumerateArray())
                {
                    if (space.ValueKind != JsonValueKind.Object) continue;
                    var pinned = ContainerAfter("pinned", space, "newContainerIDs") ?? ContainerAfter("pinned", space, "containerIDs");
                    spaces.Add(new ArcSpace(Named(Str(space, "title")) ?? "Space", ProfileName(space), pinned is null ? [] : Nodes(pinned, 0)));
                }
            }

            var favorites = new List<ArcItem>();
            if (m.TryGetProperty("topAppsContainerIDs", out var tops) && tops.ValueKind == JsonValueKind.Array)
            {
                var all = tops.EnumerateArray().ToList();
                for (var i = 0; i < all.Count; i++)
                {
                    if (all[i].ValueKind == JsonValueKind.String || i + 1 >= all.Count || all[i + 1].ValueKind != JsonValueKind.String) continue;
                    foreach (var node in Nodes(all[i + 1].GetString()!, 0))
                        if (node.Item is { } it) favorites.Add(it);
                }
            }
            return new ArcSidebarData(favorites, spaces);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Named(string? text)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        return t.Length > 300 ? t[..300] : t;
    }

    private static string? ContainerAfter(string label, JsonElement space, string listName)
    {
        if (!space.TryGetProperty(listName, out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var all = list.EnumerateArray().ToList();
        for (var i = 0; i + 1 < all.Count; i++)
        {
            var matches = all[i].ValueKind == JsonValueKind.String ? all[i].GetString() == label
                : all[i].ValueKind == JsonValueKind.Object && all[i].TryGetProperty(label, out _);
            if (matches && all[i + 1].ValueKind == JsonValueKind.String) return all[i + 1].GetString();
        }
        return null;
    }

    private static string ProfileName(JsonElement space)
    {
        if (space.TryGetProperty("profile", out var p) && p.ValueKind == JsonValueKind.Object &&
            p.TryGetProperty("custom", out var custom) && custom.ValueKind == JsonValueKind.Object)
        {
            var inner = custom.TryGetProperty("_0", out var zero) && zero.ValueKind == JsonValueKind.Object ? zero : custom;
            if (Str(inner, "directoryBasename") is { Length: > 0 } name) return name;
        }
        return "Default";
    }
}
