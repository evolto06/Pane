using System.Text.Json;
using SearchWin.Assets.Scripts;
using SearchWin.Curtain;
using SearchWin.Design;
using SearchWin.Dusk;
using SearchWin.SiteStyles;
using SearchWin.Shell;
using SearchWin.Shield;

namespace SearchWin.Tabs;

/// <summary>
/// Where a script is registered to run at document creation (WebView2:
/// AddScriptToExecuteOnDocumentCreatedAsync). An interface so the registration can be checked in tests.
/// </summary>
public interface IDocumentScriptSink
{
    Task<string> AddDocumentCreatedAsync(string script);
    void RemoveDocumentCreated(string id);
}

/// <summary>
/// The scripts every tab gets, built from embedded files. Nothing here is a C# string literal of
/// JavaScript; the files in Assets/Scripts are the source.
/// </summary>
public static class PageScripts
{
    private const string SheetsMark = "/*__SHEETS__*/";
    private const string MarksMark = "/*__MARKS__*/";

    public static string Keys(string nonce, Func<string, bool>? featureOn = null) =>
        ScriptLoader.Load("page_keys.js")
            .Replace("__TABLE__", JsonSerializer.Serialize(Commands.BridgeNames(featureOn)))
            .Replace("__NONCE__", nonce);

    public static string Dirty(string nonce) => ScriptLoader.Load("dirty.js").Replace("__NONCE__", nonce);

    /// <summary>Shift-click on a link opens the peek panel (registered only while Peek is on).</summary>
    public static string Peek(string nonce) => ScriptLoader.Load("peek.js").Replace("__NONCE__", nonce);

    public static string Media(string nonce) => ScriptLoader.Load("media_state.js").Replace("__NONCE__", nonce);

    public static string Picker(string nonce) =>
        ScriptLoader.Load("curtain_picker.js")
            .Replace(SheetsMark, ScriptLoader.Load("page_sheets.js"))
            .Replace(MarksMark, ScriptLoader.Load("curtain_marks.js"))
            .Replace("__COLORS__", Palette.PickerColorsJson())
            .Replace("__NONCE__", nonce);

    /// <summary>The cosmetic hiding and YouTube script, with the on/off state and paused sites it needs.</summary>
    public static string Shield(ShieldPolicy shield) =>
        ScriptLoader.Load("shield.js")
            .Replace(SheetsMark, ScriptLoader.Load("page_sheets.js"))
            .Replace("/*__YOUTUBE__*/", ScriptLoader.Load("youtube_page.js"))
            .Replace("__DATA__", ShieldCosmetics.DataJson(shield.Enabled, shield.Paused));

    /// <summary>Every saved selector by site; the script keeps only the entry for the page it runs in.</summary>
    public static string Curtain(CurtainStore store) =>
        ScriptLoader.Load("curtain_style.js")
            .Replace(SheetsMark, ScriptLoader.Load("page_sheets.js"))
            .Replace(MarksMark, ScriptLoader.Load("curtain_marks.js"))
            .Replace("__MAP__", store.MapJson());

    /// <summary>Darken this site: the sites that are dark, and the palette's two lightness levels.</summary>
    public static string Dusk(DuskStore store) =>
        ScriptLoader.Load("dusk.js")
            .Replace("__HOSTS__", store.HostsJson())
            .Replace("__LEVELS__", Palette.DuskLevelsJson());

    /// <summary>Each site's own CSS, applied at document creation.</summary>
    public static string SiteStyles(SiteStylesStore store) =>
        ScriptLoader.Load("site_styles.js")
            .Replace(SheetsMark, ScriptLoader.Load("page_sheets.js"))
            .Replace("__MAP__", store.MapJson());

    /// <summary>Sign-in field watching, only while Passwords is on.</summary>
    public static string Forms(string nonce) => ScriptLoader.Load("forms.js").Replace("__NONCE__", nonce);

    /// <summary>Picture-in-picture for the largest playing video (run by the host, with a user gesture).</summary>
    public static string Float() => ScriptLoader.Load("float_video.js");

    /// <summary>reader.css with the palette in front of it.</summary>
    public static string ReaderSheet() =>
        ScriptLoader.Load("reader.css").Replace("__PALETTE__", Palette.ReaderCssVariables());

    public static string Reader(string nonce, string look) =>
        ScriptLoader.Load("reader.js")
            .Replace("__SHEET__", JsonSerializer.Serialize(ReaderSheet()))
            .Replace("__LOOK__", JsonSerializer.Serialize(look))
            .Replace("__NONCE__", nonce);
}

/// <summary>
/// A document-created script that is replaced when its content changes. Replacements are serialized,
/// and the old registration is removed only after the new one exists.
/// </summary>
public sealed class ScriptSlot
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _id;
    private string? _content;

    public async Task SetAsync(IDocumentScriptSink sink, string script)
    {
        await _gate.WaitAsync();
        try
        {
            if (_content == script) return;
            // An empty script means "nothing registered": the old one goes and no new one is added.
            var next = script.Length == 0 ? null : await sink.AddDocumentCreatedAsync(script);
            if (_id is not null) sink.RemoveDocumentCreated(_id);
            _id = next;
            _content = script;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// The set of document-created scripts for one tab: fixed ones (keys, dirty, media, picker) and the two
/// that follow state (Shield, Hide Elements), which are re-registered when that state changes.
/// </summary>
public sealed class PageScriptSet
{
    private readonly ScriptSlot _shield = new();
    private readonly ScriptSlot _curtain = new();
    private readonly ScriptSlot _peek = new();
    private readonly ScriptSlot _keys = new();
    private readonly Dictionary<string, ScriptSlot> _extra = [];

    public string Nonce { get; } = Guid.NewGuid().ToString("N");

    public async Task InstallFixedAsync(IDocumentScriptSink sink)
    {
        await sink.AddDocumentCreatedAsync(PageScripts.Dirty(Nonce));
        await sink.AddDocumentCreatedAsync(PageScripts.Media(Nonce));
        await sink.AddDocumentCreatedAsync(PageScripts.Picker(Nonce));
    }

    /// <param name="features">Which Phase 3 features are on; the keys of the others are left to the page.</param>
    public async Task RefreshAsync(IDocumentScriptSink sink, ShieldPolicy shield, CurtainStore curtain, bool peek = false,
        Func<string, bool>? features = null,
        Func<string, IReadOnlyDictionary<string, string>>? extras = null)
    {
        await _keys.SetAsync(sink, PageScripts.Keys(Nonce, features));
        await _shield.SetAsync(sink, PageScripts.Shield(shield));
        await _curtain.SetAsync(sink, PageScripts.Curtain(curtain));
        await _peek.SetAsync(sink, peek ? PageScripts.Peek(Nonce) : "");

        // Phase 4: darkening, site styles and sign-in watching. A slot whose feature is off holds an empty script.
        if (extras is not null)
        {
            foreach (var (slot, script) in extras(Nonce))
            {
                if (!_extra.TryGetValue(slot, out var held)) _extra[slot] = held = new ScriptSlot();
                await held.SetAsync(sink, script);
            }
        }
    }

    public async Task InstallAllAsync(IDocumentScriptSink sink, ShieldPolicy shield, CurtainStore curtain, bool peek = false,
        Func<string, bool>? features = null,
        Func<string, IReadOnlyDictionary<string, string>>? extras = null)
    {
        await InstallFixedAsync(sink);
        await RefreshAsync(sink, shield, curtain, peek, features, extras);
    }
}
