using Microsoft.Win32;
using System.Diagnostics;

namespace SearchWin.Store;

/// <summary>
/// Registers SearchWin as a browser under HKCU (StartMenuInternet + http/https/.htm/.html)
/// and opens Windows Default Apps settings.
/// </summary>
public static class DefaultBrowser
{
    private const string AppId = "SearchWin";
    private const string ProgId = "SearchWinHTML";

    public static void RegisterCurrentUser(string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var exe = executablePath ?? Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return;

        var quotedExe = $"\"{exe}\"";
        var openCommand = $"\"{exe}\" \"%1\"";

        try
        {
            using (var clientKey = Registry.CurrentUser.CreateSubKey($@"Software\Clients\StartMenuInternet\{AppId}"))
            {
                clientKey.SetValue("", "SearchWin");
                using var cap = clientKey.CreateSubKey("Capabilities");
                cap.SetValue("ApplicationName", "SearchWin");
                cap.SetValue("ApplicationDescription", "Minimal browser with nothing in the way.");

                using var urlAssoc = cap.CreateSubKey("URLAssociations");
                urlAssoc.SetValue("http", ProgId);
                urlAssoc.SetValue("https", ProgId);

                using var fileAssoc = cap.CreateSubKey("FileAssociations");
                fileAssoc.SetValue(".htm", ProgId);
                fileAssoc.SetValue(".html", ProgId);

                using var icon = clientKey.CreateSubKey("DefaultIcon");
                icon.SetValue("", $"{quotedExe},0");

                using var cmd = clientKey.CreateSubKey(@"shell\open\command");
                cmd.SetValue("", openCommand);
            }

            using (var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            {
                regApps.SetValue(AppId, $@"Software\Clients\StartMenuInternet\{AppId}\Capabilities");
            }

            using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
            {
                progKey.SetValue("", "SearchWin HTML Document");
                using var icon = progKey.CreateSubKey("DefaultIcon");
                icon.SetValue("", $"{quotedExe},0");
                using var cmd = progKey.CreateSubKey(@"shell\open\command");
                cmd.SetValue("", openCommand);
            }
        }
        catch
        {
            // Registry writes should never block startup.
        }
    }

    public static void OpenSystemDefaultAppsPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"ms-settings:defaultapps?registeredAppUser={AppId}",
                UseShellExecute = true
            });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "ms-settings:defaultapps",
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }
}
