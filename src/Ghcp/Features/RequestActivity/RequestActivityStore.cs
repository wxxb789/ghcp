using System.Collections.Concurrent;
using System.Globalization;

namespace Ghcp.Features.RequestActivity;

/// <summary>
/// The bounded request activity store: active map plus a fixed newest-first ring.
/// Every request owns one <see cref="Slot"/>; mutations take that slot's lock only, so concurrent
/// requests never serialize on a store-wide monitor (Goal 0023 phase B: the single lock was 40.8 %
/// of S1 on-CPU at c=32). Totals are interlocked counters and effect totals live in a concurrent
/// map; the ring, the dynamic-effect cap and a few short structural transitions keep their own locks.
/// </summary>
public sealed class RequestActivityStore
{
    public const int RecentRequestLimit = 256;
    public const int MaxDynamicEffectIds = 256;
    public const string DynamicEffectOverflowId = "lossy_dynamic_effects_capped";

    private readonly TimeProvider _timeProvider;
    private readonly int _capacity;
    private readonly ConcurrentDictionary<string, Slot> _active = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _effectCounts = new(StringComparer.Ordinal);
    private readonly Lock _effectAdmission = new();
    private readonly Lock _ringGate = new();
    private ActivityRing _recent;
    private long _started;
    private long _completed;
    private long _failed;
    private long _aborted;

    public RequestActivityStore(TimeProvider? timeProvider = null, RequestActivityStoreOptions? options = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _capacity = options?.Capacity ?? RequestActivityStoreOptions.DefaultCapacity;
        if (_capacity < 1 || _capacity > RecentRequestLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Request activity ring capacity must be between 1 and 256.");
        }

        _recent = new ActivityRing(_capacity);
    }

    public int Capacity => _capacity;

    public void Start(
        string requestId,
        string? accountName,
        string method,
        string endpoint,
        string? requestedModel = null)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        var slot = new Slot
        {
            RequestId = requestId,
            AccountName = string.IsNullOrEmpty(accountName) ? null : RequestErrorSanitizer.SanitizeTag(accountName),
            Method = RequestErrorSanitizer.SanitizeMethod(method),
            Endpoint = endpoint,
            State = ObservedRequestState.InFlight,
            StartedAt = _timeProvider.GetUtcNow(),
            RequestedModel = string.IsNullOrEmpty(requestedModel)
                ? null
                : RequestErrorSanitizer.SanitizeModelId(requestedModel),
        };
        if (_active.TryAdd(requestId, slot))
        {
            Interlocked.Increment(ref _started);
        }
    }

    public void RecordRequestedModel(string requestId, string model)
    {
        string sanitized = RequestErrorSanitizer.SanitizeModelId(model);
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                slot.RequestedModel = sanitized;
            }
        }
    }

    public void RecordModelMapping(string requestId, ObservedModelMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (!_active.TryGetValue(requestId, out Slot? slot))
        {
            return;
        }

        lock (slot.Gate)
        {
            int previouslyRecordedSteps = slot.ModelTransforms.Count;
            if (!string.IsNullOrEmpty(mapping.OriginalModel))
            {
                slot.RequestedModel = RequestErrorSanitizer.SanitizeModelId(mapping.OriginalModel);
            }

            slot.ModelTransforms = mapping.Steps
                .Select(static step => new ObservedModelTransform(
                    step.Tag,
                    RequestErrorSanitizer.SanitizeModelId(step.From),
                    RequestErrorSanitizer.SanitizeModelId(step.To)))
                .ToList();
            if (slot.ModelTransforms.Count > 0)
            {
                slot.EffectiveModel = slot.ModelTransforms[^1].To;
            }
            else if (slot.RequestedModel is not null)
            {
                slot.EffectiveModel = slot.RequestedModel;
            }

            for (int i = previouslyRecordedSteps; i < mapping.Steps.Count; i++)
            {
                string? effect = RequestEffectCatalog.EffectForModelTransform(mapping.Steps[i].Tag);
                if (effect is not null)
                {
                    RecordEffectLocked(slot, effect, 1);
                }
            }
        }
    }

    public void RecordStrategy(string requestId, string strategy)
    {
        string sanitized = RequestErrorSanitizer.SanitizeTag(strategy);
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                slot.SelectedStrategy = sanitized;
            }
        }
    }

    public void RecordPath(string requestId, ObservedRequestPath path)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                slot.Path = path;
            }
        }
    }

    public void BeginEffectBuffer(string requestId)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                slot.EffectBuffer ??= new Dictionary<string, int>(StringComparer.Ordinal);
            }
        }
    }

    public void CommitEffectBuffer(string requestId)
    {
        if (!_active.TryGetValue(requestId, out Slot? slot))
        {
            return;
        }

        lock (slot.Gate)
        {
            if (slot.EffectBuffer is not { } buffer)
            {
                return;
            }

            slot.EffectBuffer = null;
            foreach ((string effect, int count) in buffer)
            {
                if (count > 0)
                {
                    RecordEffectLocked(slot, effect, count);
                }
            }
        }
    }

    public void DiscardEffectBuffer(string requestId)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                slot.EffectBuffer = null;
            }
        }
    }

    public void RecordEffect(string requestId, string effect, int count = 1)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                RecordEffectLocked(slot, effect, count);
            }
        }
    }

    public void RecordEffect(string requestId, string effect, double count)
    {
        if (!double.IsFinite(count) || count <= 0)
        {
            return;
        }

        RecordEffect(requestId, effect, (int)Math.Floor(count));
    }

    public void RecordError(string requestId, string summary)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                slot.ErrorSummary = RequestErrorSanitizer.SanitizeStoredErrorSummary(summary);
            }
        }
    }

    public void RecordErrorIfMissing(string requestId, string summary)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                if (slot.ErrorSummary is null)
                {
                    slot.ErrorSummary = RequestErrorSanitizer.SanitizeStoredErrorSummary(summary);
                }
            }
        }
    }

    public void MarkStreaming(string requestId)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                if (slot.State != ObservedRequestState.Aborted)
                {
                    slot.State = ObservedRequestState.Streaming;
                }
            }
        }
    }

    public void MarkStreamOwned(string requestId)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                if (!slot.StreamOwned)
                {
                    slot.StreamOwned = true;
                    slot.StreamStatus = null;
                }
            }
        }
    }

    public bool IsStreamOwned(string requestId) =>
        _active.TryGetValue(requestId, out Slot? slot) && Volatile.Read(ref slot.StreamOwnedFlag) != 0;

    public void MarkAborted(string requestId)
    {
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                slot.State = ObservedRequestState.Aborted;
            }

            return;
        }

        lock (_ringGate)
        {
            if (_recent.UpdateFirst(
                    entry => entry.RequestId == requestId && entry.State == ObservedRequestState.Completed,
                    entry => CloneWithState(entry, ObservedRequestState.Aborted)))
            {
                Interlocked.Decrement(ref _completed);
                Interlocked.Increment(ref _aborted);
            }
        }
    }

    public ObservedRequest? Complete(string requestId, int status)
    {
        if (!_active.TryGetValue(requestId, out Slot? slot))
        {
            return null;
        }

        ObservedRequest completed;
        bool aborted;
        bool failed;
        lock (slot.Gate)
        {
            if (slot.StreamOwned)
            {
                slot.StreamStatus ??= status;
                return null;
            }

            if (slot.Completed)
            {
                return null;
            }

            slot.Completed = true;
            aborted = slot.State == ObservedRequestState.Aborted && slot.ErrorSummary is null;
            failed = !aborted && (status >= 400 || slot.ErrorSummary is not null);
            completed = Project(slot, _timeProvider.GetUtcNow(), aborted
                ? ObservedRequestState.Aborted
                : failed ? ObservedRequestState.Failed : ObservedRequestState.Completed, status);
        }

        _active.TryRemove(new KeyValuePair<string, Slot>(requestId, slot));
        lock (_ringGate)
        {
            _recent.Push(completed);
        }

        if (aborted)
        {
            Interlocked.Increment(ref _aborted);
        }
        else
        {
            Interlocked.Increment(ref _completed);
        }

        if (failed)
        {
            Interlocked.Increment(ref _failed);
        }

        return completed;
    }

    public ObservedRequest? CompleteStream(string requestId, int? status = null)
    {
        int resolved;
        if (_active.TryGetValue(requestId, out Slot? slot))
        {
            lock (slot.Gate)
            {
                if (!slot.StreamOwned)
                {
                    resolved = status ?? 200;
                }
                else
                {
                    resolved = status ?? slot.StreamStatus ?? 200;
                    slot.StreamOwned = false;
                }
            }
        }
        else
        {
            resolved = status ?? 200;
        }

        return Complete(requestId, resolved);
    }

    public RequestActivitySnapshot Snapshot()
    {
        DateTimeOffset at = _timeProvider.GetUtcNow();
        var active = new List<ObservedRequest>(_active.Count);
        foreach (Slot slot in _active.Values)
        {
            lock (slot.Gate)
            {
                if (!slot.Completed)
                {
                    active.Add(Project(slot, at, slot.State, status: null));
                }
            }
        }

        active.Sort(static (left, right) => right.StartedAt.CompareTo(left.StartedAt));
        List<ObservedRequest> recent;
        int recentCount;
        lock (_ringGate)
        {
            recentCount = _recent.Count;
            recent = _recent.NewestFirst().Select(Clone).ToList();
        }

        return new RequestActivitySnapshot(
            active,
            recent,
            new RequestActivityTotals(ReadStarted(), ReadCompleted(), ReadFailed(), ReadAborted()),
            CopyEffectCounts());
    }

    public RequestActivitySummary Summary()
    {
        int recentCount;
        lock (_ringGate)
        {
            recentCount = _recent.Count;
        }

        return new RequestActivitySummary(
            _active.Count,
            recentCount,
            new RequestActivityTotals(ReadStarted(), ReadCompleted(), ReadFailed(), ReadAborted()),
            CopyEffectCounts());
    }

    public void Reset()
    {
        _active.Clear();
        _effectCounts.Clear();
        lock (_ringGate)
        {
            _recent = new ActivityRing(_capacity);
        }

        Interlocked.Exchange(ref _started, 0);
        Interlocked.Exchange(ref _completed, 0);
        Interlocked.Exchange(ref _failed, 0);
        Interlocked.Exchange(ref _aborted, 0);
    }

    private int ReadStarted() => (int)Interlocked.Read(ref _started);

    private int ReadCompleted() => (int)Interlocked.Read(ref _completed);

    private int ReadFailed() => (int)Interlocked.Read(ref _failed);

    private int ReadAborted() => (int)Interlocked.Read(ref _aborted);

    private Dictionary<string, int> CopyEffectCounts()
    {
        var copy = new Dictionary<string, int>(_effectCounts.Count, StringComparer.Ordinal);
        foreach ((string effect, long count) in _effectCounts)
        {
            if (count > 0)
            {
                copy[effect] = (int)Math.Min(int.MaxValue, count);
            }
        }

        return copy;
    }

    private void RecordEffectLocked(Slot slot, string effect, int count)
    {
        if (count <= 0 || !RequestEffectNormalizer.IsValidEffectId(effect))
        {
            return;
        }

        if (slot.EffectBuffer is { } buffer)
        {
            string buffered = ResolveCappedEffect(effect, buffer);
            buffer[buffered] = buffer.GetValueOrDefault(buffered) + count;
            return;
        }

        string resolved = ResolveCappedEffect(effect, buffer: null);
        AddEffectTotal(resolved, count);
        slot.EffectCounts[resolved] = slot.EffectCounts.GetValueOrDefault(resolved) + count;
    }

    private void AddEffectTotal(string effect, int count)
        => _effectCounts.AddOrUpdate(effect, count, (_, value) => value + count);

    private string ResolveCappedEffect(string effect, Dictionary<string, int>? buffer)
    {
        if (RequestEffectCatalog.IsCatalogId(effect)
            || effect == DynamicEffectOverflowId
            || _effectCounts.ContainsKey(effect)
            || (buffer is not null && buffer.ContainsKey(effect)))
        {
            return effect;
        }

        lock (_effectAdmission)
        {
            if (_effectCounts.ContainsKey(effect) || (buffer is not null && buffer.ContainsKey(effect)))
            {
                return effect;
            }

            int dynamicCount = CountDynamicKeys(_effectCounts);
            if (buffer is not null)
            {
                dynamicCount += CountDynamicKeys(buffer);
            }

            if (dynamicCount >= MaxDynamicEffectIds)
            {
                return DynamicEffectOverflowId;
            }

            // Reserve the id under the admission lock so two requests cannot both pass the cap
            // check and then insert the (N+1)th dynamic id. The reservation carries count 0 until
            // the caller's AddOrUpdate publishes its real count.
            _effectCounts.TryAdd(effect, 0);
            return effect;
        }
    }

    private static int CountDynamicKeys(Dictionary<string, int> counts)
    {
        int count = 0;
        foreach (string key in counts.Keys)
        {
            if (key != DynamicEffectOverflowId && !RequestEffectCatalog.IsCatalogId(key))
            {
                count++;
            }
        }

        return count;
    }

    private static int CountDynamicKeys(ConcurrentDictionary<string, long> counts)
    {
        int count = 0;
        foreach (string key in counts.Keys)
        {
            if (key != DynamicEffectOverflowId && !RequestEffectCatalog.IsCatalogId(key))
            {
                count++;
            }
        }

        return count;
    }

    private static ObservedRequest Project(
        Slot request,
        DateTimeOffset now,
        ObservedRequestState state,
        int? status)
    {
        long durationMs = Math.Max(0, (long)(now - request.StartedAt).TotalMilliseconds);
        return new ObservedRequest
        {
            RequestId = request.RequestId,
            AccountName = request.AccountName,
            Method = request.Method,
            Endpoint = request.Endpoint,
            State = state,
            StartedAt = FormatIso(request.StartedAt),
            DurationMs = durationMs,
            Status = status,
            RequestedModel = request.RequestedModel,
            EffectiveModel = request.EffectiveModel,
            ModelTransforms = request.ModelTransforms
                .Select(static step => new ObservedModelTransform(step.Tag, step.From, step.To))
                .ToList(),
            SelectedStrategy = request.SelectedStrategy,
            Effects = request.EffectCounts
                .Where(static pair => pair.Value > 0)
                .Select(static pair => new ObservedEffect(pair.Key, pair.Value))
                .ToList(),
            ErrorSummary = request.ErrorSummary,
            Path = request.Path,
        };
    }

    private static ObservedRequest Clone(ObservedRequest request) =>
        new()
        {
            RequestId = request.RequestId,
            AccountName = request.AccountName,
            Method = request.Method,
            Endpoint = request.Endpoint,
            State = request.State,
            StartedAt = request.StartedAt,
            DurationMs = request.DurationMs,
            Status = request.Status,
            RequestedModel = request.RequestedModel,
            EffectiveModel = request.EffectiveModel,
            ModelTransforms = request.ModelTransforms
                .Select(static step => new ObservedModelTransform(step.Tag, step.From, step.To))
                .ToList(),
            SelectedStrategy = request.SelectedStrategy,
            Effects = request.Effects.Select(static effect => new ObservedEffect(effect.Id, effect.Count)).ToList(),
            ErrorSummary = request.ErrorSummary,
            Path = request.Path,
        };

    private static ObservedRequest CloneWithState(ObservedRequest request, ObservedRequestState state) =>
        new()
        {
            RequestId = request.RequestId,
            AccountName = request.AccountName,
            Method = request.Method,
            Endpoint = request.Endpoint,
            State = state,
            StartedAt = request.StartedAt,
            DurationMs = request.DurationMs,
            Status = request.Status,
            RequestedModel = request.RequestedModel,
            EffectiveModel = request.EffectiveModel,
            ModelTransforms = [.. request.ModelTransforms],
            SelectedStrategy = request.SelectedStrategy,
            Effects = [.. request.Effects],
            ErrorSummary = request.ErrorSummary,
            Path = request.Path,
        };

    private static string FormatIso(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private sealed class Slot
    {
        public readonly Lock Gate = new();
        public int StreamOwnedFlag;
        public required string RequestId { get; init; }
        public string? AccountName { get; init; }
        public required string Method { get; init; }
        public required string Endpoint { get; init; }
        public ObservedRequestState State { get; set; }
        public DateTimeOffset StartedAt { get; init; }
        public string? RequestedModel { get; set; }
        public string? EffectiveModel { get; set; }
        public List<ObservedModelTransform> ModelTransforms { get; set; } = [];
        public string? SelectedStrategy { get; set; }
        public string? ErrorSummary { get; set; }
        public ObservedRequestPath? Path { get; set; }
        public Dictionary<string, int> EffectCounts { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int>? EffectBuffer { get; set; }
        public bool Completed { get; set; }
        public int? StreamStatus { get; set; }

        public bool StreamOwned
        {
            get => Volatile.Read(ref StreamOwnedFlag) != 0;
            set => Volatile.Write(ref StreamOwnedFlag, value ? 1 : 0);
        }
    }

    private sealed class ActivityRing
    {
        private readonly ObservedRequest?[] _entries;
        private int _next;
        private int _size;

        public ActivityRing(int capacity) => _entries = new ObservedRequest?[capacity];

        public int Count => _size;

        public void Push(ObservedRequest value)
        {
            _entries[_next] = value;
            _next = (_next + 1) % _entries.Length;
            _size = Math.Min(_size + 1, _entries.Length);
        }

        public IEnumerable<ObservedRequest> NewestFirst()
        {
            for (int offset = 0; offset < _size; offset++)
            {
                int index = (_next - 1 - offset + _entries.Length) % _entries.Length;
                if (_entries[index] is { } value)
                {
                    yield return value;
                }
            }
        }

        public bool UpdateFirst(
            Func<ObservedRequest, bool> predicate,
            Func<ObservedRequest, ObservedRequest> update)
        {
            for (int offset = 0; offset < _size; offset++)
            {
                int index = (_next - 1 - offset + _entries.Length) % _entries.Length;
                if (_entries[index] is { } value && predicate(value))
                {
                    _entries[index] = update(value);
                    return true;
                }
            }

            return false;
        }
    }
}
