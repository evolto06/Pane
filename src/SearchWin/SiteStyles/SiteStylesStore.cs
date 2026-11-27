using System.Text.Json;
using SearchWin.Store;

namespace SearchWin.SiteStyles;

/// <summary>One site's own CSS, and whether it is applied.</summary>
public sealed class SiteStyle
{
    public string Css { get; set; } = "";
    public bool Off { get; set; }
}

/// <summary>sitestyles.json: CSS the person wrote for a site, by host (lower case, no www).</summary>
public sealed class SiteStylesStore
{
    public const int MostCssLength = 200_000;

    private readonly string _path;
    private readonly Dictionary<string, SiteStyle> _styles;

    public event Action? Changed;

    public SiteStylesStore(string rootFolder)
    {
        _path = StorePaths.FilePath(rootFolder, "sitestyles.json");
        _styles = new Dictionary<string, SiteStyle>(
            JsonFile.Load<Dictionary<string, SiteStyle>>(_path, () => []), StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, SiteStyle> All => _styles;

    public SiteStyle? Find(string host) => _styles.GetValueOrDefault(host);

    /// <summary>Keeps the CSS for a site. Empty CSS removes the entry.</summary>
    public void Put(string host, string css, bool off)
    {
        if (host.Length == 0) return;
        css = css.Length > MostCssLength ? css[..MostCssLength] : css;
        if (string.IsNullOrWhiteSpace(css)) _styles.Remove(host);
        else _styles[host] = new SiteStyle { Css = css, Off = off };
        JsonFile.Save(_path, _styles);
        Changed?.Invoke();
    }

    public bool SetOff(string host, bool off)
    {
        if (Find(host) is not { } s) return false;
        s.Off = off;
        JsonFile.Save(_path, _styles);
        Changed?.Invoke();
        return true;
    }

    /// <summary>{ host: css } for every site whose style is on; the page script keeps only its own entry.</summary>
    public string MapJson() => JsonSerializer.Serialize(
        _styles.Where(kv => !kv.Value.Off).ToDictionary(kv => kv.Key, kv => kv.Value.Css));
}
