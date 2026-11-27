using SearchWin.Omnibox;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Private tabs (Ctrl+Shift+N): an InPrivate WebView2 profile, marked in the column. A private tab
/// never appears in session.json, history or Ctrl+Shift+T, and closing the last private tab wipes
/// its cookies. Off until turned on in Settings.
/// </summary>
public sealed partial class Browser
{
    private ITabHost? _lastPrivateHost;

    public bool PrivateTabsEnabled => Settings.Organizing.PrivateTabs;

    public bool HasPrivateTabs => Tabs.Any(t => t.IsPrivate);

    public Tab? NewPrivateTab(Uri? url = null)
    {
        if (!PrivateTabsEnabled) return null;

        // A private tab still blank is reused rather than piled up.
        if (url is null && Tabs.LastOrDefault(t => t.IsPrivate && t.IsBlank) is { } blank)
        {
            Select(blank);
            FocusRequest++;
            return blank;
        }

        var tab = new Tab { IsPrivate = true, SpaceId = CurrentSpaceId };
        if (url is not null)
            tab.Restore(url, Address.Pretty(url));
        Tabs.Add(tab);
        Select(tab);
        FocusRequest++;
        return tab;
    }

    /// <summary>The cookies and site data of the private profile go when its last tab does.</summary>
    private void ReleasePrivateTab(Tab tab)
    {
        if (!tab.IsPrivate) return;
        if (Tabs.Any(t => t != tab && t.IsPrivate) || (PeekTab is { IsPrivate: true } && !ReferenceEquals(PeekTab, tab)))
            return;
        (tab.Host ?? _lastPrivateHost)?.WipeSiteData();
        _lastPrivateHost = null;
    }
}
