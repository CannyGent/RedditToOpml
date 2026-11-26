#nullable enable
using Microsoft.Extensions.Options;
using RedditToOpml.Data;
using Serilog;

namespace RedditToOpml.Feeds;

public sealed class RedditFeedCollector(
    Repository repository, FeedStore store, IRedditScraper scraper,
    IOptions<RedditFeedOptions> options, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            Log.Information("Reddit browser collection is disabled");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            await CollectNextAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(15), clock, stoppingToken);
        }
    }

    internal async Task<bool> CollectNextAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var state = store.GetCollector();
        if (now < state.NextNavigation || now < state.CooldownUntil) return false;
        if (now >= state.NavigationWindowStart.AddHours(1))
            state = state with { NavigationWindowStart = now, NavigationsInWindow = 0 };
        if (state.NavigationsInWindow >= options.Value.MaximumNavigationsPerHour) return false;
        var names = repository.GetSubredditNames()
            .Select(name => SubredditName.Normalize(name) ?? throw new InvalidDataException($"Invalid subscribed subreddit: {name}"))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var due = names.Select(name => (Name: name, Feed: store.Get(name)))
            .Where(item => item.Feed.NextAttempt <= now)
            .OrderBy(item => item.Feed.NextAttempt)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (due.Name is null) return false;
        state = state with { NavigationsInWindow = state.NavigationsInWindow + 1 };
        var delay = TimeSpan.FromSeconds(Random.Shared.Next(
            options.Value.MinimumNavigationDelaySeconds, options.Value.MaximumNavigationDelaySeconds + 1));
        // Persist pacing before navigation as well, so a process restart cannot cause a burst.
        store.SaveCollector(state with { NextNavigation = now.AddSeconds(options.Value.NavigationTimeoutSeconds) + delay });
        Log.Information("Collecting new posts for r/{Subreddit}", due.Name);
        try
        {
            var posts = await scraper.FetchAsync(due.Name, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            now = clock.GetUtcNow();
            var overlap = due.Feed.Posts.Length == 0 || posts.Any(p => due.Feed.Posts.Any(old => old.Id == p.Id));
            var merged = posts.Concat(due.Feed.Posts).DistinctBy(p => p.Id)
                .OrderByDescending(p => p.Published).Take(options.Value.MaximumPostsPerFeed).ToArray();
            store.Save(due.Name, new FeedSnapshot
            {
                Posts = merged,
                LastAttempt = now,
                LastSuccess = now,
                NextAttempt = now.AddMinutes(options.Value.RefreshIntervalMinutes),
                PossibleCoverageGap = due.Feed.PossibleCoverageGap || !overlap
            });
            store.SaveCollector(state with { NextNavigation = now + delay, CooldownUntil = default, ConsecutiveGlobalFailures = 0 });
            if (!overlap)
                Log.Warning("No listing overlap for r/{Subreddit}; posts may have been missed between refreshes", due.Name);
            Log.Information("Collected {Count} posts for r/{Subreddit}; retained {Total}", posts.Length, due.Name, merged.Length);
        }
        catch (RedditCollectionException e)
        {
            now = clock.GetUtcNow();
            var next = now.AddMinutes(options.Value.FailureRetryMinutes);
            var updatedState = state with { NextNavigation = now + delay };
            if (e.Global)
            {
                var failures = Math.Min(state.ConsecutiveGlobalFailures + 1, 20);
                var minutes = Math.Min(options.Value.MaximumCooldownMinutes,
                    options.Value.GlobalCooldownMinutes * Math.Pow(2, failures - 1));
                var cooldown = TimeSpan.FromMinutes(minutes);
                if (e.RetryAfter is { } retry && retry > cooldown) cooldown = retry;
                next = now + (cooldown > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue - now : cooldown);
                updatedState = updatedState with { CooldownUntil = next, ConsecutiveGlobalFailures = failures };
                Log.Warning("Pausing all Reddit collection until {Until}", next);
            }
            store.SaveCollector(updatedState);
            store.Save(due.Name, due.Feed with { LastAttempt = now, LastError = e.Message, NextAttempt = next });
            Log.Error(e, "Could not collect r/{Subreddit}; preserving last good feed", due.Name);
        }
        return true;
    }
}
