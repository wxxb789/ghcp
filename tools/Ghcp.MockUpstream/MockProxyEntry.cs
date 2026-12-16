namespace Ghcp.MockUpstream;

public sealed record MockProxyEntry(
    string Method,
    string Authority,
    string? ProxyAuthorization,
    string? SocksUser = null,
    string? SocksPassword = null,
    string? GreetingHex = null,
    string? AuthenticationHex = null,
    byte? AddressType = null);
