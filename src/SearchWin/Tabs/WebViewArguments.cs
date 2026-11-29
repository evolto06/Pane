namespace SearchWin.Tabs;

/// <summary>The command line given to the shared WebView2 environment.</summary>
public static class WebViewArguments
{
    public const string RendererLimit = "--renderer-process-limit=1";
    public const string NoSiteIsolation = "--disable-site-isolation-trials";

    /// <summary>
    /// The AdditionalBrowserArguments for the environment, or null for none. With the shared process on, every
    /// page runs in one renderer, and any argument already present is kept.
    /// </summary>
    public static string? Build(bool shareProcess, string? existing = null)
    {
        var parts = (existing ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (shareProcess)
        {
            if (!parts.Contains(RendererLimit)) parts.Add(RendererLimit);
            if (!parts.Contains(NoSiteIsolation)) parts.Add(NoSiteIsolation);
        }
        return parts.Count == 0 ? null : string.Join(' ', parts);
    }
}
