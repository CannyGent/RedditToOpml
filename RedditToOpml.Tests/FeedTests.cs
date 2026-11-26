using System.Globalization;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using RedditToOpml.Controllers;
using RedditToOpml.Data;
using RedditToOpml.Feeds;
using Xunit;

namespace RedditToOpml.Tests;

public sealed class FeedTests : IDisposable
{
    private readonly TestEnvironment _environment = new();
    private readonly TestClock _clock = new();
    private readonly IOptions<RedditFeedOptions> _options = Options.Create(new RedditFeedOptions());

    public FeedTests() => Directory.CreateDirectory(_environment.ContentRootPath);

    [Fact]
    public void RssEscapesMarkupAndPreservesStableIdsAndPublicationDates()
    {
        var post = Post("t3_first") with { Title = "A & B <C>", Body = "<script>alert('x')</script>\nHello & goodbye\u0001\U0001F600" };
        var document = XDocument.Parse(RssFeedWriter.Write("homeassistant", new FeedSnapshot { Posts = [post], LastSuccess = _clock.GetUtcNow() }));
        var item = Assert.Single(document.Descendants("item"));
        Assert.Equal(post.Title, item.Element("title")!.Value);
        Assert.Equal(post.Id, item.Element("guid")!.Value);
        Assert.Equal("false", item.Element("guid")!.Attribute("isPermaLink")!.Value);
        Assert.Equal(post.Published.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), item.Element("pubDate")!.Value);
        Assert.DoesNotContain("<script>", item.Element("description")!.Value);
        Assert.Contains("&lt;script&gt;", item.Element("description")!.Value);
        Assert.Contains("<br />", item.Element("description")!.Value);
        Assert.Contains("\uFFFD\U0001F600", System.Net.WebUtility.HtmlDecode(item.Element("description")!.Value));
        Assert.Equal(post.Author, item.Element(XName.Get("creator", "http://purl.org/dc/elements/1.1/"))!.Value);
    }

    [Theory]
    [InlineData("../store")]
    [InlineData("r/../../x")]
    [InlineData("homeassistant?sort=new")]
    [InlineData("")]
    public void RejectsInvalidSubredditPaths(string name)
    {
        Assert.Null(SubredditName.Normalize(name));
        Assert.Throws<ArgumentException>(() => new FeedStore(_environment).Get(name));
    }

    [Fact]
    public void InvalidPostMetadataIsAnExplicitFailure()
    {
        var post = new RedditBrowserScraper.BrowserPost
        {
            Id = "t3_test", Title = "Test", Published = "2026-11-26T15:00:00Z",
            Permalink = "https://evil.invalid/r/homeassistant/comments/test/title/"
        };
        Assert.Throws<RedditCollectionException>(() => RedditBrowserScraper.ParsePost(post, "homeassistant"));
        post.Permalink = "/r/homeassistant/comments/test/title/";
        post.ContentUrl = "/gallery/test";
        var parsed = RedditBrowserScraper.ParsePost(post, "homeassistant");
        Assert.Equal("https://www.reddit.com/r/homeassistant/comments/test/title/",
            parsed.Permalink);
        Assert.Equal("https://www.reddit.com/gallery/test", parsed.ContentUrl);
        post.ContentUrl = "javascript:alert(1)";
        Assert.Throws<RedditCollectionException>(() => RedditBrowserScraper.ParsePost(post, "homeassistant"));
    }

    [Fact]
    public void RetryAfterSupportsSecondsAndHttpDates()
    {
        Assert.Equal(TimeSpan.FromSeconds(120), RedditBrowserScraper.ParseRetryAfter("120", _clock.GetUtcNow()));
        var date = _clock.GetUtcNow().AddHours(2).ToString("r");
        Assert.Equal(TimeSpan.FromHours(2), RedditBrowserScraper.ParseRetryAfter(date, _clock.GetUtcNow()));
        Assert.Null(RedditBrowserScraper.ParseRetryAfter("invalid", _clock.GetUtcNow()));
    }

    [Fact]
    public async Task CollectorDeduplicatesPersistsAndPacesAcrossRestart()
    {
        var repository = CreateRepository("r/homeassistant");
        var store = new FeedStore(_environment);
        var scraper = new FakeScraper { Posts = [Post("t3_first"), Post("t3_first")] };
        var collector = new RedditFeedCollector(repository, store, scraper, _options, _clock);
        Assert.True(await collector.CollectNextAsync(default));
        Assert.Single(store.Get("homeassistant").Posts);
        Assert.False(await collector.CollectNextAsync(default));
        Assert.Equal(1, scraper.Calls);

        var restartedStore = new FeedStore(_environment);
        var restarted = new RedditFeedCollector(repository, restartedStore, scraper, _options, _clock);
        Assert.False(await restarted.CollectNextAsync(default));
        Assert.Single(restartedStore.Get("homeassistant").Posts);
        _clock.Now = _clock.Now.AddHours(3);
        scraper.Posts = [Post("t3_second"), Post("t3_first")];
        Assert.True(await restarted.CollectNextAsync(default));
        Assert.Equal(2, restartedStore.Get("homeassistant").Posts.Length);
        Assert.False(restartedStore.Get("homeassistant").PossibleCoverageGap);
    }

    [Fact]
    public async Task GlobalFailuresPauseOtherSubredditsAndPreserveLastGoodFeed()
    {
        var repository = CreateRepository("homeassistant", "selfhosted");
        var store = new FeedStore(_environment);
        var good = new FeedSnapshot { Posts = [Post("t3_first")], LastSuccess = _clock.Now.AddHours(-3) };
        store.Save("homeassistant", good);
        var scraper = new FakeScraper { Failure = new RedditCollectionException("HTTP 429", true, TimeSpan.FromHours(3)) };
        var collector = new RedditFeedCollector(repository, store, scraper, _options, _clock);
        Assert.True(await collector.CollectNextAsync(default));
        Assert.Equal(_clock.Now.AddHours(3), store.GetCollector().CooldownUntil);
        Assert.Equal(good.Posts, store.Get("homeassistant").Posts);
        Assert.Equal(good.LastSuccess, store.Get("homeassistant").LastSuccess);
        Assert.Equal("HTTP 429", store.Get("homeassistant").LastError);
        _clock.Now = _clock.Now.AddHours(2);
        var restarted = new RedditFeedCollector(repository, new FeedStore(_environment), scraper, _options, _clock);
        Assert.False(await restarted.CollectNextAsync(default));
        Assert.Equal(1, scraper.Calls);
    }

    [Fact]
    public async Task MissingOverlapReportsPossibleCoverageGap()
    {
        var repository = CreateRepository("homeassistant");
        var store = new FeedStore(_environment);
        store.Save("homeassistant", new FeedSnapshot { Posts = [Post("t3_old")], LastSuccess = _clock.Now.AddHours(-4) });
        var collector = new RedditFeedCollector(repository, store, new FakeScraper { Posts = [Post("t3_new")] }, _options, _clock);
        await collector.CollectNextAsync(default);
        Assert.True(new FeedStore(_environment).Get("homeassistant").PossibleCoverageGap);
    }

    [Fact]
    public async Task RepeatedGlobalFailuresBackOffExponentiallyAndSuccessResetsCooldown()
    {
        var repository = CreateRepository("homeassistant");
        var store = new FeedStore(_environment);
        var scraper = new FakeScraper { Failure = new RedditCollectionException("Challenge", true) };
        var collector = new RedditFeedCollector(repository, store, scraper, _options, _clock);
        await collector.CollectNextAsync(default);
        Assert.Equal(_clock.Now.AddHours(1), store.GetCollector().CooldownUntil);
        _clock.Now = _clock.Now.AddHours(1);
        await collector.CollectNextAsync(default);
        Assert.Equal(_clock.Now.AddHours(2), store.GetCollector().CooldownUntil);
        _clock.Now = _clock.Now.AddHours(2);
        scraper.Failure = null;
        scraper.Posts = [Post("t3_recovered")];
        await collector.CollectNextAsync(default);
        Assert.Equal(0, store.GetCollector().ConsecutiveGlobalFailures);
        Assert.Null(store.Get("homeassistant").LastError);
    }

    [Fact]
    public async Task SubredditSpecificFailureDoesNotPauseOtherSubscriptions()
    {
        var repository = CreateRepository("homeassistant", "selfhosted");
        var store = new FeedStore(_environment);
        var scraper = new FakeScraper { Failure = new RedditCollectionException("HTTP 404", false) };
        var collector = new RedditFeedCollector(repository, store, scraper, _options, _clock);
        await collector.CollectNextAsync(default);
        Assert.Equal(default, store.GetCollector().CooldownUntil);
        _clock.Now = store.GetCollector().NextNavigation;
        scraper.Failure = null;
        scraper.Posts = [Post("t3_other")];
        Assert.True(await collector.CollectNextAsync(default));
        Assert.NotNull(store.Get("selfhosted").LastSuccess);
    }

    [Fact]
    public async Task GlobalNavigationBudgetPersistsAcrossRestart()
    {
        var repository = CreateRepository("homeassistant", "selfhosted");
        var store = new FeedStore(_environment);
        var options = Options.Create(new RedditFeedOptions { MaximumNavigationsPerHour = 1 });
        var scraper = new FakeScraper { Posts = [Post("t3_first")] };
        var collector = new RedditFeedCollector(repository, store, scraper, options, _clock);
        Assert.True(await collector.CollectNextAsync(default));
        _clock.Now = _clock.Now.AddMinutes(10);
        var restarted = new RedditFeedCollector(repository, new FeedStore(_environment), scraper, options, _clock);
        Assert.False(await restarted.CollectNextAsync(default));
        _clock.Now = _clock.Now.AddMinutes(50);
        Assert.True(await restarted.CollectNextAsync(default));
        Assert.Equal(2, scraper.Calls);
        Assert.Equal(1, store.GetCollector().NavigationsInWindow);
    }

    [Fact]
    public void FeedRequestsServePersistedStaleDataWithoutCollecting()
    {
        var store = new FeedStore(_environment);
        var controller = new RateLimitedProxyController(store, _options, _clock)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Assert.Equal(503, Assert.IsType<ObjectResult>(controller.GetFeed("homeassistant")).StatusCode);
        store.Save("homeassistant", new FeedSnapshot
        {
            Posts = [Post("t3_first")], LastSuccess = _clock.Now.AddHours(-3), LastError = "Offline"
        });
        var response = Assert.IsType<ContentResult>(controller.GetFeed("homeassistant"));
        Assert.Equal("application/rss+xml; charset=utf-8", response.ContentType);
        Assert.Equal("true", controller.Response.Headers["X-Feed-Stale"]);
        Assert.Single(XDocument.Parse(response.Content!).Descendants("item"));
    }

    [Fact]
    public void OpmlUsesExistingFeedRouteForBothStoredNameFormats()
    {
        var repository = CreateRepository("r/homeassistant", "selfhosted");
        var controller = new OpmlController(repository);
        var response = Assert.IsType<ContentResult>(controller.GetOpml());
        var urls = XDocument.Parse(response.Content!).Descendants("outline")
            .Select(e => e.Attribute("xmlUrl")?.Value).Where(v => v is not null).ToArray();
        Assert.Contains("https://redditopml.cannygent.com/rss/r/homeassistant", urls);
        Assert.Contains("https://redditopml.cannygent.com/rss/r/selfhosted", urls);
    }

    private Repository CreateRepository(params string[] names)
    {
        var repository = new Repository(_environment);
        foreach (var name in names)
            repository.Subscriptions.Add(new Subscription { Subreddit = name, Category = "Tech" });
        repository.Save();
        return repository;
    }

    private RedditPost Post(string id) => new(id, "Test post", $"https://www.reddit.com/r/homeassistant/comments/{id[3..]}/test/",
        _clock.Now, "testuser", "Body", null, "text");

    public void Dispose() => Directory.Delete(_environment.ContentRootPath, recursive: true);

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 26, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeScraper : IRedditScraper
    {
        public RedditPost[] Posts { get; set; } = [];
        public RedditCollectionException? Failure { get; set; }
        public int Calls { get; private set; }
        public Task<RedditPost[]> FetchAsync(string subreddit, CancellationToken cancellationToken)
        {
            Calls++;
            return Failure is null ? Task.FromResult(Posts) : Task.FromException<RedditPost[]>(Failure);
        }
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ContentRootPath { get; set; } = Path.Combine(Path.GetTempPath(), "RedditToOpml-tests-" + Guid.NewGuid().ToString("N"));
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "RedditToOpml";
    }
}
