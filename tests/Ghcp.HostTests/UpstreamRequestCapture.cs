using System.Collections.Concurrent;
using System.Text;

namespace Ghcp.HostTests;

/// <summary>Captures the raw outgoing upstream request (path, headers, body) before forwarding to the mock.</summary>
public sealed class UpstreamRequestCapture
{
    private readonly ConcurrentQueue<CapturedRequest> _requests = new();

    public IReadOnlyList<CapturedRequest> Requests => _requests.ToArray();

    public CapturedRequest One(string path) => Requests.Single(request => request.Path == path);

    public IReadOnlyList<CapturedRequest> At(string path) =>
        Requests.Where(request => request.Path == path).ToArray();

    public Func<HttpMessageHandler, HttpMessageHandler> Wrap => inner => new DelegateHttpHandler(
        async (request, cancellationToken) =>
        {
            byte[] body = request.Content is null
                ? []
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            if (request.Content is { } content)
            {
                foreach (var header in content.Headers)
                {
                    headers[header.Key] = string.Join(",", header.Value);
                }
            }

            _requests.Enqueue(new CapturedRequest(
                request.Method.Method,
                request.RequestUri?.AbsolutePath ?? string.Empty,
                request.RequestUri?.PathAndQuery ?? string.Empty,
                body,
                headers));
            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(request, cancellationToken);
        });

    public sealed record CapturedRequest(
        string Method,
        string Path,
        string Target,
        byte[] Body,
        Dictionary<string, string> Headers)
    {
        public string Text => Encoding.UTF8.GetString(Body);

        public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
    }
}
