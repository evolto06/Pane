using SearchWin.Passwords;
using SearchWin.Popups;
using SearchWin.Tabs;
using SearchWin.Updater;

namespace SearchWin.Shell;

/// <summary>The updater (on by default): one check a day, "Update ready", and a Restart that only the person presses.</summary>
public sealed partial class Browser
{
    private UpdateManager? _updates;

    /// <summary>
    /// Where updates come from. Empty until a feed and a code-signing publisher exist (see <see cref="UpdaterConfig"/>);
    /// with it empty the updater makes no request at all.
    /// </summary>
    public UpdaterConfig UpdaterSettings { get; set; } = UpdaterConfig.Unconfigured;

    public IUpdateVerifier? UpdateVerifier { get; set; }

    public System.Net.Http.HttpMessageHandler? UpdateHandler { get; set; }

    public Version CurrentVersion { get; set; } =
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0, 0);

    public UpdateManager Updates =>
        _updates ??= new UpdateManager(_storeRoot, UpdaterSettings, CurrentVersion, UpdateVerifier, UpdateHandler);

    public PendingUpdate? ReadyUpdate { get; private set; }
    public string UpdateNotice { get; private set; } = "";

    /// <summary>Raised when "Update ready" should show.</summary>
    public event Action? UpdateReady;

    /// <summary>Raised when the person pressed Restart; the window starts the app again. Nothing raises it by itself.</summary>
    public event Action? RestartRequested;

    /// <summary>At launch and now and then: asks if a day has passed since the last time.</summary>
    public async Task CheckForUpdateAsync(DateTimeOffset? now = null)
    {
        if (!Extras.Updater) return;
        var when = now ?? DateTimeOffset.UtcNow;
        var result = await Updates.CheckIfDueAsync(Extras.LastUpdateCheck, when, at =>
        {
            Extras.LastUpdateCheck = at;
            _settingsStore.Save();
        });
        UpdateNotice = result.Message ?? "";
        if (result.Outcome == UpdateOutcome.Ready || Updates.Pending() is not null)
        {
            ReadyUpdate = Updates.Pending();
            if (ReadyUpdate is not null) UpdateReady?.Invoke();
        }
        ExtrasChanged?.Invoke();
    }

    /// <summary>The Restart button.</summary>
    public void RestartForUpdate()
    {
        if (ReadyUpdate is not null) RestartRequested?.Invoke();
    }

    private void OnPageCommittedForExtras(Tab tab, Uri url)
    {
        // A page's blocked windows belong to the page: a new one starts with none.
        if (CurrentOffer is not null) DismissOffer();
        if (tab.BlockedPopups.Count > 0)
            tab.BlockedPopups = [];
    }
}
