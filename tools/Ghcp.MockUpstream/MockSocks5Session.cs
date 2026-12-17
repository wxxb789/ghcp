using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Ghcp.MockUpstream;

internal static class MockSocks5Session
{
    public static async Task RunAsync(
        Stream stream,
        string? requiredCredentials,
        Action<MockProxyEntry> record,
        Func<bool> refuseConnection,
        Action relayStarted,
        CancellationToken cancellationToken)
    {
        byte[] count = await ReadAsync(stream, 1, cancellationToken);
        byte[] methods = await ReadAsync(stream, count[0], cancellationToken);
        string greeting = "05" + Convert.ToHexString(count) + Convert.ToHexString(methods);
        byte method = requiredCredentials is null
            ? methods.FirstOrDefault(value => value is 0 or 2, (byte)255)
            : methods.Contains((byte)2) ? (byte)2 : (byte)255;
        await stream.WriteAsync(new byte[] { 5, method }, cancellationToken);
        if (method == 255)
        {
            return;
        }

        string? user = null;
        string? password = null;
        string? authentication = null;
        if (method == 2)
        {
            byte[] auth = await ReadAsync(stream, 2, cancellationToken);
            byte[] userBytes = await ReadAsync(stream, auth[1], cancellationToken);
            byte[] passwordLength = await ReadAsync(stream, 1, cancellationToken);
            byte[] passwordBytes = await ReadAsync(stream, passwordLength[0], cancellationToken);
            user = Encoding.UTF8.GetString(userBytes);
            password = Encoding.UTF8.GetString(passwordBytes);
            authentication = Convert.ToHexString(auth) + Convert.ToHexString(userBytes)
                + Convert.ToHexString(passwordLength) + Convert.ToHexString(passwordBytes);
            int separator = requiredCredentials?.IndexOf(':') ?? -1;
            bool accepted = auth[0] == 1 && auth[1] != 0 && passwordLength[0] != 0
                && (requiredCredentials is null || separator >= 1
                    && requiredCredentials.AsSpan(0, separator).SequenceEqual(user)
                    && requiredCredentials.AsSpan(separator + 1).SequenceEqual(password));
            await stream.WriteAsync(new byte[] { 1, accepted ? (byte)0 : (byte)1 }, cancellationToken);
            if (!accepted)
            {
                return;
            }
        }

        byte[] request = await ReadAsync(stream, 4, cancellationToken);
        if (request[0] != 5 || request[2] != 0 || request[1] != 1)
        {
            await ReplyAsync(stream, 7, cancellationToken);
            return;
        }

        byte addressType = request[3];
        int addressLength = addressType switch
        {
            1 => 4,
            4 => 16,
            3 => (await ReadAsync(stream, 1, cancellationToken))[0],
            _ => 0,
        };
        if (addressLength == 0)
        {
            await ReplyAsync(stream, 8, cancellationToken);
            return;
        }

        byte[] address = await ReadAsync(stream, addressLength, cancellationToken);
        byte[] portBytes = await ReadAsync(stream, 2, cancellationToken);
        int port = (portBytes[0] << 8) | portBytes[1];
        string host = addressType == 3 ? Encoding.ASCII.GetString(address) : new IPAddress(address).ToString();
        string authority = addressType == 4 ? $"[{host}]:{port}" : $"{host}:{port}";
        record(new MockProxyEntry("SOCKS5", authority, null, user, password, greeting, authentication, addressType));

        IPAddress? destination = host switch
        {
            "127.0.0.1" => IPAddress.Loopback,
            "::1" => IPAddress.IPv6Loopback,
            _ when host.Equals("localhost", StringComparison.OrdinalIgnoreCase) => IPAddress.Loopback,
            _ => null,
        };
        if (destination is null || port == 0 || refuseConnection())
        {
            await ReplyAsync(stream, 2, cancellationToken);
            return;
        }

        using var upstream = new TcpClient(destination.AddressFamily);
        relayStarted();
        try
        {
            await upstream.ConnectAsync(destination, port, cancellationToken);
        }
        catch (SocketException)
        {
            await ReplyAsync(stream, 5, cancellationToken);
            return;
        }

        await ReplyAsync(stream, 0, cancellationToken);
        await MockConnectProxy.RelayAsync(stream, upstream.GetStream(), cancellationToken);
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int length, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        return bytes;
    }

    private static ValueTask ReplyAsync(Stream stream, byte status, CancellationToken cancellationToken) =>
        stream.WriteAsync(new byte[] { 5, status, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
}
