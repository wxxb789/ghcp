using System.Text;
using System.Text.Json;
using Ghcp.Platform;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// Reads `config.json` with a per-key JsonDocument registry (never IConfiguration): strict JSON types,
/// BOM strip, UTF-8 replacement decoding, depth 1024, and ghc-proxy's parse-failure and resilience rules.
/// </summary>
public sealed class ConfigFileReader
{
    public const int MaximumDepth = 1024;

    private const string LegacyTokenKey = "githubToken";

    private readonly IOwnerOnlyFileStore _fileStore;

    public ConfigFileReader(IOwnerOnlyFileStore fileStore)
    {
        ArgumentNullException.ThrowIfNull(fileStore);
        _fileStore = fileStore;
    }

    public async Task<GhcpConfigFile> ReadAsync(
        string filePath,
        Action<string> warn,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warn);

        byte[]? bytes = await _fileStore.ReadAllBytesAsync(filePath, warn, cancellationToken);
        if (bytes is null)
        {
            return GhcpConfigFile.Empty;
        }

        string text = Encoding.UTF8.GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return GhcpConfigFile.Empty;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = MaximumDepth });
        }
        catch (JsonException ex)
        {
            return HandleParseFailure(text, ex.Message, warn);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                warn("config.json is not a valid object. Using defaults.");
                return GhcpConfigFile.Empty;
            }

            var raw = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                raw[property.Name] = property.Value;
            }

            if (raw.Remove(LegacyTokenKey))
            {
                warn("config.json githubToken is ignored (legacy key; it is not a token origin).");
            }

            ValidateHardFailKey(raw, "accountRouting");
            ValidateHardFailKey(raw, "m365");
            ValidateFileBaseUrl(raw, "githubApiBaseUrl", githubBase: false);
            ValidateFileBaseUrl(raw, "githubBaseUrl", githubBase: true);

            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            var presentKeys = new List<string>();
            var invalid = new List<string>();

            foreach (GhcpConfigKey key in GhcpConfigKeyRegistry.Keys)
            {
                if (!raw.TryGetValue(key.Name, out JsonElement element))
                {
                    continue;
                }

                try
                {
                    values[key.Name] = key.Parse(element);
                    presentKeys.Add(key.Name);
                }
                catch (ConfigFieldException ex)
                {
                    invalid.Add($"{key.Name}: {ex.Message}");
                }
            }

            if (invalid.Count > 0)
            {
                warn(
                    $"config.json has invalid fields: {string.Join("; ", invalid)} Using defaults for invalid fields.");
            }
            else
            {
                var unknown = raw.Keys
                    .Where(name => !GhcpConfigKeyRegistry.Names.Contains(name))
                    .ToList();
                if (unknown.Count > 0)
                {
                    warn($"config.json contains unknown fields: {string.Join(", ", unknown)}");
                }
            }

            return GhcpConfigKeyRegistry.Build(values, presentKeys);
        }
    }

    private static void ValidateHardFailKey(Dictionary<string, JsonElement> raw, string name)
    {
        if (!raw.TryGetValue(name, out JsonElement element))
        {
            return;
        }

        try
        {
            _ = GhcpConfigKeyRegistry.Find(name)!.Parse(element);
        }
        catch (ConfigFieldException ex)
        {
            throw new GhcpConfigurationException($"config.json {name} is invalid: {ex.Message}");
        }
    }

    private static void ValidateFileBaseUrl(
        Dictionary<string, JsonElement> raw,
        string name,
        bool githubBase)
    {
        if (!raw.TryGetValue(name, out JsonElement element))
        {
            return;
        }

        string text;
        try
        {
            text = ConfigJson.Text(element, name);
        }
        catch (ConfigFieldException ex)
        {
            throw new GhcpConfigurationException($"config.json {name} is invalid: {ex.Message}");
        }

        bool ok = githubBase
            ? GhcpApiBaseUrl.TryCreateGitHubBase(text, "config.json " + name, out _, out string? error)
            : GhcpApiBaseUrl.TryCreate(text, "config.json " + name, out _, out error);

        if (!ok)
        {
            throw new GhcpConfigurationException(error!);
        }
    }

    private static GhcpConfigFile HandleParseFailure(string text, string reason, Action<string> warn)
    {
        if (text.Contains("\"accountRouting\"", StringComparison.Ordinal))
        {
            throw new GhcpConfigurationException($"config.json accountRouting could not be parsed: {reason}");
        }

        if (text.Contains("\"m365\"", StringComparison.Ordinal))
        {
            throw new GhcpConfigurationException($"config.json m365 could not be parsed: {reason}");
        }

        warn($"Failed to parse config.json: {reason}. Using defaults.");
        return GhcpConfigFile.Empty;
    }
}
