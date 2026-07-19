using Microsoft.Extensions.Caching.Memory;

namespace RedditToOpml;

public class RateLimitService
{
    public SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
    public DateTime LastFetched = DateTime.MinValue;
    public MemoryCache Cache = new MemoryCache(new MemoryCacheOptions());
}