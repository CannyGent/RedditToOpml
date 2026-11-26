using Microsoft.Playwright;
using RedditToOpml.Feeds;
using Xunit;

namespace RedditToOpml.Tests;

public sealed class BrowserListingTests
{
    [CdpFact]
    public async Task ListingWaitsForBodyAndLoadsOnlyOneBatchForShortRenders()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync(
            Environment.GetEnvironmentVariable("REDDIT_TEST_CDP_ENDPOINT")!, new() { Timeout = 20000 });
        var page = await browser.Contexts[0].NewPageAsync();
        try
        {
            await page.SetViewportSizeAsync(1000, 600);
            await page.EvaluateAsync("document.documentElement.innerHTML = '<head></head><body></body>'");
            await page.EvaluateAsync("document.body.remove()");
            Assert.False(await page.EvaluateAsync<bool>(RedditBrowserScraper.ListingReadinessScript));
            var missingBody = await page.EvaluateAsync<RedditBrowserScraper.BrowserListing>(
                RedditBrowserScraper.ListingExtractionScript);
            Assert.False(missingBody.Blocked);
            Assert.Empty(missingBody.Posts);

            await page.EvaluateAsync("""
                () => {
                    document.documentElement.innerHTML = '<head></head><body><div id="posts"></div><div style="height:2000px"></div></body>';
                    window.batchLoads = 0;
                    delete window.__redditFeedReadiness;
                    function addPosts(count) {
                        for (let i = 0; i < count; i++) {
                            const post = document.createElement('shreddit-post');
                            post.setAttribute('id', 't3_' + document.querySelectorAll('shreddit-post').length);
                            post.setAttribute('post-title', 'Access denied troubleshooting');
                            post.setAttribute('permalink', '/r/homeassistant/comments/test/title/');
                            post.setAttribute('created-timestamp', '2026-11-26T18:00:00Z');
                            post.textContent = 'Access denied troubleshooting';
                            document.querySelector('#posts').appendChild(post);
                        }
                    }
                    addPosts(3);
                    window.addEventListener('scroll', () => {
                        if (window.scrollY > 0 && window.batchLoads === 0) {
                            window.batchLoads++;
                            addPosts(24);
                        }
                    });
                }
                """);
            await RedditBrowserScraper.WaitForListingAsync(page, default);
            var listing = await page.EvaluateAsync<RedditBrowserScraper.BrowserListing>(
                RedditBrowserScraper.ListingExtractionScript);
            Assert.False(listing.Blocked);
            Assert.Equal(27, listing.Posts.Length);
            Assert.Equal(1, await page.EvaluateAsync<int>("window.batchLoads"));

            await page.EvaluateAsync("""
                () => {
                    window.scrollTo(0, 0);
                    window.batchLoads = 0;
                    delete window.__redditFeedReadiness;
                }
                """);
            await RedditBrowserScraper.WaitForListingAsync(page, default);
            Assert.Equal(0, await page.EvaluateAsync<int>("window.batchLoads"));
            Assert.Equal(27, await page.Locator("shreddit-post").CountAsync());

            await page.EvaluateAsync("""
                () => { document.body.textContent = "You've been blocked by network security"; }
                """);
            await RedditBrowserScraper.WaitForListingAsync(page, default);
            var blocked = await page.EvaluateAsync<RedditBrowserScraper.BrowserListing>(
                RedditBrowserScraper.ListingExtractionScript);
            Assert.True(blocked.Blocked);
            Assert.Empty(blocked.Posts);
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    private sealed class CdpFactAttribute : FactAttribute
    {
        public CdpFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("REDDIT_TEST_CDP_ENDPOINT")))
                Skip = "Set REDDIT_TEST_CDP_ENDPOINT to run isolated DOM fixtures in an existing browser; no Reddit pages are requested.";
        }
    }
}
