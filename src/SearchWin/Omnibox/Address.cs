using System.Globalization;
using System.IO;
using System.Text;

namespace SearchWin.Omnibox;

/// <summary>
/// Address parsing and formatting, ported from upstream Address.swift.
/// </summary>
public static class Address
{
    private static readonly HashSet<string> AllowedSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "file", "about", "data", InternalPage.Scheme
    };

    private static readonly HashSet<string> BlockedOtherAppSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "javascript", "blob", InternalPage.Scheme
    };

    /// <summary>
    /// An address typed for another app (e.g., vnc://, ssh://, slack://),
    /// accepted only if a scheme other than SearchWin's is registered with an external handler.
    /// </summary>
    public static Uri? OtherAppFrom(string typed, Func<Uri, string?> opener)
    {
        var text = typed.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace))
            return null;

        var split = text.IndexOf("://", StringComparison.Ordinal);
        if (split <= 0)
            return null;

        var scheme = text[..split].ToLowerInvariant();
        if (AllowedSchemes.Contains(scheme) || BlockedOtherAppSchemes.Contains(scheme))
            return null;

        if (!char.IsLetter(scheme[0]) || !scheme.All(c => char.IsLetterOrDigit(c) || c is '+' or '-' or '.'))
            return null;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return null;

        if (!string.Equals(uri.Scheme, scheme, StringComparison.OrdinalIgnoreCase))
            return null;

        var app = opener(uri);
        return string.IsNullOrWhiteSpace(app) ? null : uri;
    }

    /// <summary>
    /// Only committed navigation checks the disk; suggestions and text drops never do.
    /// </summary>
    public static Uri? FileFrom(string typed)
    {
        var text = typed.Trim();
        if (string.IsNullOrEmpty(text))
            return null;

        string? path = null;
        if (text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith(@"~\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
                return null;
            var rel = text[2..].Replace('/', Path.DirectorySeparatorChar);
            path = Path.Combine(home, rel);
        }
        else if (text.StartsWith("/", StringComparison.Ordinal) && !text.StartsWith("//", StringComparison.Ordinal))
        {
            // Unix-style rooted path if present
            path = text;
        }
        else if (text.Length >= 3 && char.IsLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/'))
        {
            path = text;
        }

        if (path is null)
            return null;

        try
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full))
                return null;

            var attrs = File.GetAttributes(full);
            if ((attrs & FileAttributes.Directory) != 0 || (attrs & FileAttributes.ReparsePoint) != 0)
                return null;

            return CreateFileUri(full);
        }
        catch
        {
            return null;
        }
    }

    public static Uri CreateFileUri(string fullPath)
    {
        // Escape %,#,? cleanly while keeping the path intact so LocalPath round-trips.
        var normalized = fullPath.Replace('\\', '/');
        if (!normalized.StartsWith('/'))
            normalized = "/" + normalized;

        var builder = new StringBuilder("file://");
        foreach (var ch in normalized)
        {
            switch (ch)
            {
                case '%': builder.Append("%25"); break;
                case '#': builder.Append("%23"); break;
                case '?': builder.Append("%3F"); break;
                case ' ': builder.Append("%20"); break;
                default: builder.Append(ch); break;
            }
        }
        return new Uri(builder.ToString());
    }

    public static Uri? UrlFrom(string typed)
    {
        var text = typed.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace))
            return null;

        // Written with a scheme, it is taken at its word (if allowed).
        var split = text.IndexOf("://", StringComparison.Ordinal);
        if (split >= 0)
        {
            var scheme = text[..split].ToLowerInvariant();
            if (!AllowedSchemes.Contains(scheme))
                return null;

            return Uri.TryCreate(text, UriKind.Absolute, out var explicitUri) ? explicitUri : null;
        }

        if (text.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(text, UriKind.Absolute, out var specialUri) ? specialUri : null;
        }

        // Everything else has to look like a host before getting a scheme.
        var headEnd = text.IndexOfAny(['/', '?', '#']);
        var head = headEnd >= 0 ? text[..headEnd] : text;
        if (head.Contains('@'))
            return null;

        if (head.StartsWith("[::1]", StringComparison.Ordinal))
            return Uri.TryCreate("http://" + text, UriKind.Absolute, out var v6Uri) ? v6Uri : null;

        var colon = head.IndexOf(':');
        var host = (colon >= 0 ? head[..colon] : head).ToLowerInvariant();
        if (!LooksLikeHost(host))
            return null;

        var isLocal = IsLocalHost(host);
        var full = (isLocal ? "http://" : "https://") + text;
        return Uri.TryCreate(full, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <summary>
    /// Parses typed text to a navigable URL, rewriting 0.0.0.0 to localhost via <see cref="Reachable"/>.
    /// </summary>
    public static Uri? Resolve(string typed)
    {
        var url = UrlFrom(typed);
        return url is null ? null : (Reachable(url) ?? url);
    }

    public static bool IsLocalHost(string host)
    {
        var lower = host.ToLowerInvariant();
        return lower == "localhost"
            || lower.EndsWith(".localhost", StringComparison.Ordinal)
            || lower.EndsWith(".local", StringComparison.Ordinal)
            || lower == "127.0.0.1"
            || lower == "0.0.0.0"
            || PrivateRange(lower);
    }

    public static bool PrivateRange(string host)
    {
        var parts = host.Split('.');
        if (parts.Length != 4)
            return false;

        Span<byte> octets = stackalloc byte[4];
        for (var i = 0; i < 4; i++)
        {
            if (!byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out octets[i]))
                return false;
        }

        return octets[0] == 10
            || (octets[0] == 192 && octets[1] == 168)
            || (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31);
    }

    /// <summary>
    /// Dev servers bind 0.0.0.0 and print that URL; browsers open localhost instead.
    /// </summary>
    public static Uri? Reachable(Uri url)
    {
        if (!string.Equals(url.Host, "0.0.0.0", StringComparison.OrdinalIgnoreCase))
            return null;

        var scheme = url.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https"))
            return null;

        var raw = url.OriginalString;
        var schemeSep = raw.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep < 0)
            return null;

        var afterScheme = schemeSep + 3;
        var hostIdx = raw.IndexOf("0.0.0.0", afterScheme, StringComparison.Ordinal);
        if (hostIdx < 0)
            return null;

        var replaced = string.Concat(raw.AsSpan(0, hostIdx), "localhost", raw.AsSpan(hostIdx + 7));
        return Uri.TryCreate(replaced, UriKind.Absolute, out var target) ? target : null;
    }

    public static bool LooksLikeHost(string host)
    {
        if (host == "localhost")
            return true;

        var parts = host.Split('.');
        if (parts.Length == 4 && parts.All(p => byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            return true;

        if (parts.Length < 2)
            return false;

        foreach (var label in parts)
        {
            if (string.IsNullOrEmpty(label)
                || label.StartsWith('-')
                || label.EndsWith('-')
                || !label.All(c => char.IsLetterOrDigit(c) || c == '-'))
            {
                return false;
            }
        }

        var tld = parts[^1];
        return tld.Length >= 2 && tld.All(char.IsLetter);
    }

    /// <summary>
    /// Returns the shortest editable representation of <paramref name="page"/> that
    /// <see cref="UrlFrom"/> resolves back to the same page.
    /// </summary>
    public static string Editable(Uri page)
    {
        var full = Format(page);
        var scheme = page.Scheme;
        var prefix = scheme + "://";
        if (string.IsNullOrEmpty(scheme) || !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return full;

        var shortForm = full[prefix.Length..];
        var candidates = new List<string> { shortForm };
        if (page.AbsolutePath == "/" && string.IsNullOrEmpty(page.Query) && string.IsNullOrEmpty(page.Fragment) && shortForm.EndsWith('/'))
        {
            candidates.Insert(0, shortForm[..^1]);
        }

        foreach (var candidate in candidates)
        {
            var back = UrlFrom(candidate);
            if (back is null) continue;
            var backStr = Format(back);
            if (backStr == full || backStr + "/" == full)
                return candidate;
        }

        return full;
    }

    public static string WithoutWWW(string address) =>
        address.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? address[4..] : address;

    public static string Pretty(Uri url)
    {
        if (url.IsFile || string.IsNullOrEmpty(url.Host))
            return Format(url);

        var bare = WithoutWWW(url.Host);
        var path = url.AbsolutePath;
        return string.IsNullOrEmpty(path) || path == "/" ? bare : bare + path;
    }

    /// <summary>
    /// Formats a Uri consistently without forcing a trailing slash on bare origins.
    /// </summary>
    public static string Format(Uri url)
    {
        if (!string.IsNullOrEmpty(url.OriginalString))
            return url.OriginalString;
        return url.AbsoluteUri;
    }
}
