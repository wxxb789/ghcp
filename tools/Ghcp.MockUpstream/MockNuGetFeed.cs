using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public sealed class MockNuGetFeed
{
    public const string FlatContainerPrefix = "/v3-flatcontainer/";

    public const string V2Prefix = "/api/v2/package/";

    public const string RedirectPrefix = "/__mock/nuget/redirect/";

    private readonly object _gate = new();
    private readonly List<MockNuGetRequest> _requests = [];
    private readonly MockUpstreamOptions _options;
    private long _sequence;
    private byte[]? _package;

    public MockNuGetFeed(MockUpstreamOptions options)
    {
        _options = options;
    }

    public long CurrentSequence => Interlocked.Read(ref _sequence);

    public event Action<MockNuGetRequest>? Recorded;

    public IReadOnlyList<MockNuGetRequest> Snapshot()
    {
        lock (_gate)
        {
            return _requests.ToArray();
        }
    }

    public MockNuGetRequest Record(HttpContext context)
    {
        long sequence = Interlocked.Increment(ref _sequence);
        var request = new MockNuGetRequest(
            sequence, context.Request.Path.Value ?? "", context.Request.Method,
            context.Request.Host.Value ?? "", context.Request.Scheme);
        lock (_gate)
        {
            _requests.Add(request);
            if (_options.NuGetLogPath is { Length: > 0 } logPath)
            {
                using var buffer = new MemoryStream();
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("sequence", sequence);
                    writer.WriteString("path", request.Path);
                    writer.WriteString("method", request.Method);
                    writer.WriteString("host", request.Host);
                    writer.WriteString("scheme", request.Scheme);
                    writer.WriteEndObject();
                }

                File.AppendAllText(logPath, Encoding.UTF8.GetString(buffer.ToArray()) + "\n", Encoding.UTF8);
            }
        }

        Recorded?.Invoke(request);

        return request;
    }

    public byte[]? Package()
    {
        lock (_gate)
        {
            if (_package is not null)
            {
                return _package;
            }

            string? path = _options.NuGetPackagePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }

            _package = File.ReadAllBytes(path);
            return _package;
        }
    }
}
