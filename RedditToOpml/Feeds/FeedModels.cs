#nullable enable
using System.Text.RegularExpressions;

namespace RedditToOpml.Feeds;

public sealed record RedditPost(
    string Id, string Title, string Permalink, DateTimeOffset Published,
    string? Author, string? Body, string? ContentUrl, string PostType);

public sealed record FeedSnapshot
{
    public RedditPost[] Posts { get; init; } = [];
    public DateTimeOffset? LastSuccess { get; init; }
    public DateTimeOffset? LastAttempt { get; init; }
    public DateTimeOffset NextAttempt { get; init; }
    public string? LastError { get; init; }
    public bool PossibleCoverageGap { get; init; }
}

public sealed record CollectorState
{
    public DateTimeOffset NextNavigation { get; init; }
    public DateTimeOffset CooldownUntil { get; init; }
    public int ConsecutiveGlobalFailures { get; init; }
    public DateTimeOffset NavigationWindowStart { get; init; }
    public int NavigationsInWindow { get; init; }
}

public static partial class SubredditName
{
    public static string? Normalize(string? value)
    {
        if (value is null) return null;
        var name = value.Trim();
        if (name.StartsWith("r/", StringComparison.OrdinalIgnoreCase)) name = name[2..];
        return ValidName().IsMatch(name) ? name.ToLowerInvariant() : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_]{2,21}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidName();
}
