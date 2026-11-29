#nullable enable
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using Serilog;

namespace RedditToOpml.Feeds;

public interface IRedditScraper
{
    Task<RedditPost[]> FetchAsync(string subreddit, CancellationToken cancellationToken);
}

public sealed class RedditCollectionException(string message, bool global, TimeSpan? retryAfter = null) : Exception(message)
{
    public bool Global { get; } = global;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed partial class RedditBrowserScraper(IOptions<RedditFeedOptions> options, TimeProvider clock) : IRedditScraper, IDisposable
{
    private IPlaywright? _playwright;

    public async Task<RedditPost[]> FetchAsync(string subreddit, CancellationToken cancellationToken)
    {
        var name = SubredditName.Normalize(subreddit) ?? throw new ArgumentException("Invalid subreddit", nameof(subreddit));
        cancellationToken.ThrowIfCancellationRequested();
        _playwright ??= await Playwright.CreateAsync();
        IBrowser? browser = null;
        IPage? page = null;
        try
        {
            browser = await _playwright.Chromium.ConnectOverCDPAsync(options.Value.CdpEndpoint,
                new() { Timeout = options.Value.NavigationTimeoutSeconds * 1000 });
            var context = browser.Contexts.FirstOrDefault()
                ?? throw new RedditCollectionException("CloakBrowser has no existing context.", true);
            page = await context.NewPageAsync();
            page.SetDefaultTimeout(20000);
            cancellationToken.ThrowIfCancellationRequested();
            var response = await page.GotoAsync($"https://www.reddit.com/r/{name}/best/",
                new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = options.Value.NavigationTimeoutSeconds * 1000 });
            if (response is null)
                throw new RedditCollectionException("Reddit navigation returned no response.", true);
            var headers = await response.AllHeadersAsync();
            if (response.Status is 403 or 429)
                throw new RedditCollectionException($"Reddit returned HTTP {response.Status}.", true,
                    ParseRetryAfter(headers.GetValueOrDefault("retry-after"), clock.GetUtcNow()));
            if (!response.Ok)
                throw new RedditCollectionException($"Reddit returned HTTP {response.Status}.", response.Status >= 500);
            await WaitForListingAsync(page, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var result = await page.EvaluateAsync<BrowserListing>(ListingExtractionScript);
            if (result.Blocked)
                throw new RedditCollectionException("Reddit displayed an access challenge; manual review required.", true);
            if (result.Posts.Length == 0)
                throw new RedditCollectionException("No posts found; refusing to replace the last good feed.", false);
            return result.Posts.Select(p => ParsePost(p, name)).DistinctBy(p => p.Id).ToArray();
        }
        catch (PlaywrightException e)
        {
            throw new RedditCollectionException($"Browser collection failed: {e.Message}", true);
        }
        finally
        {
            // Close only our tab. Closing a CDP-connected Playwright browser disconnects the client.
            if (page is not null)
            {
                try { await page.CloseAsync(); }
                catch (PlaywrightException e) { Log.Warning(e, "Could not close collector tab"); }
            }
            if (browser is not null)
            {
                try { await browser.CloseAsync(); }
                catch (PlaywrightException e) { Log.Warning(e, "Could not disconnect collector from CDP"); }
            }
        }
    }

    internal static async Task WaitForListingAsync(IPage page, CancellationToken cancellationToken)
    {
        await page.WaitForFunctionAsync(ListingReadinessScript);
        cancellationToken.ThrowIfCancellationRequested();
        var count = await page.Locator("shreddit-post").CountAsync();
        // Short initial renders can leave the first lazy-loaded batch below the viewport.
        if (count is > 0 and < 25)
        {
            Log.Information("Only {Count} posts rendered; scrolling once to load the first listing batch", count);
            await page.EvaluateAsync("""
                () => {
                    delete window.__redditFeedReadiness;
                    const root = document.documentElement;
                    if (root)
                        window.scrollTo(0, root.scrollHeight);
                }
                """);
            await page.WaitForFunctionAsync(ListingReadinessScript);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    internal const string ListingReadinessScript = """
        () => {
            const body = document.body;
            if (!body)
                return false;
            const count = document.querySelectorAll('shreddit-post').length;
            if (count === 0 && /blocked by network security|verify you are human|too many requests|access denied|you've been blocked/i.test(body.innerText))
                return true;
            const now = performance.now();
            const state = window.__redditFeedReadiness ??= { started: now, changed: now, count };
            if (count !== state.count) {
                state.count = count;
                state.changed = now;
            }
            return count > 0 && now - state.started >= 5000 && now - state.changed >= 2000;
        }
        """;

    internal const string ListingExtractionScript = """
        () => ({
            Blocked: !!document.body && !document.querySelector('shreddit-post') &&
                /blocked by network security|verify you are human|too many requests|access denied|you've been blocked/i.test(document.body.innerText),
            Posts: [...document.querySelectorAll('shreddit-post')]
                .filter(p => !p.closest('shreddit-ad-post') && !p.hasAttribute('promoted') && !p.hasAttribute('is-ad'))
                .map(p => ({
                    Id: p.getAttribute('id'),
                    Title: p.getAttribute('post-title'),
                    Permalink: p.getAttribute('permalink'),
                    Published: p.querySelector('time[datetime]')?.getAttribute('datetime') || p.getAttribute('created-timestamp'),
                    Author: p.getAttribute('author'),
                    Body: p.querySelector('shreddit-post-text-body[slot="text-body"]')?.innerText ||
                        p.querySelector('[slot="text-body"]')?.innerText || null,
                    ContentUrl: p.getAttribute('content-href'),
                    PostType: p.getAttribute('post-type') || 'text'
                }))
        })
        """;

    internal static TimeSpan? ParseRetryAfter(string? value, DateTimeOffset now)
    {
        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
            return TimeSpan.FromSeconds(Math.Min(seconds, Math.Floor((DateTimeOffset.MaxValue - now).TotalSeconds)));
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            return date > now ? date - now : TimeSpan.Zero;
        return null;
    }

    internal static RedditPost ParsePost(BrowserPost post, string subreddit)
    {
        if (post.Id is null || !PostId().IsMatch(post.Id) || string.IsNullOrWhiteSpace(post.Title) ||
            !DateTimeOffset.TryParse(post.Published, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var published) ||
            post.Permalink is null ||
            !Uri.TryCreate(new Uri("https://www.reddit.com"), post.Permalink, out var permalink) ||
            permalink.Scheme != "https" || permalink.Host != "www.reddit.com" ||
            !permalink.AbsolutePath.StartsWith($"/r/{subreddit}/comments/", StringComparison.OrdinalIgnoreCase))
            throw new RedditCollectionException("Post metadata is missing or invalid; Reddit's markup may have changed.", false);
        string? content = null;
        if (!string.IsNullOrWhiteSpace(post.ContentUrl))
        {
            if (!Uri.TryCreate(new Uri("https://www.reddit.com"), post.ContentUrl, out var url) || url.Scheme is not ("https" or "http"))
                throw new RedditCollectionException("Post contains an invalid content URL.", false);
            content = url.AbsoluteUri;
        }
        return new(post.Id, post.Title, permalink.AbsoluteUri, published, post.Author, post.Body, content, post.PostType);
    }

    [GeneratedRegex("^t3_[a-z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PostId();

    public void Dispose() => _playwright?.Dispose();

    public sealed class BrowserListing
    {
        public bool Blocked { get; set; }
        public BrowserPost[] Posts { get; set; } = [];
    }

    public sealed class BrowserPost
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public string? Permalink { get; set; }
        public string? Published { get; set; }
        public string? Author { get; set; }
        public string? Body { get; set; }
        public string? ContentUrl { get; set; }
        public string PostType { get; set; } = "text";
    }
}
