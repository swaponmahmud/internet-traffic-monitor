using System.Text.Json.Serialization;

namespace InternetTrafficMonitor.Core;

public enum WebsiteActivityResult
{
    Resolved,
    BlockedByCloudflare,
    BlockedByRule,
    NoAnswer,
    DnsError
}

public sealed record WebsiteActivityEntry(string Domain, DateTimeOffset LastSeen, WebsiteActivityResult Result, long Requests)
{
    [JsonIgnore]
    public DateTime LocalTime => LastSeen.LocalDateTime;

    [JsonIgnore]
    public bool IsBlocked => Result is WebsiteActivityResult.BlockedByCloudflare or WebsiteActivityResult.BlockedByRule;

    [JsonIgnore]
    public string Outcome => Result switch
    {
        WebsiteActivityResult.BlockedByCloudflare => "Blocked · Cloudflare Families",
        WebsiteActivityResult.BlockedByRule => "Blocked · Manual rule",
        WebsiteActivityResult.NoAnswer => "No DNS answer",
        WebsiteActivityResult.DnsError => "DNS error",
        _ => "DNS answered"
    };
}

public sealed record WebsiteActivityReport(WebsiteActivityEntry[]? Entries, string Status,
    WebsiteActivityEntry[]? AdultFilterBlocks = null, string? AdultFilterBlocksStatus = null);

public sealed record WebsiteBlockHistory(Guid Id, string Owner, WebsiteActivityEntry[] Entries);

public sealed class WebsiteActivityLog(Func<WebsiteFilterState> readSettings,
    Func<WebsiteBlockHistory?>? loadBlocks = null, Action<WebsiteBlockHistory?>? saveBlocks = null)
{
    public const int Capacity = 500;
    private readonly object _gate = new();
    private readonly LinkedList<WebsiteActivityEntry> _recent = new();
    private readonly Dictionary<(string, WebsiteActivityResult), LinkedListNode<WebsiteActivityEntry>> _entries = new();
    private readonly Dictionary<string, WebsiteActivityEntry> _blocks = new(StringComparer.Ordinal);
    private (Guid? Session, string? Owner) _scope;
    private (Guid? Id, string? Owner) _blockScope;
    private bool _blockScopeLoaded;
    private bool _blocksDirty;
    private bool _blockStorageFailed;

    public void Record(WebsiteFilterState requestSettings, string domain, WebsiteActivityResult result)
    {
        if (!requestSettings.AdultEnabled || !HasOwner(requestSettings) || WebsiteFilter.NormalizeDomain(domain) != domain)
            return;

        lock (_gate)
        {
            var current = ReadCurrentScope();
            if (current?.AdultEnabled != true || _scope != (requestSettings.ActivitySession, requestSettings.ActivityOwner))
                return;

            var key = (domain, result);
            var entry = new WebsiteActivityEntry(domain, DateTimeOffset.UtcNow, result, 1);
            if (result == WebsiteActivityResult.BlockedByCloudflare)
            {
                UpdateBlockedDomain(entry);
                _blocksDirty |= current.ActivityHistory.HasValue;
            }

            if (_entries.TryGetValue(key, out var node))
            {
                node.Value = entry with { Requests = node.Value.Requests + 1 };
                _recent.Remove(node);
                _recent.AddFirst(node);
                return;
            }

            _entries.Add(key, _recent.AddFirst(entry));
            if (_recent.Count > Capacity && _recent.Last is { } oldest)
            {
                _entries.Remove((oldest.Value.Domain, oldest.Value.Result));
                _recent.RemoveLast();
            }
        }
    }

    public WebsiteActivityReport Read(string? requester)
    {
        lock (_gate)
        {
            var current = ReadCurrentScope();
            if (current is null)
                return new(null, "Website activity is unavailable while the filter settings cannot be read.");
            if (!HasOwner(current))
                return new([], current.AdultEnabled
                    ? "Turn Adult Filter off and back on to start an activity log."
                    : "Turn on Adult Filter to record domain requests.");
            if (requester != _scope.Owner)
                return new(null, "Only the Windows account that enabled Adult Filter can view this activity.");

            var blocks = GetBlockedDomains();
            string blockStatus = blocks.Length == 0 ? "No domains blocked by Adult Filter yet." :
                $"Showing {blocks.Length} domain(s) blocked by Adult Filter.";
            if (current.ActivityHistory is null && current.AdultEnabled)
                blockStatus += " Turn Adult Filter off and back on to save future blocks between restarts.";
            else if (_blockStorageFailed)
                blockStatus += " The PC could not save or load the block history.";

            return new(_recent.ToArray(), current.AdultEnabled
                ? "Recording requests that reach the local DNS filter."
                : "Adult Filter is off. Showing the previous session.", blocks, blockStatus);
        }
    }

    public void PersistBlockedDomains()
    {
        lock (_gate)
        {
            if (saveBlocks is null || ReadCurrentScope() is not { } current || !_blocksDirty)
                return;

            try
            {
                saveBlocks(current.ActivityHistory is { } id && _blockScope.Owner is { } owner && _blocks.Count > 0
                    ? new(id, owner, GetBlockedDomains()) : null);
                _blocksDirty = false;
                _blockStorageFailed = false;
            }
            catch (Exception exception) when (IsStorageError(exception))
            {
                _blockStorageFailed = true;
            }
        }
    }

    private void UpdateBlockedDomain(WebsiteActivityEntry entry)
    {
        if (_blocks.TryGetValue(entry.Domain, out var previous))
            entry = entry with { Requests = previous.Requests + 1 };
        _blocks[entry.Domain] = entry;
        if (_blocks.Count > Capacity)
            _blocks.Remove(_blocks.Values.MinBy(row => row.LastSeen)!.Domain);
    }

    private WebsiteActivityEntry[] GetBlockedDomains() => _blocks.Values.OrderByDescending(row => row.LastSeen).ToArray();

    private WebsiteFilterState? ReadCurrentScope()
    {
        WebsiteFilterState current;
        try { current = readSettings(); }
        catch (Exception exception) when (IsStorageError(exception))
        {
            return null;
        }
        var scope = (current.ActivitySession, current.ActivityOwner);
        if (scope != _scope)
        {
            _recent.Clear();
            _entries.Clear();
            _scope = scope;
        }
        var blockScope = (current.ActivityHistory ?? current.ActivitySession, current.ActivityOwner);
        if (!_blockScopeLoaded || blockScope != _blockScope)
        {
            _blockScopeLoaded = true;
            _blockScope = blockScope;
            _blocks.Clear();
            _blocksDirty = false;
            _blockStorageFailed = false;
            try
            {
                var saved = loadBlocks?.Invoke();
                if (saved is not null && saved.Id == current.ActivityHistory && saved.Owner == blockScope.ActivityOwner)
                {
                    foreach (var entry in saved.Entries.Take(Capacity))
                        _blocks[entry.Domain] = entry;
                }
                else
                    _blocksDirty = saved is not null;
            }
            catch (Exception exception) when (IsStorageError(exception))
            {
                _blockStorageFailed = true;
            }
        }
        return current;
    }

    private static bool HasOwner(WebsiteFilterState settings) =>
        settings.ActivitySession is { } session && session != Guid.Empty && !string.IsNullOrEmpty(settings.ActivityOwner);

    private static bool IsStorageError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        System.Text.Json.JsonException or System.Security.SecurityException;
}
