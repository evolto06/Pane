using SearchWin.Store;

namespace SearchWin.Import;

/// <summary>What one import added. Importing again adds nothing, so every count is of what was new.</summary>
public sealed record ImportSummary(int Bookmarks = 0, int History = 0, int Tabs = 0, int Spaces = 0, int Pins = 0, string? Problem = null)
{
    public static ImportSummary operator +(ImportSummary a, ImportSummary b) => new(
        a.Bookmarks + b.Bookmarks, a.History + b.History, a.Tabs + b.Tabs, a.Spaces + b.Spaces, a.Pins + b.Pins, a.Problem ?? b.Problem);

    public bool IsEmpty => Bookmarks + History + Tabs + Spaces + Pins == 0;

    public string Describe()
    {
        if (Problem is not null) return Problem;
        if (IsEmpty) return "Nothing new to bring over.";
        var parts = new List<string>();
        void Add(int n, string one, string many) { if (n > 0) parts.Add($"{n} {(n == 1 ? one : many)}"); }
        Add(Bookmarks, "bookmark", "bookmarks");
        Add(History, "history entry", "history entries");
        Add(Tabs, "open tab", "open tabs");
        Add(Spaces, "space", "spaces");
        Add(Pins, "pin", "pins");
        return "Brought over " + string.Join(", ", parts) + ".";
    }
}

/// <summary>
/// Putting what other browsers kept into this one's stores. Everything is merged by what it is, not by when
/// it came: a bookmark is a page, a folder is a name within its parent, a history entry is an address, an
/// open tab is an address. Running the same import twice therefore changes nothing the second time.
/// </summary>
public sealed class ImportService
{
    private readonly BookmarksStore _bookmarks;
    private readonly HistoryStore _history;

    public ImportService(BookmarksStore bookmarks, HistoryStore history)
    {
        _bookmarks = bookmarks;
        _history = history;
    }

    /// <summary>Bookmarks go under a folder named after where they came from, folders kept as folders.</summary>
    public int AddBookmarks(string sourceName, IEnumerable<ImportedMark> marks)
    {
        var list = marks.ToList();
        if (list.Count == 0) return 0;
        var top = FolderNamed(null, "Imported from " + sourceName);
        return Merge(top.Id, list);
    }

    private int Merge(Guid parent, IEnumerable<ImportedMark> marks)
    {
        var added = 0;
        foreach (var mark in marks)
        {
            if (mark.IsFolder)
            {
                var folder = FolderNamed(parent, mark.Title);
                added += Merge(folder.Id, mark.Children ?? []);
            }
            else if (mark.Url is { } url && _bookmarks.FindByUrl(url) is null)
            {
                _bookmarks.Add(url, mark.Title, parent);
                added++;
            }
        }
        return added;
    }

    private Bookmark FolderNamed(Guid? parent, string title)
    {
        var siblings = parent is { } id ? _bookmarks.Find(id)?.Children ?? [] : _bookmarks.Roots.ToList();
        return siblings.FirstOrDefault(b => b.IsFolder && string.Equals(b.Title, title, StringComparison.Ordinal))
               ?? _bookmarks.AddFolder(title, parent);
    }

    public int AddHistory(IEnumerable<ImportedVisit> visits)
    {
        var added = 0;
        foreach (var v in visits)
            if (_history.ImportVisit(v.Url, v.Title, v.Last, v.Count, persist: false)) added++;
        if (added > 0) _history.Save();
        return added;
    }
}
