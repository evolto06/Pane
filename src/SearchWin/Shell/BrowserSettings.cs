using System.Text.Json;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// The Settings page (search://settings) in a tab, and the messages it sends.
/// </summary>
public sealed partial class Browser
{
    public static readonly Uri SettingsUrl = new InternalPage(InternalPageKind.Settings).Url;

    /// <summary>Ctrl+,: opens Settings in a tab, or switches to it if it is already open.</summary>
    public void OpenSettings()
    {
        var existing = Tabs.FirstOrDefault(t =>
            (t.Url ?? t.PendingUrl) is { } u && InternalPagePolicy.IsInternal(u) &&
            string.Equals(u.Host, SettingsUrl.Host, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Select(existing);
            return;
        }

        var tab = NewTab(SettingsUrl);
        tab.Title = "Settings";
    }

    public void SetSidebar(bool sidebar)
    {
        if (IsSidebar == sidebar) return;
        ToggleSidebar();
    }

    public void SetShieldEnabled(bool on) => Blocker.SetEnabled(on);

    /// <summary>
    /// A request from search://settings (already checked to come from that page). Returns the state to
    /// post back to the page.
    /// </summary>
    public string HandleSettingsMessage(JsonElement msg)
    {
        var op = msg.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
        var id = msg.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
        msg.TryGetProperty("value", out var value);

        if (op == "set" && id is not null)
            SettingsCatalog.Apply(this, id, value);
        else if (op == "action" && id is not null)
            SettingsCatalog.Act(this, id, value);
        else if (op == "get")
            _ = RefreshMemoryAsync(); // the page asks again every couple of seconds while it is open

        return SettingsCatalog.SnapshotJson(this);
    }
}
