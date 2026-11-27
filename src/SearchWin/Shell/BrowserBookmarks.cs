using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using SearchWin.Omnibox;
using SearchWin.Store;

namespace SearchWin.Shell;

/// <summary>
/// Bookmarks: Ctrl+Shift+B bookmarks the page and shows a small confirmation; the panel is the
/// search://bookmarks page; the bar is optional (upstream Bookmarks.swift, BookmarksBar.swift).
/// Off until turned on in Settings.
/// </summary>
public sealed partial class Browser
{
    private readonly BookmarksStore _bookmarksStore;

    public BookmarksStore Bookmarks => _bookmarksStore;

    public bool BookmarksEnabled => Settings.Organizing.Bookmarks;
    public bool BookmarksBarShown => Settings.Organizing.Bookmarks && Settings.Organizing.BookmarksBar;

    public static readonly Uri BookmarksUrl = new InternalPage(InternalPageKind.Bookmarks).Url;

    /// <summary>The bookmark the small confirmation is about (null when it is not showing).</summary>
    [ObservableProperty]
    private Bookmark? _bookmarkConfirmation;

    public bool IsActiveBookmarked =>
        BookmarksEnabled && (ActiveTab?.Url ?? ActiveTab?.PendingUrl) is { } url && _bookmarksStore.FindByUrl(url) is not null;

    /// <summary>
    /// Ctrl+Shift+B: bookmarks the front page (a page already bookmarked is not added twice) and shows the
    /// confirmation, where the folder can be picked or the bookmark removed.
    /// </summary>
    public Bookmark? BookmarkActive() => ActiveTab is { } tab ? BookmarkTab(tab) : null;

    /// <summary>Bookmarks a tab's page and shows the confirmation.</summary>
    public Bookmark? BookmarkTab(SearchWin.Tabs.Tab tab)
    {
        if (!BookmarksEnabled) return null;
        var url = tab.Url ?? tab.PendingUrl;
        if (url is null || url.Scheme is not ("http" or "https")) return null;

        var mark = _bookmarksStore.Add(url, tab.Title);
        BookmarkConfirmation = mark;
        OnPropertyChanged(nameof(IsActiveBookmarked));
        return mark;
    }

    public void DismissBookmarkConfirmation() => BookmarkConfirmation = null;

    /// <summary>The confirmation's "Remove": the bookmark goes and the confirmation with it.</summary>
    public bool RemoveBookmark(Bookmark mark)
    {
        var removed = _bookmarksStore.Remove(mark.Id);
        if (ReferenceEquals(BookmarkConfirmation, mark) || BookmarkConfirmation?.Id == mark.Id)
            BookmarkConfirmation = null;
        OnPropertyChanged(nameof(IsActiveBookmarked));
        return removed;
    }

    /// <summary>The confirmation's folder choice.</summary>
    public bool MoveBookmark(Bookmark mark, Guid? folder) => _bookmarksStore.Move(mark.Id, folder);

    public Bookmark? NewBookmarkFolder(string name, Guid? parent = null) =>
        BookmarksEnabled ? _bookmarksStore.AddFolder(name, parent) : null;

    /// <summary>Opens the bookmarks panel (search://bookmarks) in a tab, or switches to it.</summary>
    public void OpenBookmarks()
    {
        if (!BookmarksEnabled) return;
        OpenInternalTab(BookmarksUrl, "Bookmarks");
    }

    /// <summary>Shows or hides the optional bookmarks bar.</summary>
    public void ToggleBookmarksBar()
    {
        if (!BookmarksEnabled) return;
        SetOrganizing("bookmarksBar", !Settings.Organizing.BookmarksBar);
    }

    /// <summary>Bookmarks that match what was typed, for the field's suggestions (never touches the network).</summary>
    private List<Suggestion> GetBookmarkSuggestions(string query, int limit)
    {
        if (!BookmarksEnabled) return [];
        var words = query.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];

        var found = new List<(Bookmark Mark, Uri Url, int Score)>();
        foreach (var mark in _bookmarksStore.Sites())
        {
            if (!Uri.TryCreate(mark.Url, UriKind.Absolute, out var url)) continue;
            var title = mark.Title.ToLowerInvariant();
            var address = HistoryStore.Stripped(Address.Editable(url));
            var text = title + " " + address;
            if (!words.All(w => text.Contains(w, StringComparison.Ordinal))) continue;

            var score = address.StartsWith(words[0], StringComparison.Ordinal) ? 3
                : title.StartsWith(words[0], StringComparison.Ordinal) ? 2 : 1;
            found.Add((mark, url, score));
        }

        return found
            .OrderByDescending(f => f.Score)
            .Take(limit)
            .Select(f => new Suggestion(Address.Editable(f.Url), f.Mark.Label, f.Url, SuggestionKind.Bookmark))
            .ToList();
    }

    // ---- the search://bookmarks page ----

    /// <summary>A request from search://bookmarks. Returns the tree to post back.</summary>
    public string HandleBookmarksMessage(JsonElement msg)
    {
        var op = Str(msg, "op");
        var id = Guid.TryParse(Str(msg, "id"), out var g) ? g : (Guid?)null;
        Guid? folder = Guid.TryParse(Str(msg, "folder"), out var f) ? f : null;
        var index = msg.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : (int?)null;

        if (BookmarksEnabled)
        {
            switch (op)
            {
                case "remove" when id is { } rid:
                    _bookmarksStore.Remove(rid);
                    break;
                case "rename" when id is { } nid:
                    _bookmarksStore.Rename(nid, Str(msg, "title") ?? "");
                    break;
                case "move" when id is { } mid:
                    _bookmarksStore.Move(mid, folder, index);
                    break;
                case "addFolder":
                    _bookmarksStore.AddFolder(Str(msg, "title") ?? "Folder", folder);
                    break;
            }
        }

        var query = Str(msg, "query") ?? "";
        return BookmarksSnapshotJson(query);
    }

    public string BookmarksSnapshotJson(string query)
    {
        object Node(Bookmark b) => new
        {
            id = b.Id,
            title = b.Title,
            label = b.Label,
            url = b.Url,
            folder = b.IsFolder,
            children = b.Children?.Select(Node).ToList()
        };

        var searching = !string.IsNullOrWhiteSpace(query);
        var state = new
        {
            enabled = BookmarksEnabled,
            query,
            roots = searching ? new List<object>() : _bookmarksStore.Roots.Select(Node).ToList(),
            found = searching ? _bookmarksStore.Search(query).Select(Node).ToList() : new List<object>(),
            folders = _bookmarksStore.Folders().Select(b => new { id = b.Id, title = b.Title }).ToList()
        };
        return JsonSerializer.Serialize(state, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }
}
