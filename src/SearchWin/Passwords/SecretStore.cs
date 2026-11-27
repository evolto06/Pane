using System.IO;
using Windows.Security.Credentials;

namespace SearchWin.Passwords;

/// <summary>A saved account, without its password: what lists and offers show.</summary>
public sealed record SavedAccount(string Site, string Username);

/// <summary>
/// Where the passwords live: Windows Credential Manager, and nowhere else. Never a JSON file, never a log.
/// An interface so the rules around it can be checked in tests with a fake.
/// </summary>
public interface ISecretStore
{
    IReadOnlyList<SavedAccount> List();
    string? GetPassword(string site, string username);
    void Put(string site, string username, string password);
    bool Remove(string site, string username);
}

/// <summary>
/// <see cref="PasswordVault"/> (Credential Manager). Every credential is tagged with the app's resource
/// name, <c>SearchWin:site:&lt;registrable domain&gt;</c>, so it is told apart from anyone else's.
/// </summary>
public sealed class PasswordVaultSecretStore : ISecretStore
{
    /// <summary>The prefix of every resource name this app writes.</summary>
    public const string ResourcePrefix = "SearchWin:site:";

    private readonly string _prefix;

    public PasswordVaultSecretStore(string? prefix = null) => _prefix = prefix ?? ResourcePrefix;

    public string ResourceFor(string site) => _prefix + site;

    private static PasswordVault Vault() => new();

    public IReadOnlyList<SavedAccount> List()
    {
        try
        {
            return Vault().RetrieveAll()
                .Where(c => c.Resource.StartsWith(_prefix, StringComparison.Ordinal))
                .Select(c => new SavedAccount(c.Resource[_prefix.Length..], c.UserName))
                .OrderBy(a => a.Site, StringComparer.Ordinal).ThenBy(a => a.Username, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (IsNothingStored(ex))
        {
            return [];
        }
    }

    public string? GetPassword(string site, string username)
    {
        try
        {
            var credential = Vault().Retrieve(ResourceFor(site), username);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (Exception ex) when (IsNothingStored(ex))
        {
            return null;
        }
    }

    public void Put(string site, string username, string password)
    {
        var vault = Vault();
        Remove(site, username);
        vault.Add(new PasswordCredential(ResourceFor(site), username, password));
    }

    public bool Remove(string site, string username)
    {
        try
        {
            var vault = Vault();
            vault.Remove(vault.Retrieve(ResourceFor(site), username));
            return true;
        }
        catch (Exception ex) when (IsNothingStored(ex))
        {
            return false;
        }
    }

    // PasswordVault reports "no such credential" as an exception with HRESULT ERROR_NOT_FOUND (0x80070490).
    private static bool IsNothingStored(Exception ex) =>
        ex.HResult == unchecked((int)0x80070490) || ex is FileNotFoundException;
}
