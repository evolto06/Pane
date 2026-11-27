using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using SearchWin.Store;

namespace SearchWin.Updater;

/// <summary>
/// Where updates come from and who must have signed them. The feed address and the publisher are not decided yet
/// (they need a hosted feed and a code-signing certificate), so both are empty and the updater asks for nothing:
/// no request is made until they are set in a release build. With a feed but no publisher, every update is refused.
/// </summary>
public sealed record UpdaterConfig(Uri? Feed, string? Publisher)
{
    public static readonly UpdaterConfig Unconfigured = new(null, null);
}

/// <summary>What the feed says is the newest build: one small JSON file.</summary>
public sealed record UpdateRelease(string Version, string Url, string? Sha256);

public sealed record PendingUpdate(string Version, string File);

public enum UpdateOutcome
{
    NotConfigured,
    NotDue,
    UpToDate,
    Ready,
    Rejected,
    Failed
}

public sealed record UpdateResult(UpdateOutcome Outcome, string? Version = null, string? Message = null);

/// <summary>Runs the installer that was downloaded and checked. A stub until there is a real installer: see <see cref="ProcessUpdateInstaller"/>.</summary>
public interface IUpdateInstaller
{
    bool Install(string path);
}

/// <summary>Starts the signed installer quietly. The arguments are those of the installer technology chosen at release time.</summary>
public sealed class ProcessUpdateInstaller : IUpdateInstaller
{
    private readonly string _arguments;

    public ProcessUpdateInstaller(string arguments = "/quiet") => _arguments = arguments;

    public bool Install(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path, _arguments) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}

/// <summary>
/// The updater (upstream Updater.swift, made to fit Windows). Once a day, one request for one small JSON file, with no
/// cookies, no query string and no identifier of this install. If it names a newer version, the installer it points at
/// is downloaded, its SHA-256 is compared when the feed gives one, and its Authenticode signature is checked against
/// the expected publisher; only then is it kept, and it is run at the next launch. A file that fails is deleted.
/// Nothing is ever restarted by the updater: "Update ready" waits for the person's Restart.
/// </summary>
public sealed class UpdateManager
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);
    private const long MostBytes = 400L << 20;

    private readonly string _folder;
    private readonly UpdaterConfig _config;
    private readonly HttpMessageHandler? _handler;
    private readonly IUpdateVerifier _verifier;
    private readonly Version _current;

    public UpdateManager(string rootFolder, UpdaterConfig config, Version current, IUpdateVerifier? verifier = null, HttpMessageHandler? handler = null)
    {
        _folder = Path.Combine(rootFolder, "Updates");
        _config = config;
        _current = current;
        _verifier = verifier ?? new AuthenticodeVerifier();
        _handler = handler;
    }

    private string PendingFile => Path.Combine(_folder, "pending.json");

    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) => last is null || now - last.Value >= Every || now < last.Value;

    /// <summary>
    /// Checks if a day has passed since <paramref name="last"/>. <paramref name="record"/> is called with the time
    /// before the request, so a failure waits for tomorrow instead of being retried at every launch.
    /// </summary>
    public async Task<UpdateResult> CheckIfDueAsync(DateTimeOffset? last, DateTimeOffset now, Action<DateTimeOffset> record, CancellationToken cancel = default)
    {
        if (_config.Feed is null) return new UpdateResult(UpdateOutcome.NotConfigured);
        if (!IsDue(last, now)) return new UpdateResult(UpdateOutcome.NotDue);
        record(now);
        return await CheckAsync(cancel);
    }

    public async Task<UpdateResult> CheckAsync(CancellationToken cancel = default)
    {
        if (_config.Feed is not { Scheme: "https" } feed)
            return new UpdateResult(UpdateOutcome.NotConfigured);
        try
        {
            using var http = NewClient();
            var json = await http.GetStringAsync(feed, cancel);
            var release = JsonSerializer.Deserialize<UpdateRelease>(json, StorePaths.JsonOptions);
            if (release is null || !Version.TryParse(release.Version, out var version) ||
                !Uri.TryCreate(release.Url, UriKind.Absolute, out var url) || url.Scheme != "https")
                return new UpdateResult(UpdateOutcome.Failed, null, "The update feed could not be read.");
            if (version <= _current) return new UpdateResult(UpdateOutcome.UpToDate, release.Version);
            if (Pending() is { } already && Version.TryParse(already.Version, out var held) && held >= version)
                return new UpdateResult(UpdateOutcome.Ready, already.Version);

            Directory.CreateDirectory(_folder);
            var name = $"SearchWin-{version}-setup{Path.GetExtension(url.AbsolutePath)}";
            var partial = Path.Combine(_folder, name + ".partial");
            var final = Path.Combine(_folder, name);
            try
            {
                using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel))
                {
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength > MostBytes)
                        return Reject(partial, "The update is larger than expected.");
                    await using var to = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                    await using var from = await response.Content.ReadAsStreamAsync(cancel);
                    await from.CopyToAsync(to, cancel);
                }

                if (release.Sha256 is { Length: > 0 } want)
                {
                    await using var check = File.OpenRead(partial);
                    var got = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel));
                    if (!string.Equals(got, want, StringComparison.OrdinalIgnoreCase))
                        return Reject(partial, "The update did not match its checksum.");
                }

                if (!_verifier.Verify(partial, _config.Publisher, out var why))
                    return Reject(partial, why);

                File.Move(partial, final, overwrite: true);
                AtomicFile.WriteJson(PendingFile, new PendingUpdate(release.Version, name));
                return new UpdateResult(UpdateOutcome.Ready, release.Version);
            }
            finally
            {
                if (File.Exists(partial)) TryDelete(partial);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            return new UpdateResult(UpdateOutcome.Failed, null, "The update could not be fetched.");
        }
    }

    private UpdateResult Reject(string file, string why)
    {
        TryDelete(file);
        return new UpdateResult(UpdateOutcome.Rejected, null, why);
    }

    private HttpClient NewClient() => _handler is null
        ? new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromMinutes(10) }
        : new HttpClient(_handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(10) };

    /// <summary>The update that is downloaded, checked and waiting to be installed, if its file is still there.</summary>
    public PendingUpdate? Pending()
    {
        if (!File.Exists(PendingFile)) return null;
        try
        {
            var p = JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(PendingFile), StorePaths.JsonOptions);
            return p is not null && p.File.Length > 0 && p.File == Path.GetFileName(p.File) && File.Exists(Path.Combine(_folder, p.File)) ? p : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// At launch: a pending update is checked once more (the file could have been changed since) and installed.
    /// Returns whether an installer was started, in which case the app should exit. A file that no longer verifies is deleted.
    /// </summary>
    public bool InstallPendingAtLaunch(IUpdateInstaller installer)
    {
        if (Pending() is not { } pending) return false;
        var path = Path.Combine(_folder, pending.File);
        if (!Version.TryParse(pending.Version, out var version) || version <= _current)
        {
            Discard(pending);
            return false;
        }
        if (!_verifier.Verify(path, _config.Publisher, out _))
        {
            Discard(pending);
            return false;
        }
        var started = installer.Install(path);
        if (started) TryDelete(PendingFile);
        return started;
    }

    private void Discard(PendingUpdate pending)
    {
        TryDelete(Path.Combine(_folder, pending.File));
        TryDelete(PendingFile);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
