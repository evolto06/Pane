using System.Text.Json;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Messages the injected page scripts post to the host. The host has already checked the sender's secret.
/// (Keys are handled where they arrive, and settings messages only from search://settings.)
/// </summary>
public sealed partial class Browser
{
    public void HandlePageMessage(Tab tab, JsonElement root)
    {
        var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        switch (type)
        {
            case "dirty":
                tab.HasUnsentText = root.TryGetProperty("value", out var d) && d.ValueKind == JsonValueKind.True;
                break;
            case "media":
                tab.InCall = root.TryGetProperty("value", out var m) && m.ValueKind == JsonValueKind.True;
                break;
            case "veil":
                HandleVeilMessage(tab, root);
                break;
            case "peek":
                if (root.TryGetProperty("url", out var pu) && pu.ValueKind == JsonValueKind.String &&
                    Uri.TryCreate(pu.GetString(), UriKind.Absolute, out var peekUrl))
                    OpenPeek(peekUrl, tab);
                break;
            case "form":
                HandleFormMessage(tab, root);
                break;
            case "readerLook":
                if (root.TryGetProperty("look", out var l) && l.ValueKind == JsonValueKind.String)
                    SetReaderLook(l.GetString() ?? "system");
                break;
        }
    }
}
