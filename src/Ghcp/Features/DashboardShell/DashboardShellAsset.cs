namespace Ghcp.Features.DashboardShell;

/// <summary>
/// One embedded Dashboard file (0017a): the raw bytes plus the Brotli and gzip variants built by
/// `build.fsx ui`. Immutable; the HTTP handler writes the selected variant's memory directly.
/// </summary>
public sealed class DashboardShellAsset
{
    public DashboardShellAsset(string path, string contentType, byte[] raw, byte[] brotli, byte[] gzip)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentException.ThrowIfNullOrEmpty(contentType);
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(brotli);
        ArgumentNullException.ThrowIfNull(gzip);
        Path = path;
        ContentType = contentType;
        Raw = raw;
        Brotli = brotli;
        Gzip = gzip;
    }

    /// <summary>The public path, e.g. <c>/dashboard/assets/app.js</c>.</summary>
    public string Path { get; }

    public string ContentType { get; }

    public ReadOnlyMemory<byte> Raw { get; }

    public ReadOnlyMemory<byte> Brotli { get; }

    public ReadOnlyMemory<byte> Gzip { get; }
}
