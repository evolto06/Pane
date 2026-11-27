using System.Text.Json;
using SearchWin.Store;

namespace SearchWin.Shell;

/// <summary>The Phase 4 side of the Settings page: toggles' values, the lists (extensions, passwords, routes) and their actions.</summary>
public static class SettingsExtras
{
    private const char Sep = '\u001f';

    public sealed record Row(string Id, string Title, string? Detail, IReadOnlyList<RowAction> Actions);

    public sealed record RowAction(string Id, string Label);

    public static IReadOnlyDictionary<string, object?> WithExtras(Browser b, Dictionary<string, object?> values)
    {
        foreach (var key in ExtrasSettings.Keys)
            values["extras." + key] = b.GetExtra(key);
        return values;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<Row>> Lists(Browser b)
    {
        var lists = new Dictionary<string, IReadOnlyList<Row>>();

        if (b.Extras.Extensions)
        {
            lists["extensions.list"] = b.ExtensionList.Items.Select(e => new Row(e.Id,
                e.Name + (e.Version.Length > 0 ? "  " + e.Version : ""),
                (e.Unpacked ? "Unpacked folder. " : "") + (e.Enabled ? "On" : "Off") + (e.Pinned ? ". Pinned next to the puzzle button" : ""),
                new List<RowAction>
                {
                    new("extensions.list.toggle", e.Enabled ? "Turn off" : "Turn on"),
                    new("extensions.list.pin", e.Pinned ? "Unpin" : "Pin"),
                }.Concat(e.Unpacked ? [new RowAction("extensions.list.reload", "Reload")] : [])
                 .Append(new RowAction("extensions.list.remove", "Remove")).ToList())).ToList();
        }

        if (b.Extras.Passwords)
        {
            lists["passwords.list"] = b.SavedPasswords.All().Select(a => new Row(a.Site + Sep + a.Username, a.Username, a.Site,
                [new RowAction("passwords.list.copy", "Copy password"), new RowAction("passwords.list.remove", "Remove")])).ToList();
        }

        if (b.Extras.SpaceRoutes)
        {
            lists["routes.list"] = b.Routes.Select(r => new Row(r.Site, r.Site, "Opens in " + (b.SpaceById(r.Space)?.Name ?? "a space that is gone"),
                [new RowAction("routes.list.remove", "Remove")])).ToList();
        }
        return lists;
    }

    public static IReadOnlyDictionary<string, object> Choices(Browser b) => new Dictionary<string, object>
    {
        ["routes.list"] = b.Spaces.Select(s => new { value = s.Id.ToString(), title = s.Name }).ToList()
    };

    public static IReadOnlyDictionary<string, string> Notices(Browser b)
    {
        var notices = new Dictionary<string, string>
        {
            ["extensions.list"] = b.ExtensionNotice,
            ["passwords.import"] = b.PasswordNotice,
            ["extras.updater"] = b.UpdateNotice,
        };
        foreach (var source in new[] { "chrome", "edge", "firefox", "arc" })
            notices["import." + source] = b.ImportNotice;
        return notices;
    }

    private static string Text(JsonElement v, string name = "text") =>
        v.ValueKind == JsonValueKind.Object && v.TryGetProperty(name, out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";

    /// <summary>The page's buttons. Long ones run in the background and the page asks again for the state.</summary>
    public static bool Act(Browser b, string id, JsonElement value)
    {
        var rowId = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        switch (id)
        {
            case "extensions.list.add": _ = b.InstallExtensionAsync(Text(value)); return true;
            case "extensions.list.toggle":
                _ = b.SetExtensionEnabledAsync(rowId, b.ExtensionList.Find(rowId) is { Enabled: false }); return true;
            case "extensions.list.pin":
                b.SetExtensionPinned(rowId, b.ExtensionList.Find(rowId) is { Pinned: false }); return true;
            case "extensions.list.reload": _ = b.ReloadExtensionAsync(rowId); return true;
            case "extensions.list.remove": _ = b.RemoveExtensionAsync(rowId); return true;
            case "extensions.unpacked": _ = PickAndLoadAsync(b); return true;

            case "passwords.import": _ = ImportPasswordsAsync(b); return true;
            case "passwords.list.copy":
                if (rowId.Split(Sep) is [var site, var user]) _ = b.CopyPasswordAsync(site, user);
                return true;
            case "passwords.list.remove":
                if (rowId.Split(Sep) is [var s2, var u2]) { b.SavedPasswords.Remove(s2, u2); }
                return true;

            case "routes.list.add":
                return Guid.TryParse(Text(value, "choice"), out var space) && b.AddRoute(Text(value), space);
            case "routes.list.remove": return b.RemoveRoute(rowId);

            case "import.chrome": case "import.edge": case "import.firefox": case "import.arc":
                _ = b.ImportFromAsync(id["import.".Length..]);
                return true;
            default:
                return false;
        }
    }

    private static async Task PickAndLoadAsync(Browser b)
    {
        if (b.FolderPicker is null) return;
        if (await b.FolderPicker() is { } folder) await b.LoadUnpackedExtensionAsync(folder);
    }

    private static async Task ImportPasswordsAsync(Browser b)
    {
        if (b.CsvPicker is null || await b.CsvPicker() is not { } text) return;
        var count = b.ImportPasswordsCsv(text);
        b.PasswordNotice = $"{count.Added} added, {count.Updated} updated, {count.Skipped} already there.";
    }
}
