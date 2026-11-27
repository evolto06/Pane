using System.IO;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using SearchWin.Assets.Scripts;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Shell;
using SearchWin.Store;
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
            _sharedEnv = await CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, null);
            return _sharedEnv;
        }
        finally
        {
            _envGate.Release();
        }
    }
}

public sealed class WebView2TabHost : ITabHost
{
    private readonly Tab _tab;
    private readonly Browser _browser;
    private readonly Panel _container;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<Task<CoreWebView2Environment>> _getEnv;
    private readonly WebView2 _webView;
    private readonly Task _initTask;
    private CoreWebView2? _core;
    private Uri? _queuedUrl;
    private bool _findScriptInjected;
    private bool _disposed;
    private readonly string _bridgeNonce = Guid.NewGuid().ToString("N");

    public WebView2 View => _webView;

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

        _container.Children.Add(_webView);
        _initTask = InitializeAsync();
    }

    public void SetVisible(bool visible)
    {
        if (_disposed) return;
        _webView.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task InitializeAsync()
    {
        try
        {
            var env = await _getEnv();
            if (_disposed) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (_disposed) return;

            _core = _webView.CoreWebView2;
            _core.Settings.AreDefaultContextMenusEnabled = true;
            _core.Settings.AreDevToolsEnabled = true;
            _core.Settings.IsStatusBarEnabled = false;

            _core.NavigationStarting += OnNavigationStarting;
            _core.SourceChanged += OnSourceChanged;
            _core.HistoryChanged += OnHistoryChanged;
            _core.DocumentTitleChanged += OnDocumentTitleChanged;
            _core.NavigationCompleted += OnNavigationCompleted;
            _core.FaviconChanged += OnFaviconChanged;
            _core.NewWindowRequested += OnNewWindowRequested;
            _core.WebMessageReceived += OnWebMessageReceived;

            // The page key bridge handles every shortcut, so Chromium's own accelerators
            // (Ctrl+P, Ctrl+R, Alt+Left, ...) are turned off to avoid running a command twice.
            _core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            var keyScript = ScriptLoader.Load("page_keys.js")
                .Replace("__TABLE__", JsonSerializer.Serialize(Commands.BridgeNames()))
                .Replace("__NONCE__", _bridgeNonce);
            await _core.AddScriptToExecuteOnDocumentCreatedAsync(keyScript);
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
        }

        _dispatcher.TryEnqueue(() =>
        {
            _tab.IsLoading = true;
            _tab.LoadProgress = 0.25;
            _tab.FailureMessage = null;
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

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        _dispatcher.TryEnqueue(() =>
        {
            _tab.IsLoading = false;
            _tab.LoadProgress = 1.0;
            _tab.CanGoBack = sender.CanGoBack;
            _tab.CanGoForward = sender.CanGoForward;

            if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                Uri.TryCreate(sender.Source, UriKind.Absolute, out var failedUri);
                _browser.OnNavigationFailed(_tab, failedUri ?? _tab.Url, $"Page failed to load ({args.WebErrorStatus}).");
            }
        });
    }

    private async void OnFaviconChanged(CoreWebView2 sender, object args)
    {
        if (string.IsNullOrWhiteSpace(sender.FaviconUri)) return;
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
            args.Handled = true;
            return;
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
                    args.Handled = true;
                }
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("nonce", out var n) || n.GetString() != _bridgeNonce) return;
            if (!root.TryGetProperty("type", out var t) || t.GetString() != "key") return;
            var combo = root.TryGetProperty("combo", out var c) ? c.GetString() : null;
            if (combo is null) return;

            var cmd = Commands.MatchBridgeName(combo);
            if (cmd is not null)
                _dispatcher.TryEnqueue(() => cmd.Execute(_browser));
        }
        catch (JsonException)
        {
            // Not one of ours.
        }
    }

    public void Navigate(Uri url)
    {
        if (_disposed) return;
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
        _core.Navigate(Address.Format(url));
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
