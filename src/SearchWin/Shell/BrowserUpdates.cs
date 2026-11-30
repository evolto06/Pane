using SearchWin.Passwords;
using SearchWin.Popups;
using SearchWin.Tabs;
using SearchWin.Updater;

namespace SearchWin.Shell;

/// <summary>
/// The updater (on by default), notify-only: one check a day, "Pane X is available", and a button that opens the
/// release page in a tab. Nothing is downloaded, installed or restarted by the app.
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

    /// <summary>The "Get it" button: the release page opens in a new tab, where the person downloads the zip.</summary>
    public Tab? OpenUpdatePage() =>
        NewerRelease is { } u && Uri.TryCreate(u.Page, UriKind.Absolute, out var page) ? NewTab(page) : null;

    private void OnPageCommittedForExtras(Tab tab, Uri url)
    {
        // A page's blocked windows belong to the page: a new one starts with none.
        if (CurrentOffer is not null) DismissOffer();
        if (tab.BlockedPopups.Count > 0)
            tab.BlockedPopups = [];
    }
}
