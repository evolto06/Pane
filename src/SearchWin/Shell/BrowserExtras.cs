using SearchWin.Curtain;
using SearchWin.Dusk;
using SearchWin.Extensions;
using SearchWin.LiveFolders;
using SearchWin.Passwords;
using SearchWin.Permissions;
using SearchWin.Popups;
using SearchWin.SiteStyles;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Phase 4: the switches, and the stores behind them. Every feature is off until it is turned on in Settings,
/// except the site card and the updater, and a store is not even opened until its feature is first used, so
/// with everything off the app reads and writes nothing it did not before.
/// </summary>
public sealed partial class Browser
{
    /// <summary>The script slots the host registers for each page (a slot whose feature is off holds an empty script).</summary>
    public const string SlotDusk = "dusk", SlotSiteStyles = "styles", SlotForms = "forms";

    private DuskStore? _duskSites;
    private SiteStylesStore? _siteStyles;
    private PermissionStore? _sitePermissions;
    private PopupSites? _popupRules;
    private LiveFolderStore? _feeds;
    private ExtensionsStore? _extensionList;
    private ExtensionManager? _extensionManager;
    private PasswordsService? _savedPasswords;

    /// <summary>Raised after a Phase 4 switch or one of its lists changed, so the window redraws what it shows.</summary>
    public event Action? ExtrasChanged;

    public ExtrasSettings Extras => Settings.Extras;

    /// <summary>Whether the feature behind a command, by its key, is on: a Phase 3 organizing feature or a Phase 4 one.</summary>
    public bool FeatureOn(string key) => GetOrganizing(key) || Extras.Get(key);

    public bool GetExtra(string key) => Extras.Get(key);

    /// <summary>Turns one Phase 4 feature on or off. It is written to settings.json and takes effect at once.</summary>
    public bool SetExtra(string key, bool on)
    {
        if (!Extras.Set(key, on)) return false;
        _settingsStore.Save();

        // Pages get (or lose) their scripts and shortcut keys from their next document.
        RefreshAllPageScripts();
        if (key == "extensions") _ = SyncExtensionsAsync();
        if (key == "passwords" && !on) ClearPasswordUi();
        if (key == "liveFolders") OnPropertyChanged(nameof(Extras));
        OnPropertyChanged(nameof(Settings));
        ExtrasChanged?.Invoke();
        return true;
    }

    public DuskStore DuskSites => _duskSites ??= NewDusk();
    public SiteStylesStore Styles => _siteStyles ??= NewStyles();
    public PermissionStore SitePermissions => _sitePermissions ??= new PermissionStore(_storeRoot);
    public PopupSites PopupRules => _popupRules ??= new PopupSites(_storeRoot);
    public LiveFolderStore Feeds => _feeds ??= new LiveFolderStore(_storeRoot, _networkHandler);
    public ExtensionsStore ExtensionList => _extensionList ??= new ExtensionsStore(_storeRoot);

    public ExtensionManager ExtensionManager =>
        _extensionManager ??= new ExtensionManager(ExtensionList, ExtensionSource) { Enabled = () => Extras.Extensions };

    /// <summary>Where Chrome extensions are fetched from; the store's public update address unless a test sets another.</summary>
    public ICrxSource? ExtensionSource { get; set; }

    /// <summary>Where saved passwords live (Credential Manager unless a test sets another) and what proves it is the person.</summary>
    public ISecretStore? SecretStore { get; set; }

    public IUserVerifier? PasswordVerifier { get; set; }

    public PasswordsService SavedPasswords =>
        _savedPasswords ??= new PasswordsService(SecretStore ?? new PasswordVaultSecretStore(), PasswordVerifier);

    private DuskStore NewDusk()
    {
        var store = new DuskStore(_storeRoot);
        store.Changed += RefreshAllPageScripts;
        return store;
    }

    private SiteStylesStore NewStyles()
    {
        var store = new SiteStylesStore(_storeRoot);
        store.Changed += RefreshAllPageScripts;
        return store;
    }

    /// <summary>
    /// The Phase 4 scripts for a page, by slot. A feature that is off gives an empty script, which registers
    /// nothing, so a page is exactly what it was before the feature existed.
    /// </summary>
    public IReadOnlyDictionary<string, string> BuildExtraScripts(string nonce) => new Dictionary<string, string>
    {
        [SlotDusk] = Extras.Dusk ? PageScripts.Dusk(DuskSites) : "",
        [SlotSiteStyles] = Extras.SiteStyles ? PageScripts.SiteStyles(Styles) : "",
        [SlotForms] = Extras.Passwords ? PageScripts.Forms(nonce) : ""
    };

    /// <summary>The site the front tab is on: its host, lower case, without www ("" for an app page).</summary>
    public string ActiveSite => CurtainStore.HostOf(ActiveTab?.Url ?? ActiveTab?.PendingUrl);

    // ---- Darken this site (Ctrl+Shift+D) ----

    public bool IsActiveDark => Extras.Dusk && ActiveSite.Length > 0 && DuskSites.IsDark(ActiveSite);

    /// <summary>Darkens or lightens the front site. Remembered per site; applied at once to every open page of it.</summary>
    public bool ToggleDusk()
    {
        if (!Extras.Dusk || ActiveSite is not { Length: > 0 } site) return false;
        var dark = DuskSites.Set(site, !DuskSites.IsDark(site));
        var script = PageScripts.Dusk(DuskSites);
        foreach (var tab in Tabs.Where(t => t.Host is not null && CurtainStore.HostOf(t.Url) == site))
            _ = tab.Host!.RunScriptAsync(script);
        OnPropertyChanged(nameof(IsActiveDark));
        return dark;
    }

    /// <summary>Raised to start a capture; the window takes the picture (it knows where the page is) and copies it.</summary>
    public event Action<SearchWin.Capture.CaptureMode>? CaptureRequested;

    public void RequestCapture(SearchWin.Capture.CaptureMode mode)
    {
        if (Extras.Capture && ActiveTab?.Host is not null) CaptureRequested?.Invoke(mode);
    }

    /// <summary>Raised to open the site card (also by a click on the tab's icon).</summary>
    public event Action? SiteCardRequested;

    public void RequestSiteCard()
    {
        if (Extras.SiteCard && ActiveTab is not null) SiteCardRequested?.Invoke();
    }

    // ---- Float video (Ctrl+Shift+P) ----

    /// <summary>Puts the largest playing video into picture-in-picture, or brings it back. Returns what the page said.</summary>
    public async Task<string?> ToggleFloatAsync()
    {
        if (!Extras.FloatVideo || ActiveTab?.Host is not { } host) return null;
        return await host.RunScriptWithGestureAsync(PageScripts.Float());
    }

    // ---- Site styles ----

    /// <summary>Raised to open the CSS editor for a site.</summary>
    public event Action<string>? SiteStyleEditorRequested;

    /// <summary>"Edit site style…" for the front site.</summary>
    public bool EditSiteStyle()
    {
        if (!Extras.SiteStyles || ActiveSite is not { Length: > 0 } site) return false;
        SiteStyleEditorRequested?.Invoke(site);
        return true;
    }

    /// <summary>Keeps a site's CSS and applies it to every open page of the site without a reload.</summary>
    public void SaveSiteStyle(string site, string css, bool off)
    {
        if (!Extras.SiteStyles) return;
        Styles.Put(site, css, off);
        var live = Styles.Find(site) is { Off: false } s ? s.Css : "";
        var script = PageScripts.SiteStyles(Styles) + ";window.__searchWinApplySiteStyle(" + System.Text.Json.JsonSerializer.Serialize(live) + ");";
        foreach (var tab in Tabs.Where(t => t.Host is not null && CurtainStore.HostOf(t.Url) == site))
            _ = tab.Host!.RunScriptAsync(script);
    }
}
