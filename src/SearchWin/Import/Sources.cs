using System.IO;
using System.Text.Json;

namespace SearchWin.Import;

/// <summary>A bookmark or a folder read from another browser.</summary>
public sealed record ImportedMark(string Title, Uri? Url, List<ImportedMark>? Children)
{
    public bool IsFolder => Url is null;
}

public sealed record ImportedVisit(Uri Url, string Title, DateTimeOffset Last, int Count);

/// <summary>Where other browsers keep things on Windows, and how to read them (upstream Import*.swift).</summary>
public static class ImportSources
{
    public const int MostItems = 100_000;

    public static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string ChromeRoot => Path.Combine(LocalAppData, "Google", "Chrome", "User Data");
    public static string EdgeRoot => Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data");
    public static string FirefoxRoot => Path.Combine(RoamingAppData, "Mozilla", "Firefox", "Profiles");

    /// <summary>Arc for Windows keeps its sidebar in its package's local cache; the first one found.</summary>
    public static string? ArcSidebarFile()
    {
        try
        {
            var packages = Path.Combine(LocalAppData, "Packages");
            if (!Directory.Exists(packages)) return null;
            foreach (var dir in Directory.EnumerateDirectories(packages, "TheBrowserCompany.Arc_*"))
            {
                var file = Path.Combine(dir, "LocalCache", "Local", "Arc", "StorableSidebar.json");
                if (File.Exists(file)) return file;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>The profile folders of a Chromium "User Data" folder: Default and Profile N.</summary>
    public static IReadOnlyList<string> ChromiumProfiles(string userData)
    {
        try
        {
            if (!Directory.Exists(userData)) return [];
            return Directory.EnumerateDirectories(userData)
                .Where(d =>
                {
                    var name = Path.GetFileName(d);
                    return name == "Default" || (name.StartsWith("Profile ", StringComparison.Ordinal) && name[8..].All(char.IsAsciiDigit));
                })
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    public static Uri? WebAddress(string? text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0)
            return null;
        // A password in the address is left behind.
        return u.UserInfo.Length == 0 ? u : new UriBuilder(u) { UserName = "", Password = "" }.Uri;
    }

    // ---- Chromium (Chrome, Edge) ----

    /// <summary>The bookmarks bar, the other bookmarks and the mobile ones, folders kept as folders.</summary>
    public static List<ImportedMark> ChromiumBookmarks(string profileFolder)
    {
        var file = Path.Combine(profileFolder, "Bookmarks");
        var result = new List<ImportedMark>();
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 64 << 20) return result;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("roots", out var roots)) return result;
            foreach (var (key, title) in new[] { ("bookmark_bar", "Bookmarks bar"), ("other", "Other bookmarks"), ("synced", "Mobile bookmarks") })
            {
                if (!roots.TryGetProperty(key, out var root)) continue;
                var kids = ChromiumChildren(root, 0, new Counter());
                if (kids.Count > 0) result.Add(new ImportedMark(title, null, kids));
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return result;
    }

    private sealed class Counter { public int N; }

    private static List<ImportedMark> ChromiumChildren(JsonElement node, int depth, Counter count)
    {
        var list = new List<ImportedMark>();
        if (depth > 64 || !node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array) return list;
        foreach (var child in children.EnumerateArray())
        {
            if (count.N >= MostItems) break;
            var type = child.TryGetProperty("type", out var t) ? t.GetString() : null;
            var name = child.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (type == "folder")
            {
                var inside = ChromiumChildren(child, depth + 1, count);
                if (inside.Count > 0) list.Add(new ImportedMark(name, null, inside));
            }
            else if (type == "url" && WebAddress(child.TryGetProperty("url", out var u) ? u.GetString() : null) is { } url)
            {
                count.N++;
                list.Add(new ImportedMark(name, url, null));
            }
        }
        return list;
    }

    /// <summary>Chromium's History: urls(url, title, visit_count, last_visit_time in microseconds since 1601).</summary>
    public static List<ImportedVisit> ChromiumHistory(string profileFolder)
    {
        var visits = new List<ImportedVisit>();
        using var db = SqliteReader.OpenCopy(Path.Combine(profileFolder, "History"));
        if (db is null) return visits;
        foreach (var row in db.Query($"SELECT url, title, visit_count, last_visit_time FROM urls ORDER BY last_visit_time DESC LIMIT {MostItems}"))
        {
            if (WebAddress(row[0] as string) is not { } url) continue;
            var micros = row[3] is long m ? m : 0;
            var last = micros > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(micros / 1000 - 11644473600000L) : DateTimeOffset.UnixEpoch;
            visits.Add(new ImportedVisit(url, row[1] as string ?? "", last, row[2] is long c ? (int)Math.Clamp(c, 1, 1_000_000) : 1));
        }
        return visits;
    }

    // ---- Firefox ----

    public static IReadOnlyList<string> FirefoxProfiles(string profiles)
    {
        try
        {
            return Directory.Exists(profiles)
                ? Directory.EnumerateDirectories(profiles).Where(d => File.Exists(Path.Combine(d, "places.sqlite"))).ToList()
                : [];
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    /// <summary>Firefox's places.sqlite: moz_bookmarks (type 1 a bookmark, 2 a folder) joined to moz_places.</summary>
    public static List<ImportedMark> FirefoxBookmarks(string profileFolder)
    {
        var result = new List<ImportedMark>();
        using var db = SqliteReader.OpenCopy(Path.Combine(profileFolder, "places.sqlite"));
        if (db is null) return result;

        var rows = db.Query(
            "SELECT b.id, b.type, b.parent, b.title, p.url FROM moz_bookmarks b LEFT JOIN moz_places p ON p.id = b.fk ORDER BY b.parent, b.position")
            .Select(r => (Id: (long)(r[0] ?? 0L), Type: (long)(r[1] ?? 0L), Parent: (long)(r[2] ?? 0L), Title: r[3] as string ?? "", Url: r[4] as string))
            .ToList();
        var byParent = rows.ToLookup(r => r.Parent);

        List<ImportedMark> Build(long parent, int depth)
        {
            var list = new List<ImportedMark>();
            if (depth > 64) return list;
            foreach (var r in byParent[parent])
            {
                if (r.Type == 2)
                {
                    var inside = Build(r.Id, depth + 1);
                    if (inside.Count > 0) list.Add(new ImportedMark(r.Title, null, inside));
                }
                else if (r.Type == 1 && WebAddress(r.Url) is { } url)
                {
                    list.Add(new ImportedMark(r.Title, url, null));
                }
            }
            return list;
        }

        // The top of the tree is id 1; its children are the menu, the toolbar, "other" and mobile.
        foreach (var root in byParent[1])
        {
            var inside = Build(root.Id, 0);
            var title = root.Title switch
            {
                "toolbar" => "Bookmarks toolbar",
                "menu" => "Bookmarks menu",
                "unfiled" => "Other bookmarks",
                "mobile" => "Mobile bookmarks",
                var other => other
            };
            if (inside.Count > 0) result.Add(new ImportedMark(title, null, inside));
        }
        return result;
    }

    // ---- open tabs of Chromium (best effort) ----

    /// <summary>
    /// The pages that were open the last time a Chromium browser closed: the newest "Session_" file of the
    /// profile's Sessions folder (SNSS), taking the last navigation of each tab. A session file in a shape this
    /// does not recognise gives nothing.
    /// </summary>
    public static List<Uri> ChromiumOpenTabs(string profileFolder)
    {
        try
        {
            var sessions = Path.Combine(profileFolder, "Sessions");
            if (!Directory.Exists(sessions)) return [];
            var newest = Directory.EnumerateFiles(sessions, "Session_*")
                .Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest is null || newest.Length > 64 << 20) return [];
            using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return Snss.Tabs(memory.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>Chromium's session files (SNSS): a header, then commands of a size, an id and a payload.</summary>
public static class Snss
{
    private const byte UpdateTabNavigation = 6;
    private const byte TabClosed = 16;

    public static List<Uri> Tabs(byte[] data)
    {
        var last = new Dictionary<int, Uri>();
        var order = new List<int>();
        if (data.Length < 8 || data[0] != 'S' || data[1] != 'N' || data[2] != 'S' || data[3] != 'S') return [];

        var i = 8;
        while (i + 3 <= data.Length)
        {
            int size = data[i] | (data[i + 1] << 8);
            if (size < 1 || i + 2 + size > data.Length) break;
            var id = data[i + 2];
            var payload = data.AsSpan(i + 3, size - 1);
            i += 2 + size;

            if (id == UpdateTabNavigation && payload.Length >= 16)
            {
                // A pickle: its own length, then the tab id, the index, and the url as a length and bytes.
                var tab = BitConverter.ToInt32(payload[4..8]);
                var urlLength = BitConverter.ToInt32(payload[12..16]);
                if (urlLength > 0 && 16 + urlLength <= payload.Length &&
                    ImportSources.WebAddress(System.Text.Encoding.UTF8.GetString(payload.Slice(16, urlLength))) is { } url)
                {
                    if (!last.ContainsKey(tab)) order.Add(tab);
                    last[tab] = url;
                }
            }
            else if (id == TabClosed && payload.Length >= 4)
            {
                var tab = BitConverter.ToInt32(payload[..4]);
                last.Remove(tab);
                order.Remove(tab);
            }
        }
        return order.Where(last.ContainsKey).Select(t => last[t]).ToList();
    }
}
