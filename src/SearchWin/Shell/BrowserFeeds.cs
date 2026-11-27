using SearchWin.LiveFolders;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Live folders (a pin folder that follows an RSS or Atom feed and refreshes on its own) and Send links to a space
/// (rules that make links from other apps open in a chosen space). Both are off until turned on.
/// </summary>
public sealed partial class Browser
{
    public bool LiveFoldersEnabled => Extras.LiveFolders && PinFoldersEnabled;

    public LiveFolder? LiveFor(PinFolder folder) => LiveFoldersEnabled ? Feeds.For(folder.Id) : null;

    /// <summary>Makes a pin folder follow a feed. The first fetch happens at once.</summary>
    public async Task<LiveFolder?> FollowFeedAsync(PinFolder folder, string typed)
    {
        if (!LiveFoldersEnabled || !PinFolders.Contains(folder) || FeedParser.Address(typed) is not { } url) return null;
        var live = Feeds.Follow(folder.Id, url, folder.Name);
        await Feeds.RefreshAsync(live, DateTimeOffset.UtcNow);
        ExtrasChanged?.Invoke();
        return live;
    }

    public void UnfollowFeed(PinFolder folder)
    {
        if (Feeds.Forget(folder.Id)) ExtrasChanged?.Invoke();
    }

    /// <summary>Called on a timer: feeds that are due are fetched. Nothing is fetched while the feature is off.</summary>
    public async Task RefreshFeedsAsync()
    {
        if (!LiveFoldersEnabled || _feeds is null && !System.IO.File.Exists(System.IO.Path.Combine(_storeRoot, "livefolders.json"))) return;
        await Feeds.RefreshDueAsync(DateTimeOffset.UtcNow);
        ExtrasChanged?.Invoke();
    }

    public Tab OpenFeedItem(FeedItem item) => NewTab(new Uri(item.Link));

    // ---- Send links to a space ----

    public bool SpaceRoutesEnabled => Extras.SpaceRoutes && SpacesEnabled;

    /// <summary>The rule table for Settings: site, and the space it sends to.</summary>
    public IReadOnlyList<SpaceRouteRule> Routes => Extras.Routes;

    public bool AddRoute(string typedSite, Guid space)
    {
        if (SpaceRoutes.SiteOf(typedSite) is not { } site || SpaceById(space) is null) return false;
        Extras.Routes.RemoveAll(r => r.Site == site);
        Extras.Routes.Add(new SpaceRouteRule { Site = site, Space = space });
        _settingsStore.Save();
        ExtrasChanged?.Invoke();
        return true;
    }

    public bool RemoveRoute(string site)
    {
        var removed = Extras.Routes.RemoveAll(r => r.Site == site) > 0;
        if (removed) { _settingsStore.Save(); ExtrasChanged?.Invoke(); }
        return removed;
    }

    /// <summary>The space a link from another app should open in, or null (rules off, no rule, or its space has gone).</summary>
    public Guid? RouteForOutsideLink(Uri url)
    {
        if (!SpaceRoutesEnabled) return null;
        return SpaceRoutes.Match(url, Extras.Routes) is { } rule && SpaceById(rule.Space) is not null ? rule.Space : null;
    }
}
