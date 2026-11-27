namespace SearchWin.Omnibox;

/// <summary>
/// Built-in browser pages (search://settings, etc.), matching upstream InternalPages.swift.
/// </summary>
public enum InternalPageKind
{
    Settings,
    History,
    Downloads,
    Bookmarks,
    Passwords,
    Archive,
    Import,
    ReleaseNotes
}

public sealed record InternalPage(InternalPageKind Kind, string? Detail = null)
{
    public const string Scheme = "search";

    public static InternalPage? TryParse(Uri url)
    {
        if (!string.Equals(url.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
            return null;

        var host = url.Host.ToLowerInvariant();
        InternalPageKind? kind = host switch
        {
            "settings" => InternalPageKind.Settings,
            "history" => InternalPageKind.History,
            "downloads" => InternalPageKind.Downloads,
            "bookmarks" => InternalPageKind.Bookmarks,
            "passwords" => InternalPageKind.Passwords,
            "archive" => InternalPageKind.Archive,
            "import" => InternalPageKind.Import,
            "release-notes" => InternalPageKind.ReleaseNotes,
            _ => null
        };

        if (kind is null) return null;
        var detail = url.AbsolutePath.Trim('/');
        return new InternalPage(kind.Value, string.IsNullOrEmpty(detail) ? null : detail);
    }

    public string HostName => Kind switch
    {
        InternalPageKind.Settings => "settings",
        InternalPageKind.History => "history",
        InternalPageKind.Downloads => "downloads",
        InternalPageKind.Bookmarks => "bookmarks",
        InternalPageKind.Passwords => "passwords",
        InternalPageKind.Archive => "archive",
        InternalPageKind.Import => "import",
        InternalPageKind.ReleaseNotes => "release-notes",
        _ => "settings"
    };

    public string Title => Kind switch
    {
        InternalPageKind.Settings => "Settings",
        InternalPageKind.History => "History",
        InternalPageKind.Downloads => "Downloads",
        InternalPageKind.Bookmarks => "Bookmarks",
        InternalPageKind.Passwords => "Passwords",
        InternalPageKind.Archive => "Archived Tabs",
        InternalPageKind.Import => "Bring Things Over",
        InternalPageKind.ReleaseNotes => "What's New",
        _ => "Settings"
    };

    public Uri Url => string.IsNullOrEmpty(Detail)
        ? new Uri($"{Scheme}://{HostName}")
        : new Uri($"{Scheme}://{HostName}/{Uri.EscapeDataString(Detail)}");
}
