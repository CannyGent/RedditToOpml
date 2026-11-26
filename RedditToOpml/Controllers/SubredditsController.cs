using Microsoft.AspNetCore.Mvc;
using RedditToOpml.Data;
using Serilog;
using RedditToOpml.Feeds;

namespace RedditToOpml.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SubredditsController(Repository repository) : ControllerBase
{
    [HttpPost("sync")]
    [Consumes("application/json")]
    public IActionResult SyncSubreddits([FromBody] string[] subreddits)
    {
        if (subreddits == null)
        {
            return BadRequest("Subreddits array is required");
        }
        if (subreddits.Any(s => SubredditName.Normalize(s) is null))
            return BadRequest("Each subreddit must be a valid name, optionally prefixed with r/.");

        var existingSubreddits = repository.Subscriptions.Select(s => s.Subreddit).ToHashSet();
        var newSubreddits = subreddits.ToHashSet();

        // Remove subreddits that are no longer in the list
        var toRemove = existingSubreddits.Except(newSubreddits).ToList();
        repository.Subscriptions.RemoveAll(s => toRemove.Contains(s.Subreddit));

        // Add new subreddits with default category "Technology"
        var toAdd = newSubreddits.Except(existingSubreddits).ToList();
        foreach (var subreddit in toAdd)
        {
            repository.Subscriptions.Add(new Subscription
            {
                Subreddit = subreddit,
                Category = "Tech"
            });
        }

        repository.Save();

        Log.Information("Synced subreddits: {Added} added, {Removed} removed", toAdd.Count, toRemove.Count);

        return Ok(new
        {
            Added = toAdd,
            Removed = toRemove,
            Total = repository.Subscriptions.Count
        });
    }
}
