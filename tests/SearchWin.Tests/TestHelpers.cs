using System.IO;
using System.Net;
using System.Net.Http;
using SearchWin.Design;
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
        ProfileName = tab.ProfileName;
        IsPrivate = tab.IsPrivate;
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

    // Phase 2 recording
    public List<string> Scripts { get; } = [];
    public Func<string, string?>? OnScript { get; set; }
    public int RefreshScriptsCount { get; private set; }
    public int SuspendCount { get; private set; }
    public int ResumeCount { get; private set; }
    public int CaptureCount { get; private set; }
    public byte[]? Picture { get; set; } = [1, 2, 3];
    public List<AppearanceMode> ColorSchemes { get; } = [];
    public List<string> Calls { get; } = [];
    public string BridgeNonce { get; set; } = "testnonce";
    public bool CanGoBackNow { get; set; }
    public bool CanGoForwardNow { get; set; }

    // Phase 3 recording
    public string? ProfileName { get; init; }
    public bool IsPrivate { get; init; }
    public int WipeCount { get; private set; }
    public void WipeSiteData() => WipeCount++;

    public Task<string?> RunScriptAsync(string script)
    {
        Scripts.Add(script);
        return Task.FromResult(OnScript?.Invoke(script));
    }

    public void RefreshPageScripts() => RefreshScriptsCount++;
    public void ApplyColorScheme(AppearanceMode mode) => ColorSchemes.Add(mode);

    public Task SuspendAsync()
    {
        SuspendCount++;
        Calls.Add("suspend");
        return Task.CompletedTask;
    }

    public void Resume()
    {
        ResumeCount++;
        Calls.Add("resume");
    }

    public Task<byte[]?> CapturePreviewAsync()
    {
        CaptureCount++;
        Calls.Add("capture");
        return Task.FromResult(Picture);
    }
}

internal sealed class MockTabHostFactory : ITabHostFactory
{
    public int CreatedCount { get; private set; }
    public List<MockTabHost> CreatedHosts { get; } = [];
    public List<string> DeletedProfiles { get; } = [];

    public void DeleteProfile(string name) => DeletedProfiles.Add(name);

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

internal static class TestPaths
{
    /// <summary>The folder holding SearchWin.sln, found by walking up from the test binaries.</summary>
    public static string RepoRoot { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SearchWin.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate SearchWin.sln above " + AppContext.BaseDirectory);
    }
}
