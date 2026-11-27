using System.Text;

namespace SearchWin.Passwords;

public sealed record CsvLogin(Uri Url, string Username, string Password);

/// <summary>Chrome's and Edge's password export: <c>name,url,username,password[,note]</c>, in CSV with quoted fields.</summary>
public static class PasswordCsv
{
    public static IReadOnlyList<CsvLogin> Parse(string csv)
    {
        var rows = Rows(csv);
        if (rows.Count == 0) return [];
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int url = header.IndexOf("url"), user = header.IndexOf("username"), pass = header.IndexOf("password");
        if (url < 0 || user < 0 || pass < 0) return [];

        var result = new List<CsvLogin>();
        foreach (var row in rows.Skip(1))
        {
            if (row.Count <= Math.Max(url, Math.Max(user, pass))) continue;
            if (!Uri.TryCreate(row[url].Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) continue;
            if (row[pass].Length == 0 || row[user].Length == 0) continue;
            result.Add(new CsvLogin(u, row[user], row[pass]));
        }
        return result;
    }

    private static List<List<string>> Rows(string text)
    {
        const char Quote = (char)34;
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var any = false;
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == Quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == Quote) { field.Append(Quote); i++; }
                    else quoted = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case Quote: quoted = true; any = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); any = true; break;
                case '\r': break;
                case '\n':
                    if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
                    row = []; field.Clear(); any = false;
                    break;
                default: field.Append(c); any = true; break;
            }
        }
        if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
