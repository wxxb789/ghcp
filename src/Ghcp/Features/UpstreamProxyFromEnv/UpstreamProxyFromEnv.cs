using System.Collections.Concurrent;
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
    private readonly ProxyCredentials _ownedCredentials = new();
    private ICredentials? _credentials;

    private UpstreamProxyFromEnv(
        ProxyValue? httpProxy,
        ProxyValue? httpsProxy,
        ProxyValue? allProxy,
        string? noProxy)
    {
        _httpProxy = httpProxy;
        _httpsProxy = httpsProxy;
        _allProxy = allProxy;
        _noProxy = noProxy?.ToLowerInvariant();
        _ownedCredentials.RegisterSocks(httpProxy);
        _ownedCredentials.RegisterSocks(httpsProxy);
        _ownedCredentials.RegisterSocks(allProxy);
    }

    public ICredentials? Credentials
    {
        get => _credentials ?? _ownedCredentials;
        set => _credentials = value;
    }

    public static UpstreamProxyFromEnv Create(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        return new UpstreamProxyFromEnv(
            Read(environment, "http_proxy"),
            Read(environment, "https_proxy"),
            Read(environment, "all_proxy"),
            ReadNoProxy(environment));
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

        Uri proxyUri = proxy.Resolve(destination.Scheme);
        _ownedCredentials.AddHttp(proxyUri, proxy.Credential);
        return proxyUri;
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
        string lowerName = name.ToLowerInvariant();
        string upperName = name.ToUpperInvariant();

        string? value = environment.GetVariable(lowerName);
        string variable = lowerName;
        if (string.IsNullOrEmpty(value))
        {
            value = environment.GetVariable(upperName);
            variable = upperName;
        }

        return string.IsNullOrEmpty(value) ? null : ProxyValue.Parse(value, variable);
    }

    private static string? ReadNoProxy(IPlatformEnvironment environment)
    {
        string? value = environment.GetVariable("no_proxy");
        if (string.IsNullOrEmpty(value))
        {
            value = environment.GetVariable("NO_PROXY");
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

    private sealed class ProxyCredentials : ICredentials
    {
        private readonly ConcurrentDictionary<string, NetworkCredential> _http = new(StringComparer.OrdinalIgnoreCase);
        // The BCL passes back the selected URI instance. Distinct variables can name the same
        // endpoint but must not share credentials (including an anonymous selection).
        private readonly Dictionary<Uri, NetworkCredential> _socks = new(ReferenceEqualityComparer.Instance);

        public void RegisterSocks(ProxyValue? value)
        {
            if (value is { SocksUri: { } uri, Credential: { } credential })
            {
                _ = (uri, credential);
                _socks.Add(uri, credential);
            }
        }

        public void AddHttp(Uri proxy, NetworkCredential? credential)
        {
            if (credential is not null)
            {
                _http[Authority(proxy)] = credential;
            }
        }

        public NetworkCredential? GetCredential(Uri uri, string? authType) =>
            uri.Scheme == "socks5" ? _socks.GetValueOrDefault(uri) : _http.GetValueOrDefault(Authority(uri));

        private static string Authority(Uri uri) =>
            uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
    }
}
