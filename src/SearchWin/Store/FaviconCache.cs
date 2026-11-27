using System.IO;

namespace SearchWin.Store;

/// <summary>
/// One small PNG per host under %LOCALAPPDATA%\SearchWin\favicons, so restored tabs
/// show their icon without waking a WebView2 or making a request.
/// </summary>
public sealed class FaviconCache
{
    private readonly string _folder;

    public FaviconCache(string rootFolder)
    {
        _folder = Path.Combine(rootFolder, "favicons");
    }

    public string PathFor(string host)
    {
        var safe = new string(host.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());
        return Path.Combine(_folder, safe + ".png");
    }

    public Uri? Lookup(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var path = PathFor(host);
        return File.Exists(path) ? new Uri(path) : null;
    }

    public Uri Save(string host, byte[] png)
    {
        var path = PathFor(host);
        AtomicFile.WriteAllBytes(path, png);
        return new Uri(path);
    }
}
