#nullable enable
using System.ComponentModel.DataAnnotations;

namespace RedditToOpml.Feeds;

public sealed class RedditFeedOptions
{
    public bool Enabled { get; set; } = true;
    [Required]
    public string CdpEndpoint { get; set; } = "";
    [Range(60, 86400)]
    public int MinimumNavigationDelaySeconds { get; set; } = 60;
    [Range(60, 86400)]
    public int MaximumNavigationDelaySeconds { get; set; } = 120;
    [Range(1, 60)]
    public int MaximumNavigationsPerHour { get; set; } = 30;
    [Range(30, 10080)]
    public int RefreshIntervalMinutes { get; set; } = 120;
    [Range(1, 10080)]
    public int FailureRetryMinutes { get; set; } = 30;
    [Range(60, 10080)]
    public int GlobalCooldownMinutes { get; set; } = 60;
    [Range(60, 43200)]
    public int MaximumCooldownMinutes { get; set; } = 1440;
    [Range(10, 120)]
    public int NavigationTimeoutSeconds { get; set; } = 45;
    [Range(25, 1000)]
    public int MaximumPostsPerFeed { get; set; } = 200;
}
