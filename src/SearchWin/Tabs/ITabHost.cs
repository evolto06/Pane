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
}

public interface ITabHostFactory
{
    int CreatedCount { get; }
    ITabHost CreateHost(Tab tab);
}
