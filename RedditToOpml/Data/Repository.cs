using System.Text.Json;

namespace RedditToOpml.Data;

public class Repository(IWebHostEnvironment environment)
{
    private bool _isInitialized = false;
    private readonly object _gate = new();
    private string[] _subredditNames = [];
    private List<Subscription> _subscriptions = [];
    private readonly string _storePath = Path.Combine(environment.ContentRootPath, "Store", "store.json");
    public List<Subscription> Subscriptions => _isInitialized ? _subscriptions : Load();
    
    private List<Subscription> Load()
    {
        lock (_gate)
        {
            if (_isInitialized) return _subscriptions;
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath));
            if (File.Exists(_storePath))
            {
                var json = File.ReadAllText(_storePath);
                _subscriptions = JsonSerializer.Deserialize<List<Subscription>>(json)
                    ?? throw new InvalidDataException("Invalid subscription store.");
            }
            else
            {
                _subscriptions = [];
                Save();
            }

            _isInitialized = true;
            _subredditNames = _subscriptions.Select(s => s.Subreddit).ToArray();
            return _subscriptions;
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath));
            var json = JsonSerializer.Serialize(_subscriptions, new JsonSerializerOptions(){WriteIndented = true});
            File.WriteAllText(_storePath, json);
            _subredditNames = _subscriptions.Select(s => s.Subreddit).ToArray();
        }
    }

    public string[] GetSubredditNames()
    {
        lock (_gate)
        {
            if (!_isInitialized) Load();
            return (string[])_subredditNames.Clone();
        }
    }
    
}