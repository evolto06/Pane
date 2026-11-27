using SearchWin.Design;

namespace SearchWin.Tabs;

public sealed record FindPageResult(int Count, int Index);

/// <summary>
/// Abstraction over WebView2 lifecycle for a single tab so Browser logic
/// can be verified deterministically in xUnit without a live HWND.
/// </summary>
public interface ITabHost : IDisposable
{
    void Navigate(Uri url);
    void Reload(bool bypassCache = false);
    void Stop();
    void GoBack();
    void GoForward();
    void FocusPage();
    void Print();
    Task<FindPageResult> FindAsync(string query, bool forward, bool findNext);
    Task ClearFindAsync();

    // Phase 2. Default members keep simple hosts (tests) small.

    /// <summary>Runs a script in the page and returns the raw JSON result, or null.</summary>
    Task<string?> RunScriptAsync(string script) => Task.FromResult<string?>(null);

    /// <summary>Re-registers the document-created scripts (Shield, Hide Elements) with current data.</summary>
    void RefreshPageScripts() { }

    /// <summary>Applies Appearance to the page's prefers-color-scheme, with no reload.</summary>
    void ApplyColorScheme(AppearanceMode mode) { }

    /// <summary>Background tabs get a Low memory target, the visible one Normal.</summary>
    void SetBackground(bool background) { }

    /// <summary>First stage of sleep: CoreWebView2.TrySuspendAsync.</summary>
    Task SuspendAsync() => Task.CompletedTask;

    void Resume() { }

    /// <summary>A PNG of the page (CapturePreviewAsync), or null.</summary>
    Task<byte[]?> CapturePreviewAsync() => Task.FromResult<byte[]?>(null);

    /// <summary>The secret the page scripts sign their messages with.</summary>
    string BridgeNonce => "";

    bool CanGoBackNow => false;
    bool CanGoForwardNow => false;

    // Phase 3.

    /// <summary>Wipes the cookies and site data of the host's profile (the last private tab closing).</summary>
    void WipeSiteData() { }

    // Phase 4.

    /// <summary>Runs a script as if a key had just been pressed in the page (picture-in-picture needs that) and returns its result.</summary>
    Task<string?> RunScriptWithGestureAsync(string script) => RunScriptAsync(script);

    /// <summary>The page zoom: 1.0 is 100 percent.</summary>
    double Zoom { get => 1.0; set { } }

    /// <summary>A PNG of the whole page, or of a region of it (x, y, width, height in page pixels from its top left), or null.</summary>
    Task<byte[]?> CapturePageAsync(bool wholePage, double[]? region = null) => Task.FromResult<byte[]?>(null);
}

public interface ITabHostFactory
{
    int CreatedCount { get; }
    ITabHost CreateHost(Tab tab);

    /// <summary>Removes a space's own profile and the data in it (the space was deleted).</summary>
    void DeleteProfile(string name) { }
}
