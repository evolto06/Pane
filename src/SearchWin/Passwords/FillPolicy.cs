using SearchWin.Shield;

namespace SearchWin.Passwords;

/// <summary>
/// The rules about where a saved password may be offered (ported from upstream's Forms and Vault security
/// tests): only to the site it was saved for, never inside a frame of another origin than the page, and
/// never over plain http (except on localhost).
/// </summary>
public static class FillPolicy
{
    /// <summary>The site a login is kept for: the registrable domain of the page's host.</summary>
    public static string? SiteOf(Uri? page)
    {
        if (page is not { IsAbsoluteUri: true, Scheme: "http" or "https" } || page.Host.Length == 0) return null;
        var site = RegistrableDomain.Of(page.Host);
        return site.Length == 0 ? null : site;
    }

    public static bool IsLocal(Uri page) =>
        page.IsLoopback || page.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a login saved for <paramref name="savedSite"/> may be offered on <paramref name="top"/>, where the
    /// focused field is in <paramref name="frame"/> (null: the page itself).
    /// </summary>
    public static bool MayOffer(string savedSite, Uri? top, Uri? frame = null)
    {
        if (SiteOf(top) is not { } site || !string.Equals(site, savedSite, StringComparison.Ordinal)) return false;
        if (top!.Scheme != "https" && !IsLocal(top)) return false;
        if (frame is not null && !SameOrigin(top, frame)) return false;
        return true;
    }

    public static bool SameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        a.Port == b.Port;
}
