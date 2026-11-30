namespace SearchWin.Passwords;

/// <summary>A login that was typed and sent, held until it is known whether it worked.</summary>
public sealed record PendingLogin(Guid Tab, string Site, string Username, string Password, string Attempt = "");

/// <summary>
/// The app offers to save only after a sign-in actually succeeded: a sign-in form was submitted, and either
/// the next page that loads in that tab is not a sign-in form again, or a single-page app removed the form
/// without a navigation. A failed sign-in brings the form back, and is dropped. A prompt already shown is
/// withdrawn if the page reports that the form came back.
/// The typed password is held in memory only, for this one decision, and is dropped whatever it is.
/// </summary>
public sealed class LoginTracker
{
    private readonly Dictionary<Guid, PendingLogin> _pending = [];

    /// <summary>A sign-in form was submitted in a tab. The attempt ties later messages to this one.</summary>
    public void Submitted(Guid tab, string site, string username, string password, string attempt = "")
    {
        if (site.Length == 0 || password.Length == 0) return;
        _pending[tab] = new PendingLogin(tab, site, username, password, attempt);
    }

    /// <summary>
    /// A page finished loading in the tab. Returns the login to offer saving, if the form submitted before
    /// has gone and the page is still on the same site; or null. When the message belongs to the held
    /// attempt, what was held is dropped either way. A message from an older attempt leaves a newer one alone.
    /// </summary>
    public PendingLogin? Loaded(Guid tab, string? site, bool pageHasPasswordForm, string attempt = "")
    {
        if (!_pending.TryGetValue(tab, out var pending)) return null;
        if (!MatchesAttempt(pending.Attempt, attempt)) return null;
        _pending.Remove(tab);
        return !pageHasPasswordForm && string.Equals(pending.Site, site, StringComparison.Ordinal) ? pending : null;
    }

    public bool Has(Guid tab) => _pending.ContainsKey(tab);

    /// <summary>The tab is gone, or the feature was turned off: drop whatever it holds.</summary>
    public void Forget(Guid tab) => _pending.Remove(tab);

    /// <summary>Drop the held login only if it is still the attempt the page is talking about.</summary>
    public bool ForgetIf(Guid tab, string attempt)
    {
        if (!_pending.TryGetValue(tab, out var pending) || !MatchesAttempt(pending.Attempt, attempt)) return false;
        return _pending.Remove(tab);
    }

    public void ForgetAll() => _pending.Clear();

    // An empty attempt is an older script or a test: it still matches.
    public static bool MatchesAttempt(string held, string incoming) =>
        held.Length == 0 || incoming.Length == 0 || string.Equals(held, incoming, StringComparison.Ordinal);
}
