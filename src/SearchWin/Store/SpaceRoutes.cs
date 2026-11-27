namespace SearchWin.Store;

/// <summary>
/// Send links to a space (upstream SpaceRoutes.swift): links to chosen sites from other apps open in the
/// chosen space. A rule is a site, its subdomains with it, and a space; the most specific site wins.
/// </summary>
public static class SpaceRoutes
{
    /// <summary>What was typed, as the site a rule keeps: "https://www.Notion.so/x", "notion.so" and "*.notion.so" are all "notion.so".</summary>
    public static string? SiteOf(string? typed)
    {
        var t = typed?.Trim().ToLowerInvariant() ?? "";
        if (t.Length == 0 || t.Contains(' ')) return null;
        if (t.StartsWith("*.", StringComparison.Ordinal)) t = t[2..];
        if (t.Contains("://"))
        {
            if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
            t = u.Host;
        }
        else
        {
            var cut = t.IndexOfAny(['/', '?', '#']);
            if (cut >= 0) t = t[..cut];
        }
        if (t.StartsWith("www.", StringComparison.Ordinal)) t = t[4..];
        return t.Length > 0 && t.Contains('.') && t.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') &&
               !t.StartsWith('.') && !t.EndsWith('.') && !t.Contains("..")
            ? t : null;
    }

    public static string? SiteOf(Uri url) =>
        url.Scheme is "http" or "https" ? SiteOf(url.Host) : null;

    /// <summary>The rule for a link: its site or a parent of it, the longest (most specific) site winning.</summary>
    public static SpaceRouteRule? Match(Uri url, IEnumerable<SpaceRouteRule> rules)
    {
        if (SiteOf(url) is not { } site) return null;
        return rules
            .Where(r => r.Site.Length > 0 && (site == r.Site || site.EndsWith("." + r.Site, StringComparison.Ordinal)))
            .OrderByDescending(r => r.Site.Length)
            .FirstOrDefault();
    }
}
