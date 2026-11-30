using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SearchWin.Updater;

/// <summary>A release newer than this build: its version and the page to download it from.</summary>
public sealed record AvailableUpdate(string Version, string Page);

public enum UpdateOutcome
{
    NotDue,
    UpToDate,
    Available,
    Failed
}

public sealed record UpdateResult(UpdateOutcome Outcome, AvailableUpdate? Update = null, string? Message = null);

/// <summary>
/// The updater, notify-only. Once a day, one request to GitHub for the latest published release of Pane, with no
/// cookies, no query string and nothing about this install. If it is newer than this build, the person is told and
/// can open the release page. Nothing is downloaded or installed by the app itself: Pane ships unsigned zips, and
/// running a file that cannot be checked against a publisher is not something the app does on its own.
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

    /// <summary>Reads a GitHub release ("tag_name" like v1.2.3, "html_url") against the running version.</summary>
    public static UpdateResult Read(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("html_url", out var html) || html.ValueKind != JsonValueKind.String ||
            ParseVersion(tag.GetString()) is not { } version ||
            !Uri.TryCreate(html.GetString(), UriKind.Absolute, out var page) ||
            page.Scheme != Uri.UriSchemeHttps || !string.Equals(page.Host, PageHost, StringComparison.OrdinalIgnoreCase))
            return new UpdateResult(UpdateOutcome.Failed, null, "Could not read the newest release.");
        if (IsTrue(root, "draft") || IsTrue(root, "prerelease"))
            return new UpdateResult(UpdateOutcome.UpToDate);

        var shown = Show(version);
        return version > Normalize(current)
            ? new UpdateResult(UpdateOutcome.Available, new AvailableUpdate(shown, page.AbsoluteUri))
            : new UpdateResult(UpdateOutcome.UpToDate);
    }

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
