using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsonText;
using Ghcp.Platform;
using Microsoft.Extensions.Logging;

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
        CancellationToken cancellationToken,
        ILogger? configurationLogger = null)
    {
        ArgumentNullException.ThrowIfNull(warn);

        byte[]? bytes = await _fileStore.ReadAllBytesAsync(filePath, warn, cancellationToken);
        if (bytes is null)
        {
            return GhcpConfigFile.Empty;
        }

        string text = Encoding.UTF8.GetString(bytes);
        return ReadDecodedText(text, warn, configurationLogger);
    }

    /// <summary>Parses already-decoded config.json text with the same rules as a fresh file read.</summary>
    public GhcpConfigFile ReadDecodedText(
        string text,
        Action<string> warn,
        ILogger? configurationLogger = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(warn);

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
            bool unreadableName = false;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!JsonText.TryReadName(property, out string name))
                {
                    unreadableName = true;
                    continue;
                }

                raw[name] = property.Value;
            }

            if (unreadableName)
            {
                warn("config.json contains a key that is not valid UTF-16; the key is ignored.");
            }

            if (raw.Remove(LegacyTokenKey))
            {
                warn("config.json githubToken is ignored (legacy key; it is not a token origin).");
            }

            var hardFailValues = new Dictionary<string, object>(StringComparer.Ordinal);
            ParseHardFailKey(raw, "accountRouting", hardFailValues);
            ParseHardFailKey(raw, "m365", hardFailValues);
            ValidateFileBaseUrl(raw, "githubApiBaseUrl");
            ValidateFileBaseUrl(raw, "githubBaseUrl");

            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            var invalid = new List<string>();

            foreach (GhcpConfigKey key in GhcpConfigKeyRegistry.Keys)
            {
                if (!raw.TryGetValue(key.Name, out JsonElement element))
                {
                    continue;
                }

                try
                {
                    values[key.Name] = hardFailValues.TryGetValue(key.Name, out object? parsed)
                        ? parsed
                        : key.Parse(element);
                }
                catch (ConfigFieldException ex)
                {
                    invalid.Add($"{key.Name}: {ex.Message}");
                }
            }

            if (invalid.Count > 0)
            {
                configurationLogger ??= new ConfigurationWarningLogger(warn);
                ConfigurationWarningLogger.InvalidFields(configurationLogger, string.Join("; ", invalid));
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

            if (values.ContainsKey("overloadFallbacks"))
            {
                configurationLogger ??= new ConfigurationWarningLogger(warn);
            }

            return GhcpConfigKeyRegistry.Build(values, configurationLogger);
        }
    }

    private static void ParseHardFailKey(
        Dictionary<string, JsonElement> raw,
        string name,
        Dictionary<string, object> parsedValues)
    {
        if (!raw.TryGetValue(name, out JsonElement element))
        {
            return;
        }

        try
        {
            parsedValues[name] = GhcpConfigKeyRegistry.Find(name)!.Parse(element);
        }
        catch (ConfigFieldException ex)
        {
            throw new GhcpConfigurationException($"config.json {name} is invalid: {ex.Message}");
        }
    }

    private static void ValidateFileBaseUrl(Dictionary<string, JsonElement> raw, string name)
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

        if (!GhcpApiBaseUrl.TryCreate(text, "config.json " + name, out _, out string? error))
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
