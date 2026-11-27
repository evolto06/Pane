using SearchWin.Store;

namespace SearchWin.Popups;

/// <summary>One refused window: where the page said it would go, if anywhere.</summary>
public sealed record BlockedPopup(Guid Id, Uri? Url);

/// <summary>
/// A window a page asked for without a click or a key just before it is refused (upstream BlockedPopups.swift).
/// With the setting on, the tab keeps the last few that were refused, and a note beside its title offers
/// each one, or Always Allow for the site. This file holds the rules and the sites that are always allowed
/// (popups.json).
/// </summary>
public sealed class PopupSites
{
    /// <summary>How many a tab keeps, newest last.</summary>
    public const int Kept = 5;

    private readonly string _path;
    private readonly SortedSet<string> _allowed;

    public PopupSites(string rootFolder)
    {
        _path = StorePaths.FilePath(rootFolder, "popups.json");
        _allowed = new SortedSet<string>(JsonFile.Load<List<string>>(_path, () => []), StringComparer.Ordinal);
    }

    public IReadOnlyCollection<string> Allowed => _allowed;

    public bool IsAllowed(string site) => site.Length > 0 && _allowed.Contains(site);

    public void Allow(string site, bool allow)
    {
        if (site.Length == 0) return;
        if (allow ? _allowed.Add(site) : _allowed.Remove(site))
            JsonFile.Save(_path, _allowed.ToList());
    }

    /// <summary>
    /// The address a refused window may be opened at from the note: a web page, nothing else. javascript:,
    /// data:, blob:, file: and about: are never opened.
    /// </summary>
    public static Uri? Openable(Uri? url) =>
        url is { IsAbsoluteUri: true, Scheme: "http" or "https" } && url.Host.Length > 0 ? url : null;

    /// <summary>The newest <see cref="Kept"/> of a list, with one added.</summary>
    public static List<BlockedPopup> Remember(IEnumerable<BlockedPopup> list, BlockedPopup next)
    {
        var all = list.ToList();
        all.Add(next);
        return all.Count > Kept ? all[^Kept..] : all;
    }
}
