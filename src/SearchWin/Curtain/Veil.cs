using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchWin.Curtain;

/// <summary>
/// One thing taken off a site (SPEC section 3 shape, from upstream Curtain.swift).
/// </summary>
public sealed class Veil
{
    public string Selector { get; set; } = "";

    /// <summary>What it was, in words, so the list reads like something rather than a stylesheet.</summary>
    public string Label { get; set; } = "";

    /// <summary>How big it was and where it sat, measured when it was hidden.</summary>
    public string? Note { get; set; }

    public DateTimeOffset Date { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>What it was, as words (kind, picture, text), checked on every later visit.</summary>
    public string? Print { get; set; }

    /// <summary>Its kind and steady classes with no place, to look for it when its place holds another thing.</summary>
    public string? Family { get; set; }

    /// <summary>Moved or resized rather than taken off. Kept for the shape; this build only hides.</summary>
    public VeilShape? Shape { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    [JsonIgnore]
    public string Id => Selector;

    /// <summary>The name the page's marks give it, the same from one launch to the next (FNV-1a).</summary>
    [JsonIgnore]
    public string Key
    {
        get
        {
            uint hash = 2166136261;
            foreach (var b in System.Text.Encoding.UTF8.GetBytes(Selector + "\n" + (Print ?? "")))
                hash = unchecked((hash ^ b) * 16777619);
            return "v" + Base36(hash);
        }
    }

    [JsonIgnore]
    public string Target => Print is null ? Selector : $"[data-searchwin-veiled~=\"{Key}\"]";

    /// <summary>
    /// A selector that could end its rule early or open a comment is never written into a stylesheet.
    /// </summary>
    public static bool IsSafeSelector(string? selector)
    {
        if (string.IsNullOrWhiteSpace(selector) || selector.Length > 2000) return false;
        if (selector.IndexOfAny(['{', '}']) >= 0) return false;
        if (selector.Contains("/*") || selector.Contains("*/")) return false;
        if (selector.Contains('\n') || selector.Contains('\r')) return false;
        return true;
    }

    /// <summary>
    /// A page that wants its banner seen says so with !important too, and the more particular of two
    /// such rules wins; three ids no element has lift this rule above any a page is likely to write.
    /// :is() keeps what was picked whole, and one it can't read matches nothing.
    /// </summary>
    public static string Rule(string selector) =>
        $":is({selector}):not(#searchwin-veiled):not(#searchwin-veiled):not(#searchwin-veiled) {{ display: none !important; }}";

    /// <summary>
    /// Its rule in the site's stylesheet, or null when the selector can't be written safely. One that is
    /// checked hides only what the page script marked as it, and carries what to check in a comment.
    /// </summary>
    public string? RuleText()
    {
        if (!IsSafeSelector(Selector)) return null;
        if (Print is null) return Rule(Selector);

        var guarded = new Dictionary<string, string>
        {
            ["k"] = Key, ["s"] = Selector, ["p"] = Print, ["f"] = Family ?? ""
        };
        // "/" is written as / so no "*/" ends the comment early.
        var json = JsonSerializer.Serialize(guarded, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default
        }).Replace("/", "\\u002F").Replace("*", "\\u002A");
        return $"/*searchwin-guard {json}*/\n" + Rule(Target);
    }

    private static string Base36(uint value)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value == 0) return "0";
        var chars = new Stack<char>();
        while (value > 0) { chars.Push(digits[(int)(value % 36)]); value /= 36; }
        return new string([.. chars]);
    }
}

public sealed class VeilShape
{
    public double? Width { get; set; }
    public double? Height { get; set; }
    public double? Dx { get; set; }
    public double? Dy { get; set; }
}
