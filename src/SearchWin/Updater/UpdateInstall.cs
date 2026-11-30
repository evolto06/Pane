using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;

namespace SearchWin.Updater;

/// <summary>A release unpacked and checked, waiting in the Updates folder to be copied over the app.</summary>
public sealed record StagedUpdate(string Version, string Folder);

public sealed record InstallResult(StagedUpdate? Staged, string? Error)
{
    public static InstallResult Fail(string why) => new(null, why);
}

/// <summary>
/// "Update and restart". Only when the person presses it: the release zip for this machine is downloaded from
/// GitHub, its SHA-256 is compared with the release's SHA256SUMS.txt, and it is unpacked into the Updates folder.
/// The app then starts a small helper (apply-update.ps1) and closes; the helper waits for it to exit, copies the
/// new files over the app folder (the same as unzipping over it), and starts Pane again. Releases are not
/// code-signed, so the checksum is all that ties the zip to its release: both come from the same GitHub release.
/// </summary>
public sealed class UpdateInstall
{
    private const long MostZipBytes = 400L << 20;
    private const long MostSumsBytes = 64 << 10;
    public const string ExeName = "Pane.exe";

    /// <summary>Release zips carry LICENSE next to Pane.exe; a build folder (dotnet run) does not, and is never overwritten.</summary>
    private const string ReleaseMarker = "LICENSE";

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

    /// <summary>Why the app in <paramref name="appFolder"/> cannot update itself in place, or null when it can.</summary>
    public static string? Blocker(string appFolder)
    {
        if (!File.Exists(Path.Combine(appFolder, ExeName)) || !File.Exists(Path.Combine(appFolder, ReleaseMarker)))
            return "This copy of Pane was not installed from a release zip.";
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

    /// <summary>Downloads, checks and unpacks the update. Reports download progress from 0 to 1 when the size is known.</summary>
    public async Task<InstallResult> DownloadAsync(AvailableUpdate update, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (update.Zip is not { } zipText || update.Sums is not { } sumsText ||
            !Uri.TryCreate(zipText, UriKind.Absolute, out var zipUrl) || !UpdateCheck.IsGitHub(zipUrl) ||
            !Uri.TryCreate(sumsText, UriKind.Absolute, out var sumsUrl) || !UpdateCheck.IsGitHub(sumsUrl))
            return InstallResult.Fail("This release has no download for this PC.");

        var zipName = Path.GetFileName(zipUrl.AbsolutePath);
        if (UpdateCheck.RuntimeId is not { } rid || zipName != UpdateCheck.ZipName(update.Version, rid))
            return InstallResult.Fail("This release has no download for this PC.");

        Directory.CreateDirectory(_folder);
        ClearOldDownloads();
        var partial = Path.Combine(_folder, zipName + ".partial");
        var staged = Path.Combine(_folder, "staged-" + update.Version);
        try
        {
            using var http = NewClient();

            var sums = await ReadSmallAsync(http, sumsUrl, cancel);
            if (sums is null || ExpectedHash(sums, zipName) is not { } want)
                return InstallResult.Fail("The release's checksum list has no entry for the download.");

            using (var response = await http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                if (total > MostZipBytes) return InstallResult.Fail("The download is larger than expected.");
                await using var to = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                await using var from = await response.Content.ReadAsStreamAsync(cancel);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await from.ReadAsync(buffer, cancel)) > 0)
                {
                    done += read;
                    if (done > MostZipBytes) return InstallResult.Fail("The download is larger than expected.");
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

            if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
            // ExtractToDirectory refuses entries that would land outside the folder.
            ZipFile.ExtractToDirectory(partial, staged);
            if (!File.Exists(Path.Combine(staged, ExeName)))
            {
                TryDeleteFolder(staged);
                return InstallResult.Fail("The download does not contain Pane.");
            }
            return new InstallResult(new StagedUpdate(update.Version, staged), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            TryDeleteFolder(staged);
            return InstallResult.Fail("The update could not be downloaded.");
        }
        finally
        {
            TryDelete(partial);
        }
    }

    /// <summary>
    /// Starts the helper that waits for this process (<paramref name="processId"/>) to exit, copies the staged files
    /// over <paramref name="appFolder"/> and starts Pane again. The caller closes the app when this returns true.
    /// </summary>
    public bool Apply(StagedUpdate staged, string appFolder, int processId)
    {
        if (!File.Exists(Path.Combine(staged.Folder, ExeName)) || Blocker(appFolder) is not null) return false;
        var script = Path.Combine(_folder, "apply-update.ps1");
        File.WriteAllText(script, LoadHelper());
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _folder
        };
        foreach (var arg in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden",
                     "-File", script,
                     "-WaitPid", processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     "-From", staged.Folder,
                     "-To", appFolder.TrimEnd('\\', '/'),
                     "-Exe", Path.Combine(appFolder, ExeName),
                     "-Log", Path.Combine(_folder, "update.log")
                 })
            info.ArgumentList.Add(arg);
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
