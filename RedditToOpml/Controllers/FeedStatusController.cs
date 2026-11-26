#nullable enable
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using RedditToOpml.Data;
using RedditToOpml.Feeds;

namespace RedditToOpml.Controllers;

[ApiController]
public sealed class FeedStatusController(
    Repository repository, FeedStore store, IOptions<RedditFeedOptions> options, TimeProvider clock) : ControllerBase
{
    [HttpGet("/api/feeds/status")]
    public IActionResult GetStatus()
    {
        var now = clock.GetUtcNow();
        var collector = store.GetCollector();
        var feeds = repository.GetSubredditNames().Select(SubredditName.Normalize).Where(n => n is not null)
            .Distinct().Select(name =>
            {
                var feed = store.Get(name!);
                return new
                {
                    Subreddit = name, Count = feed.Posts.Length, feed.LastSuccess, feed.LastAttempt,
                    feed.NextAttempt, feed.LastError, feed.PossibleCoverageGap,
                    Stale = feed.LastSuccess is null || feed.LastError is not null ||
                        now - feed.LastSuccess > TimeSpan.FromMinutes(options.Value.RefreshIntervalMinutes)
                };
            }).ToArray();
        return Ok(new
        {
            options.Value.Enabled, collector.NextNavigation, collector.CooldownUntil, collector.ConsecutiveGlobalFailures,
            options.Value.MaximumNavigationsPerHour, collector.NavigationsInWindow,
            NavigationWindowEnds = collector.NavigationWindowStart.AddHours(1), Feeds = feeds
        });
    }
}
