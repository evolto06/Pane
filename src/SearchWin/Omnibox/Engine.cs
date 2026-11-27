using System.Text;

namespace SearchWin.Omnibox;

public enum SearchEngine
{
    Google,
    DuckDuckGo,
    Bing,
    Ecosia,
    Startpage,
    Kagi,
    Brave,
    Qwant,
    Custom
}

/// <summary>
/// Search engines and query URL construction, ported from upstream Engine.swift.
/// </summary>
public static class Engine
{
    public const SearchEngine Standard = SearchEngine.Google;
    private const string Mark = "SEARCHWORDSGOHERE";

    public static string GetTitle(this SearchEngine engine) => engine switch
    {
        SearchEngine.Google => "Google",
        SearchEngine.DuckDuckGo => "DuckDuckGo",
        SearchEngine.Bing => "Bing",
        SearchEngine.Ecosia => "Ecosia",
        SearchEngine.Startpage => "Startpage",
        SearchEngine.Kagi => "Kagi",
        SearchEngine.Brave => "Brave Search",
        SearchEngine.Qwant => "Qwant",
        SearchEngine.Custom => "Custom",
        _ => "Google"
    };

    public static string GetTemplate(this SearchEngine engine, string custom = "") => engine switch
    {
        SearchEngine.Google => "https://www.google.com/search?q=%s",
        SearchEngine.DuckDuckGo => "https://duckduckgo.com/?q=%s",
        SearchEngine.Bing => "https://www.bing.com/search?q=%s",
        SearchEngine.Ecosia => "https://www.ecosia.org/search?q=%s",
        SearchEngine.Startpage => "https://www.startpage.com/sp/search?query=%s",
        SearchEngine.Kagi => "https://kagi.com/search?q=%s",
        SearchEngine.Brave => "https://search.brave.com/search?q=%s",
        SearchEngine.Qwant => "https://www.qwant.com/?q=%s",
        SearchEngine.Custom => Accepts(Written(custom)) ? Written(custom) : Standard.GetTemplate(),
        _ => Standard.GetTemplate()
    };

    public static string GetName(this SearchEngine engine, string custom = "")
    {
        if (engine != SearchEngine.Custom)
            return engine.GetTitle();
        return BareHost(Written(custom)) ?? Standard.GetTitle();
    }

    public static string Written(string template)
    {
        var text = template.Trim().Replace("{searchTerms}", "%s", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(text) && !text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;
        return text;
    }

    public static bool Accepts(string template) => HostOf(template) is not null;

    public static string? BareHost(string template)
    {
        var host = HostOf(template);
        if (host is null) return null;
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    public static Uri? UrlFor(string text, string template)
    {
        var words = text.Trim();
        if (string.IsNullOrEmpty(words) || !template.Contains("%s", StringComparison.Ordinal))
            return null;

        var escaped = PercentEncodeUnreserved(words);
        var baseTemplate = template.Replace("%s", Mark, StringComparison.Ordinal);
        if (!Uri.TryCreate(baseTemplate, UriKind.Absolute, out _))
            return null;

        var finalString = baseTemplate.Replace(Mark, escaped, StringComparison.Ordinal);
        return Uri.TryCreate(finalString, UriKind.Absolute, out var uri) ? uri : null;
    }

    public static string PercentEncodeUnreserved(string input)
    {
        var bytes = Encoding.UTF8.GetBytes(input);
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            if ((b >= 'A' && b <= 'Z') ||
                (b >= 'a' && b <= 'z') ||
                (b >= '0' && b <= '9') ||
                b == '-' || b == '.' || b == '_' || b == '~')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%');
                sb.Append(b.ToString("X2"));
            }
        }
        return sb.ToString();
    }

    private static string? HostOf(string template)
    {
        var trimmed = template.Trim();
        if (!trimmed.Contains("%s", StringComparison.Ordinal))
            return null;

        if (!Uri.TryCreate(trimmed.Replace("%s", "a", StringComparison.Ordinal), UriKind.Absolute, out var parts) ||
            !Uri.TryCreate(trimmed.Replace("%s", "b", StringComparison.Ordinal), UriKind.Absolute, out var other))
        {
            return null;
        }

        var scheme = parts.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https"))
            return null;

        if (string.IsNullOrEmpty(parts.Host) || !string.Equals(parts.Host, other.Host, StringComparison.OrdinalIgnoreCase))
            return null;

        return parts.Host.ToLowerInvariant();
    }
}
