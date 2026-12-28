using System.Text.Json.Nodes;

namespace Ghcp.Features.ResponsesEmulator;

/// <summary>
/// Per-runtime in-memory Responses emulator store: six ordered, TTL-bound maps capped by total entry
/// count, with expiry pruning on read/write and a lazy 60 s sweep timer driven by <see cref="TimeProvider"/>.
/// </summary>
public sealed class ResponsesEmulatorState : IDisposable
{
    public const int DefaultMaxTotalEntries = 10_000;

    public const int DefaultTtlSeconds = 14400;

    private readonly Lock _gate = new();
    private readonly int _maxTotalEntries;
    private readonly int _ttlSeconds;
    private readonly TimeSpan _sweepInterval;
    private readonly TimeProvider _timeProvider;
    private readonly ResponsesEmulatorEntryMap<JsonObject> _responses = new();
    private readonly ResponsesEmulatorEntryMap<JsonObject> _conversations = new();
    private readonly ResponsesEmulatorEntryMap<string> _conversationHeads = new();
    private readonly ResponsesEmulatorEntryMap<JsonArray> _inputItems = new();
    private readonly ResponsesEmulatorEntryMap<ResponsesEmulatorDeletionFlag> _responseDeletionFlags = new();
    private readonly ResponsesEmulatorEntryMap<ResponsesEmulatorDeletionFlag> _inputItemDeletionFlags = new();
    private long _sequence;
    private ITimer? _sweepTimer;

    public ResponsesEmulatorState(ResponsesEmulatorSettings? settings = null)
    {
        settings ??= new ResponsesEmulatorSettings();
        _maxTotalEntries = settings.MaxTotalEntries > 0
            ? settings.MaxTotalEntries
            : DefaultMaxTotalEntries;
        _ttlSeconds = settings.TtlSeconds > 0 ? settings.TtlSeconds : DefaultTtlSeconds;
        _sweepInterval = settings.SweepInterval is { } interval && interval > TimeSpan.Zero
            ? interval
            : TimeSpan.FromSeconds(60);
        _timeProvider = settings.TimeProvider ?? TimeProvider.System;
    }

    public int TotalEntries
    {
        get
        {
            lock (_gate)
            {
                return SumEntries();
            }
        }
    }

    public void SetResponse(JsonObject response, double? ttlSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        lock (_gate)
        {
            string id = ResponsesEmulatorJson.RequiredString(response, "id");
            long now = NowMs();
            _responseDeletionFlags.Remove(id);
            if (response["conversation"] is JsonObject conversation
                && ResponsesEmulatorJson.TryConversationId(conversation, out string? conversationId))
            {
                WriteConversation(conversationId!, conversation, ttlSeconds, now);
                WriteHead(conversationId!, id, ttlSeconds, now);
            }

            WriteResponse(id, response, ttlSeconds, now);
        }
    }

    public JsonObject? GetResponse(string responseId)
    {
        lock (_gate)
        {
            long now = NowMs();
            if (ReadDeletionFlag(_responseDeletionFlags, responseId, now) is not null)
            {
                return null;
            }

            return _responses.TryRead(responseId, now, ResponsesEmulatorJson.CloneObject, out JsonObject? value)
                ? value
                : null;
        }
    }

    public JsonObject DeleteResponse(string responseId, double? ttlSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(responseId);
        lock (_gate)
        {
            long now = NowMs();
            PruneExpiredCore(now);
            _responses.TryRead(responseId, now, ResponsesEmulatorJson.CloneObject, out JsonObject? existing);
            _responses.Remove(responseId);
            _inputItems.Remove(responseId);
            PutDeletionFlag(_responseDeletionFlags, responseId, ttlSeconds, now);
            PutDeletionFlag(_inputItemDeletionFlags, responseId, ttlSeconds, now);
            if (existing is not null
                && existing["conversation"] is JsonObject conversation
                && ResponsesEmulatorJson.TryConversationId(conversation, out string? conversationId)
                && _conversationHeads.TryRead(conversationId!, now, static value => value, out string? head)
                && string.Equals(head, responseId, StringComparison.Ordinal))
            {
                _conversationHeads.Remove(conversationId!);
            }

            return new JsonObject
            {
                ["id"] = responseId,
                ["object"] = "response.deleted",
                ["deleted"] = true,
            };
        }
    }

    public void SetConversation(JsonObject conversation, double? ttlSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        lock (_gate)
        {
            if (!ResponsesEmulatorJson.TryConversationId(conversation, out string? conversationId))
            {
                return;
            }

            WriteConversation(conversationId!, conversation, ttlSeconds, NowMs());
        }
    }

    public JsonObject? GetConversation(string conversationId)
    {
        lock (_gate)
        {
            return _conversations.TryRead(
                conversationId,
                NowMs(),
                ResponsesEmulatorJson.CloneObject,
                out JsonObject? value)
                ? value
                : null;
        }
    }

    public void SetConversationHead(string conversationId, string responseId, double? ttlSeconds = null)
    {
        lock (_gate)
        {
            WriteHead(conversationId, responseId, ttlSeconds, NowMs());
        }
    }

    public string? GetConversationHead(string conversationId)
    {
        lock (_gate)
        {
            return _conversationHeads.TryRead(
                conversationId,
                NowMs(),
                static value => value,
                out string? value)
                ? value
                : null;
        }
    }

    public void SetInputItems(string responseId, JsonArray inputItems, double? ttlSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(inputItems);
        lock (_gate)
        {
            _inputItemDeletionFlags.Remove(responseId);
            WriteInputItems(responseId, inputItems, ttlSeconds, NowMs());
        }
    }

    public JsonArray? GetInputItems(string responseId)
    {
        lock (_gate)
        {
            long now = NowMs();
            if (ReadDeletionFlag(_inputItemDeletionFlags, responseId, now) is not null)
            {
                return null;
            }

            return _inputItems.TryRead(responseId, now, ResponsesEmulatorJson.CloneArray, out JsonArray? value)
                ? value
                : null;
        }
    }

    public ResponsesEmulatorDeletionFlag? GetDeletionFlag(ResponsesEmulatorDeletionKind kind, string id)
    {
        lock (_gate)
        {
            ResponsesEmulatorEntryMap<ResponsesEmulatorDeletionFlag> map = kind == ResponsesEmulatorDeletionKind.Response
                ? _responseDeletionFlags
                : _inputItemDeletionFlags;
            return ReadDeletionFlag(map, id, NowMs());
        }
    }

    public void PruneExpired(long? nowMsOverride = null)
    {
        lock (_gate)
        {
            PruneExpiredCore(nowMsOverride ?? NowMs());
        }
    }

    public ResponsesEmulatorSnapshot Snapshot(long? nowMsOverride = null)
    {
        lock (_gate)
        {
            PruneExpiredCore(nowMsOverride ?? NowMs());
            return new ResponsesEmulatorSnapshot(
                _responses.Count,
                _conversations.Count,
                _conversationHeads.Count,
                _inputItems.Count,
                _responseDeletionFlags.Count + _inputItemDeletionFlags.Count);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _responses.Clear();
            _conversations.Clear();
            _conversationHeads.Clear();
            _inputItems.Clear();
            _responseDeletionFlags.Clear();
            _inputItemDeletionFlags.Clear();
            _sweepTimer?.Dispose();
            _sweepTimer = null;
        }
    }

    public void Dispose() => Clear();

    private void WriteResponse(string id, JsonObject response, double? ttlSeconds, long now)
    {
        if (!_responses.ContainsKey(id))
        {
            EnforceCapOnWrite(now);
        }

        WriteEntry(_responses, id, response, ttlSeconds, now, ResponsesEmulatorJson.CloneObject);
    }

    private void WriteConversation(string id, JsonObject conversation, double? ttlSeconds, long now)
    {
        if (!_conversations.ContainsKey(id))
        {
            EnforceCapOnWrite(now);
        }

        WriteEntry(_conversations, id, conversation, ttlSeconds, now, ResponsesEmulatorJson.CloneObject);
    }

    private void WriteHead(string conversationId, string responseId, double? ttlSeconds, long now)
    {
        if (!_conversationHeads.ContainsKey(conversationId))
        {
            EnforceCapOnWrite(now);
        }

        WriteEntry(_conversationHeads, conversationId, responseId, ttlSeconds, now, static value => value);
    }

    private void WriteInputItems(string responseId, JsonArray items, double? ttlSeconds, long now)
    {
        if (!_inputItems.ContainsKey(responseId))
        {
            EnforceCapOnWrite(now);
        }

        WriteEntry(_inputItems, responseId, items, ttlSeconds, now, ResponsesEmulatorJson.CloneArray);
    }

    private void WriteEntry<T>(
        ResponsesEmulatorEntryMap<T> map,
        string key,
        T value,
        double? ttlSeconds,
        long now,
        Func<T, T> clone)
    {
        EnsureSweepTimer();
        long expiresAt = now + ResolveTtlSeconds(ttlSeconds) * 1000L;
        long sequence = map.ContainsKey(key) ? 0 : ++_sequence;
        map.Write(key, value, expiresAt, sequence, clone);
    }

    private void PutDeletionFlag(
        ResponsesEmulatorEntryMap<ResponsesEmulatorDeletionFlag> map,
        string id,
        double? ttlSeconds,
        long now)
    {
        EnsureSweepTimer();
        if (!map.ContainsKey(id))
        {
            EnforceCapOnWrite(now);
        }

        long expiresAt = now + ResolveTtlSeconds(ttlSeconds) * 1000L;
        long sequence = map.ContainsKey(id) ? 0 : ++_sequence;
        var flag = new ResponsesEmulatorDeletionFlag(true, now, expiresAt);
        map.Write(id, flag, expiresAt, sequence, static value => value);
    }

    private static ResponsesEmulatorDeletionFlag? ReadDeletionFlag(
        ResponsesEmulatorEntryMap<ResponsesEmulatorDeletionFlag> map,
        string id,
        long now) =>
        map.TryRead(id, now, static value => value, out ResponsesEmulatorDeletionFlag flag)
            ? flag
            : null;

    private void EnsureSweepTimer()
    {
        if (_sweepTimer is not null)
        {
            return;
        }

        _sweepTimer = _timeProvider.CreateTimer(
            static state => ((ResponsesEmulatorState)state!).SweepCallback(),
            this,
            _sweepInterval,
            _sweepInterval);
    }

    private void SweepCallback()
    {
        lock (_gate)
        {
            PruneExpiredCore(NowMs());
        }
    }

    private void EnforceCapOnWrite(long now)
    {
        if (SumEntries() < _maxTotalEntries)
        {
            return;
        }

        PruneExpiredCore(now);
        while (SumEntries() >= _maxTotalEntries)
        {
            ResponsesEmulatorStateMap? largest = LargestMap();
            if (largest is null || largest.Count == 0 || !largest.TryEvictOldest())
            {
                break;
            }
        }
    }

    private int SumEntries() =>
        _responses.Count
        + _conversations.Count
        + _conversationHeads.Count
        + _inputItems.Count
        + _responseDeletionFlags.Count
        + _inputItemDeletionFlags.Count;

    private ResponsesEmulatorStateMap? LargestMap()
    {
        ResponsesEmulatorStateMap? largest = null;
        int largestSize = 0;
        foreach (ResponsesEmulatorStateMap map in Maps())
        {
            if (map.Count > largestSize)
            {
                largestSize = map.Count;
                largest = map;
            }
        }

        return largest;
    }

    private IEnumerable<ResponsesEmulatorStateMap> Maps()
    {
        yield return _responses;
        yield return _conversations;
        yield return _conversationHeads;
        yield return _inputItems;
        yield return _responseDeletionFlags;
        yield return _inputItemDeletionFlags;
    }

    private void PruneExpiredCore(long now)
    {
        _responses.Prune(now);
        _conversations.Prune(now);
        _conversationHeads.Prune(now);
        _inputItems.Prune(now);
        _responseDeletionFlags.Prune(now);
        _inputItemDeletionFlags.Prune(now);
    }

    private int ResolveTtlSeconds(double? ttlSeconds)
    {
        if (ttlSeconds is { } value && double.IsFinite(value) && value > 0)
        {
            return (int)Math.Floor(value);
        }

        return _ttlSeconds;
    }

    private long NowMs() => _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    internal abstract class ResponsesEmulatorStateMap
    {
        public abstract int Count { get; }

        public abstract bool ContainsKey(string key);

        public abstract bool TryEvictOldest();

        public abstract void Prune(long now);

        public abstract void Clear();
    }

    internal sealed class ResponsesEmulatorEntryMap<T> : ResponsesEmulatorStateMap
    {
        private readonly Dictionary<string, ResponsesEmulatorEntry> _entries = new(StringComparer.Ordinal);
        private readonly SortedSet<Expiry> _expiry = new(ExpiryComparer.Instance);

        public override int Count => _entries.Count;

        public override bool ContainsKey(string key) => _entries.ContainsKey(key);

        public bool TryRead(string key, long now, Func<T, T> clone, out T value)
        {
            if (!_entries.TryGetValue(key, out ResponsesEmulatorEntry? entry))
            {
                value = default!;
                return false;
            }

            if (entry.ExpiresAt <= now)
            {
                Remove(key);
                value = default!;
                return false;
            }

            value = clone(entry.Value);
            return true;
        }

        public void Write(string key, T value, long expiresAt, long sequence, Func<T, T> clone)
        {
            if (_entries.TryGetValue(key, out ResponsesEmulatorEntry? existing))
            {
                _expiry.Remove(new Expiry(existing.ExpiresAt, existing.Sequence, key));
                existing.ExpiresAt = expiresAt;
                existing.Value = clone(value);
                _expiry.Add(new Expiry(expiresAt, existing.Sequence, key));
                return;
            }

            _entries[key] = new ResponsesEmulatorEntry(expiresAt, sequence, clone(value));
            _expiry.Add(new Expiry(expiresAt, sequence, key));
        }

        public bool Remove(string key)
        {
            if (!_entries.Remove(key, out ResponsesEmulatorEntry? entry))
            {
                return false;
            }

            _expiry.Remove(new Expiry(entry.ExpiresAt, entry.Sequence, key));
            return true;
        }

        public override bool TryEvictOldest()
        {
            if (_expiry.Count == 0)
            {
                return false;
            }

            Expiry oldest = _expiry.Min;
            _expiry.Remove(oldest);
            return _entries.Remove(oldest.Key);
        }

        public override void Prune(long now)
        {
            while (_expiry.Count > 0)
            {
                Expiry oldest = _expiry.Min;
                if (oldest.ExpiresAt > now)
                {
                    break;
                }

                _expiry.Remove(oldest);
                _entries.Remove(oldest.Key);
            }
        }

        public override void Clear()
        {
            _entries.Clear();
            _expiry.Clear();
        }

        internal sealed class ResponsesEmulatorEntry(long expiresAt, long sequence, T value)
        {
            public long ExpiresAt { get; set; } = expiresAt;

            public long Sequence { get; } = sequence;

            public T Value { get; set; } = value;
        }

        private readonly record struct Expiry(long ExpiresAt, long Sequence, string Key);

        private sealed class ExpiryComparer : IComparer<Expiry>
        {
            public static readonly ExpiryComparer Instance = new();

            public int Compare(Expiry left, Expiry right)
            {
                int byExpiry = left.ExpiresAt.CompareTo(right.ExpiresAt);
                if (byExpiry != 0)
                {
                    return byExpiry;
                }

                int bySequence = left.Sequence.CompareTo(right.Sequence);
                return bySequence != 0 ? bySequence : string.CompareOrdinal(left.Key, right.Key);
            }
        }
    }
}
