using System.Globalization;

namespace Ghcp.Features.RequestActivity;

/// <summary>The bounded request activity store: active map plus a fixed newest-first ring.</summary>
public sealed class RequestActivityStore
{
    public const int RecentRequestLimit = 256;
    public const int MaxDynamicEffectIds = 256;
    public const string DynamicEffectOverflowId = "lossy_dynamic_effects_capped";

    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly int _capacity;
    private readonly Dictionary<string, ActiveRequest> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StreamState> _streamOwned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, int>> _effectBuffers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _effectCounts = new(StringComparer.Ordinal);
    private ActivityRing _recent;
    private int _started;
    private int _completed;
    private int _failed;
    private int _aborted;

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
        lock (_gate)
        {
            if (_active.ContainsKey(requestId))
            {
                return;
            }

            _active[requestId] = new ActiveRequest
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
            _started++;
        }
    }

    public void RecordRequestedModel(string requestId, string model)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(requestId, out ActiveRequest? request))
            {
                request.RequestedModel = RequestErrorSanitizer.SanitizeModelId(model);
            }
        }
    }

    public void RecordModelMapping(string requestId, ObservedModelMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        lock (_gate)
        {
            if (!_active.TryGetValue(requestId, out ActiveRequest? request))
            {
                return;
            }

            int previouslyRecordedSteps = request.ModelTransforms.Count;
            if (!string.IsNullOrEmpty(mapping.OriginalModel))
            {
                request.RequestedModel = RequestErrorSanitizer.SanitizeModelId(mapping.OriginalModel);
            }

            request.ModelTransforms = mapping.Steps
                .Select(static step => new ObservedModelTransform(
                    step.Tag,
                    RequestErrorSanitizer.SanitizeModelId(step.From),
                    RequestErrorSanitizer.SanitizeModelId(step.To)))
                .ToList();
            if (request.ModelTransforms.Count > 0)
            {
                request.EffectiveModel = request.ModelTransforms[^1].To;
            }
            else if (request.RequestedModel is not null)
            {
                request.EffectiveModel = request.RequestedModel;
            }

            for (int i = previouslyRecordedSteps; i < mapping.Steps.Count; i++)
            {
                string? effect = RequestEffectCatalog.EffectForModelTransform(mapping.Steps[i].Tag);
                if (effect is not null)
                {
                    RecordEffectLocked(requestId, effect, 1);
                }
            }
        }
    }

    public void RecordStrategy(string requestId, string strategy)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(requestId, out ActiveRequest? request))
            {
                request.SelectedStrategy = RequestErrorSanitizer.SanitizeTag(strategy);
            }
        }
    }

    public void RecordPath(string requestId, ObservedRequestPath path)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(requestId, out ActiveRequest? request))
            {
                request.Path = path;
            }
        }
    }

    public void BeginEffectBuffer(string requestId)
    {
        lock (_gate)
        {
            if (_active.ContainsKey(requestId) && !_effectBuffers.ContainsKey(requestId))
            {
                _effectBuffers[requestId] = new Dictionary<string, int>(StringComparer.Ordinal);
            }
        }
    }

    public void CommitEffectBuffer(string requestId)
    {
        lock (_gate)
        {
            if (!_effectBuffers.Remove(requestId, out Dictionary<string, int>? buffer))
            {
                return;
            }

            foreach ((string effect, int count) in buffer)
            {
                if (count > 0)
                {
                    RecordEffectLocked(requestId, effect, count);
                }
            }
        }
    }

    public void DiscardEffectBuffer(string requestId)
    {
        lock (_gate)
        {
            _effectBuffers.Remove(requestId);
        }
    }

    public void RecordEffect(string requestId, string effect, int count = 1)
    {
        lock (_gate)
        {
            RecordEffectLocked(requestId, effect, count);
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
        lock (_gate)
        {
            if (_active.TryGetValue(requestId, out ActiveRequest? request))
            {
                request.ErrorSummary = RequestErrorSanitizer.SanitizeStoredErrorSummary(summary);
            }
        }
    }

    public void RecordErrorIfMissing(string requestId, string summary)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(requestId, out ActiveRequest? request) && request.ErrorSummary is null)
            {
                request.ErrorSummary = RequestErrorSanitizer.SanitizeStoredErrorSummary(summary);
            }
        }
    }

    public void MarkStreaming(string requestId)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(requestId, out ActiveRequest? request)
                && request.State != ObservedRequestState.Aborted)
            {
                request.State = ObservedRequestState.Streaming;
            }
        }
    }

    public void MarkStreamOwned(string requestId)
    {
        lock (_gate)
        {
            if (_active.ContainsKey(requestId) && !_streamOwned.ContainsKey(requestId))
            {
                _streamOwned[requestId] = new StreamState();
            }
        }
    }

    public bool IsStreamOwned(string requestId)
    {
        lock (_gate)
        {
            return _streamOwned.ContainsKey(requestId);
        }
    }

    public void MarkAborted(string requestId)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(requestId, out ActiveRequest? request))
            {
                request.State = ObservedRequestState.Aborted;
                return;
            }

            if (_recent.UpdateFirst(
                    entry => entry.RequestId == requestId && entry.State == ObservedRequestState.Completed,
                    entry => CloneWithState(entry, ObservedRequestState.Aborted)))
            {
                _completed--;
                _aborted++;
            }
        }
    }

    public ObservedRequest? Complete(string requestId, int status)
    {
        lock (_gate)
        {
            if (_streamOwned.TryGetValue(requestId, out StreamState? stream))
            {
                stream.Status ??= status;
                return null;
            }

            if (!_active.Remove(requestId, out ActiveRequest? request))
            {
                return null;
            }

            _effectBuffers.Remove(requestId);
            bool aborted = request.State == ObservedRequestState.Aborted && request.ErrorSummary is null;
            bool failed = !aborted && (status >= 400 || request.ErrorSummary is not null);
            ObservedRequest completed = Project(request, _timeProvider.GetUtcNow(), aborted
                ? ObservedRequestState.Aborted
                : failed ? ObservedRequestState.Failed : ObservedRequestState.Completed, status);
            _recent.Push(completed);
            if (aborted)
            {
                _aborted++;
            }
            else
            {
                _completed++;
            }

            if (failed)
            {
                _failed++;
            }

            return completed;
        }
    }

    public ObservedRequest? CompleteStream(string requestId, int? status = null)
    {
        int resolved;
        lock (_gate)
        {
            if (!_streamOwned.Remove(requestId, out StreamState? stream))
            {
                resolved = status ?? 200;
            }
            else
            {
                resolved = status ?? stream.Status ?? 200;
            }
        }

        return Complete(requestId, resolved);
    }

    public RequestActivitySnapshot Snapshot()
    {
        lock (_gate)
        {
            DateTimeOffset at = _timeProvider.GetUtcNow();
            List<ObservedRequest> active = _active.Values
                .OrderByDescending(static request => request.StartedAt)
                .Select(request => Project(request, at, request.State, status: null))
                .ToList();
            List<ObservedRequest> recent = _recent.NewestFirst().Select(Clone).ToList();
            return new RequestActivitySnapshot(
                active,
                recent,
                new RequestActivityTotals(_started, _completed, _failed, _aborted),
                new Dictionary<string, int>(_effectCounts, StringComparer.Ordinal));
        }
    }

    public RequestActivitySummary Summary()
    {
        lock (_gate)
        {
            return new RequestActivitySummary(
                _active.Count,
                _recent.Count,
                new RequestActivityTotals(_started, _completed, _failed, _aborted),
                new Dictionary<string, int>(_effectCounts, StringComparer.Ordinal));
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _active.Clear();
            _streamOwned.Clear();
            _effectBuffers.Clear();
            _recent = new ActivityRing(_capacity);
            _effectCounts.Clear();
            _started = 0;
            _completed = 0;
            _failed = 0;
            _aborted = 0;
        }
    }

    private void RecordEffectLocked(string requestId, string effect, int count)
    {
        if (count <= 0 || !RequestEffectNormalizer.IsValidEffectId(effect))
        {
            return;
        }

        if (!_active.TryGetValue(requestId, out ActiveRequest? request))
        {
            return;
        }

        if (_effectBuffers.TryGetValue(requestId, out Dictionary<string, int>? buffer))
        {
            string buffered = ResolveCappedEffect(effect, buffer);
            buffer[buffered] = buffer.GetValueOrDefault(buffered) + count;
            return;
        }

        string resolved = ResolveCappedEffect(effect, buffer: null);
        _effectCounts[resolved] = _effectCounts.GetValueOrDefault(resolved) + count;
        request.EffectCounts[resolved] = request.EffectCounts.GetValueOrDefault(resolved) + count;
    }

    private string ResolveCappedEffect(string effect, Dictionary<string, int>? buffer)
    {
        if (RequestEffectCatalog.IsCatalogId(effect)
            || effect == DynamicEffectOverflowId
            || _effectCounts.ContainsKey(effect)
            || (buffer is not null && buffer.ContainsKey(effect)))
        {
            return effect;
        }

        int dynamicCount = CountDynamicKeys(_effectCounts);
        if (buffer is not null)
        {
            dynamicCount += CountDynamicKeys(buffer);
        }

        return dynamicCount < MaxDynamicEffectIds ? effect : DynamicEffectOverflowId;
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

    private static ObservedRequest Project(
        ActiveRequest request,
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

    private sealed class ActiveRequest
    {
        public required string RequestId { get; init; }
        public string? AccountName { get; init; }
        public required string Method { get; init; }
        public required string Endpoint { get; init; }
        public required ObservedRequestState State { get; set; }
        public required DateTimeOffset StartedAt { get; init; }
        public string? RequestedModel { get; set; }
        public string? EffectiveModel { get; set; }
        public List<ObservedModelTransform> ModelTransforms { get; set; } = [];
        public string? SelectedStrategy { get; set; }
        public string? ErrorSummary { get; set; }
        public ObservedRequestPath? Path { get; set; }
        public Dictionary<string, int> EffectCounts { get; } = new(StringComparer.Ordinal);
    }

    private sealed class StreamState
    {
        public int? Status { get; set; }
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
