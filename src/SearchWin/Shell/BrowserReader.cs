using System.Text.Json;
using SearchWin.Omnibox;
using SearchWin.Tabs;

namespace SearchWin.Shell;

public enum ReaderOutcome
{
    Unavailable,
    Read,
    NoArticle
}

public sealed record ReaderResult(ReaderOutcome Outcome, double ScrollY)
{
    /// <summary>Reads "read:123" or "none:123" as the script answers it (a JSON string).</summary>
    public static ReaderResult Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new ReaderResult(ReaderOutcome.Unavailable, 0);
        string? text;
        try { text = JsonSerializer.Deserialize<string>(json); }
        catch (JsonException) { text = json.Trim('"'); }
        if (text is null) return new ReaderResult(ReaderOutcome.Unavailable, 0);

        var colon = text.IndexOf(':');
        var kind = colon < 0 ? text : text[..colon];
        double.TryParse(colon < 0 ? "0" : text[(colon + 1)..], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var scroll);
        return kind switch
        {
            "read" => new ReaderResult(ReaderOutcome.Read, scroll),
            "none" => new ReaderResult(ReaderOutcome.NoArticle, scroll),
            _ => new ReaderResult(ReaderOutcome.Unavailable, 0)
        };
    }
}

/// <summary>
/// Reading mode: Ctrl+Shift+R, Esc or Ctrl+Shift+R again to leave.
/// </summary>
public sealed partial class Browser
{
    public void ToggleReader() => _ = ToggleReaderAsync();

    public async Task<ReaderResult> ToggleReaderAsync()
    {
        if (ActiveTab is not { Host: { } host } tab)
            return new ReaderResult(ReaderOutcome.Unavailable, 0);

        if (tab.IsReading)
        {
            ExitReader();
            return new ReaderResult(ReaderOutcome.Unavailable, 0);
        }

        var url = tab.Url;
        if (url is null || InternalPagePolicy.IsInternal(url))
            return new ReaderResult(ReaderOutcome.Unavailable, 0);

        var script = PageScripts.Reader(host.BridgeNonce, Settings.ReaderLook);
        var result = ReaderResult.Parse(await host.RunScriptAsync(script));
        if (result.Outcome != ReaderOutcome.Unavailable)
        {
            // A page with no article also shows a note, so Esc has something to put back.
            tab.IsReading = true;
            tab.ReaderScrollY = result.ScrollY;
        }
        return result;
    }

    /// <summary>
    /// Puts the original page back at its scroll position: the page is loaded again and scrolled to
    /// where it was when reading mode opened.
    /// </summary>
    public void ExitReader()
    {
        if (ActiveTab is not { } tab || !tab.IsReading) return;
        tab.IsReading = false;
        tab.PendingScroll = (0, tab.ReaderScrollY);
        tab.Host?.Reload();
    }

    public void SetReaderLook(string look)
    {
        if (look is not ("system" or "light" or "dark")) return;
        Settings.ReaderLook = look;
        _settingsStore.Save();
    }
}
