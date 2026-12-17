namespace Ghcp.HostTests;

/// <summary>
/// The JSONL log directory a <see cref="Ghcp.MockUpstream.MockConnectProxy"/> writes, deleted when the
/// owning test ends. The proxy closes the file after every append, so it can be removed once the proxy
/// has been disposed.
/// </summary>
public sealed class ProxyLogDirectory : IDisposable
{
    private readonly string _root;

    private ProxyLogDirectory(string root)
    {
        _root = root;
        Path = System.IO.Path.Combine(root, "proxy.jsonl");
    }

    public string Path { get; }

    public static ProxyLogDirectory Create(string prefix) => new(HostFixture.NewTempDirectory(prefix));

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
