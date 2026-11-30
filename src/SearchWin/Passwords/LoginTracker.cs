namespace SearchWin.Passwords;

/// <summary>A login that was typed and sent, held until it is known whether it worked.</summary>
public sealed record PendingLogin(Guid Tab, string Site, string Username, string Password);

/// <summary>
/// The app offers to save only after a sign-in actually succeeded: a sign-in form was submitted, and either
/// the next page that loads in that tab is not a sign-in form again, or a single-page app removed the form
/// without a navigation. A failed sign-in brings the form back, and is dropped.
/// The typed password is held in memory only, for this one decision, and is dropped whatever it is.
/// </summary>
public sealed class LoginTracker
{
    private readonly Dictionary<Guid, PendingLogin> _pending = [];

    /// <summary>A sign-in form was submitted in a tab.</summary>
    public void Submitted(Guid tab, string site, string username, string password)
    {
        if (site.Length == 0 || password.Length == 0) return;
        _pending[tab] = new PendingLogin(tab, site, username, password);
    }

    /// <summary>
    /// A page finished loading in the tab. Returns the login to offer saving, if the form submitted before
    /// has gone and the page is still on the same site; or null. Either way what was held is dropped.
    /// </summary>
    public PendingLogin? Loaded(Guid tab, string? site, bool pageHasPasswordForm)
    {
        if (!_pending.Remove(tab, out var pending)) return null;
        return !pageHasPasswordForm && string.Equals(pending.Site, site, StringComparison.Ordinal) ? pending : null;
    }

    public bool Has(Guid tab) => _pending.ContainsKey(tab);

    public void Forget(Guid tab) => _pending.Remove(tab);

    /// <summary>The feature was turned off: drop everything held for every tab.</summary>
    public void ForgetAll() => _pending.Clear();
}
