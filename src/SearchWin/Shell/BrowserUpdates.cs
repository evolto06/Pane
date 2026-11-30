using SearchWin.Passwords;
using SearchWin.Popups;
using SearchWin.Tabs;
using SearchWin.Updater;

namespace SearchWin.Shell;

/// <summary>
/// The updater (on by default): one check a day, "Pane X is available", and "Update and restart", which only the
/// person presses. Nothing is downloaded before that, and Pane never restarts on its own.
/// </summary>
public sealed partial class Browser
{
    private UpdateCheck? _updates;
    private string? _announced;

    public System.Net.Http.HttpMessageHandler? UpdateHandler { get; set; }

    public Version CurrentVersion { get; set; } =
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0, 0);

    public UpdateCheck Updates => _updates ??= new UpdateCheck(CurrentVersion, UpdateHandler);

    /// <summary>A newer release than this build, from the last check (kept across launches), or null.</summary>
    public AvailableUpdate? NewerRelease
    {
        get
        {
            if (Extras.AvailableUpdate is not { } u) return null;
            return UpdateCheck.ParseVersion(u.Version) is { } v && v > UpdateCheck.Normalize(CurrentVersion) ? u : null;
        }
    }

    public string UpdateNotice { get; private set; } = "";

    /// <summary>Raised once per run for each newer version found: the window shows "Pane X is available".</summary>
    public event Action? UpdateAvailable;

    /// <summary>At launch and now and then: asks only if a day has passed since the last time.</summary>
    public async Task CheckForUpdateAsync(DateTimeOffset? now = null)
    {
        if (!Extras.Updater) return;
        var when = now ?? DateTimeOffset.UtcNow;
        var result = await Updates.CheckIfDueAsync(Extras.LastUpdateCheck, when, at =>
        {
            Extras.LastUpdateCheck = at;
            _settingsStore.Save();
        });

        switch (result.Outcome)
        {
            case UpdateOutcome.Available:
                Extras.AvailableUpdate = result.Update;
                _settingsStore.Save();
                break;
            case UpdateOutcome.UpToDate when Extras.AvailableUpdate is not null:
                Extras.AvailableUpdate = null;
                _settingsStore.Save();
                break;
        }

        var newer = NewerRelease;
        UpdateNotice = newer is not null
            ? $"Pane {newer.Version} is available."
            : result.Message ?? (result.Outcome == UpdateOutcome.UpToDate ? "Pane is up to date." : UpdateNotice);

        if (newer is not null && newer.Version != _announced)
        {
            _announced = newer.Version;
            UpdateAvailable?.Invoke();
        }
        ExtrasChanged?.Invoke();
    }

    /// <summary>The release page in a new tab: release notes, or the zip by hand when Pane cannot update itself.</summary>
    public Tab? OpenUpdatePage() =>
        NewerRelease is { } u && Uri.TryCreate(u.Page, UriKind.Absolute, out var page) ? NewTab(page) : null;

    private UpdateInstall? _installer;

    public Func<System.Diagnostics.ProcessStartInfo, bool>? UpdateProcessStarter { get; set; }

    public UpdateInstall Installer => _installer ??= new UpdateInstall(_storeRoot, UpdateHandler, UpdateProcessStarter);

    /// <summary>The folder Pane runs from: the one an update is copied into.</summary>
    public string AppFolder { get; set; } = AppContext.BaseDirectory;

    public int AppProcessId { get; set; } = Environment.ProcessId;

    /// <summary>Why "Update and restart" is not offered for the newer release, or null when it is.</summary>
    public string? UpdateBlocker => NewerRelease is { } update ? UpdateInstall.Blocker(AppFolder, update) : "Pane is up to date.";

    /// <summary>Installed by the setup wizard: updating runs the new setup, and Windows asks for administrator approval.</summary>
    public bool UpdateAsksForApproval => UpdateInstall.InstalledBySetup(AppFolder);

    public bool Updating { get; private set; }

    /// <summary>Raised once the helper is running: the window closes so it can copy the new files and start Pane.</summary>
    public event Action? QuitForUpdate;

    /// <summary>
    /// "Update and restart": downloads and checks the release, then hands over to the helper and asks the window to
    /// close. Returns null when Pane is about to close, or why it could not update (Pane stays open as it was).
    /// </summary>
    public async Task<string?> UpdateNowAsync(IProgress<double>? progress = null)
    {
        if (Updating) return "An update is already being downloaded.";
        if (NewerRelease is not { } update) return "Pane is up to date.";
        if (UpdateBlocker is { } blocked) return blocked;
        Updating = true;
        try
        {
            var result = await Installer.DownloadAsync(update, AppFolder, progress);
            if (result.Staged is not { } staged) return result.Error ?? "The update could not be downloaded.";
            if (!Installer.Apply(staged, AppFolder, AppProcessId)) return "The update could not be started.";
            QuitForUpdate?.Invoke();
            return null;
        }
        finally
        {
            Updating = false;
        }
    }

    private void OnPageCommittedForExtras(Tab tab, Uri url)
    {
        // A page's blocked windows belong to the page: a new one starts with none.
        if (CurrentOffer is not null) DismissOffer();
        if (tab.BlockedPopups.Count > 0)
            tab.BlockedPopups = [];
    }
}
