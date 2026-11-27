using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Phase 3's settings switches, and small things the organizing features share.
/// </summary>
public sealed partial class Browser
{
    public static readonly IReadOnlyList<string> OrganizingKeys =
        ["spaces", "tabGroups", "pinFolders", "splitView", "bookmarks", "bookmarksBar", "historyPage", "downloads", "peek", "privateTabs"];

    public bool GetOrganizing(string key) => key switch
    {
        "spaces" => Settings.Organizing.Spaces,
        "tabGroups" => Settings.Organizing.TabGroups,
        "pinFolders" => Settings.Organizing.PinFolders,
        "splitView" => Settings.Organizing.SplitView,
        "bookmarks" => Settings.Organizing.Bookmarks,
        "bookmarksBar" => Settings.Organizing.BookmarksBar,
        "historyPage" => Settings.Organizing.HistoryPage,
        "downloads" => Settings.Organizing.Downloads,
        "peek" => Settings.Organizing.Peek,
        "privateTabs" => Settings.Organizing.PrivateTabs,
        _ => false
    };

    /// <summary>Turns one Phase 3 feature on or off (settings.json is written, and it takes effect at once).</summary>
    public bool SetOrganizing(string key, bool on)
    {
        var o = Settings.Organizing;
        switch (key)
        {
            case "spaces": o.Spaces = on; break;
            case "tabGroups": o.TabGroups = on; break;
            case "pinFolders": o.PinFolders = on; break;
            case "splitView": o.SplitView = on; break;
            case "bookmarks": o.Bookmarks = on; break;
            case "bookmarksBar": o.BookmarksBar = on; break;
            case "historyPage": o.HistoryPage = on; break;
            case "downloads": o.Downloads = on; break;
            case "peek": o.Peek = on; break;
            case "privateTabs": o.PrivateTabs = on; break;
            default: return false;
        }
        _settingsStore.Save();

        // With spaces off there is only Personal.
        if (key == "spaces" && !on && CurrentSpaceId != Space.FirstId)
            SwitchSpaceCore(Space.FirstId);

        // A page gets the peek script and the shortcut keys of the features that are on, from its next document.
        RefreshAllPageScripts();
        if (key == "peek" && !on) ClosePeek();
        if (key == "splitView") OnSplitShapeChanged();
        if (key == "bookmarks" && !on) BookmarkConfirmation = null;

        OnPropertyChanged(nameof(Settings));
        OrganizingChanged?.Invoke();
        return true;
    }

    /// <summary>Raised when a Phase 3 switch changed, so the window redraws what it shows.</summary>
    public event Action? OrganizingChanged;

    /// <summary>Opens an app page in a tab, or switches to the one already open.</summary>
    public Tab OpenInternalTab(Uri url, string title)
    {
        var existing = Tabs.FirstOrDefault(t =>
            (t.Url ?? t.PendingUrl) is { } u && SearchWin.Omnibox.InternalPagePolicy.IsInternal(u) &&
            string.Equals(u.Host, url.Host, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Select(existing);
            return existing;
        }

        var tab = NewTab(url);
        tab.Title = title;
        return tab;
    }

    /// <summary>Things drawn over the page that don't belong to a space or a split close when the tabs change under them.</summary>
    private void CloseTransientPanels()
    {
        ClosePeek();
        HiddenPanelOpen = false;
        BookmarkConfirmation = null;
        if (IsFindOpen)
        {
            IsFindOpen = false;
            FindQuery = "";
            FindStatus = "";
        }
    }
}
