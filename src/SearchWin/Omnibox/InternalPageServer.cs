using System.Text;
using SearchWin.Assets.Scripts;
using SearchWin.Design;

namespace SearchWin.Omnibox;

public sealed record InternalResponse(string ContentType, byte[] Body);

/// <summary>
/// Serves the app's own pages from embedded assets (Assets/Pages): search://settings, search://history and
/// search://bookmarks. A page may load only its own script and style, from its own host.
/// </summary>
public static class InternalPageServer
{
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src search://settings; style-src search://settings 'unsafe-inline'; img-src data:";

    /// <summary>The policy for a page: scripts and styles only from its own host.</summary>
    public static string PolicyFor(Uri url)
    {
        var host = url.Host.ToLowerInvariant();
        return $"default-src 'none'; script-src search://{host}; style-src search://{host} 'unsafe-inline'; img-src data:";
    }

    // host -> (page html, file name -> content type). Everything not listed is a 404.
    private static readonly Dictionary<string, (string Html, string[] Files)> Pages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["settings"] = ("settings.html", ["settings.css", "settings.js"]),
        ["history"] = ("history.html", ["pages.css", "history.js"]),
        ["bookmarks"] = ("bookmarks.html", ["pages.css", "bookmarks.js"]),
    };

    public static InternalResponse? TryGet(Uri url)
    {
        if (!InternalPagePolicy.IsInternal(url)) return null;
        if (!Pages.TryGetValue(url.Host, out var page)) return null;

        var path = url.AbsolutePath.Trim('/');
        try
        {
            if (path.Length == 0 || path == "index.html")
            {
                var html = ScriptLoader.Load(page.Html).Replace("/*__PALETTE__*/", Palette.PageCssVariables());
                return new InternalResponse("text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
            }

            if (Array.IndexOf(page.Files, path) < 0) return null;
            var type = path.EndsWith(".css", StringComparison.Ordinal) ? "text/css; charset=utf-8" : "text/javascript; charset=utf-8";
            return new InternalResponse(type, Encoding.UTF8.GetBytes(ScriptLoader.Load(path)));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
