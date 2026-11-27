using System.Text;
using System.Text.Json;

namespace SearchWin.Shield;

/// <summary>
/// The cosmetic hiding rules and the data the injected shield script is built from.
/// </summary>
public static class ShieldCosmetics
{
    private const string Hide = " { display: none !important; }";

    /// <summary>A leading "*" matches the domain and its subdomains, on whole labels.</summary>
    public static bool SiteMatches(string host, string pattern)
    {
        var h = host.TrimEnd('.').ToLowerInvariant();
        var p = pattern.TrimStart('*').ToLowerInvariant();
        if (!pattern.StartsWith('*')) return h == p;
        return h == p || h.EndsWith("." + p, StringComparison.Ordinal);
    }

    /// <summary>Selector groups that apply on <paramref name="host"/>, one rule each.</summary>
    public static IReadOnlyList<string> SelectorsFor(string? host)
    {
        var list = new List<string> { string.Join(", ", Lists.Slots) };
        if (string.IsNullOrEmpty(host)) return list;
        foreach (var entry in Lists.SlotsBySite)
            if (entry.Sites.Any(s => SiteMatches(host, s))) list.Add(entry.Selector);
        if (Lists.RedditSites.Any(s => SiteMatches(host, s)))
            list.Add(string.Join(", ", Lists.Reddit));
        return list;
    }

    public static string Stylesheet(string? host)
    {
        var sb = new StringBuilder();
        foreach (var sel in SelectorsFor(host))
            sb.Append(sel).Append(Hide).Append('\n');
        return sb.ToString();
    }

    /// <summary>The data object the shield script matches against location.hostname.</summary>
    public static string DataJson(bool enabled, IEnumerable<string> paused)
    {
        var data = new
        {
            enabled,
            paused = paused.ToArray(),
            slots = string.Join(", ", Lists.Slots),
            bySite = Lists.SlotsBySite.Select(e => new { sites = e.Sites, selector = e.Selector }).ToArray(),
            reddit = new { sites = Lists.RedditSites, selector = string.Join(", ", Lists.Reddit) },
            ytHosts = Lists.YouTubeHosts,
        };
        return JsonSerializer.Serialize(data);
    }
}
