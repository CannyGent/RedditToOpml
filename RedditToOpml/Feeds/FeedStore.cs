#nullable enable
using System.Text.Json;

namespace RedditToOpml.Feeds;

public sealed class FeedStore
{
    private readonly string _directory;
    private readonly object _gate = new();
    private readonly Dictionary<string, FeedSnapshot> _feeds = new(StringComparer.OrdinalIgnoreCase);
    private CollectorState? _collector;

    public FeedStore(IWebHostEnvironment environment)
    {
        _directory = Path.Combine(environment.ContentRootPath, "Store", "Feeds");
        Directory.CreateDirectory(_directory);
    }

    public FeedSnapshot Get(string subreddit)
    {
        var name = SubredditName.Normalize(subreddit) ?? throw new ArgumentException("Invalid subreddit", nameof(subreddit));
        lock (_gate)
        {
            if (!_feeds.TryGetValue(name, out var feed))
            {
                feed = Read<FeedSnapshot>(Path.Combine(_directory, "r-" + name + ".json")) ?? new FeedSnapshot();
                _feeds.Add(name, feed);
            }
            return feed;
        }
    }

    public void Save(string subreddit, FeedSnapshot snapshot)
    {
        var name = SubredditName.Normalize(subreddit) ?? throw new ArgumentException("Invalid subreddit", nameof(subreddit));
        lock (_gate)
        {
            Write(Path.Combine(_directory, "r-" + name + ".json"), snapshot);
            _feeds[name] = snapshot;
        }
    }

    public CollectorState GetCollector()
    {
        lock (_gate)
            return _collector ??= Read<CollectorState>(Path.Combine(_directory, "collector-state.json")) ?? new CollectorState();
    }

    public void SaveCollector(CollectorState state)
    {
        lock (_gate)
        {
            Write(Path.Combine(_directory, "collector-state.json"), state);
            _collector = state;
        }
    }

    private static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path))
            ?? throw new InvalidDataException($"Invalid feed state in {path}");
    }

    private static void Write<T>(string path, T value)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value));
        File.Move(temporary, path, overwrite: true);
    }
}
