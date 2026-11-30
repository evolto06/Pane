using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SearchWin.Updater;

/// <summary>
/// A release newer than this build: its version, its page, and (when the release has them) the zip for this
/// machine's architecture, its setup wizard, and the release's SHA256SUMS.txt, which make a one-click update possible.
/// </summary>
public sealed record AvailableUpdate(string Version, string Page, string? Zip = null, string? Sums = null, string? Setup = null)
{
    /// <summary>A portable copy (unzipped by hand) updates from the zip.</summary>
    public bool CanInstall => Zip is not null && Sums is not null;

    /// <summary>A copy installed by the setup wizard updates by running the new setup.</summary>
    public bool CanRunSetup => Setup is not null && Sums is not null;
}

public enum UpdateOutcome
{
    NotDue,
    UpToDate,
    Available,
    Failed
}

public sealed record UpdateResult(UpdateOutcome Outcome, AvailableUpdate? Update = null, string? Message = null);

/// <summary>
/// The update check. Once a day, one request to GitHub for the latest published release of Pane, with no cookies,
/// no query string and nothing about this install. If it is newer than this build, the person is told. Nothing is
/// downloaded until they press "Update and restart" (see <see cref="UpdateInstall"/>).
/// </summary>
public sealed class UpdateCheck
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    /// <summary>The one address the updater asks. Drafts and pre-releases are never "latest".</summary>
    public static readonly Uri Feed = new("https://api.github.com/repos/evolto06/Pane/releases/latest");

    /// <summary>Release pages must be on GitHub, so a feed answer cannot send the person anywhere else.</summary>
    private const string PageHost = "github.com";

    private readonly Version _current;
    private readonly HttpMessageHandler? _handler;

    public UpdateCheck(Version current, HttpMessageHandler? handler = null)
    {
        _current = Normalize(current);
        _handler = handler;
    }

    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) => last is null || now - last.Value >= Every || now < last.Value;

    /// <summary>
    /// Asks if a day has passed since <paramref name="last"/>. <paramref name="record"/> is called with the time
    /// before the request, so a failure waits for tomorrow instead of being retried at every launch.
    /// </summary>
    public async Task<UpdateResult> CheckIfDueAsync(DateTimeOffset? last, DateTimeOffset now, Action<DateTimeOffset> record, CancellationToken cancel = default)
    {
        if (!IsDue(last, now)) return new UpdateResult(UpdateOutcome.NotDue);
        record(now);
        return await CheckAsync(cancel);
    }

    public async Task<UpdateResult> CheckAsync(CancellationToken cancel = default)
    {
        try
        {
            using var http = NewClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
            // GitHub refuses requests without a User-Agent. The product name alone: no version, no machine.
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Pane", null));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.SendAsync(request, cancel);
            if (!response.IsSuccessStatusCode)
                return new UpdateResult(UpdateOutcome.Failed, null, "Could not check for updates.");
            var json = await response.Content.ReadAsStringAsync(cancel);
            return Read(json, _current);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new UpdateResult(UpdateOutcome.Failed, null, "Could not check for updates.");
        }
    }

    /// <summary>The release zip's name for this machine, as scripts/release.ps1 names it, or null on other architectures.</summary>
    public static string? RuntimeId => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "win-x64",
        System.Runtime.InteropServices.Architecture.Arm64 => "win-arm64",
        _ => null
    };

    public static string ZipName(string version, string rid) => $"Pane-{version}-{rid}.zip";

    public static string SetupName(string version, string rid) => $"Pane-{version}-{rid}-setup.exe";

    public const string SumsName = "SHA256SUMS.txt";

    /// <summary>Reads a GitHub release ("tag_name" like v1.2.3, "html_url", "assets") against the running version.</summary>
    public static UpdateResult Read(string json, Version current) => Read(json, current, RuntimeId);

    public static UpdateResult Read(string json, Version current, string? rid)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("html_url", out var html) || html.ValueKind != JsonValueKind.String ||
            ParseVersion(tag.GetString()) is not { } version ||
            !Uri.TryCreate(html.GetString(), UriKind.Absolute, out var page) || !IsGitHub(page))
            return new UpdateResult(UpdateOutcome.Failed, null, "Could not read the newest release.");
        if (IsTrue(root, "draft") || IsTrue(root, "prerelease"))
            return new UpdateResult(UpdateOutcome.UpToDate);

        var shown = Show(version);
        if (version <= Normalize(current)) return new UpdateResult(UpdateOutcome.UpToDate);
        var zip = rid is null ? null : Asset(root, ZipName(shown, rid));
        var setup = rid is null ? null : Asset(root, SetupName(shown, rid));
        var sums = Asset(root, SumsName);
        return new UpdateResult(UpdateOutcome.Available, new AvailableUpdate(shown, page.AbsoluteUri, zip, sums, setup));
    }

    /// <summary>The download address of the release file with exactly this name, if it is an https address on GitHub.</summary>
    private static string? Asset(JsonElement root, string name)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var a in assets.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object ||
                !a.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString() != name ||
                !a.TryGetProperty("browser_download_url", out var u) || u.ValueKind != JsonValueKind.String)
                continue;
            return Uri.TryCreate(u.GetString(), UriKind.Absolute, out var url) && IsGitHub(url) ? url.AbsoluteUri : null;
        }
        return null;
    }

    public static bool IsGitHub(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && string.Equals(url.Host, PageHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>"v1.2.3" or "1.2.3" (or two to four parts) to a version with every part set; anything else is null.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        return Version.TryParse(t, out var v) ? Normalize(v) : null;
    }

    /// <summary>Unset parts become 0, so 1.2.0 and 1.2.0.0 are the same version.</summary>
    public static Version Normalize(Version v) =>
        new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>1.2.0.0 is shown as 1.2.0, the way releases are tagged.</summary>
    public static string Show(Version v) => v.Revision > 0 ? v.ToString(4) : v.ToString(3);

    private static bool IsTrue(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    private HttpClient NewClient() => _handler is null
        ? new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) }
        : new HttpClient(_handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
}
