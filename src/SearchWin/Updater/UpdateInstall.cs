using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;

namespace SearchWin.Updater;

/// <summary>
/// A checked update waiting in the Updates folder: either an unpacked zip (<paramref name="Folder"/>, copied over a
/// portable copy) or a setup wizard (<paramref name="Setup"/>, run silently over an installed copy).
/// </summary>
public sealed record StagedUpdate(string Version, string? Folder = null, string? Setup = null);

public sealed record InstallResult(StagedUpdate? Staged, string? Error)
{
    public static InstallResult Fail(string why) => new(null, why);
}

/// <summary>
/// "Update and restart". Only when the person presses it, the release file for this machine is downloaded from
/// GitHub and its SHA-256 is compared with the release's SHA256SUMS.txt.
/// <list type="bullet">
/// <item>Installed by the setup wizard (Program Files, an uninstaller beside Pane.exe): the new setup is run
/// silently. Windows asks for administrator approval, as it did at install.</item>
/// <item>Portable (a zip unpacked by hand): the zip is unpacked and its files are copied over the folder.</item>
/// </list>
/// Either way a small helper (apply-update.ps1) waits for Pane to exit, does the work, and starts Pane again as the
/// person (never as administrator). Releases are not code-signed, so the checksum is all that ties a download to
/// its release: both come from the same GitHub release.
/// </summary>
public sealed class UpdateInstall
{
    private const long MostDownloadBytes = 400L << 20;
    private const long MostSumsBytes = 64 << 10;
    public const string ExeName = "Pane.exe";

    /// <summary>Release zips carry LICENSE next to Pane.exe; a build folder (dotnet run) does not, and is never overwritten.</summary>
    private const string ReleaseMarker = "LICENSE";

    /// <summary>The uninstaller Inno Setup puts beside the app: this copy was installed by Pane's setup wizard.</summary>
    private const string Uninstaller = "unins000.exe";

    private readonly string _folder;
    private readonly HttpMessageHandler? _handler;
    private readonly Func<ProcessStartInfo, bool> _start;

    public UpdateInstall(string rootFolder, HttpMessageHandler? handler = null, Func<ProcessStartInfo, bool>? start = null)
    {
        _folder = Path.Combine(rootFolder, "Updates");
        _handler = handler;
        _start = start ?? StartProcess;
    }

    public string UpdatesFolder => _folder;

    public static bool InstalledBySetup(string appFolder) => File.Exists(Path.Combine(appFolder, Uninstaller));

    /// <summary>Why the app in <paramref name="appFolder"/> cannot update itself to <paramref name="update"/>, or null when it can.</summary>
    public static string? Blocker(string appFolder, AvailableUpdate update)
    {
        if (!File.Exists(Path.Combine(appFolder, ExeName)))
            return "This copy of Pane was not installed from a release.";
        if (InstalledBySetup(appFolder))
            return update.CanRunSetup ? null : "This release has no installer for this PC.";
        if (!File.Exists(Path.Combine(appFolder, ReleaseMarker)))
            return "This copy of Pane was not installed from a release.";
        if (!update.CanInstall)
            return "This release has no download for this PC.";
        try
        {
            var probe = Path.Combine(appFolder, $".pane-write-test-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Pane's folder cannot be written to without administrator rights.";
        }
    }

    /// <summary>Downloads and checks the update for the copy in <paramref name="appFolder"/>. Reports progress from 0 to 1.</summary>
    public async Task<InstallResult> DownloadAsync(AvailableUpdate update, string appFolder, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var useSetup = InstalledBySetup(appFolder);
        if (UpdateCheck.RuntimeId is not { } rid ||
            (useSetup ? update.Setup : update.Zip) is not { } fileText || update.Sums is not { } sumsText ||
            !Uri.TryCreate(fileText, UriKind.Absolute, out var fileUrl) || !UpdateCheck.IsGitHub(fileUrl) ||
            !Uri.TryCreate(sumsText, UriKind.Absolute, out var sumsUrl) || !UpdateCheck.IsGitHub(sumsUrl))
            return InstallResult.Fail("This release has no download for this PC.");

        var fileName = Path.GetFileName(fileUrl.AbsolutePath);
        var expectedName = useSetup ? UpdateCheck.SetupName(update.Version, rid) : UpdateCheck.ZipName(update.Version, rid);
        if (fileName != expectedName) return InstallResult.Fail("This release has no download for this PC.");

        Directory.CreateDirectory(_folder);
        ClearOldDownloads();
        var partial = Path.Combine(_folder, fileName + ".partial");
        var staged = Path.Combine(_folder, "staged-" + update.Version);
        var setup = Path.Combine(_folder, fileName);
        try
        {
            using var http = NewClient();

            var sums = await ReadSmallAsync(http, sumsUrl, cancel);
            if (sums is null || ExpectedHash(sums, fileName) is not { } want)
                return InstallResult.Fail("The release's checksum list has no entry for the download.");

            using (var response = await http.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                if (total > MostDownloadBytes) return InstallResult.Fail("The download is larger than expected.");
                await using var to = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                await using var from = await response.Content.ReadAsStreamAsync(cancel);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await from.ReadAsync(buffer, cancel)) > 0)
                {
                    done += read;
                    if (done > MostDownloadBytes) return InstallResult.Fail("The download is larger than expected.");
                    await to.WriteAsync(buffer.AsMemory(0, read), cancel);
                    if (total > 0) progress?.Report((double)done / total.Value);
                }
            }

            await using (var check = File.OpenRead(partial))
            {
                var got = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel));
                if (!string.Equals(got, want, StringComparison.OrdinalIgnoreCase))
                    return InstallResult.Fail("The download did not match its checksum, so it was deleted.");
            }

            if (useSetup)
            {
                File.Move(partial, setup, overwrite: true);
                return new InstallResult(new StagedUpdate(update.Version, Setup: setup), null);
            }

            if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
            // ExtractToDirectory refuses entries that would land outside the folder.
            ZipFile.ExtractToDirectory(partial, staged);
            if (!File.Exists(Path.Combine(staged, ExeName)))
            {
                TryDeleteFolder(staged);
                return InstallResult.Fail("The download does not contain Pane.");
            }
            return new InstallResult(new StagedUpdate(update.Version, Folder: staged), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            TryDeleteFolder(staged);
            TryDelete(setup);
            return InstallResult.Fail("The update could not be downloaded.");
        }
        finally
        {
            TryDelete(partial);
        }
    }

    /// <summary>
    /// Starts the helper that waits for this process (<paramref name="processId"/>) to exit, installs the update into
    /// <paramref name="appFolder"/> and starts Pane again. The caller closes the app when this returns true.
    /// </summary>
    public bool Apply(StagedUpdate staged, string appFolder, int processId)
    {
        var args = new List<string>
        {
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden",
            "-File", Path.Combine(_folder, "apply-update.ps1"),
            "-WaitPid", processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-To", appFolder.TrimEnd('\\', '/'),
            "-Exe", Path.Combine(appFolder, ExeName),
            "-Log", Path.Combine(_folder, "update.log")
        };
        if (staged.Setup is { } setup && File.Exists(setup) && InstalledBySetup(appFolder))
            args.AddRange(["-Setup", setup]);
        else if (staged.Folder is { } folder && File.Exists(Path.Combine(folder, ExeName)) && !InstalledBySetup(appFolder))
            args.AddRange(["-From", folder]);
        else
            return false;

        File.WriteAllText(Path.Combine(_folder, "apply-update.ps1"), LoadHelper());
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _folder
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return _start(info);
    }

    /// <summary>The expected SHA-256 for <paramref name="fileName"/> in a "hash  name" list (sha256sum's format).</summary>
    public static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            var space = line.IndexOf(' ');
            if (space != 64) continue;
            var name = line[space..].Trim().TrimStart('*');
            if (name == fileName && line[..64].All(Uri.IsHexDigit)) return line[..64];
        }
        return null;
    }

    private static string LoadHelper()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith(".apply-update.ps1", StringComparison.OrdinalIgnoreCase));
        using var stream = asm.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task<string?> ReadSmallAsync(HttpClient http, Uri url, CancellationToken cancel)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MostSumsBytes) return null;
        var text = await response.Content.ReadAsStringAsync(cancel);
        return text.Length > MostSumsBytes ? null : text;
    }

    private void ClearOldDownloads()
    {
        foreach (var dir in Directory.EnumerateDirectories(_folder, "staged-*")) TryDeleteFolder(dir);
        foreach (var file in Directory.EnumerateFiles(_folder, "*.partial")) TryDelete(file);
        foreach (var file in Directory.EnumerateFiles(_folder, "Pane-*-setup.exe")) TryDelete(file);
    }

    private HttpClient NewClient() => _handler is null
        ? new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromMinutes(10) }
        : new HttpClient(_handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(10) };

    private static bool StartProcess(ProcessStartInfo info)
    {
        try
        {
            return Process.Start(info) is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
