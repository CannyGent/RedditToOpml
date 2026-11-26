using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using RedditToOpml.Feeds;

namespace RedditToOpml.Controllers;

public class RateLimitedProxyController(FeedStore feedStore, IOptions<RedditFeedOptions> options, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    [Produces("application/rss+xml")]
    [Route("/rss/r/{subreddit}")]
    public IActionResult GetFeed([FromRoute]string subreddit)
    {
        var name = SubredditName.Normalize(subreddit);
        if (name is null) return BadRequest("Invalid subreddit name.");
        var feed = feedStore.Get(name);
        if (feed.LastSuccess is null)
        {
            Response.Headers.RetryAfter = "300";
            return StatusCode(503, "No collected feed yet. Only synced subscriptions are collected.");
        }
        Response.Headers["X-Feed-Last-Success"] = feed.LastSuccess.Value.ToString("O");
        Response.Headers["X-Feed-Stale"] = (feed.LastError is not null ||
            clock.GetUtcNow() - feed.LastSuccess.Value > TimeSpan.FromMinutes(options.Value.RefreshIntervalMinutes)).ToString().ToLowerInvariant();
        Response.Headers["X-Feed-Possible-Coverage-Gap"] = feed.PossibleCoverageGap.ToString().ToLowerInvariant();
        return Content(RssFeedWriter.Write(name, feed, options.Value.RefreshIntervalMinutes), "application/rss+xml", Encoding.UTF8);
    }
}