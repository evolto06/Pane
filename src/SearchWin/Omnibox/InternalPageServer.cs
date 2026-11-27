using System.Text;
using SearchWin.Assets.Scripts;
using SearchWin.Design;

namespace SearchWin.Omnibox;

public sealed record InternalResponse(string ContentType, byte[] Body);

/// <summary>
/// Serves the app's own pages from embedded assets (Assets/Pages). Only search://settings exists so far.
/// </summary>
public static class InternalPageServer
{
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src search://settings; style-src search://settings 'unsafe-inline'; img-src data:";

    public static InternalResponse? TryGet(Uri url)
    {
        if (!InternalPagePolicy.IsInternal(url)) return null;
        if (!string.Equals(url.Host, "settings", StringComparison.OrdinalIgnoreCase)) return null;

        var path = url.AbsolutePath.Trim('/');
        try
        {
            switch (path)
            {
                case "":
                case "index.html":
                    var html = ScriptLoader.Load("settings.html").Replace("/*__PALETTE__*/", Palette.PageCssVariables());
                    return new InternalResponse("text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
                case "settings.css":
                    return new InternalResponse("text/css; charset=utf-8", Encoding.UTF8.GetBytes(ScriptLoader.Load("settings.css")));
                case "settings.js":
                    return new InternalResponse("text/javascript; charset=utf-8", Encoding.UTF8.GetBytes(ScriptLoader.Load("settings.js")));
                default:
                    return null;
            }
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
