using System.IO;
using System.Net;
using System.Net.Http;
using SearchWin.Tabs;

namespace SearchWin.Tests;

internal sealed class TempStoreFolder : IDisposable
{
    public string Path { get; }

    public TempStoreFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SearchWinTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
        catch { }
    }
}

internal sealed class MockTabHost : ITabHost
{
    public Tab Tab { get; }
    public List<Uri> NavigatedUrls { get; } = [];
    public int ReloadCount { get; private set; }
    public int BypassCacheReloadCount { get; private set; }
    public int FocusCount { get; private set; }
    public bool Disposed { get; private set; }

    public MockTabHost(Tab tab)
    {
        Tab = tab;
    }

    public void Navigate(Uri url)
    {
        NavigatedUrls.Add(url);
        Tab.Url = url;
    }

    public void Reload(bool bypassCache = false)
    {
        ReloadCount++;
        if (bypassCache) BypassCacheReloadCount++;
    }

    public void Stop() { }
    public void GoBack() { }
    public void GoForward() { }
    public void FocusPage() => FocusCount++;
    public void Print() { }
    public Task<FindPageResult> FindAsync(string query, bool forward, bool findNext) => Task.FromResult(new FindPageResult(0, 0));
    public Task ClearFindAsync() => Task.CompletedTask;
    public void Dispose() => Disposed = true;
}

internal sealed class MockTabHostFactory : ITabHostFactory
{
    public int CreatedCount { get; private set; }
    public List<MockTabHost> CreatedHosts { get; } = [];

    public ITabHost CreateHost(Tab tab)
    {
        CreatedCount++;
        var host = new MockTabHost(tab);
        CreatedHosts.Add(host);
        return host;
    }
}

internal sealed class RecordingHttpMessageHandler : HttpMessageHandler
{
    public int RequestCount { get; private set; }
    public List<Uri?> RequestedUris { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestCount++;
        RequestedUris.Add(request.RequestUri);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}
