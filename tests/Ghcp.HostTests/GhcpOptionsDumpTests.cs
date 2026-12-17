using System.Reflection;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.HostTests;

public sealed class GhcpOptionsDumpTests
{
    private const string Secret = "SECRETPW";

    private const string SecretUrl = "https://u:" + Secret + "@example.test/x";

    /// <summary>
    /// The dump is the only place a URL value reaches the console, and masking must not depend on the
    /// resolver validating the value: <c>editorVersionUrl</c> is passed through unvalidated until 0004b.
    /// The loop is the audit: every URL-shaped option in <see cref="GhcpOptions"/> gets the secret URL and
    /// the dump must mask it, so a new URL option that skips masking fails here.
    /// </summary>
    [Test]
    public async Task EveryUrlOptionIsMaskedWithItsSource()
    {
        var names = new List<string>();

        foreach (PropertyInfo property in UrlProperties())
        {
            names.Add(property.Name);
            GhcpOptions options = Options();
            object secret = property.PropertyType.GetGenericArguments()[0] == typeof(Uri)
                ? new Uri(SecretUrl)
                : SecretUrl;
            property.SetValue(
                options,
                Activator.CreateInstance(property.PropertyType, secret, GhcpOptionSource.Environment));

            using var writer = new StringWriter();
            GhcpOptionsDump.Write(options, gitHubTokenPresent: false, GhcpOptionSource.Default, writer);
            string dump = writer.ToString();

            await Assert.That(dump.Contains(Secret, StringComparison.Ordinal)).IsFalse();
            await Assert.That(dump.Contains("***@example.test/x (environment)", StringComparison.Ordinal)).IsTrue();
        }

        // The audited list. Adding a URL option to GhcpOptions makes this fail until it is named here and
        // masked above.
        names.Sort(StringComparer.Ordinal);
        await Assert.That(string.Join(",", names)).IsEqualTo("EditorVersionUrl,GitHubApiBaseUrl,GitHubBaseUrl");
    }

    [Test]
    [Arguments("https://u:" + Secret + "@example.test/x", "https://***@example.test/x")]
    [Arguments("https://u:" + Secret + "@example.test/a@b", "https://***@example.test/a@b")]
    [Arguments("https://example.test/x", "https://example.test/x")]
    [Arguments("https://example.test/a@b/x", "https://example.test/a@b/x")]
    [Arguments("http://u:" + Secret + "@example.test:8080/x", "http://***@example.test:8080/x")]
    [Arguments("https://u:SEC%52ETPW@example.test/x", "https://***@example.test/x")]
    [Arguments("https://u%3ASECRETPW@example.test/x", "https://***@example.test/x")]
    [Arguments("https://u:" + Secret + "@[bad/a@b", "<redacted>")]
    [Arguments("https://u:" + Secret + "@[bad?q=a@b", "<redacted>")]
    [Arguments("https://u:" + Secret + "@[bad#f@q", "<redacted>")]
    [Arguments("@" + Secret, "<redacted>")]
    [Arguments("not a url u:" + Secret + "@example.test", "<redacted>")]
    [Arguments("//u:" + Secret + "@example.test/x", "<redacted>")]
    [Arguments("https://u:" + Secret + "@[::bad", "<redacted>")]
    // Not a hierarchical http(s) URL: there is no authority to mask, so the value is never echoed (r5 P1-1).
    [Arguments(@"C:\u:" + Secret + "@x", "<redacted>")]
    [Arguments(@"\\host\u:" + Secret + "@x", "<redacted>")]
    [Arguments("/u:" + Secret + "@host/x", "<redacted>")]
    [Arguments("foo:u:" + Secret + "@x", "<redacted>")]
    [Arguments("news:u:" + Secret + "@x", "<redacted>")]
    [Arguments("urn:u:" + Secret, "<redacted>")]
    [Arguments("user:" + Secret + "@proxy.example.com:8080", "<redacted>")]
    // A query or fragment is printed as a placeholder, never as its text (r5 P2-1).
    [Arguments("https://u:x@h/x?token=" + Secret, "https://***@h/x?<redacted>")]
    [Arguments("https://h/x#" + Secret, "https://h/x#<redacted>")]
    [Arguments("https://h:8443/p", "https://h:8443/p")]
    [Arguments("https://u:" + Secret + "@[::1]:8443/x", "https://***@[::1]:8443/x")]
    public async Task MaskUserInfoNeverLeavesACredentialBehind(string value, string expected)
    {
        string masked = GhcpOptionsDump.MaskUserInfo(value);

        await Assert.That(masked).IsEqualTo(expected);
    }

    /// <summary>Every option whose value is a URL: an absolute <see cref="Uri"/> or a string named *Url.</summary>
    private static IEnumerable<PropertyInfo> UrlProperties() =>
        typeof(GhcpOptions)
            .GetProperties()
            .Where(property => property.PropertyType.IsGenericType
                && property.PropertyType.GetGenericTypeDefinition() == typeof(Sourced<>))
            .Where(property =>
            {
                Type valueType = property.PropertyType.GetGenericArguments()[0];
                return valueType == typeof(Uri)
                    || (valueType == typeof(string) && property.Name.EndsWith("Url", StringComparison.Ordinal));
            });

    private static GhcpOptions Options() => new()
    {
        Host = new Sourced<string>("127.0.0.1", GhcpOptionSource.Default),
        Port = new Sourced<int>(4141, GhcpOptionSource.Default),
        AccountType = new Sourced<string>("individual", GhcpOptionSource.Default),
        Verbose = new Sourced<bool>(true, GhcpOptionSource.CommandLine),
        UpstreamProxyMode = new Sourced<UpstreamProxyMode>(UpstreamProxyMode.Off, GhcpOptionSource.Default),
        GitHubApiBaseUrl = new Sourced<Uri>(new Uri("https://api.github.test/"), GhcpOptionSource.Default),
        GitHubBaseUrl = new Sourced<Uri>(new Uri("https://github.test/"), GhcpOptionSource.Default),
        EditorVersionUrl = new Sourced<string>("https://editor.test/version", GhcpOptionSource.Default),
        EditorVersionLocalProbe = new Sourced<bool>(true, GhcpOptionSource.Default),
        ModelFallback = new ModelFallbackSelection
        {
            ClaudeOpus = new Sourced<string?>(null, GhcpOptionSource.Default),
            ClaudeSonnet = new Sourced<string?>(null, GhcpOptionSource.Default),
            ClaudeHaiku = new Sourced<string?>(null, GhcpOptionSource.Default),
        },
        File = GhcpConfigFile.Empty,
    };
}
