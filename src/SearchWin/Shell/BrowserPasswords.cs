using System.Text.Json;
using SearchWin.Passwords;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>Saved accounts offered beneath the field that has focus, for the page's own site only.</summary>
public sealed record PasswordOffer(Guid Tab, double X, double Y, IReadOnlyList<SavedAccount> Accounts);

/// <summary>A sign-in that worked, with the question whether to keep it. Dropped on any answer.</summary>
public sealed record SavePrompt(PendingLogin Login, bool Replaces);

/// <summary>
/// Passwords (off by default): offers under a focused sign-in field, filling only when an account is picked, and
/// saving only after a sign-in actually succeeded. Everything goes through Credential Manager.
/// </summary>
public sealed partial class Browser
{
    private readonly LoginTracker _loginWatch = new();

    public PasswordOffer? CurrentOffer { get; private set; }
    public SavePrompt? CurrentSavePrompt { get; private set; }

    /// <summary>The offer under the focused field, only while its tab is the one in front.</summary>
    public PasswordOffer? ActiveOffer => CurrentOffer is { } offer && offer.Tab == ActiveTabId ? offer : null;

    /// <summary>The question to save, only while its tab is the one in front.</summary>
    public SavePrompt? ActiveSavePrompt => CurrentSavePrompt is { } prompt && prompt.Login.Tab == ActiveTabId ? prompt : null;

    public bool PasswordsEnabled => Extras.Passwords;

    /// <summary>What the last import said (counts only).</summary>
    public string PasswordNotice { get; set; } = "";

    /// <summary>Raised when the offer under a field or the question to save appeared or went.</summary>
    public event Action? PasswordUiChanged;

    private void ClearPasswords()
    {
        _loginWatch.ForgetAll();
        CurrentOffer = null;
        CurrentSavePrompt = null;
        PasswordUiChanged?.Invoke();
    }

    /// <summary>The tab is gone: so is anything held or asked for it.</summary>
    private void ForgetTabPasswords(Guid tab)
    {
        _loginWatch.Forget(tab);
        var changed = false;
        if (CurrentOffer is { } offer && offer.Tab == tab)
        {
            CurrentOffer = null;
            changed = true;
        }
        if (CurrentSavePrompt is { } prompt && prompt.Login.Tab == tab)
        {
            CurrentSavePrompt = null;
            changed = true;
        }
        if (changed) PasswordUiChanged?.Invoke();
    }

    /// <summary>A message from forms.js (already checked for the page's secret).</summary>
    private void HandleFormMessage(Tab tab, JsonElement root)
    {
        if (!Extras.Passwords) return;
        var op = root.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
        var page = tab.Url;

        // The script says which origin it runs in; a message from a page the tab has since left is dropped.
        if (!root.TryGetProperty("origin", out var origin) || origin.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(origin.GetString(), UriKind.Absolute, out var from) || page is null ||
            !FillPolicy.SameOrigin(from, page))
            return;

        // One sign-in attempt can send several messages; the id keeps an old answer from a newer one.
        var attempt = root.TryGetProperty("attempt", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";

        switch (op)
        {
            case "focus":
                if (!ReferenceEquals(tab, ActiveTab)) return;
                var accounts = SavedPasswords.OffersFor(page);
                CurrentOffer = accounts.Count == 0
                    ? null
                    : new PasswordOffer(tab.Id, Number(root, "x"), Number(root, "y"), accounts);
                PasswordUiChanged?.Invoke();
                break;

            case "submit":
                if (tab.IsPrivate || FillPolicy.SiteOf(page) is not { } site) return;
                var username = root.TryGetProperty("username", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
                var password = root.TryGetProperty("password", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                _loginWatch.Submitted(tab.Id, site, username, password, attempt);
                break;

            case "loaded":
                var hasForm = root.TryGetProperty("hasPasswordForm", out var h) && h.ValueKind == JsonValueKind.True;
                if (_loginWatch.Loaded(tab.Id, FillPolicy.SiteOf(page), hasForm, attempt) is not { } pending) return;
                // Already saved exactly as typed: nothing to ask.
                var saved = SavedPasswords.PasswordToFill(page, null, pending.Site, pending.Username);
                if (saved == pending.Password) return;
                CurrentSavePrompt = new SavePrompt(pending, saved is not null);
                PasswordUiChanged?.Invoke();
                break;

            case "stalled":
                // The form came back (or never went away): this was not a sign-in that worked.
                _loginWatch.ForgetIf(tab.Id, attempt);
                break;

            case "withdraw":
                // The form came back after success was reported. Withdraw the question if it is still open.
                _loginWatch.ForgetIf(tab.Id, attempt);
                if (CurrentSavePrompt is { } shown && shown.Login.Tab == tab.Id &&
                    LoginTracker.MatchesAttempt(shown.Login.Attempt, attempt))
                {
                    CurrentSavePrompt = null;
                    PasswordUiChanged?.Invoke();
                }
                break;
        }
    }

    private static double Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;

    /// <summary>The person picked an account: now, and only now, it is filled in.</summary>
    public async Task<bool> FillAccountAsync(SavedAccount account)
    {
        if (!Extras.Passwords || ActiveTab is not { Host: { } host } tab) return false;
        var password = SavedPasswords.PasswordToFill(tab.Url, null, account.Site, account.Username);
        CurrentOffer = null;
        PasswordUiChanged?.Invoke();
        if (password is null) return false;
        var script = $"window.__searchWinFill && window.__searchWinFill({JsonSerializer.Serialize(account.Username)}, {JsonSerializer.Serialize(password)})";
        return await host.RunScriptAsync(script) == "true";
    }

    public void DismissOffer()
    {
        if (CurrentOffer is null) return;
        CurrentOffer = null;
        PasswordUiChanged?.Invoke();
    }

    /// <summary>"Save": the sign-in that worked goes to Credential Manager, for the site it was typed on.</summary>
    public bool SavePendingLogin()
    {
        if (CurrentSavePrompt is not { } prompt) return false;
        CurrentSavePrompt = null;
        PasswordUiChanged?.Invoke();
        return SavedPasswords.Save(prompt.Login.Site, prompt.Login.Username, prompt.Login.Password);
    }

    public void DismissSavePrompt()
    {
        if (CurrentSavePrompt is null) return;
        CurrentSavePrompt = null;
        PasswordUiChanged?.Invoke();
    }

    /// <summary>Copying a saved password out needs Windows Hello. The text goes to the clipboard through <see cref="CopyTextRequested"/>.</summary>
    public async Task<bool> CopyPasswordAsync(string site, string username)
    {
        if (!Extras.Passwords) return false;
        var password = await SavedPasswords.PasswordToCopyAsync(site, username);
        if (password is null) return false;
        CopyTextRequested?.Invoke(password);
        return true;
    }

    /// <summary>A Chrome or Edge CSV export, read by the window and handed here as text.</summary>
    public ImportCount ImportPasswordsCsv(string csv)
    {
        var count = Extras.Passwords ? SavedPasswords.ImportCsv(csv) : new ImportCount(0, 0, 0);
        ExtrasChanged?.Invoke();
        return count;
    }

    /// <summary>The window raises this to pick a CSV file; set by it.</summary>
    public Func<Task<string?>>? CsvPicker { get; set; }
}
