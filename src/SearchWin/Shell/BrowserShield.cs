using SearchWin.Shield;

namespace SearchWin.Shell;

/// <summary>
/// Shield's side of the browser: preparing it at launch, and the per-site pause.
/// </summary>
public sealed partial class Browser
{
    /// <summary>
    /// The list is prepared in the background at launch. A page that starts loading before it is ready
    /// would make its first requests without it, so the first loads wait for it, a second at most.
    /// </summary>
    private void PrepareShield()
    {
        Blocker.BeginPreparing();
        Task.Run(() =>
        {
            try
            {
                // Touch what the first page needs so it is not built on the UI thread.
                _ = ShieldMatcher.Default.IsListed("doubleclick.net");
                _ = Tabs_PageScriptsWarmup();
                Blocker.MarkReady();
            }
            catch (Exception ex)
            {
                Blocker.MarkReady(ex.Message);
            }
        });
    }

    private string Tabs_PageScriptsWarmup() => SearchWin.Tabs.PageScripts.Shield(Blocker);

    /// <summary>Tells every open page the Shield state changed, so its next document gets the new script.</summary>
    public void RefreshAllPageScripts()
    {
        foreach (var tab in Tabs)
            tab.Host?.RefreshPageScripts();
    }

    /// <summary>The site the front tab is on, as Shield and Hide Elements know it.</summary>
    public string ActiveSiteHost =>
        SearchWin.Curtain.CurtainStore.HostOf(ActiveTab?.Url ?? ActiveTab?.PendingUrl);

    public bool IsBlockerPausedHere => ActiveSiteHost.Length > 0 && Blocker.IsPaused(ActiveSiteHost);

    /// <summary>"Turn off blocker for this site" (and back on). Takes effect on the next navigation.</summary>
    public void ToggleShieldForActiveSite()
    {
        var host = ActiveSiteHost;
        if (host.Length == 0) return;
        Blocker.Pause(host, !Blocker.IsPaused(host));
        OnPropertyChanged(nameof(IsBlockerPausedHere));
    }
}
