using System.Text;
using System.Text.Json;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Kernel.JsonText;
using Ghcp.Platform;

namespace Ghcp.Features.GhcProxyImport;

public sealed class GhcProxyImporter
{
    public const string ConfigFileName = "config.json";
    public const string LegacyMigrationBackupFileName = "config.json.github-token-migration.bak";

    private static readonly IdentityCredentialProtector PlainProtector = new();

    private readonly GitHubTokenStore.GitHubTokenStore _tokenStore;
    private readonly IOwnerOnlyFileStore _fileStore;

    public GhcProxyImporter(GitHubTokenStore.GitHubTokenStore tokenStore, IOwnerOnlyFileStore fileStore)
    {
        ArgumentNullException.ThrowIfNull(tokenStore);
        ArgumentNullException.ThrowIfNull(fileStore);

        _tokenStore = tokenStore;
        _fileStore = fileStore;
    }

    public async Task<GhcProxyImportResult> ImportAsync(
        string sourceDirectory,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        string sourceCredentials = GitHubTokenStore.GitHubTokenStore.CredentialsPath(sourceDirectory);
        string sourceConfig = Path.Combine(sourceDirectory, ConfigFileName);
        string sourceBackup = Path.Combine(sourceDirectory, LegacyMigrationBackupFileName);

        string destCredentials = GitHubTokenStore.GitHubTokenStore.CredentialsPath(destinationDirectory);
        string destConfig = Path.Combine(destinationDirectory, ConfigFileName);

        if (!File.Exists(sourceCredentials))
        {
            throw new GhcProxyImportException(
                $"Source credentials.json not found at {sourceCredentials}.");
        }

        if (File.Exists(sourceBackup))
        {
            throw new GhcProxyImportException(
                $"Found pending legacy migration backup at {sourceBackup}; run ghc-proxy once to finish its migration before importing.");
        }

        byte[]? configBytes = null;
        if (File.Exists(sourceConfig))
        {
            try
            {
                configBytes = await File.ReadAllBytesAsync(sourceConfig, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new GhcProxyImportException($"Could not read source config.json at {sourceConfig}: {ex.Message}.", ex);
            }

            if (ConfigContainsLegacyGitHubToken(configBytes))
            {
                throw new GhcProxyImportException(
                    $"Source config.json at {sourceConfig} still contains a legacy githubToken; run ghc-proxy once to finish its migration before importing.");
            }
        }

        if (File.Exists(destCredentials))
        {
            throw new GhcProxyImportException(
                $"Destination already contains credentials.json at {destCredentials}; refusing to overwrite.");
        }

        if (File.Exists(destConfig))
        {
            throw new GhcProxyImportException(
                $"Destination already contains config.json at {destConfig}; refusing to overwrite.");
        }

        byte[] credentialsBytes;
        try
        {
            credentialsBytes = await _tokenStore.PrepareImportBytesAsync(sourceCredentials, PlainProtector, cancellationToken);
        }
        catch (GitHubTokenStoreException ex)
        {
            throw new GhcProxyImportException(ex.Message, ex);
        }

        bool wroteCredentials = false;
        try
        {
            await _fileStore.WriteAtomicallyAsync(
                destCredentials,
                (stream, ct) => stream.WriteAsync(credentialsBytes, ct).AsTask(),
                cancellationToken);
            wroteCredentials = true;

            if (configBytes is not null)
            {
                await _fileStore.WriteAtomicallyAsync(
                    destConfig,
                    (stream, ct) => stream.WriteAsync(configBytes, ct).AsTask(),
                    cancellationToken);
            }

            return new GhcProxyImportResult(configBytes is not null);
        }
        catch (OperationCanceledException)
        {
            if (wroteCredentials)
            {
                FileDeletion.TryDelete(destCredentials);
            }

            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (wroteCredentials)
            {
                FileDeletion.TryDelete(destCredentials);
            }

            throw new GhcProxyImportException($"Import failed while writing destination files: {ex.Message}.", ex);
        }
    }

    private static bool ConfigContainsLegacyGitHubToken(byte[] bytes)
    {
        try
        {
            var reader = new Utf8JsonReader(bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return Encoding.UTF8.GetString(bytes).Contains("\"githubToken\"", StringComparison.Ordinal);
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (!JsonText.TryNameEquals(ref reader, "githubToken", out bool isLegacyToken))
                {
                    return Encoding.UTF8.GetString(bytes).Contains("\"githubToken\"", StringComparison.Ordinal);
                }

                if (isLegacyToken)
                {
                    return true;
                }

                reader.Skip();
            }

            return false;
        }
        catch (JsonException)
        {
            return Encoding.UTF8.GetString(bytes).Contains("\"githubToken\"", StringComparison.Ordinal);
        }
    }

    private sealed class IdentityCredentialProtector : ICredentialProtector
    {
        public string Protect(string canonicalBase64, string accountName) => canonicalBase64;

        public string Unprotect(string storedValue, string accountName, string credentialsPath) => storedValue;
    }
}
