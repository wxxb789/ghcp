using System.Net;

namespace Ghcp.HostTests;

/// <summary>The peer address the test-side startup filter installs on every request.</summary>
public sealed class RemoteIpAccessor
{
    public IPAddress? Address { get; set; }
}
