namespace SearchWin.Omnibox;

/// <summary>
/// Keyword search shortcuts (e.g. "yt cats"), ported from upstream Keyword.swift.
/// </summary>
public sealed record KeywordEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Keyword { get; init; } = "";
    public string Template { get; init; } = "";

    public string Name => Engine.BareHost(Template) ?? Template;

    private const string Mark = "SEARCHWORDSGOHERE";

    public string? Matches(string typed)
    {
        var word = Keyword.Trim();
        if (string.IsNullOrEmpty(word)) return null;

        var space = typed.IndexOf(' ');
        if (space < 0) return null;

        if (!string.Equals(typed[..space], word, StringComparison.OrdinalIgnoreCase))
            return null;

        var rest = typed[(space + 1)..].Trim();
        return string.IsNullOrEmpty(rest) ? null : rest;
    }

    public static (KeywordEntry Keyword, string Query)? Match(string typed, IReadOnlyList<KeywordEntry> keywords)
    {
        foreach (var entry in keywords)
        {
            if (!Accepts(entry.Template)) continue;
            var rest = entry.Matches(typed);
            if (rest is not null)
                return (entry, rest);
        }
        return null;
    }

    public static bool Accepts(string template)
    {
        var trimmed = template.Trim();
        if (!Engine.Accepts(trimmed))
            return false;

        var partsCount = trimmed.Split("%s", StringSplitOptions.None).Length - 1;
        if (partsCount != 1)
            return false;

        if (!Uri.TryCreate(trimmed.Replace("%s", Mark, StringComparison.Ordinal), UriKind.Absolute, out var uri))
            return false;

        return uri.AbsolutePath.Contains(Mark, StringComparison.Ordinal)
            || uri.Query.Contains(Mark, StringComparison.Ordinal)
            || uri.Fragment.Contains(Mark, StringComparison.Ordinal);
    }

    public static string Address(string typed)
    {
        var trimmed = typed.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Contains("://", StringComparison.Ordinal))
            return trimmed;

        return char.IsLetterOrDigit(trimmed[0]) ? "https://" + trimmed : trimmed;
    }

    public static string? Problem(string word, string template, IReadOnlyList<KeywordEntry> existing)
    {
        var trimmedWord = word.Trim();
        if (string.IsNullOrEmpty(trimmedWord))
            return "A word to type first, like yt";
        if (trimmedWord.Any(char.IsWhiteSpace))
            return "One word, with no spaces in it";

        var taken = existing.FirstOrDefault(k => string.Equals(k.Keyword, trimmedWord, StringComparison.OrdinalIgnoreCase));
        if (taken is not null)
            return $"{taken.Keyword} already goes to {taken.Name}";

        if (!Accepts(Address(template)))
            return "An http or https address with %s once, where the words go";

        return null;
    }
}
