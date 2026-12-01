namespace SearchWin.Passwords;

public sealed record ImportCount(int Added, int Updated, int Skipped);

/// <summary>
/// Saving, offering, copying and importing logins, all through an <see cref="ISecretStore"/>. Nothing here
/// writes a password to a file or a log.
/// </summary>
public sealed class PasswordsService
{
    private readonly ISecretStore _store;
    private readonly IUserVerifier _verifier;

    public PasswordsService(ISecretStore store, IUserVerifier? verifier = null)
    {
        _store = store;
        _verifier = verifier ?? new WindowsHelloVerifier();
    }

    public IReadOnlyList<SavedAccount> All() => _store.List();

    /// <summary>The accounts that may be offered under a focused field. Nothing is filled until one is picked.</summary>
    public IReadOnlyList<SavedAccount> OffersFor(Uri? top, Uri? frame = null) =>
        _store.List().Where(a => FillPolicy.MayOffer(a.Site, top, frame)).ToList();

    public bool Save(Uri page, string username, string password) =>
        FillPolicy.SiteOf(page) is { } site && Save(site, username, password);

    /// <summary>Keep a login for the site it was entered on, not for whatever page the tab shows later.</summary>
    public bool Save(string site, string username, string password)
    {
        if (site.Length == 0 || password.Length == 0) return false;
        _store.Put(site, username, password);
        return true;
    }

    /// <summary>The password of an offered account, for filling it: only for a page it may be offered on.</summary>
    public string? PasswordToFill(Uri? top, Uri? frame, string site, string username) =>
        FillPolicy.MayOffer(site, top, frame) ? _store.GetPassword(site, username) : null;

    /// <summary>Copying a password out requires Windows Hello. Returns null if it was not proved or not found.</summary>
    public async Task<string?> PasswordToCopyAsync(string site, string username)
    {
        if (!await _verifier.VerifyAsync($"Copy the password for {username} on {site}")) return null;
        return _store.GetPassword(site, username);
    }

    public bool Remove(string site, string username) => _store.Remove(site, username);

    /// <summary>
    /// Logins from a Chrome or Edge CSV export. One that is already saved for the site and username is
    /// updated if its password differs and left alone otherwise, so importing twice adds nothing.
    /// </summary>
    public ImportCount ImportCsv(string csv)
    {
        int added = 0, updated = 0, skipped = 0;
        var known = _store.List().ToHashSet();
        foreach (var login in PasswordCsv.Parse(csv))
        {
            if (FillPolicy.SiteOf(login.Url) is not { } site) { skipped++; continue; }
            var account = new SavedAccount(site, login.Username);
            if (known.Contains(account))
            {
                if (_store.GetPassword(site, login.Username) == login.Password) { skipped++; continue; }
                _store.Put(site, login.Username, login.Password);
                updated++;
            }
            else
            {
                _store.Put(site, login.Username, login.Password);
                known.Add(account);
                added++;
            }
        }
        return new ImportCount(added, updated, skipped);
    }
}
