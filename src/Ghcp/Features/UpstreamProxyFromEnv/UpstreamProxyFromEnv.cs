using System.Net;
using System.Text;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Platform;

namespace Ghcp.Features.UpstreamProxyFromEnv;

/// <summary>
/// `proxy-from-env` 2.1.0 `getProxyForUrl` over <see cref="IPlatformEnvironment"/>, exposed as an
/// <see cref="IWebProxy"/> for `UseProxy = true`. Unparsable values and unsupported schemes
/// fail startup naming the variable (delta proxy-env-strict).
/// </summary>
public sealed class UpstreamProxyFromEnv : IWebProxy
{
    private readonly ProxyValue? _httpProxy;
    private readonly ProxyValue? _httpsProxy;
    private readonly ProxyValue? _allProxy;
    private readonly string? _noProxy;
    private readonly ProxyCredentials _ownedCredentials;
    private ICredentials? _credentials;

    private UpstreamProxyFromEnv(
        ProxyValue? httpProxy,
        ProxyValue? httpsProxy,
        ProxyValue? allProxy,
        string? noProxy,
        ProxyCredentials ownedCredentials)
    {
        _httpProxy = httpProxy;
        _httpsProxy = httpsProxy;
        _allProxy = allProxy;
        _noProxy = noProxy?.ToLowerInvariant();
        _ownedCredentials = ownedCredentials;
    }

    public ICredentials? Credentials
    {
        get => _credentials ?? _ownedCredentials;
        set => _credentials = value;
    }

    public static UpstreamProxyFromEnv Create(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        ProxyValue? httpProxy = Read(environment, "http_proxy");
        ProxyValue? httpsProxy = Read(environment, "https_proxy");
        ProxyValue? allProxy = Read(environment, "all_proxy");

        return new UpstreamProxyFromEnv(
            httpProxy,
            httpsProxy,
            allProxy,
            ReadNoProxy(environment),
            ProxyCredentials.Build(httpProxy, httpsProxy, allProxy));
    }

    public Uri? GetProxy(Uri destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        if (!ShouldProxy(destination))
        {
            return null;
        }

        ProxyValue? proxy = destination.Scheme switch
        {
            "http" => _httpProxy ?? _allProxy,
            "https" => _httpsProxy ?? _allProxy,
            _ => _allProxy,
        };

        if (proxy is null)
        {
            return null;
        }

        if (proxy.SocksUri is { } socksUri)
        {
            return socksUri;
        }

        return proxy.Resolve(destination.Scheme);
    }

    public bool IsBypassed(Uri host) => GetProxy(host) is null;

    private bool ShouldProxy(Uri destination)
    {
        if (string.IsNullOrEmpty(_noProxy))
        {
            return true;
        }

        if (string.Equals(_noProxy, "*", StringComparison.Ordinal))
        {
            return false;
        }

        string hostname = destination.Host;
        if (hostname.Contains(':') && !hostname.StartsWith('['))
        {
            hostname = "[" + hostname + "]";
        }

        hostname = hostname.ToLowerInvariant();
        int port = destination.IsDefaultPort ? DefaultPort(destination.Scheme) : destination.Port;

        foreach (string entry in _noProxy.Split(
                     [',', ' ', '\t', '\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (EntryMatches(entry, hostname, port))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EntryMatches(string entry, string hostname, int port)
    {
        string proxyHostname = entry;
        int proxyPort = 0;

        int colon = entry.LastIndexOf(':');
        if (colon > 0 && int.TryParse(entry[(colon + 1)..], out int parsedPort) && parsedPort > 0)
        {
            proxyHostname = entry[..colon];
            proxyPort = parsedPort;
        }

        if (proxyPort != 0 && proxyPort != port)
        {
            return false;
        }

        if (proxyHostname.Length == 0)
        {
            return false;
        }

        if (proxyHostname[0] is not ('.' or '*'))
        {
            return string.Equals(hostname, proxyHostname, StringComparison.Ordinal);
        }

        string suffix = proxyHostname[0] == '*' ? proxyHostname[1..] : proxyHostname;
        return hostname.EndsWith(suffix, StringComparison.Ordinal);
    }

    private static int DefaultPort(string scheme) =>
        scheme switch
        {
            "http" => 80,
            "https" => 443,
            _ => 0,
        };

    private static ProxyValue? Read(IPlatformEnvironment environment, string name)
    {
        string? value = Find(environment, name, out string variable);
        return string.IsNullOrEmpty(value) ? null : ProxyValue.Parse(value, variable);
    }

    private static string? ReadNoProxy(IPlatformEnvironment environment) =>
        Find(environment, "no_proxy", out _);

    private static string? Find(IPlatformEnvironment environment, string name, out string variable)
    {
        string lowerName = name.ToLowerInvariant();
        string upperName = name.ToUpperInvariant();

        variable = lowerName;
        string? value = environment.GetVariable(lowerName);
        if (string.IsNullOrEmpty(value))
        {
            variable = upperName;
            value = environment.GetVariable(upperName);
        }

        return string.IsNullOrEmpty(value) ? null : value;
    }

    private sealed record ProxyValue(string Raw, NetworkCredential? Credential, Uri? SocksUri)
    {
        public static ProxyValue Parse(string raw, string variableName)
        {
            string text = raw.Trim();
            bool hasScheme = text.Contains("://", StringComparison.Ordinal);
            string candidate = hasScheme ? text : "http://" + text;

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed) || parsed.Host.Length == 0)
            {
                throw Invalid(variableName, "not a valid URL");
            }

            string scheme = parsed.Scheme;
            bool socks = scheme is "socks5" or "socks";
            if (!socks && scheme is not ("http" or "https"))
            {
                throw Invalid(variableName, "unsupported proxy scheme");
            }

            NetworkCredential? credential = null;
            if (parsed.UserInfo.Length > 0)
            {
                int colon = parsed.UserInfo.IndexOf(':');
                string user = Uri.UnescapeDataString(colon < 0 ? parsed.UserInfo : parsed.UserInfo[..colon]);
                string password = colon < 0 ? string.Empty : Uri.UnescapeDataString(parsed.UserInfo[(colon + 1)..]);
                if (socks && (Encoding.UTF8.GetByteCount(user) > 255 || Encoding.UTF8.GetByteCount(password) > 255))
                {
                    throw Invalid(variableName, "SOCKS5 credentials exceed 255 UTF-8 bytes");
                }

                if (!socks || (user.Length > 0 && password.Length > 0))
                {
                    credential = new NetworkCredential(user, password);
                }
            }

            Uri? socksUri = socks
                ? new UriBuilder("socks5", parsed.Host, parsed.Port < 0 ? 1080 : parsed.Port).Uri
                : null;
            return new ProxyValue(text, credential, socksUri);
        }

        public Uri Resolve(string destinationScheme)
        {
            string candidate = Raw.Contains("://", StringComparison.Ordinal)
                ? Raw
                : destinationScheme + "://" + Raw;
            var builder = new UriBuilder(candidate) { UserName = string.Empty, Password = string.Empty };
            return builder.Uri;
        }

        private static GhcpConfigurationException Invalid(string variableName, string reason) =>
            new($"invalid {variableName}: {reason}");
    }

    /// <summary>
    /// The credential each proxy URI resolves to, built once by <see cref="Create"/>: concurrent requests
    /// only ever read it, so <see cref="GetProxy"/> never mutates shared state.
    /// </summary>
    private sealed class ProxyCredentials : ICredentials
    {
        private readonly Dictionary<string, NetworkCredential> _http;
        // The BCL passes back the selected URI instance. Distinct variables can name the same
        // endpoint but must not share credentials (including an anonymous selection).
        private readonly Dictionary<Uri, NetworkCredential> _socks;

        private ProxyCredentials(
            Dictionary<string, NetworkCredential> http,
            Dictionary<Uri, NetworkCredential> socks)
        {
            _http = http;
            _socks = socks;
        }

        public static ProxyCredentials Build(ProxyValue? httpProxy, ProxyValue? httpsProxy, ProxyValue? allProxy)
        {
            // The proxy a destination scheme resolves to, as GetProxy selects it; a scheme-less value resolves
            // against that scheme. Two variables naming the exact same proxy URI with different credentials
            // still share one key (an IWebProxy lookup receives only the proxy URI); the https registration wins.
            var byAuthority = new Dictionary<string, NetworkCredential>(StringComparer.OrdinalIgnoreCase);
            var socks = new Dictionary<Uri, NetworkCredential>(ReferenceEqualityComparer.Instance);
            Add(byAuthority, httpProxy ?? allProxy, "http");
            Add(byAuthority, httpsProxy ?? allProxy, "https");
            RegisterSocks(socks, httpProxy);
            RegisterSocks(socks, httpsProxy);
            RegisterSocks(socks, allProxy);
            return new ProxyCredentials(byAuthority, socks);
        }

        public NetworkCredential? GetCredential(Uri uri, string? authType) =>
            uri.Scheme == "socks5" ? _socks.GetValueOrDefault(uri) : _http.GetValueOrDefault(Authority(uri));

        private static void RegisterSocks(Dictionary<Uri, NetworkCredential> socks, ProxyValue? value)
        {
            if (value is { SocksUri: { } uri, Credential: { } credential })
            {
                socks[uri] = credential;
            }
        }

        private static void Add(
            Dictionary<string, NetworkCredential> byAuthority,
            ProxyValue? proxy,
            string destinationScheme)
        {
            if (proxy is { SocksUri: null, Credential: not null })
            {
                byAuthority[Authority(proxy.Resolve(destinationScheme))] = proxy.Credential;
            }
        }

        // Scheme + effective port: `Uri.Port` resolves the default 80/443, and two proxies on the same host
        // (HTTP_PROXY and HTTPS_PROXY) must never share one credential entry.
        private static string Authority(Uri uri) => $"{uri.Scheme}://{uri.Host}:{uri.Port}";
    }
}
