using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

/// <summary>
/// Plain-TCP HTTP and SOCKS5 proxy stub. Requests are logged and only loopback targets are relayed.
/// </summary>
public sealed class MockConnectProxy : IAsyncDisposable
{
    private const int MaximumHeaderBytes = 16 * 1024;

    private readonly TcpListener _listener;
    private readonly string _logPath;
    private readonly string? _requiredAuthorization;
    private readonly string? _requiredSocksCredentials;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();
    private readonly List<MockProxyEntry> _entries = [];
    private readonly Task _acceptLoop;
    private int _socksRelayCount;
    private volatile bool _refuseSocksConnections;

    private MockConnectProxy(
        TcpListener listener, string logPath, string? requiredAuthorization, string? requiredSocksCredentials,
        TimeProvider timeProvider)
    {
        _listener = listener;
        _logPath = logPath;
        _requiredAuthorization = requiredAuthorization;
        _requiredSocksCredentials = requiredSocksCredentials;
        _timeProvider = timeProvider;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public static MockConnectProxy Start(
        int port, string logPath, string? requiredAuthorization = null, string? requiredSocksCredentials = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logPath);

        string? directory = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        return new MockConnectProxy(
            listener, logPath, requiredAuthorization, requiredSocksCredentials, timeProvider ?? TimeProvider.System);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int SocksRelayCount => Volatile.Read(ref _socksRelayCount);

    public void RefuseNewSocksConnections() => _refuseSocksConnections = true;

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
                byte[] first = new byte[1];
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5), _timeProvider))
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, deadline.Token))
                {
                    if (await stream.ReadAsync(first, idle.Token) == 0)
                    {
                        return;
                    }
                }

                if (first[0] == 5)
                {
                    await MockSocks5Session.RunAsync(
                        stream, _requiredSocksCredentials, Record, () => _refuseSocksConnections,
                        () => Interlocked.Increment(ref _socksRelayCount), _shutdown.Token);
                    return;
                }

                byte[] header = await ReadHeaderAsync(stream, first, _shutdown.Token);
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
                    // The stub closes after this response; announce close so the client opens a new
                    // connection for the authenticated retry instead of racing this one's close.
                    await WriteAsync(
                        stream,
                        "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"mock\"\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                    return;
                }

                if (!TrySplitAuthority(authority, out string host, out int port)
                    || !TryGetLoopbackAddress(host, out IPAddress address) || port is < 1 or > 65535)
                {
                    await WriteAsync(
                        stream,
                        "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                    return;
                }

                using var upstream = new TcpClient(address.AddressFamily);
                await upstream.ConnectAsync(address, port, _shutdown.Token);
                NetworkStream upstreamStream = upstream.GetStream();

                if (method.Equals("CONNECT", StringComparison.Ordinal))
                {
                    await WriteAsync(stream, "HTTP/1.1 200 Connection Established\r\n\r\n");
                }
                else
                {
                    await upstreamStream.WriteAsync(header, _shutdown.Token);
                }

                await RelayAsync(stream, upstreamStream, _shutdown.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The client went away or the stub is shutting down.
            }
        }
    }

    internal static async Task RelayAsync(Stream downstream, Stream upstream, CancellationToken cancellationToken)
    {
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task up = downstream.CopyToAsync(upstream, relay.Token);
        Task down = upstream.CopyToAsync(downstream, relay.Token);
        await Task.WhenAny(up, down);
        await relay.CancelAsync();
        await Task.WhenAll(up, down);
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

            if (entry.AddressType is byte addressType)
            {
                writer.WriteString("socksUser", entry.SocksUser);
                writer.WriteString("socksPassword", entry.SocksPassword);
                writer.WriteString("greetingHex", entry.GreetingHex);
                writer.WriteString("authenticationHex", entry.AuthenticationHex);
                writer.WriteNumber("addressType", addressType);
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

    private static async Task<byte[]> ReadHeaderAsync(
        NetworkStream stream, byte[] first, CancellationToken cancellationToken)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        buffer.Write(first);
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

    private static bool TryGetLoopbackAddress(string host, out IPAddress address)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            address = IPAddress.Loopback;
            return true;
        }

        if (IPAddress.TryParse(host, out IPAddress? parsed) && IPAddress.IsLoopback(parsed))
        {
            address = parsed;
            return true;
        }

        address = IPAddress.None;
        return false;
    }
}
