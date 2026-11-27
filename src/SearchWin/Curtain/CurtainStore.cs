using System.IO;
using System.Text;
using System.Text.Json;
using SearchWin.Store;

namespace SearchWin.Curtain;

/// <summary>
/// Taking things off a page and keeping them off. Everything is remembered by site, as a list of
/// selectors in hidden.json, and put back on by a stylesheet injected at document creation, so nothing
/// is ever seen appearing and vanishing.
/// </summary>
public sealed class CurtainStore
{
    private readonly string _filePath;
    private readonly Dictionary<string, List<Veil>> _byHost;

    /// <summary>Raised with the site whose list changed.</summary>
    public event Action<string>? Changed;

    public CurtainStore(string? rootFolder = null)
    {
        _filePath = StorePaths.FilePath(rootFolder ?? StorePaths.DefaultRootFolder(), "hidden.json");
        _byHost = Load();
    }

    /// <summary>The key a site is remembered by: its host, lower case, without www.</summary>
    public static string HostOf(Uri? url)
    {
        if (url is null || url.Scheme is not ("http" or "https")) return "";
        var host = url.Host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    public IReadOnlyList<Veil> VeilsOn(string? host) =>
        host is not null && _byHost.TryGetValue(host, out var list) ? list.ToList() : [];

    public IReadOnlyDictionary<string, List<Veil>> All => _byHost;

    public bool Hide(Veil veil, string host)
    {
        if (string.IsNullOrEmpty(host) || string.IsNullOrWhiteSpace(veil.Selector)) return false;
        if (!_byHost.TryGetValue(host, out var list))
            _byHost[host] = list = [];
        if (list.Any(v => v.Selector == veil.Selector)) return false;
        list.Add(veil);
        Save();
        Changed?.Invoke(host);
        return true;
    }

    public void Restore(Veil veil, string host)
    {
        if (!_byHost.TryGetValue(host, out var list)) return;
        list.RemoveAll(v => v.Selector == veil.Selector);
        if (list.Count == 0) _byHost.Remove(host);
        Save();
        Changed?.Invoke(host);
    }

    /// <summary>Puts the last one back.</summary>
    public Veil? Undo(string host)
    {
        if (!_byHost.TryGetValue(host, out var list) || list.Count == 0) return null;
        var last = list[^1];
        Restore(last, host);
        return last;
    }

    public void RestoreAll(string host)
    {
        if (_byHost.Remove(host))
        {
            Save();
            Changed?.Invoke(host);
        }
    }

    /// <summary>
    /// The stylesheet for a site. Each selector stands alone in its own rule: one selector the browser
    /// can't parse would otherwise take the whole list down with it. Never throws.
    /// </summary>
    public string Css(string? host)
    {
        var sb = new StringBuilder();
        foreach (var veil in VeilsOn(host))
        {
            string? rule;
            try { rule = veil.RuleText(); }
            catch { rule = null; }
            if (rule is null) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(rule);
        }
        return sb.ToString();
    }

    /// <summary>host -> stylesheet, as the JSON object curtain_style.js picks its site from.</summary>
    public string MapJson()
    {
        var map = new Dictionary<string, string>();
        foreach (var host in _byHost.Keys)
        {
            var css = Css(host);
            if (css.Length > 0) map[host] = css;
        }
        return JsonSerializer.Serialize(map);
    }

    private Dictionary<string, List<Veil>> Load()
    {
        if (!File.Exists(_filePath)) return [];
        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<Dictionary<string, List<Veil>>>(json, StorePaths.JsonOptions) ?? [];
        }
        catch
        {
            StorePaths.Quarantine(_filePath);
            return [];
        }
    }

    private void Save() => AtomicFile.WriteJson(_filePath, _byHost);
}
