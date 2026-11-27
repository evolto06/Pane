using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using SearchWin.Curtain;

namespace SearchWin.Shell;

/// <summary>
/// Hide Elements: picking mode, the saved list for the site on screen, and the panel that lists it.
/// </summary>
public sealed partial class Browser
{
    [ObservableProperty]
    private bool _hiddenPanelOpen;

    /// <summary>What is hidden on the site the front tab is on.</summary>
    public ObservableCollection<Veil> HereVeils { get; } = [];

    /// <summary>Said once when picking fails ("it has no name of its own on this page").</summary>
    [ObservableProperty]
    private string? _pickingTrouble;

    public void RefreshHereVeils()
    {
        HereVeils.Clear();
        foreach (var veil in Veils.VeilsOn(ActiveSiteHost))
            HereVeils.Add(veil);
        OnPropertyChanged(nameof(ActiveSiteHost));
    }

    /// <summary>Ctrl+Shift+H: pointing mode on or off in the front tab.</summary>
    public void ToggleHiding()
    {
        if (ActiveTab is not { Host: not null } tab || ActiveSiteHost.Length == 0) return;
        if (tab.IsPicking) StopHiding();
        else StartHiding(tab);
    }

    private void StartHiding(SearchWin.Tabs.Tab tab)
    {
        tab.IsPicking = true;
        PickingTrouble = null;
        _ = tab.Host?.RunScriptAsync("window.__searchWinCurtain && window.__searchWinCurtain.on()");
    }

    public void StopHiding()
    {
        if (ActiveTab is not { } tab) return;
        tab.IsPicking = false;
        _ = tab.Host?.RunScriptAsync("window.__searchWinCurtain && window.__searchWinCurtain.off()");
    }

    /// <summary>Ctrl+Shift+U: what is hidden on this site, with a way back.</summary>
    public void ToggleHiddenPanel()
    {
        RefreshHereVeils();
        HiddenPanelOpen = !HiddenPanelOpen;
    }

    public void RestoreVeil(Veil veil)
    {
        var host = ActiveSiteHost;
        if (host.Length == 0) return;
        Veils.Restore(veil, host);
    }

    public void RestoreAllHere()
    {
        var host = ActiveSiteHost;
        if (host.Length > 0) Veils.RestoreAll(host);
    }

    /// <summary>
    /// A chosen element arriving from the page (already checked for the page's secret). Saved under the
    /// tab's site and brought to every open tab of that site.
    /// </summary>
    public void HandleVeilMessage(SearchWin.Tabs.Tab tab, JsonElement msg)
    {
        if (msg.TryGetProperty("off", out var off) && off.ValueKind == JsonValueKind.True)
        {
            tab.IsPicking = false;
            return;
        }

        if (msg.TryGetProperty("trouble", out var trouble) && trouble.ValueKind == JsonValueKind.String)
        {
            PickingTrouble = trouble.GetString();
            return;
        }

        var selector = Str(msg, "selector");
        var host = CurtainStore.HostOf(tab.Url);
        if (string.IsNullOrWhiteSpace(selector) || host.Length == 0) return;

        var print = Str(msg, "print");
        var family = Str(msg, "family");
        var veil = new Veil
        {
            Selector = selector,
            Label = Str(msg, "label") is { Length: > 0 } label ? label : selector,
            Note = Str(msg, "note") ?? "",
            Date = DateTimeOffset.UtcNow,
            Print = string.IsNullOrEmpty(print) ? null : print,
            Family = string.IsNullOrEmpty(family) ? null : family
        };
        Veils.Hide(veil, host);
    }

    private static string? Str(JsonElement msg, string name) =>
        msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The list for a site changed: every open tab of that site hides (or shows) it at once, and every
    /// page gets the new document-created script for its next load.
    /// </summary>
    private void OnVeilsChanged(string host)
    {
        var css = JsonSerializer.Serialize(Veils.Css(host));
        foreach (var tab in Tabs)
        {
            if (tab.Host is not { } h) continue;
            h.RefreshPageScripts();
            if (CurtainStore.HostOf(tab.Url) == host)
                _ = h.RunScriptAsync($"window.__searchWinApplyVeils && window.__searchWinApplyVeils({css})");
        }
        if (ActiveSiteHost == host) RefreshHereVeils();
    }
}
