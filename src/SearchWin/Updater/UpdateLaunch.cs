using System.IO;
using SearchWin.Store;

namespace SearchWin.Updater;

/// <summary>
/// The first thing the app does at launch: if an update was downloaded and checked, and the updater is on, run its
/// installer (after checking the signature once more) and let this process end. With nothing pending this costs one
/// file-exists check and reads nothing else.
/// </summary>
public static class UpdateLaunch
{
    /// <summary>True when an installer was started and the app should exit instead of opening a window.</summary>
    public static bool TryInstallPending(string? rootFolder = null, UpdaterConfig? config = null, IUpdateInstaller? installer = null)
    {
        var root = rootFolder ?? StorePaths.DefaultRootFolder();
        if (!File.Exists(Path.Combine(root, "Updates", "pending.json"))) return false;
        try
        {
            if (!new SettingsStore(root).Current.Extras.Updater) return false;
            var current = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0, 0);
            var manager = new UpdateManager(root, config ?? UpdaterConfig.Unconfigured, current);
            return manager.InstallPendingAtLaunch(installer ?? new ProcessUpdateInstaller());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
