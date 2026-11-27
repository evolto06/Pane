using System.Text;
using System.Xml;

namespace SearchWin.LiveFolders;

public sealed record FeedItem(string Title, string Link);

/// <summary>A feed read: its title and its newest items.</summary>
public sealed record FeedRead(string Title, IReadOnlyList<FeedItem> Items);

/// <summary>
/// Reads RSS 2.0, RSS 1.0 (RDF) and Atom (upstream LiveFolders.swift): items with a title and a web link.
/// Anything else, or a link that is not http or https, is skipped. No DTD is ever read.
/// </summary>
public static class FeedParser
{
    public const int MostItems = 30;

    public static FeedRead? Parse(string xml) => Parse(Encoding.UTF8.GetBytes(xml));

    public static FeedRead? Parse(byte[] data)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true,
            IgnoreWhitespace = true, MaxCharactersInDocument = 8_000_000
        };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(data), settings);
            var items = new List<FeedItem>();
            string feedTitle = "";
            var depth = new Stack<string>();
            string? title = null, link = null;
            var inItem = false;

            // ReadElementContentAsString leaves the reader on the node after the element, so that node is not read again.
            var positioned = false;
            while (positioned || reader.Read())
            {
                positioned = false;
                if (reader.NodeType == XmlNodeType.Element)
                {
                    var name = reader.LocalName.ToLowerInvariant();
                    var empty = reader.IsEmptyElement;
                    if (name is "item" or "entry")
                    {
                        inItem = true; title = null; link = null;
                        if (!empty) depth.Push(name);
                        continue;
                    }
                    if (name == "link" && inItem)
                    {
                        // Atom: <link href="..." rel="alternate"/>; RSS: <link>text</link>.
                        var href = reader.GetAttribute("href");
                        var rel = reader.GetAttribute("rel");
                        if (href is not null)
                        {
                            if (rel is null or "alternate") link ??= href;
                            if (!empty) depth.Push(name);
                            continue;
                        }
                        if (!empty) { link ??= reader.ReadElementContentAsString().Trim(); positioned = true; }
                        continue;
                    }
                    if (name == "title")
                    {
                        if (empty) continue;
                        var text = Clean(reader.ReadElementContentAsString());
                        positioned = true;
                        if (inItem) title ??= text;
                        else if (feedTitle.Length == 0) feedTitle = text;
                        continue;
                    }
                    if (!empty) depth.Push(name);
                }
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    if (depth.Count == 0) continue;
                    var name = depth.Pop();
                    if (name is "item" or "entry" && inItem)
                    {
                        inItem = false;
                        if (Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0)
                            items.Add(new FeedItem(string.IsNullOrWhiteSpace(title) ? u.Host : title!, u.AbsoluteUri));
                        if (items.Count >= MostItems) break;
                    }
                }
            }
            return items.Count == 0 && feedTitle.Length == 0 ? null : new FeedRead(feedTitle, items);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string Clean(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    /// <summary>What was typed, as a feed address: http or https, with a scheme added when missing.</summary>
    public static Uri? Address(string? typed)
    {
        var t = typed?.Trim() ?? "";
        if (t.Length == 0 || t.Contains(' ')) return null;
        if (!t.Contains("://")) t = "https://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0 ? u : null;
    }
}
