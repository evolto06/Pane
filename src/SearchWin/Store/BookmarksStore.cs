using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchWin.Store;

/// <summary>
/// SPEC §3: a tree of { id, title, url?, children? } where a folder has no url (upstream Bookmarks.swift).
/// </summary>
public sealed class Bookmark
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string? Url { get; set; }
    public List<Bookmark>? Children { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    [JsonIgnore]
    public bool IsFolder => Url is null;

    /// <summary>What a list reads it as: its name, or for one without, its address.</summary>
    [JsonIgnore]
    public string Label => string.IsNullOrWhiteSpace(Title) ? (Url ?? "") : Title;

    public static Bookmark Site(string title, Uri url) =>
        new() { Title = title, Url = SearchWin.Omnibox.Address.Format(url) };

    public static Bookmark Folder(string title, IEnumerable<Bookmark>? children = null) =>
        new() { Title = title, Url = null, Children = children?.ToList() ?? [] };
}

/// <summary>
/// The bookmarks tree, kept in bookmarks.json and written atomically after each change.
/// </summary>
public sealed class BookmarksStore
{
    private readonly string _filePath;
    private List<Bookmark> _roots;

    public event Action? Changed;

    public BookmarksStore(string? rootFolder = null)
    {
        _filePath = StorePaths.FilePath(rootFolder ?? StorePaths.DefaultRootFolder(), "bookmarks.json");
        _roots = Load();
    }

    public IReadOnlyList<Bookmark> Roots => _roots;

    private List<Bookmark> Load()
    {
        if (!File.Exists(_filePath)) return [];
        try
        {
            var json = File.ReadAllText(_filePath);
            var list = JsonSerializer.Deserialize<List<Bookmark>>(json, StorePaths.JsonOptions) ?? [];
            Normalize(list, []);
            return list;
        }
        catch
        {
            StorePaths.Quarantine(_filePath);
            return [];
        }
    }

    /// <summary>A folder always has a children list; ids stay unique (a duplicate is given a new one).</summary>
    private static void Normalize(List<Bookmark> list, HashSet<Guid> seen)
    {
        foreach (var item in list)
        {
            if (item.Id == Guid.Empty || !seen.Add(item.Id))
            {
                item.Id = Guid.NewGuid();
                seen.Add(item.Id);
            }
            if (item.IsFolder)
            {
                item.Children ??= [];
                Normalize(item.Children, seen);
            }
            else
            {
                item.Children = null;
            }
        }
    }

    private void Save()
    {
        AtomicFile.WriteJson(_filePath, _roots);
        Changed?.Invoke();
    }

    // ---- reading ----

    public IEnumerable<Bookmark> Flatten() => Flatten(_roots);

    private static IEnumerable<Bookmark> Flatten(IEnumerable<Bookmark> items)
    {
        foreach (var item in items)
        {
            yield return item;
            if (item.Children is { } kids)
            {
                foreach (var child in Flatten(kids))
                    yield return child;
            }
        }
    }

    public IEnumerable<Bookmark> Sites() => Flatten().Where(b => !b.IsFolder);
    public IEnumerable<Bookmark> Folders() => Flatten().Where(b => b.IsFolder);

    public Bookmark? Find(Guid id) => Flatten().FirstOrDefault(b => b.Id == id);

    public Bookmark? FindByUrl(Uri url)
    {
        var key = HistoryStore.Identity(url);
        return Sites().FirstOrDefault(b =>
            Uri.TryCreate(b.Url, UriKind.Absolute, out var u) && HistoryStore.Identity(u) == key);
    }

    private (List<Bookmark> Siblings, Bookmark? Parent)? Locate(Guid id) => Locate(_roots, null, id);

    private static (List<Bookmark>, Bookmark?)? Locate(List<Bookmark> list, Bookmark? parent, Guid id)
    {
        foreach (var item in list)
        {
            if (item.Id == id) return (list, parent);
            if (item.Children is { } kids && Locate(kids, item, id) is { } found) return found;
        }
        return null;
    }

    /// <summary>The folder a bookmark is in (null at the top, or for one that isn't here).</summary>
    public Guid? ParentOf(Guid id) => Locate(id)?.Parent?.Id;

    /// <summary>Sites and folders whose name or address holds every word typed.</summary>
    public IReadOnlyList<Bookmark> Search(string query)
    {
        var words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.ToLowerInvariant()).ToArray();
        if (words.Length == 0) return Flatten().ToList();

        return Flatten().Where(b =>
        {
            var text = (b.Title + " " + (b.Url ?? "")).ToLowerInvariant();
            return words.All(w => text.Contains(w, StringComparison.Ordinal));
        }).ToList();
    }

    // ---- changing ----

    /// <summary>Adds a page (once: a page already here is returned as it is). A bad folder id means the top.</summary>
    public Bookmark Add(Uri url, string title, Guid? folder = null)
    {
        if (FindByUrl(url) is { } existing) return existing;

        var mark = Bookmark.Site(string.IsNullOrWhiteSpace(title) ? SearchWin.Omnibox.Address.Pretty(url) : title, url);
        ListFor(folder).Add(mark);
        Save();
        return mark;
    }

    public Bookmark AddFolder(string title, Guid? parent = null)
    {
        var folder = Bookmark.Folder(string.IsNullOrWhiteSpace(title) ? "Folder" : title.Trim());
        ListFor(parent).Add(folder);
        Save();
        return folder;
    }

    private List<Bookmark> ListFor(Guid? folder)
    {
        if (folder is { } id && Find(id) is { IsFolder: true } target)
            return target.Children ??= [];
        return _roots;
    }

    public bool Remove(Guid id)
    {
        if (Locate(id) is not { } where) return false;
        where.Siblings.RemoveAll(b => b.Id == id);
        Save();
        return true;
    }

    public bool Remove(Uri url)
    {
        var found = FindByUrl(url);
        return found is not null && Remove(found.Id);
    }

    public bool Rename(Guid id, string title)
    {
        var item = Find(id);
        if (item is null) return false;
        if (item.IsFolder && string.IsNullOrWhiteSpace(title)) return false; // a folder always has a name
        item.Title = title.Trim();
        Save();
        return true;
    }

    /// <summary>
    /// Moves a site or folder into <paramref name="folder"/> (null for the top) at <paramref name="index"/>
    /// (null for the end). A folder cannot go into itself or one of its own folders.
    /// </summary>
    public bool Move(Guid id, Guid? folder, int? index = null)
    {
        if (Locate(id) is not { } where) return false;
        var item = where.Siblings.First(b => b.Id == id);

        if (folder is { } target)
        {
            var destination = Find(target);
            if (destination is not { IsFolder: true }) return false;
            if (item.IsFolder && (item.Id == target || Flatten(item.Children ?? []).Any(b => b.Id == target)))
                return false;
        }

        var oldIndex = where.Siblings.IndexOf(item);
        where.Siblings.RemoveAt(oldIndex);
        var into = ListFor(folder);
        var at = index ?? into.Count;
        if (ReferenceEquals(into, where.Siblings) && index is { } wanted && wanted > oldIndex)
            at = wanted - 1; // the item left a place before the one asked for
        into.Insert(Math.Clamp(at, 0, into.Count), item);
        Save();
        return true;
    }
}
