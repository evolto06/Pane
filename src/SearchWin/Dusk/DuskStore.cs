using System.Text.Json;
using SearchWin.Curtain;
using SearchWin.Store;

namespace SearchWin.Dusk;

/// <summary>dusk.json: the sites the person asked to be darkened. The choice is remembered per site.</summary>
public sealed class DuskStore
{
    private readonly string _path;
    private readonly SortedSet<string> _hosts;

    public event Action? Changed;

    public DuskStore(string rootFolder)
    {
        _path = StorePaths.FilePath(rootFolder, "dusk.json");
        _hosts = new SortedSet<string>(JsonFile.Load<List<string>>(_path, () => []), StringComparer.Ordinal);
    }

    public IReadOnlyCollection<string> Hosts => _hosts;

    /// <summary>Whether the site (a host, www stripped) is darkened.</summary>
    public bool IsDark(string host) => host.Length > 0 && _hosts.Contains(host);

    public bool IsDark(Uri? url) => IsDark(CurtainStore.HostOf(url));

    /// <summary>Darkens or lightens a site; returns the new state.</summary>
    public bool Set(string host, bool dark)
    {
        if (host.Length == 0) return false;
        var changed = dark ? _hosts.Add(host) : _hosts.Remove(host);
        if (changed)
        {
            JsonFile.Save(_path, _hosts.ToList());
            Changed?.Invoke();
        }
        return dark;
    }

    /// <summary>The hosts as a JSON array, for the page script (which keeps only whether its own site is in it).</summary>
    public string HostsJson() => JsonSerializer.Serialize(_hosts);
}
