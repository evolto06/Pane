using System.IO;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using SearchWin.Assets.Scripts;
using SearchWin.Downloads;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Shell;
using SearchWin.Store;
using Windows.Storage.Streams;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;

namespace SearchWin.Tabs;

public sealed class WebView2TabHostFactory : ITabHostFactory
{
    private readonly Func<Browser> _browserAccessor;
    private readonly Panel _hostContainer;
    private readonly DispatcherQueue _dispatcher;
    private CoreWebView2Environment? _sharedEnv;
    private readonly SemaphoreSlim _envGate = new(1, 1);

    public int CreatedCount { get; private set; }

    /// <summary>The shared environment once the first page has made it (the memory readout lists its processes).</summary>
    public CoreWebView2Environment? SharedEnvironment => _sharedEnv;

    public WebView2TabHostFactory(Func<Browser> browserAccessor, Panel hostContainer, DispatcherQueue dispatcher)
    {
        _browserAccessor = browserAccessor;
        _hostContainer = hostContainer;
        _dispatcher = dispatcher;
    }

    public ITabHost CreateHost(Tab tab)
    {
        CreatedCount++;
        return new WebView2TabHost(tab, _browserAccessor(), _hostContainer, _dispatcher, GetEnvironmentAsync);
    }

    /// <summary>
    /// A deleted space's profile goes with its sign-ins. WebView2 deletes a profile through a live
    /// object, so a hidden page is opened on it just long enough to ask.
    /// </summary>
    public async void DeleteProfile(string name)
    {
        try
        {
            var env = await GetEnvironmentAsync();
            var probe = new WebView2 { Visibility = Visibility.Collapsed };
            _hostContainer.Children.Add(probe);
            try
            {
                var options = env.CreateCoreWebView2ControllerOptions();
                options.ProfileName = name;
                options.IsInPrivateModeEnabled = false;
                await probe.EnsureCoreWebView2Async(env, options);
                probe.CoreWebView2.Profile.Delete();
            }
            finally
            {
                _hostContainer.Children.Remove(probe);
                probe.Close();
            }
        }
        catch
        {
            // The data stays on disk and is simply unused.
        }
    }

    private async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (_sharedEnv is not null)
            return _sharedEnv;

        await _envGate.WaitAsync();
        try
        {
            if (_sharedEnv is not null)
                return _sharedEnv;

            var userDataFolder = System.IO.Path.Combine(StorePaths.DefaultRootFolder(), "WebView2");
            System.IO.Directory.CreateDirectory(userDataFolder);

            // search:// is the app's own scheme (the Settings page), served from embedded assets.
            var options = new CoreWebView2EnvironmentOptions();
            // Chrome extensions (Settings > Extensions): the profile can hold them only if the environment says so.
            if (_browserAccessor().Extras.Extensions)
                options.AreBrowserExtensionsEnabled = true;
            // "Share one page process for all tabs" (read once, here: it takes effect after a restart).
            if (WebViewArguments.Build(_browserAccessor().Extras.ShareProcess) is { } arguments)
                options.AdditionalBrowserArguments = arguments;
            // The projected CustomSchemeRegistrations getter returns a copy, so adding to it registers
            // nothing; the whole list has to be assigned.
            options.CustomSchemeRegistrations = new List<CoreWebView2CustomSchemeRegistration>
            {
                new(InternalPage.Scheme) { TreatAsSecure = 1, HasAuthorityComponent = true }
            };
            _sharedEnv = await CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, options);
            return _sharedEnv;
        }
        finally
        {
            _envGate.Release();
        }
    }
}

public sealed class WebView2TabHost : ITabHost, IDocumentScriptSink
{
    private readonly Tab _tab;
    private readonly Browser _browser;
    private readonly Panel _container;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<Task<CoreWebView2Environment>> _getEnv;
    private readonly WebView2 _webView;
    private readonly Task _initTask;
    private readonly PageScriptSet _scripts = new();
    private CoreWebView2Environment? _env;
    private CoreWebView2? _core;
    private Uri? _queuedUrl;
    private Uri? _pageUri;
    private string? _browserNav;
    private bool _findScriptInjected;
    private bool _disposed;
    private int _downloads;

    public WebView2 View => _webView;
    public string BridgeNonce => _scripts.Nonce;
    public bool CanGoBackNow => _core?.CanGoBack == true;
    public bool CanGoForwardNow => _core?.CanGoForward == true;

    public WebView2TabHost(
        Tab tab,
        Browser browser,
        Panel container,
        DispatcherQueue dispatcher,
        Func<Task<CoreWebView2Environment>> getEnv)
    {
        _tab = tab;
        _browser = browser;
        _container = container;
        _dispatcher = dispatcher;
        _getEnv = getEnv;

        _webView = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = _browser.ActiveTabId == _tab.Id ? Visibility.Visible : Visibility.Collapsed
        };

        _webView.GotFocus += (_, _) => _browser.PaneFocused(_tab);
        _container.Children.Add(_webView);
        _initTask = InitializeAsync();
    }

    public void SetVisible(bool visible)
    {
        if (_disposed) return;
        _webView.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SetBackground(!visible);
    }

    private async Task InitializeAsync()
    {
        try
        {
            _env = await _getEnv();
            if (_disposed) return;
            if (_tab.IsPrivate || _tab.ProfileName is not null)
            {
                // A space with sign-ins of its own, or a private tab: a profile of its own.
                var options = _env.CreateCoreWebView2ControllerOptions();
                options.ProfileName = _tab.ProfileName ?? ProfilePolicy.PrivateName;
                options.IsInPrivateModeEnabled = _tab.IsPrivate;
                await _webView.EnsureCoreWebView2Async(_env, options);
            }
            else
            {
                await _webView.EnsureCoreWebView2Async(_env);
            }
            if (_disposed) return;

            _core = _webView.CoreWebView2;
            _core.Settings.AreDefaultContextMenusEnabled = true;
            _core.Settings.AreDevToolsEnabled = true;
            _core.Settings.IsStatusBarEnabled = false;
            // The app has its own save-and-fill flow (Passwords); Chromium's must not compete with it
            // or keep credentials anywhere but Credential Manager.
            _core.Settings.IsPasswordAutosaveEnabled = false;

            _core.NavigationStarting += OnNavigationStarting;
            _core.SourceChanged += OnSourceChanged;
            _core.HistoryChanged += OnHistoryChanged;
            _core.DocumentTitleChanged += OnDocumentTitleChanged;
            _core.NavigationCompleted += OnNavigationCompleted;
            _core.DOMContentLoaded += OnDomContentLoaded;
            _core.FaviconChanged += OnFaviconChanged;
            _core.NewWindowRequested += OnNewWindowRequested;
            _core.WebMessageReceived += OnWebMessageReceived;
            _core.IsDocumentPlayingAudioChanged += OnAudioChanged;
            _core.DownloadStarting += OnDownloadStarting;
            _core.PermissionRequested += OnPermissionRequested;
            _browser.OnProfileReady(_core.Profile.ProfileName, new SearchWin.Extensions.WebView2ExtensionRuntime(_core.Profile));

            // Shield: every request passes through here; a blocked one gets an empty 403.
            _core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            // "*" does not match custom schemes: the app's own pages need a filter of their own.
            _core.AddWebResourceRequestedFilter(InternalPage.Scheme + "://*", CoreWebView2WebResourceContext.All);
            _core.WebResourceRequested += OnWebResourceRequested;

            // The page key bridge handles every shortcut, so Chromium's own accelerators
            // (Ctrl+P, Ctrl+R, Alt+Left, ...) are turned off to avoid running a command twice.
            _core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            ApplyColorScheme(_browser.Appearance);
            await _scripts.InstallAllAsync(this, _browser.Blocker, _browser.Veils, _browser.PeekEnabled, _browser.FeatureOn, _browser.BuildExtraScripts);
            if (_disposed) return;

            if (_queuedUrl is not null)
            {
                var target = _queuedUrl;
                _queuedUrl = null;
                NavigateCore(target);
            }
        }
        catch (Exception ex)
        {
            _dispatcher.TryEnqueue(() => _browser.OnNavigationFailed(_tab, _tab.Url, ex.Message));
        }
    }

    // ---- document-created scripts ----

    public Task<string> AddDocumentCreatedAsync(string script) =>
        _core is null ? Task.FromResult("") : _core.AddScriptToExecuteOnDocumentCreatedAsync(script).AsTask();

    public void RemoveDocumentCreated(string id)
    {
        if (!string.IsNullOrEmpty(id)) _core?.RemoveScriptToExecuteOnDocumentCreated(id);
    }

    public void RefreshPageScripts()
    {
        if (_core is null || _disposed) return;
        _ = RefreshScriptsSafeAsync();
    }

    private async Task RefreshScriptsSafeAsync()
    {
        try { await _scripts.RefreshAsync(this, _browser.Blocker, _browser.Veils, _browser.PeekEnabled, _browser.FeatureOn, _browser.BuildExtraScripts); }
        catch { }
    }

    // ---- requests ----

    private void OnWebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (_env is null || !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri)) return;

        if (InternalPagePolicy.IsInternal(uri))
        {
            ServeInternal(args, uri);
            return;
        }

        if (uri.Scheme is not ("http" or "https")) return;

        // The page itself is never blocked, only what it asks for.
        if (args.ResourceContext == CoreWebView2WebResourceContext.Document &&
            _pageUri is not null && InternalPagePolicy.SameAddress(uri, _pageUri))
            return;

        if (_browser.Blocker.ShouldBlock(uri, _pageUri))
            args.Response = _env.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    private void ServeInternal(CoreWebView2WebResourceRequestedEventArgs args, Uri uri)
    {
        var env = _env!;
        // Only an internal page (or the browser's own navigation to one) is served its assets: a web page
        // that fetches or frames search:// gets a 403.
        if (!InternalPagePolicy.AllowsRequest(uri, _pageUri))
        {
            args.Response = env.CreateWebResourceResponse(null, 403, "Refused", "");
            return;
        }

        var page = InternalPageServer.TryGet(uri);
        if (page is null)
        {
            args.Response = env.CreateWebResourceResponse(null, 404, "Not found", "");
            return;
        }

        var headers = $"Content-Type: {page.ContentType}\r\nCache-Control: no-store\r\n" +
                      $"Content-Security-Policy: {InternalPageServer.PolicyFor(uri)}";
        args.Response = env.CreateWebResourceResponse(new MemoryStream(page.Body).AsRandomAccessStream(), 200, "OK", headers);
    }

    private bool ConsumeBrowserNavigation(Uri target)
    {
        var expected = _browserNav;
        if (expected is null || !Uri.TryCreate(expected, UriKind.Absolute, out var want)) return false;
        if (!InternalPagePolicy.SameAddress(want, target)) return false;
        _browserNav = null;
        return true;
    }

    // ---- navigation events ----

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        _findScriptInjected = false;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
        {
            var reachable = Address.Reachable(uri);
            if (reachable is not null)
            {
                args.Cancel = true;
                _dispatcher.TryEnqueue(() => Navigate(reachable));
                return;
            }

            // A page loaded from the web can't open the app's own pages; the browser itself can.
            var byBrowser = InternalPagePolicy.IsInternal(uri) && ConsumeBrowserNavigation(uri);
            if (!InternalPagePolicy.AllowsNavigation(uri, _pageUri, byBrowser))
            {
                args.Cancel = true;
                return;
            }
            _pageUri = uri;
        }

        _dispatcher.TryEnqueue(() =>
        {
            _tab.IsLoading = true;
            _tab.LoadProgress = 0.25;
            _tab.FailureMessage = null;
            _tab.IsReading = false;
            _tab.IsPicking = false;
            _tab.HasUnsentText = false;
            _tab.InCall = false;
        });
    }

    private void OnSourceChanged(CoreWebView2 sender, CoreWebView2SourceChangedEventArgs args)
    {
        if (Uri.TryCreate(sender.Source, UriKind.Absolute, out var uri) &&
            !string.Equals(uri.OriginalString, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            _dispatcher.TryEnqueue(() => _browser.OnNavigationCommitted(_tab, uri));
        }
    }

    private void OnHistoryChanged(CoreWebView2 sender, object args)
    {
        _dispatcher.TryEnqueue(() =>
        {
            _tab.CanGoBack = sender.CanGoBack;
            _tab.CanGoForward = sender.CanGoForward;
        });
    }

    private void OnDocumentTitleChanged(CoreWebView2 sender, object args)
    {
        var title = sender.DocumentTitle ?? "";
        _dispatcher.TryEnqueue(() => _browser.OnTitleChanged(_tab, title));
    }

    private void OnDomContentLoaded(CoreWebView2 sender, CoreWebView2DOMContentLoadedEventArgs args)
    {
        if (Math.Abs(_zoom - 1.0) > 0.001) Zoom = _zoom;
        // The woken page has something to show: its picture goes.
        _dispatcher.TryEnqueue(() =>
        {
            if (_tab.IsAsleep) _tab.FinishWake();
        });
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        _dispatcher.TryEnqueue(() =>
        {
            _tab.IsLoading = false;
            _tab.LoadProgress = 1.0;
            _tab.CanGoBack = sender.CanGoBack;
            _tab.CanGoForward = sender.CanGoForward;
            if (_tab.IsAsleep) _tab.FinishWake();

            if (args.IsSuccess && _tab.PendingScroll is { } scroll)
            {
                _tab.PendingScroll = null;
                var x = scroll.X.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var y = scroll.Y.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _ = RunScriptAsync($"window.scrollTo({x},{y})");
            }

            if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                Uri.TryCreate(sender.Source, UriKind.Absolute, out var failedUri);
                _browser.OnNavigationFailed(_tab, failedUri ?? _tab.Url, $"Page failed to load ({args.WebErrorStatus}).");
            }
        });
    }

    private async void OnFaviconChanged(CoreWebView2 sender, object args)
    {
        if (string.IsNullOrWhiteSpace(sender.FaviconUri) || _tab.IsPrivate) return;
        try
        {
            // Keep a local PNG per host so restored tabs show their icon without touching the network.
            var host = Uri.TryCreate(sender.Source, UriKind.Absolute, out var source) ? source.Host : "";
            if (string.IsNullOrEmpty(host)) return;

            using var stream = await sender.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            using var memory = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(memory);
            if (memory.Length == 0 || _disposed) return;

            var saved = _browser.Favicons.Save(host, memory.ToArray());
            _dispatcher.TryEnqueue(() =>
            {
                if (_tab.Url?.Host == host)
                    _tab.Favicon = saved.AbsoluteUri;
            });
        }
        catch
        {
            // A missing icon just leaves the monogram.
        }
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        if (!args.IsUserInitiated)
        {
            // No click or key just before it: refused, unless the site was set to Always Allow.
            var asked = args.Uri ?? "";
            var allow = _browser.HandleNewWindowRequestNoGesture(_tab, asked);
            if (!allow)
            {
                args.Handled = true;
                return;
            }
        }

        var deferral = args.GetDeferral();
        var uri = args.Uri ?? "";
        _dispatcher.TryEnqueue(async () =>
        {
            try
            {
                var created = _browser.HandleNewWindowRequest(_tab, uri, isUserInitiated: true);
                if (created is not null)
                {
                    if (_browser.EnsureHost(created) is WebView2TabHost newHost)
                    {
                        await newHost._initTask;
                        if (newHost._core is not null)
                            args.NewWindow = newHost._core;
                    }
                }
                // Refused (a web page opening search://) or made: either way no stray window.
                args.Handled = true;
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private void OnPermissionRequested(CoreWebView2 sender, CoreWebView2PermissionRequestedEventArgs args)
    {
        SearchWin.Permissions.PermissionKind? kind = args.PermissionKind switch
        {
            CoreWebView2PermissionKind.Camera => SearchWin.Permissions.PermissionKind.Camera,
            CoreWebView2PermissionKind.Microphone => SearchWin.Permissions.PermissionKind.Microphone,
            CoreWebView2PermissionKind.Geolocation => SearchWin.Permissions.PermissionKind.Location,
            CoreWebView2PermissionKind.Notifications => SearchWin.Permissions.PermissionKind.Notifications,
            _ => null
        };
        if (kind is null || !_browser.Extras.SiteCard || !Uri.TryCreate(args.Uri, UriKind.Absolute, out var origin)) return;

        // One question per site and kind; the answer is kept and applied without asking again.
        var deferral = args.GetDeferral();
        _dispatcher.TryEnqueue(async () =>
        {
            try
            {
                var allowed = await _browser.DecidePermissionAsync(_tab, origin, kind.Value);
                if (allowed is { } yes)
                    args.State = yes ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    // ---- state the sleeping rules look at ----

    private void OnAudioChanged(CoreWebView2 sender, object args)
    {
        var playing = sender.IsDocumentPlayingAudio;
        _dispatcher.TryEnqueue(() => _tab.IsAudible = playing);
    }

    private void OnDownloadStarting(CoreWebView2 sender, CoreWebView2DownloadStartingEventArgs args)
    {
        var op = args.DownloadOperation;
        _downloads++;
        _dispatcher.TryEnqueue(() => _tab.IsDownloading = true);
        op.StateChanged += (o, _) =>
        {
            if (o.State == CoreWebView2DownloadState.InProgress) return;
            _downloads = Math.Max(0, _downloads - 1);
            _dispatcher.TryEnqueue(() => _tab.IsDownloading = _downloads > 0);
        };

        // With the downloads list on, the file goes to the Downloads folder (or the space's own) and
        // the browser shows it itself; with it off WebView2 handles it as before.
        if (!_browser.DownloadsEnabled) return;
        var suggested = System.IO.Path.GetFileName(args.ResultFilePath ?? "");
        var path = _browser.DownloadPathFor(_tab, string.IsNullOrWhiteSpace(suggested) ? "download" : suggested);
        args.ResultFilePath = path;
        args.Handled = true;
        _browser.TrackDownload(_tab, new WebView2Download(op), path);
    }

    // ---- messages from page scripts ----

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

            // The Settings page talks to the host, and only that page.
            if (type == "settings")
            {
                Uri.TryCreate(args.Source, UriKind.Absolute, out var source);
                if (!InternalPagePolicy.MayChangeSettings(source)) return;
                var clone = root.Clone();
                _dispatcher.TryEnqueue(() =>
                {
                    var state = _browser.HandleSettingsMessage(clone);
                    if (_core is not null && !_disposed) _core.PostWebMessageAsJson(state);
                });
                return;
            }

            // So do the History and Bookmarks pages, each only for itself.
            if (type is "history" or "bookmarks")
            {
                Uri.TryCreate(args.Source, UriKind.Absolute, out var from);
                if (!InternalPagePolicy.MayTalkAs(type, from)) return;
                var message = root.Clone();
                _dispatcher.TryEnqueue(() =>
                {
                    var state = type == "history"
                        ? _browser.HandleHistoryMessage(message)
                        : _browser.HandleBookmarksMessage(message);
                    if (_core is not null && !_disposed) _core.PostWebMessageAsJson(state);
                });
                return;
            }

            if (!root.TryGetProperty("nonce", out var n) || n.GetString() != _scripts.Nonce) return;

            if (type == "key")
            {
                var combo = root.TryGetProperty("combo", out var c) ? c.GetString() : null;
                if (combo is null) return;
                var cmd = Commands.MatchBridgeName(combo);
                if (cmd is not null)
                    _dispatcher.TryEnqueue(() => cmd.Execute(_browser));
                return;
            }

            var copy = root.Clone();
            _dispatcher.TryEnqueue(() => _browser.HandlePageMessage(_tab, copy));
        }
        catch (JsonException)
        {
            // Not one of ours.
        }
    }

    // ---- ITabHost ----

    public void Navigate(Uri url)
    {
        if (_disposed) return;
        _browserNav = Address.Format(url);
        if (_core is null)
        {
            _queuedUrl = url;
            return;
        }
        NavigateCore(url);
    }

    private void NavigateCore(Uri url)
    {
        if (_core is null) return;
        // The first loads of a launch wait for Shield, a second at most.
        _browser.Blocker.WhenReady(() => _dispatcher.TryEnqueue(() =>
        {
            if (_core is not null && !_disposed)
                _core.Navigate(Address.Format(url));
        }));
    }

    public void Reload(bool bypassCache = false)
    {
        if (_core is null || _disposed) return;
        if (bypassCache)
            _ = _core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        else
            _core.Reload();
    }

    public void Stop() => _core?.Stop();
    public void GoBack() { if (_core?.CanGoBack == true) _core.GoBack(); }
    public void GoForward() { if (_core?.CanGoForward == true) _core.GoForward(); }
    public void FocusPage() => _webView.Focus(FocusState.Programmatic);
    public void Print() => _core?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);

    public async Task<string?> RunScriptAsync(string script)
    {
        if (_core is null || _disposed) return null;
        try { return await _core.ExecuteScriptAsync(script); }
        catch { return null; }
    }

    /// <summary>Appearance sets the page's prefers-color-scheme with no reload.</summary>
    public void ApplyColorScheme(AppearanceMode mode)
    {
        if (_core is null || _disposed) return;
        try
        {
            _core.Profile.PreferredColorScheme = mode switch
            {
                AppearanceMode.Light => CoreWebView2PreferredColorScheme.Light,
                AppearanceMode.Dark => CoreWebView2PreferredColorScheme.Dark,
                _ => CoreWebView2PreferredColorScheme.Auto
            };
        }
        catch { }
    }

    public void SetBackground(bool background)
    {
        if (_core is null || _disposed) return;
        try
        {
            _core.MemoryUsageTargetLevel = background
                ? CoreWebView2MemoryUsageTargetLevel.Low
                : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }
    }

    /// <summary>Cookies and site data of this profile go (the last private tab closing).</summary>
    public void WipeSiteData()
    {
        if (_core is null || _disposed) return;
        try
        {
            _core.CookieManager.DeleteAllCookies();
            _ = _core.Profile.ClearBrowsingDataAsync();
        }
        catch
        {
            // The InPrivate profile is dropped with its last page anyway.
        }
    }

    /// <summary>Puts the page into a pane of the layout grid, or gives it the whole stage.</summary>
    public void Place(int row, int column, Thickness margin, int span = 1)
    {
        if (_disposed) return;
        Microsoft.UI.Xaml.Controls.Grid.SetRow(_webView, row);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(_webView, column);
        Microsoft.UI.Xaml.Controls.Grid.SetRowSpan(_webView, span);
        Microsoft.UI.Xaml.Controls.Grid.SetColumnSpan(_webView, span);
        _webView.Margin = margin;
    }

    public async Task SuspendAsync()
    {
        if (_core is null || _disposed) return;
        try { await _core.TrySuspendAsync(); }
        catch { }
    }

    public void Resume()
    {
        if (_core is null || _disposed) return;
        try { if (_core.IsSuspended) _core.Resume(); }
        catch { }
    }

    /// <summary>Runs a script as if the person had just pressed a key: DevTools Runtime.evaluate with userGesture.</summary>
    public async Task<string?> RunScriptWithGestureAsync(string script)
    {
        if (_core is null || _disposed) return null;
        try
        {
            var parameters = JsonSerializer.Serialize(new { expression = script, userGesture = true, awaitPromise = true, returnByValue = true });
            var json = await _core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) ? v.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Page zoom by CSS zoom on the root element (the XAML WebView2 does not expose the controller's ZoomFactor),
    /// applied again to each new document of the page.
    /// </summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            _zoom = value;
            _ = RunScriptAsync($"document.documentElement.style.zoom = '{_zoom.ToString(System.Globalization.CultureInfo.InvariantCulture)}'");
        }
    }

    private double _zoom = 1.0;

    /// <summary>Page.captureScreenshot: the whole page beyond the window (captureBeyondViewport), or a clip of it.</summary>
    public async Task<byte[]?> CapturePageAsync(bool wholePage, double[]? region = null)
    {
        if (_core is null || _disposed) return null;
        try
        {
            object parameters;
            if (wholePage)
            {
                parameters = new { format = "png", captureBeyondViewport = true, fromSurface = true };
            }
            else if (region is { Length: 4 })
            {
                var scroll = await RunScriptAsync("[window.scrollX, window.scrollY]");
                using var pos = JsonDocument.Parse(scroll ?? "[0,0]");
                var sx = pos.RootElement[0].GetDouble();
                var sy = pos.RootElement[1].GetDouble();
                parameters = new
                {
                    format = "png", fromSurface = true, captureBeyondViewport = true,
                    clip = new { x = region[0] + sx, y = region[1] + sy, width = region[2], height = region[3], scale = 1 }
                };
            }
            else
            {
                return null;
            }
            var json = await _core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", JsonSerializer.Serialize(parameters));
            using var doc = JsonDocument.Parse(json);
            return Convert.FromBase64String(doc.RootElement.GetProperty("data").GetString() ?? "");
        }
        catch
        {
            return null;
        }
    }

    public async Task<byte[]?> CapturePreviewAsync()
    {
        if (_core is null || _disposed) return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await _core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            stream.Seek(0);
            using var memory = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(memory);
            return memory.Length == 0 ? null : memory.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public async Task<FindPageResult> FindAsync(string query, bool forward, bool findNext)
    {
        if (_core is null || _disposed)
            return new FindPageResult(0, 0);

        try
        {
            if (!_findScriptInjected)
            {
                var css = Palette.FindCss(_browser.Appearance);
                var script = ScriptLoader.Load("page_find.js")
                    .Replace("__FIND_MATCH__", css.Match)
                    .Replace("__FIND_CURRENT_TEXT__", css.CurrentText)
                    .Replace("__FIND_CURRENT__", css.Current);
                await _core.ExecuteScriptAsync(script);
                _findScriptInjected = true;
            }

            var action = findNext ? "step" : "find";
            var argQuery = JsonSerializer.Serialize(query);
            var argForward = forward ? "true" : "false";
            var json = await _core.ExecuteScriptAsync($"window.__searchWinFindAction('{action}', {argQuery}, {argForward});");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var count = doc.RootElement.TryGetProperty("count", out var c) ? c.GetInt32() : 0;
                var index = doc.RootElement.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
                return new FindPageResult(count, index);
            }
        }
        catch { }

        return new FindPageResult(0, 0);
    }

    public async Task ClearFindAsync()
    {
        if (_core is null || _disposed) return;
        try
        {
            if (_findScriptInjected)
                await _core.ExecuteScriptAsync("window.__searchWinFindAction('clear', '', true);");
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _dispatcher.TryEnqueue(() =>
        {
            _container.Children.Remove(_webView);
            _webView.Close();
        });
    }
}

/// <summary>One WebView2 download, as the downloads list sees it.</summary>
public sealed class WebView2Download : IDownloadOperation
{
    private readonly CoreWebView2DownloadOperation _op;

    public WebView2Download(CoreWebView2DownloadOperation op)
    {
        _op = op;
        _op.BytesReceivedChanged += (_, _) => Changed?.Invoke();
        _op.StateChanged += (_, _) => Changed?.Invoke();
    }

    public event Action? Changed;

    public string Url => _op.Uri;
    public string ResultFilePath => _op.ResultFilePath;
    public long BytesReceived => (long)_op.BytesReceived;
    public long? TotalBytes => _op.TotalBytesToReceive is { } total && total > 0 ? (long)total : null;
    public bool CanResume => _op.CanResume;

    public DownloadState State => _op.State switch
    {
        CoreWebView2DownloadState.Completed => DownloadState.Completed,
        CoreWebView2DownloadState.Interrupted => _op.InterruptReason switch
        {
            CoreWebView2DownloadInterruptReason.UserPaused => DownloadState.Paused,
            CoreWebView2DownloadInterruptReason.UserCanceled => DownloadState.Cancelled,
            _ => DownloadState.Failed
        },
        _ => DownloadState.InProgress
    };

    public void Pause() { try { _op.Pause(); } catch { } }
    public void Resume() { try { _op.Resume(); } catch { } }
    public void Cancel() { try { _op.Cancel(); } catch { } }
}
