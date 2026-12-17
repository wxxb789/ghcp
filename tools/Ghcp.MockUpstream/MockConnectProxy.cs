using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

/// <summary>
/// `mock --connect-proxy`: a plain-TCP proxy stub with no TLS. Every connection is appended to a JSONL
/// log as {method, authority, proxyAuthorization}; bytes are relayed only to loopback authorities, and
/// any other authority is recorded and answered 502. It handles CONNECT and absolute-form requests.
/// </summary>
public sealed class MockConnectProxy : IAsyncDisposable
{
    private const int MaximumHeaderBytes = 16 * 1024;

    private readonly TcpListener _listener;
    private readonly string _logPath;
    private readonly string? _requiredAuthorization;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();
    private readonly List<MockProxyEntry> _entries = [];
    private readonly Task _acceptLoop;

    private MockConnectProxy(TcpListener listener, string logPath, string? requiredAuthorization)
    {
        _listener = listener;
        _logPath = logPath;
        _requiredAuthorization = requiredAuthorization;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public static MockConnectProxy Start(int port, string logPath, string? requiredAuthorization = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logPath);

        string? directory = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        return new MockConnectProxy(listener, logPath, requiredAuthorization);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public IReadOnlyList<MockProxyEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        _listener.Stop();
        try
        {
            await _acceptLoop;
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Shutting down.
        }

        _shutdown.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_shutdown.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                byte[] header = await ReadHeaderAsync(stream, _shutdown.Token);
                if (header.Length == 0)
                {
                    return;
                }

                string text = Encoding.ASCII.GetString(header);
                string[] lines = text.Split("\r\n", StringSplitOptions.None);
                string[] requestLine = lines[0].Split(' ');
                if (requestLine.Length < 2)
                {
                    return;
                }

                string method = requestLine[0];
                string target = requestLine[1];
                string authority = method == "CONNECT" ? target : AbsoluteAuthority(target);
                string? authorization = FindHeader(lines, "proxy-authorization");

                Record(new MockProxyEntry(method, authority, authorization));

                if (_requiredAuthorization is not null
                    && !string.Equals(authorization, _requiredAuthorization, StringComparison.Ordinal))
                {
                    await WriteAsync(
                        stream,
                        "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"mock\"\r\nContent-Length: 0\r\n\r\n");
                    return;
                }

                if (!TrySplitAuthority(authority, out string host, out int port) || !IsLoopbackHost(host))
                {
                    await WriteAsync(stream, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n");
                    return;
                }

                using var upstream = new TcpClient();
                await upstream.ConnectAsync(host, port, _shutdown.Token);
                NetworkStream upstreamStream = upstream.GetStream();

                if (method.Equals("CONNECT", StringComparison.Ordinal))
                {
                    await WriteAsync(stream, "HTTP/1.1 200 Connection Established\r\n\r\n");
                }
                else
                {
                    await upstreamStream.WriteAsync(header, _shutdown.Token);
                }

                Task up = stream.CopyToAsync(upstreamStream, _shutdown.Token);
                Task down = upstreamStream.CopyToAsync(stream, _shutdown.Token);
                await Task.WhenAny(up, down);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The client went away or the stub is shutting down.
            }
        }
    }

    private void Record(MockProxyEntry entry)
    {
        string line;
        var buffer = new ArrayBufferWriter<byte>(160);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("method", entry.Method);
            writer.WriteString("authority", entry.Authority);
            if (entry.ProxyAuthorization is not null)
            {
                writer.WriteString("proxyAuthorization", entry.ProxyAuthorization);
            }

            writer.WriteEndObject();
        }

        line = Encoding.UTF8.GetString(buffer.WrittenSpan);

        lock (_gate)
        {
            _entries.Add(entry);
            File.AppendAllText(_logPath, line + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }

    private static async Task<byte[]> ReadHeaderAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        byte[] single = new byte[1];

        while (buffer.WrittenCount < MaximumHeaderBytes)
        {
            int read = await stream.ReadAsync(single, cancellationToken);
            if (read == 0)
            {
                break;
            }

            buffer.Write(single.AsSpan(0, read));
            ReadOnlySpan<byte> written = buffer.WrittenSpan;
            if (written.Length >= 4
                && written[^4] == '\r'
                && written[^3] == '\n'
                && written[^2] == '\r'
                && written[^1] == '\n')
            {
                break;
            }
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static Task WriteAsync(NetworkStream stream, string text) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

    private static string AbsoluteAuthority(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out Uri? uri))
        {
            return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        }

        return target;
    }

    private static string? FindHeader(string[] lines, string name)
    {
        foreach (string line in lines)
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && string.Equals(line[..colon], name, StringComparison.OrdinalIgnoreCase))
            {
                return line[(colon + 1)..].Trim();
            }
        }

        return null;
    }

    private static bool TrySplitAuthority(string authority, out string host, out int port)
    {
        host = authority;
        port = 0;

        if (authority.StartsWith('['))
        {
            int close = authority.IndexOf(']');
            if (close < 0)
            {
                return false;
            }

            host = authority[1..close];
            return close + 2 < authority.Length
                && int.TryParse(authority[(close + 2)..], out port);
        }

        int colon = authority.LastIndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        host = authority[..colon];
        return int.TryParse(authority[(colon + 1)..], out port);
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.Ordinal)
        || (IPAddress.TryParse(host, out IPAddress? address) && address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes()[0] == 127);
}
