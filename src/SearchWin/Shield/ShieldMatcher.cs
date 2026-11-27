namespace SearchWin.Shield;

/// <summary>
/// Decides whether a request is blocked. A request is blocked when its host is a listed domain or a
/// subdomain of one (whole labels only, as upstream's host regex) and it is third-party. Matching
/// walks the host's label suffixes through a HashSet.
/// </summary>
public sealed class ShieldMatcher
{
    public static readonly ShieldMatcher Default = new(Lists.Unwanted);

    private readonly HashSet<string> _domains;

    public ShieldMatcher(IEnumerable<string> domains)
    {
        _domains = new HashSet<string>(domains, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsListed(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        var h = host.TrimEnd('.');
        var start = 0;
        while (true)
        {
            if (_domains.Contains(start == 0 ? h : h[start..])) return true;
            var dot = h.IndexOf('.', start);
            if (dot < 0) return false;
            start = dot + 1;
        }
    }

    public bool IsBlocked(Uri request, Uri? page)
    {
        if (request.Scheme is not ("http" or "https")) return false;
        var pageHost = page?.Host;
        var pageIsYouTube = IsYouTubePage(pageHost);

        if (IsYouTubeAdRequest(request)) return true;
        if (pageIsYouTube && IsYouTubeOnlyBlock(request)) return true;

        if (!IsListed(request.Host)) return false;
        if (!RegistrableDomain.IsThirdParty(request.Host, pageHost)) return false;

        // YouTube's own blocker test is let through on YouTube's pages only.
        if (pageIsYouTube &&
            string.Equals(request.Host, "static.doubleclick.net", StringComparison.OrdinalIgnoreCase) &&
            request.AbsolutePath.StartsWith("/instream/ad_status.js", StringComparison.Ordinal))
            return false;

        return true;
    }

    public bool IsBlocked(string requestUrl, string? pageUrl)
    {
        if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var req)) return false;
        Uri? page = null;
        if (pageUrl is not null) Uri.TryCreate(pageUrl, UriKind.Absolute, out page);
        return IsBlocked(req, page);
    }

    private static bool IsYouTubeHost(string host) =>
        host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsYouTubePage(string? host) =>
        !string.IsNullOrEmpty(host) &&
        (IsYouTubeHost(host) ||
         host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase) ||
         host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase));

    // Ad paths on youtube.com's own hosts, first-party or not.
    private static bool IsYouTubeAdRequest(Uri u)
    {
        if (!IsYouTubeHost(u.Host)) return false;
        var path = u.AbsolutePath;
        foreach (var p in Lists.YouTubeAdPaths)
            if (path.StartsWith(p, StringComparison.Ordinal)) return true;
        return path == "/api/stats/qoe" && u.Query.Contains("adformat=", StringComparison.Ordinal);
    }

    // Google's ad paths and the video ads SDK, only from YouTube's pages.
    private static bool IsYouTubeOnlyBlock(Uri u) =>
        ((u.Host.Equals("google.com", StringComparison.OrdinalIgnoreCase) ||
          u.Host.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase)) &&
         u.AbsolutePath.StartsWith("/pagead/", StringComparison.Ordinal))
        || u.Host.Equals("imasdk.googleapis.com", StringComparison.OrdinalIgnoreCase);
}
