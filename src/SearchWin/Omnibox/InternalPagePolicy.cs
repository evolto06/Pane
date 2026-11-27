namespace SearchWin.Omnibox;

/// <summary>
/// Who may reach the app's own pages (search://...). A page loaded from the web can neither open nor
/// script them; only the browser itself (the field, a command, a menu) or another internal page can.
/// </summary>
public static class InternalPagePolicy
{
    public static bool IsInternal(Uri? url) =>
        url is not null && string.Equals(url.Scheme, InternalPage.Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a navigation to <paramref name="target"/> may go ahead. <paramref name="from"/> is the page
    /// the tab is on; <paramref name="browserInitiated"/> is true when the app itself asked for it.
    /// </summary>
    public static bool AllowsNavigation(Uri target, Uri? from, bool browserInitiated)
    {
        if (!IsInternal(target)) return true;
        return browserInitiated || IsInternal(from);
    }

    /// <summary>
    /// Whether a request for an internal address (a page, its script, an iframe, a fetch) is served:
    /// only while the page asking is itself internal.
    /// </summary>
    public static bool AllowsRequest(Uri request, Uri? page)
    {
        if (!IsInternal(request)) return true;
        return IsInternal(page);
    }

    /// <summary>Only the settings page may send settings messages to the host.</summary>
    public static bool MayChangeSettings(Uri? source) =>
        IsInternal(source) && string.Equals(source!.Host, "settings", StringComparison.OrdinalIgnoreCase);

    /// <summary>Only the History page may send history messages, and only the Bookmarks page bookmarks messages.</summary>
    public static bool MayTalkAs(string page, Uri? source) =>
        IsInternal(source) && string.Equals(source!.Host, page, StringComparison.OrdinalIgnoreCase);

    public static bool SameAddress(Uri a, Uri b) =>
        string.Equals(a.GetLeftPart(UriPartial.Path).TrimEnd('/'), b.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            StringComparison.OrdinalIgnoreCase);
}
