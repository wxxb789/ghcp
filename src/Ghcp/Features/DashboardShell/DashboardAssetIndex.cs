using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.Features.DashboardShell;

/// <summary>
/// The four embedded Dashboard files (0017a), validated once at startup against
/// <c>dashboard/manifest.json</c> schema 1. A build without embedded UI is an empty index (the handler's
/// 503 path); a present but malformed set is a controlled startup failure, never a per-request 500.
/// </summary>
public sealed class DashboardAssetIndex
{
    public const string IndexPath = "/dashboard/index.html";
    public const string AppScriptPath = "/dashboard/assets/app.js";
    public const string AppStylePath = "/dashboard/assets/app.css";
    public const string ThemeInitPath = "/dashboard/theme-init.js";
    public const string ManifestResourceName = "dashboard/manifest.json";

    /// <summary>The fixed manifest order; the build writes exactly this sequence.</summary>
    public static IReadOnlyList<string> OrderedPaths { get; } =
        [IndexPath, AppScriptPath, AppStylePath, ThemeInitPath];

    private static readonly Dictionary<string, string> ContentTypes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IndexPath] = "text/html; charset=utf-8",
            [AppScriptPath] = "text/javascript; charset=utf-8",
            [AppStylePath] = "text/css; charset=utf-8",
            [ThemeInitPath] = "text/javascript; charset=utf-8",
        };

    private DashboardAssetIndex(IReadOnlyDictionary<string, DashboardShellAsset> assets) => Assets = assets;

    /// <summary>No embedded UI (a clean build without `artifacts/ui`).</summary>
    public static DashboardAssetIndex Empty { get; } =
        new(new Dictionary<string, DashboardShellAsset>(StringComparer.Ordinal));

    public IReadOnlyDictionary<string, DashboardShellAsset> Assets { get; }

    public bool IsEmpty => Assets.Count == 0;

    public bool TryGet(string path, out DashboardShellAsset asset) => Assets.TryGetValue(path, out asset!);

    /// <summary>Builds the index from an assembly's <c>dashboard/</c> manifest resources.</summary>
    public static DashboardAssetIndex FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith("dashboard/", StringComparison.Ordinal))
            {
                continue;
            }

            using Stream? stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                continue;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            // MSBuild expands %(RecursiveDir) with the host separator; the manifest and the handler
            // use '/', so the logical name is normalized here (Windows would otherwise say
            // "dashboard/assets\app.js").
            resources[name.Replace('\\', '/')] = buffer.ToArray();
        }

        return FromResources(resources);
    }

    /// <summary>
    /// Builds the index from logical resource names (<c>dashboard/index.html</c>,
    /// <c>dashboard/assets/app.js.br</c>, <c>dashboard/manifest.json</c>, ...). The Host-test seam.
    /// </summary>
    public static DashboardAssetIndex FromResources(IReadOnlyDictionary<string, byte[]> resources)
    {
        ArgumentNullException.ThrowIfNull(resources);

        if (!resources.ContainsKey(ManifestResourceName))
        {
            bool anyDashboardResource = false;
            foreach (string name in resources.Keys)
            {
                if (name.StartsWith("dashboard/", StringComparison.Ordinal))
                {
                    anyDashboardResource = true;
                    break;
                }
            }

            return anyDashboardResource
                ? throw new InvalidOperationException(
                    $"The embedded Dashboard is missing {ManifestResourceName}.")
                : Empty;
        }

        var assets = new Dictionary<string, DashboardShellAsset>(StringComparer.Ordinal);
        using (JsonDocument manifest = ParseManifest(resources[ManifestResourceName]))
        {
            JsonElement root = manifest.RootElement;
            RequireProperty(root, "schema", JsonValueKind.Number, ManifestResourceName);
            if (root.GetProperty("schema").GetInt32() != 1)
            {
                throw new InvalidOperationException(
                    $"Unsupported Dashboard asset manifest schema {root.GetProperty("schema").GetInt32()}.");
            }

            RequireProperty(root, "files", JsonValueKind.Array, ManifestResourceName);
            JsonElement files = root.GetProperty("files");
            if (files.GetArrayLength() != OrderedPaths.Count)
            {
                throw new InvalidOperationException(
                    $"The Dashboard asset manifest must list exactly {OrderedPaths.Count} files, found {files.GetArrayLength()}.");
            }

            int position = 0;
            foreach (JsonElement file in files.EnumerateArray())
            {
                string expectedPath = OrderedPaths[position++];
                RequireProperty(file, "path", JsonValueKind.String, ManifestResourceName);
                string path = file.GetProperty("path").GetString()!;
                if (!string.Equals(path, expectedPath, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The Dashboard asset manifest entry {position} must be {expectedPath}, found {path}.");
                }

                RequireProperty(file, "contentType", JsonValueKind.String, path);
                string contentType = file.GetProperty("contentType").GetString()!;
                if (!string.Equals(contentType, ContentTypes[path], StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The Dashboard asset manifest content type for {path} must be {ContentTypes[path]}, found {contentType}.");
                }

                byte[] raw = ReadResource(resources, RawName(path), path, "raw");
                byte[] brotli = ReadResource(resources, RawName(path) + ".br", path, "brotli");
                byte[] gzip = ReadResource(resources, RawName(path) + ".gz", path, "gzip");
                ValidateVariant(file, path, "raw", raw);
                ValidateVariant(file, path, "br", brotli);
                ValidateVariant(file, path, "gzip", gzip);
                assets[path] = new DashboardShellAsset(path, contentType, raw, brotli, gzip);
            }
        }

        return new DashboardAssetIndex(assets);
    }

    private static string RawName(string publicPath) => "dashboard" + publicPath["/dashboard".Length..];

    private static JsonDocument ParseManifest(byte[] bytes)
    {
        try
        {
            return JsonDocument.Parse(bytes);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("The embedded Dashboard asset manifest is not valid JSON.", exception);
        }
    }

    private static void RequireProperty(JsonElement element, string name, JsonValueKind kind, string subject)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != kind)
        {
            throw new InvalidOperationException(
                $"The Dashboard asset manifest {subject} must declare a {kind} \"{name}\".");
        }
    }

    private static byte[] ReadResource(
        IReadOnlyDictionary<string, byte[]> resources,
        string name,
        string path,
        string variant)
    {
        if (!resources.TryGetValue(name, out byte[]? bytes))
        {
            throw new InvalidOperationException(
                $"The embedded Dashboard is missing the {variant} bytes for {path} ({name}).");
        }

        return bytes;
    }

    private static void ValidateVariant(JsonElement file, string path, string variant, byte[] bytes)
    {
        RequireProperty(file, variant + "Sha256", JsonValueKind.String, path);
        RequireProperty(file, variant + "Bytes", JsonValueKind.Number, path);
        string declaredHash = file.GetProperty(variant + "Sha256").GetString()!;
        long declaredBytes = file.GetProperty(variant + "Bytes").GetInt64();
        if (declaredBytes != bytes.LongLength)
        {
            throw new InvalidOperationException(
                $"The Dashboard asset manifest declares {declaredBytes} {variant} bytes for {path}, embedded {bytes.LongLength}.");
        }

        string actualHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(declaredHash, actualHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The Dashboard asset manifest {variant} SHA-256 for {path} does not match the embedded bytes.");
        }
    }
}
