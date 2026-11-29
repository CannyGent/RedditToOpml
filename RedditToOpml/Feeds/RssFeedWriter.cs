#nullable enable
using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;
using Serilog;

namespace RedditToOpml.Feeds;

public static class RssFeedWriter
{
    public static string Write(string subreddit, FeedSnapshot snapshot, int refreshIntervalMinutes = 120)
    {
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        var channel = new XElement("channel",
            new XElement("title", $"Reddit r/{subreddit} - best posts"),
            new XElement("link", $"https://www.reddit.com/r/{subreddit}/best/"),
            new XElement("description", $"Best posts from r/{subreddit}. Text may be a listing preview; open the discussion for the full post."),
            new XElement("ttl", refreshIntervalMinutes));
        if (snapshot.LastSuccess is { } updated)
            channel.Add(new XElement("lastBuildDate", updated.UtcDateTime.ToString("r", CultureInfo.InvariantCulture)));
        foreach (var post in snapshot.Posts.OrderByDescending(p => p.Published))
        {
            var html = string.IsNullOrWhiteSpace(post.Body) ? "" : $"<p>{WebUtility.HtmlEncode(XmlSafeText(post.Body)).Replace("\n", "<br />")}</p>";
            if (post.ContentUrl is { } url && url != post.Permalink)
                html += $"<p><a href=\"{WebUtility.HtmlEncode(url)}\">View linked content ({WebUtility.HtmlEncode(XmlSafeText(post.PostType))})</a></p>";
            html += $"<p><a href=\"{WebUtility.HtmlEncode(post.Permalink)}\">Read the Reddit discussion</a></p>";
            var item = new XElement("item",
                new XElement("title", XmlSafeText(post.Title)),
                new XElement("link", post.Permalink),
                new XElement("guid", new XAttribute("isPermaLink", "false"), post.Id),
                new XElement("pubDate", post.Published.UtcDateTime.ToString("r", CultureInfo.InvariantCulture)),
                new XElement("description", html),
                new XElement(content + "encoded", html));
            if (!string.IsNullOrWhiteSpace(post.Author))
                item.Add(new XElement(dc + "creator", XmlSafeText(post.Author)));
            channel.Add(item);
        }
        return new XDocument(new XDeclaration("1.0", "utf-8", null),
            new XElement("rss", new XAttribute("version", "2.0"),
                new XAttribute(XNamespace.Xmlns + "content", content),
                new XAttribute(XNamespace.Xmlns + "dc", dc), channel)).ToString();
    }

    private static string XmlSafeText(string value)
    {
        var result = new StringBuilder(value.Length);
        var replacements = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value is 0x9 or 0xA or 0xD or >= 0x20 and <= 0xD7FF or >= 0xE000 and <= 0xFFFD or >= 0x10000 and <= 0x10FFFF)
                result.Append(rune.ToString());
            else
            {
                result.Append('\uFFFD');
                replacements++;
            }
        }
        if (replacements > 0)
            Log.Warning("Replaced {Count} invalid XML characters in feed text", replacements);
        return result.ToString();
    }
}
