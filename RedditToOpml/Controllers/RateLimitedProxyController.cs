using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Serilog;

namespace RedditToOpml.Controllers;

public class RateLimitedProxyController(RateLimitService rateLimitService) : ControllerBase
{
    [HttpGet]
    [Produces("application/xml")]
    [Route("/rss/r/{subreddit}")]
    public async Task<IActionResult> GetOpml([FromRoute]string subreddit)
    {
        Log.Information("Fetching rss from reddit for {subreddit}", subreddit);
        using var httpClient = new HttpClient();
        httpClient.DefaultRequestHeaders.Add("User-Agent", "freshrss-proxy (by /u/alephhelix)");
        var url = $"https://www.reddit.com/r/{subreddit}/top.rss?t=week&limit=50&feed=b68953d69af8a5a6e2bccb837d15fde8a65207bf&user=alephhelix";
        if (rateLimitService.Cache.TryGetValue(url, out string cached))
        {
            Log.Information("Cache hit - returning cached content");
            return Content(cached, "application/rss+xml", Encoding.UTF8);
        }
        
        Log.Information("Awaiting lock");
        await rateLimitService.Gate.WaitAsync();
        try
        {
            var wait = TimeSpan.FromSeconds(5) - (DateTime.UtcNow - rateLimitService.LastFetched);
            if (wait > TimeSpan.Zero)
            {
                Log.Information("Rate limiting for {delay}", wait);
                await Task.Delay(wait);
            }

            var response = await httpClient.GetAsync(url);
            rateLimitService.LastFetched = DateTime.UtcNow;

            if ((int)response.StatusCode == 429)
            {
                var retry = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
                Log.Information("Reddit sent response code 429 - too many requests - backing off for {delay}", retry);
                await Task.Delay(retry);
                return StatusCode(503);
            }

            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync();
            rateLimitService.Cache.Set(url, body, TimeSpan.FromMinutes(60));
            Log.Information("Successfully retrieved rss for {subreddit}", subreddit);
            return Content(body, "application/rss+xml", Encoding.UTF8);
        }
        catch (Exception e)
        {
            Log.Error(e, "Error retrieving rss for subreddit {name}", subreddit);
            return StatusCode(503);
        }
        finally
        {
            rateLimitService.Gate.Release();
        }
    }
}