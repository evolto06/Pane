using SearchWin.Capture;
using SearchWin.Passwords;
using SearchWin.Permissions;
using SearchWin.Popups;
using SearchWin.Shield;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// The site card (the tab's icon, with the connection, zoom and permissions), blocked pop-ups and Capture.
/// </summary>
public sealed partial class Browser
{
    // ---- Blocked pop-ups ----

    /// <summary>
    /// A page asked for a window with no click or key just before it. With Blocked pop-ups on it is noted for
    /// the tab (the last few) so a note beside the title can offer it, and it opens anyway only on a site the
    /// person chose Always Allow for. With the setting off it is refused as it always was. Returns whether it may open.
    /// </summary>
    private bool PopupAllowedWithoutGesture(Tab opener, string uriString)
    {
        if (!Extras.BlockedPopups) return false;

        var site = FillPolicy.SiteOf(opener.Url);
        if (site is not null && PopupRules.IsAllowed(site)) return true;

        Uri.TryCreate(uriString, UriKind.Absolute, out var target);
        opener.BlockedPopups = PopupSites.Remember(opener.BlockedPopups, new BlockedPopup(Guid.NewGuid(), PopupSites.Openable(target)));
        ExtrasChanged?.Invoke();
        return false;
    }

    /// <summary>For the page host: a window was asked for without a gesture. True only when it may open anyway.</summary>
    public bool HandleNewWindowRequestNoGesture(Tab opener, string uriString) => PopupAllowedWithoutGesture(opener, uriString);

    /// <summary>Open from the note: as if the link had been clicked. Only a web address; anything else is dropped.</summary>
    public Tab? OpenBlockedPopup(Tab tab, BlockedPopup popup)
    {
        tab.BlockedPopups = tab.BlockedPopups.Where(p => p.Id != popup.Id).ToList();
        ExtrasChanged?.Invoke();
        return PopupSites.Openable(popup.Url) is { } url ? HandleNewWindowRequest(tab, url.AbsoluteUri, isUserInitiated: true) : null;
    }

    /// <summary>Always Allow for the page's site: its own pages may open windows without a click. Clears the note.</summary>
    public void AlwaysAllowPopups(Tab tab)
    {
        if (FillPolicy.SiteOf(tab.Url) is { } site) PopupRules.Allow(site, true);
        tab.BlockedPopups = [];
        ExtrasChanged?.Invoke();
    }

    // ---- Permissions (camera, microphone, location, notifications) ----

    /// <summary>Asks the person once for a site and a kind: true to allow, false to refuse, null for no answer.</summary>
    public Func<string, PermissionKind, Task<bool?>>? PermissionPrompt { get; set; }

    /// <summary>
    /// A page asked to use a permission. A site is asked once; the answer is saved and applied without asking
    /// again (a private tab's answer is kept for the session only). Null means the browser is not deciding
    /// (the site card is off) and WebView2's own handling stands.
    /// </summary>
    public async Task<bool?> DecidePermissionAsync(Tab tab, Uri? origin, PermissionKind kind)
    {
        if (!Extras.SiteCard) return null;
        var host = PermissionHost(origin);
        if (host.Length == 0) return null;
        return await SitePermissions.DecideAsync(host, kind, tab.IsPrivate,
            async () => PermissionPrompt is null ? null : await PermissionPrompt(host, kind));
    }

    public static string PermissionHost(Uri? origin) =>
        origin is { IsAbsoluteUri: true, Scheme: "http" or "https" } ? origin.Host.ToLowerInvariant() : "";

    // ---- The site card ----

    public SiteCardInfo? DescribeActiveSite()
    {
        if (!Extras.SiteCard || ActiveTab is not { } tab) return null;
        var url = tab.Url ?? tab.PendingUrl;
        if (url is null) return null;
        var host = PermissionHost(url);
        var answers = host.Length == 0
            ? new Dictionary<PermissionKind, PermissionAnswer>()
            : Enum.GetValues<PermissionKind>().ToDictionary(k => k, k => SitePermissions.Get(host, k, tab.IsPrivate));
        return new SiteCardInfo(tab.DisplayHost, SiteCard.ConnectionOf(url), SearchWin.Omnibox.Address.Format(url), tab.Host?.Zoom ?? 1.0, answers);
    }


    /// <summary>Changes what a site may use (from the card). Ask forgets the answer.</summary>
    public void SetSitePermission(Tab tab, PermissionKind kind, PermissionAnswer answer)
    {
        var host = PermissionHost(tab.Url ?? tab.PendingUrl);
        if (host.Length == 0) return;
        SitePermissions.Set(host, kind, answer, tab.IsPrivate);
        ExtrasChanged?.Invoke();
    }

    public const double MinZoom = 0.25, MaxZoom = 5.0;

    public double SetZoom(double zoom)
    {
        if (ActiveTab?.Host is not { } host) return 1.0;
        host.Zoom = Math.Round(Math.Clamp(zoom, MinZoom, MaxZoom), 2);
        ExtrasChanged?.Invoke();
        return host.Zoom;
    }

    public double StepZoom(int direction) => SetZoom((ActiveTab?.Host?.Zoom ?? 1.0) + 0.1 * direction);

    // ---- Capture ----

    /// <summary>
    /// A picture of the front page: what is visible, the whole page, or a region (x, y, width, height in page
    /// pixels from its top left). Null when Capture is off or the page cannot be captured.
    /// </summary>
    public async Task<byte[]?> CaptureAsync(CaptureMode mode, double[]? region = null)
    {
        if (!Extras.Capture || ActiveTab?.Host is not { } host) return null;
        return mode switch
        {
            CaptureMode.Visible => await host.CapturePreviewAsync(),
            CaptureMode.WholePage => await host.CapturePageAsync(true),
            _ => region is { Length: 4 } ? await host.CapturePageAsync(false, region) : null
        };
    }

    /// <summary>Saves a capture to the Downloads folder (or the space's own). Returns the path.</summary>
    public string? SaveCapture(byte[] png, DateTimeOffset? now = null)
    {
        if (ActiveTab is not { } tab) return null;
        var path = DownloadPathFor(tab, CaptureNaming.FileName(now ?? DateTimeOffset.Now, tab.DisplayHost));
        System.IO.File.WriteAllBytes(path, png);
        return path;
    }
}

/// <summary>What the site card shows.</summary>
public sealed record SiteCardInfo(string Site, ConnectionKind Connection, string Address, double Zoom,
    IReadOnlyDictionary<PermissionKind, PermissionAnswer> Permissions);

public enum ConnectionKind
{
    /// <summary>An https page: drawn in the safe color.</summary>
    Secure,

    /// <summary>An http page: drawn in the unsafe color.</summary>
    Insecure,

    /// <summary>The app's own page, or a file: neither.</summary>
    Local
}

public static class SiteCard
{
    public static ConnectionKind ConnectionOf(Uri url) => url.Scheme switch
    {
        "https" => ConnectionKind.Secure,
        "http" => ConnectionKind.Insecure,
        _ => ConnectionKind.Local
    };

    public static string ConnectionText(ConnectionKind kind) => kind switch
    {
        ConnectionKind.Secure => "The connection is secure",
        ConnectionKind.Insecure => "The connection is not secure",
        _ => "Nothing is sent over the internet for this page"
    };
}
