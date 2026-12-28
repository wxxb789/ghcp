using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Platform;

namespace Ghcp.Features.GitHubTokenStore;

public sealed class GitHubTokenStore : IDisposable
{
    public const int SchemaVersion = 1;
    public const string FileName = "credentials.json";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentCharacter = ' ',
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IOwnerOnlyFileStore _fileStore;
    private readonly ICredentialProtector _protector;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public GitHubTokenStore(IOwnerOnlyFileStore fileStore, ICredentialProtector protector)
    {
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(protector);

        _fileStore = fileStore;
        _protector = protector;
    }

    public void Dispose() => _writeGate.Dispose();

    public static string CredentialsPath(string appDirectory) => Path.Combine(appDirectory, FileName);

    public async Task<GitHubCredentialSnapshot?> ReadAsync(
        string credentialsPath,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        JsonObject? root = await ReadValidatedDocumentAsync(credentialsPath, onRepairWarning, cancellationToken);
        if (root is null)
        {
            return null;
        }

        return DecodeSnapshot(root, credentialsPath, _protector);
    }

    public async Task<GitHubStoredCredential?> ReadActiveAsync(
        string credentialsPath,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        GitHubCredentialSnapshot? snapshot = await ReadAsync(credentialsPath, onRepairWarning, cancellationToken);
        return snapshot is null ? null : snapshot.Accounts[snapshot.ActiveAccount];
    }

    public async Task SaveAccountAsync(
        string credentialsPath,
        string? accountName,
        string githubToken,
        string? gheDomain,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialsPath);
        string trimmedToken = GitHubTokenCodec.TrimEcmaScriptWhitespace(githubToken ?? string.Empty);
        if (trimmedToken.Length == 0)
        {
            throw new GitHubTokenStoreException("Refusing to persist an empty GitHub token.");
        }

        string? normalizedAccount = null;
        if (accountName is not null)
        {
            if (!GitHubAccountName.TryNormalize(accountName, out string valid, out string? nameError))
            {
                throw new GitHubTokenStoreException(nameError!);
            }

            normalizedAccount = valid;
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            JsonObject? existing = await ReadValidatedDocumentAsync(credentialsPath, onRepairWarning, cancellationToken);
            string selectedAccount = normalizedAccount
                ?? existing?["activeAccount"]?.GetValue<string>()
                ?? GitHubAccountName.Default;

            if (string.Equals(selectedAccount, GitHubAccountName.ReservedM365, StringComparison.Ordinal))
            {
                throw new GitHubTokenStoreException(
                    $"The account name \"{GitHubAccountName.ReservedM365}\" is reserved for the Microsoft 365 gateway and cannot hold a GitHub credential.");
            }

            JsonObject root;
            JsonObject accountsNode;

            if (existing is null)
            {
                root = new JsonObject
                {
                    ["version"] = SchemaVersion,
                    ["activeAccount"] = selectedAccount,
                };
                accountsNode = new JsonObject();
                root["accounts"] = accountsNode;
            }
            else
            {
                root = existing;
                accountsNode = (JsonObject)root["accounts"]!;
                ReprotectAccounts(accountsNode, credentialsPath, _protector);
            }

            JsonObject accountObj = accountsNode[selectedAccount] as JsonObject ?? new JsonObject();
            string canonical = GitHubTokenCodec.EncodeCanonical(trimmedToken);
            accountObj["githubToken"] = _protector.Protect(canonical, selectedAccount);

            if (!string.IsNullOrEmpty(gheDomain))
            {
                accountObj["gheDomain"] = gheDomain;
            }
            else
            {
                accountObj.Remove("gheDomain");
            }

            accountsNode[selectedAccount] = accountObj;
            byte[] bytes = Serialize(root);
            await _fileStore.WriteAtomicallyAsync(
                credentialsPath,
                (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(),
                cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Create-only credential write (<c>src/lib/credentials.ts:148-198,200-251</c>): rejects an
    /// existing account or the reserved m365 target without touching the file, preserves every
    /// unknown root/account field, sets or clears <c>gheDomain</c>, writes canonical Base64 through
    /// the platform protector and keeps the remaining accounts and active selection.
    /// </summary>
    public async Task WriteNewAccountAsync(
        string credentialsPath,
        string accountName,
        string githubToken,
        string? gheDomain,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialsPath);
        string trimmedToken = GitHubTokenCodec.TrimEcmaScriptWhitespace(githubToken ?? string.Empty);
        if (trimmedToken.Length == 0)
        {
            throw new GitHubTokenStoreException("Refusing to persist an empty GitHub token.");
        }

        if (!GitHubAccountName.TryNormalize(accountName, out string selectedAccount, out string? nameError))
        {
            throw new GitHubTokenStoreException(nameError!);
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            JsonObject? existing = await ReadValidatedDocumentAsync(credentialsPath, onRepairWarning, cancellationToken);
            JsonObject? existingAccounts = existing is null ? null : (JsonObject)existing["accounts"]!;
            bool createOnlyConflict = existingAccounts is not null && existingAccounts.ContainsKey(selectedAccount);
            if (createOnlyConflict)
            {
                throw new GitHubTokenStoreException(
                    $"credentials.json at {credentialsPath} already contains account \"{selectedAccount}\". The file was left unchanged.");
            }

            JsonObject root;
            JsonObject accountsNode;
            if (existing is null)
            {
                root = new JsonObject
                {
                    ["version"] = SchemaVersion,
                    ["activeAccount"] = selectedAccount,
                };
                accountsNode = new JsonObject();
                root["accounts"] = accountsNode;
            }
            else
            {
                root = existing;
                accountsNode = (JsonObject)root["accounts"]!;
                ReprotectAccounts(accountsNode, credentialsPath, _protector);
            }

            string canonical = Convert.ToBase64String(Utf8NoBom.GetBytes(trimmedToken));
            var accountObj = new JsonObject
            {
                ["githubToken"] = _protector.Protect(canonical, selectedAccount),
            };
            if (!string.IsNullOrEmpty(gheDomain))
            {
                accountObj["gheDomain"] = gheDomain;
            }

            accountsNode[selectedAccount] = accountObj;
            byte[] bytes = Serialize(root);
            await _fileStore.WriteAtomicallyAsync(
                credentialsPath,
                (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(),
                cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Removes one credential entry (<c>src/lib/credentials.ts:170-198</c>): missing account or
    /// active selection leaves the file unchanged, surviving fields stay byte-identical in shape,
    /// the last entry deletes the file, and removing the active account selects the first remaining
    /// name in code-unit order.
    /// </summary>
    public async Task RemoveAccountAsync(
        string credentialsPath,
        string accountName,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialsPath);
        ArgumentNullException.ThrowIfNull(accountName);

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            JsonObject? existing = await ReadValidatedDocumentAsync(credentialsPath, onRepairWarning, cancellationToken);
            var accountsNode = existing is null ? null : (JsonObject)existing["accounts"]!;
            if (existing is null || accountsNode is null || !accountsNode.ContainsKey(accountName))
            {
                throw new GitHubTokenStoreException(
                    $"credentials.json at {credentialsPath} does not contain account \"{accountName}\". The file was left unchanged.");
            }

            string activeAccount = existing["activeAccount"]!.GetValue<string>();
            if (!accountsNode.ContainsKey(activeAccount))
            {
                throw new GitHubTokenStoreException(
                    $"credentials.json at {credentialsPath} selects missing account \"{activeAccount}\". The file was left unchanged.");
            }

            accountsNode.Remove(accountName);
            var remaining = new List<string>(accountsNode.Count);
            foreach (KeyValuePair<string, JsonNode?> pair in accountsNode)
            {
                remaining.Add(pair.Key);
            }

            remaining.Sort(StringComparer.Ordinal);
            if (remaining.Count == 0)
            {
                await _fileStore.DeleteIfExistsAsync(credentialsPath, cancellationToken);
                return;
            }

            string nextActive = string.Equals(activeAccount, accountName, StringComparison.Ordinal) ? remaining[0] : activeAccount;
            existing["activeAccount"] = nextActive;
            byte[] bytes = Serialize(existing);
            await _fileStore.WriteAtomicallyAsync(
                credentialsPath,
                (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(),
                cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<byte[]> PrepareImportBytesAsync(
        string sourcePath,
        ICredentialProtector sourceProtector,
        CancellationToken cancellationToken)
    {
        JsonObject root = await ReadAndTransformForImportAsync(sourcePath, sourceProtector, cancellationToken);
        return Serialize(root);
    }

    private async Task<JsonObject> ReadAndTransformForImportAsync(
        string sourcePath,
        ICredentialProtector sourceProtector,
        CancellationToken cancellationToken)
    {
        byte[] rawBytes;
        try
        {
            rawBytes = await File.ReadAllBytesAsync(sourcePath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new GitHubTokenStoreException(
                $"Could not read credentials.json at {sourcePath}: {ex.Message}.",
                ex);
        }

        JsonObject root = ParseAndValidateDocument(rawBytes, sourcePath);
        JsonObject accountsNode = (JsonObject)root["accounts"]!;
        ReprotectAccounts(accountsNode, sourcePath, sourceProtector);

        return root;
    }

    private void ReprotectAccounts(
        JsonObject accountsNode,
        string credentialsPath,
        ICredentialProtector sourceProtector)
    {
        foreach (KeyValuePair<string, JsonNode?> pair in accountsNode)
        {
            JsonObject accountObj = (JsonObject)pair.Value!;
            string stored = accountObj["githubToken"]!.GetValue<string>();
            string unprotected = UnprotectWithStoreError(sourceProtector, stored, pair.Key, credentialsPath);
            string plainToken = GitHubTokenCodec.DecodeCanonical(unprotected, pair.Key, credentialsPath);
            string canonical = GitHubTokenCodec.EncodeCanonical(plainToken);
            accountObj["githubToken"] = _protector.Protect(canonical, pair.Key);
        }
    }

    private async Task<JsonObject?> ReadValidatedDocumentAsync(
        string credentialsPath,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        byte[]? bytes;
        try
        {
            bytes = await _fileStore.ReadAllBytesAsync(credentialsPath, onRepairWarning, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new GitHubTokenStoreException(
                $"Could not read credentials.json at {credentialsPath}: {ex.Message}.",
                ex);
        }

        if (bytes is null)
        {
            return null;
        }

        return ParseAndValidateDocument(bytes, credentialsPath);
    }

    private static JsonObject ParseAndValidateDocument(byte[] bytes, string credentialsPath)
    {
        string text;
        try
        {
            text = Utf8NoBom.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} is not valid JSON. The file was left unchanged.",
                ex);
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} is not valid JSON. The file was left unchanged.",
                ex);
        }
        catch (InvalidOperationException ex)
        {
            // The root object materializes eagerly, so a lone UTF-16 surrogate on it surfaces here;
            // MaterializeDocumentTree covers the nested rows that JsonNode leaves lazy.
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} carries text that is not valid UTF-16. The file was left unchanged.",
                ex);
        }

        if (parsed is not JsonObject root)
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} has an invalid schema. The file was left unchanged.");
        }

        MaterializeDocumentTree(root, credentialsPath);

        if (!root.TryGetPropertyValue("version", out JsonNode? versionNode))
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} has unsupported version undefined. The file was left unchanged.");
        }

        if (versionNode is not JsonValue versionValue || !TryGetExactInt(versionValue, out int version) || version != SchemaVersion)
        {
            string rendered = versionNode is null ? "null" : versionNode.ToJsonString();
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} has unsupported version {rendered}. The file was left unchanged.");
        }

        if (!TryGetNonEmptyString(root, "activeAccount", out string activeAccount)
            || !root.TryGetPropertyValue("accounts", out JsonNode? accountsRaw)
            || accountsRaw is not JsonObject accountsObj)
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} has an invalid schema. The file was left unchanged.");
        }

        foreach (KeyValuePair<string, JsonNode?> pair in accountsObj)
        {
            if (string.IsNullOrEmpty(pair.Key) || pair.Value is not JsonObject accountObj)
            {
                throw new GitHubTokenStoreException(
                    $"credentials.json at {credentialsPath} has an invalid schema. The file was left unchanged.");
            }

            if (!TryGetNonEmptyString(accountObj, "githubToken", out _))
            {
                throw new GitHubTokenStoreException(
                    $"credentials.json at {credentialsPath} has an invalid schema. The file was left unchanged.");
            }

            if (accountObj.TryGetPropertyValue("gheDomain", out JsonNode? gheNode) && gheNode is not null)
            {
                if (!TryGetNonEmptyString(accountObj, "gheDomain", out _))
                {
                    throw new GitHubTokenStoreException(
                        $"credentials.json at {credentialsPath} has an invalid schema. The file was left unchanged.");
                }
            }
        }

        if (!accountsObj.ContainsKey(activeAccount))
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} selects missing account \"{activeAccount}\". The file was left unchanged.");
        }

        return root;
    }

    /// <summary>
    /// JsonNode parses lazily: duplicate property names throw ArgumentException and a lone UTF-16
    /// surrogate throws InvalidOperationException only when a name or string value materializes.
    /// Walk the tree eagerly so either surfaces as a clean GitHubTokenStoreException instead of an
    /// unhandled crash from a later lookup.
    /// </summary>
    private static void MaterializeDocumentTree(JsonNode? node, string credentialsPath)
    {
        try
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (KeyValuePair<string, JsonNode?> pair in obj)
                    {
                        MaterializeDocumentTree(pair.Value, credentialsPath);
                    }

                    break;
                case JsonArray array:
                    foreach (JsonNode? item in array)
                    {
                        MaterializeDocumentTree(item, credentialsPath);
                    }

                    break;
                case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                    _ = value.GetValue<string>();
                    break;
            }
        }
        catch (ArgumentException ex)
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} is not valid JSON. The file was left unchanged.",
                ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} carries text that is not valid UTF-16. The file was left unchanged.",
                ex);
        }
    }

    private static GitHubCredentialSnapshot DecodeSnapshot(
        JsonObject root,
        string credentialsPath,
        ICredentialProtector protector)
    {
        string activeAccount = root["activeAccount"]!.GetValue<string>();
        JsonObject accountsObj = (JsonObject)root["accounts"]!;
        var accounts = new Dictionary<string, GitHubStoredCredential>(StringComparer.Ordinal);

        foreach (KeyValuePair<string, JsonNode?> pair in accountsObj)
        {
            JsonObject accountObj = (JsonObject)pair.Value!;
            string stored = accountObj["githubToken"]!.GetValue<string>();
            string unprotected = UnprotectWithStoreError(protector, stored, pair.Key, credentialsPath);
            string plainToken = GitHubTokenCodec.DecodeCanonical(unprotected, pair.Key, credentialsPath);
            string? gheDomain = accountObj.TryGetPropertyValue("gheDomain", out JsonNode? gheNode) && gheNode is not null
                ? gheNode.GetValue<string>()
                : null;
            accounts[pair.Key] = new GitHubStoredCredential(pair.Key, plainToken, gheDomain);
        }

        return new GitHubCredentialSnapshot(activeAccount, accounts);
    }

    private static string UnprotectWithStoreError(
        ICredentialProtector protector,
        string stored,
        string accountName,
        string credentialsPath)
    {
        try
        {
            return protector.Unprotect(stored, accountName, credentialsPath);
        }
        catch (CredentialProtectionException ex)
        {
            throw new GitHubTokenStoreException(ex.Message, ex);
        }
    }

    private static bool TryGetExactInt(JsonValue value, out int number)
    {
        number = 0;
        if (value.GetValueKind() != JsonValueKind.Number)
        {
            return false;
        }

        if (value.TryGetValue<int>(out int intValue))
        {
            number = intValue;
            return true;
        }

        if (value.TryGetValue<double>(out double dbl) && dbl == Math.Truncate(dbl) && dbl is >= int.MinValue and <= int.MaxValue)
        {
            number = (int)dbl;
            return true;
        }

        return false;
    }

    private static bool TryGetNonEmptyString(JsonObject obj, string propertyName, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetPropertyValue(propertyName, out JsonNode? node)
            || node is not JsonValue jsonValue
            || jsonValue.GetValueKind() != JsonValueKind.String)
        {
            return false;
        }

        string? raw = jsonValue.GetValue<string>();
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        value = raw;
        return true;
    }

    private static byte[] Serialize(JsonObject root)
    {
        using var stream = new MemoryStream(256);
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            root.WriteTo(writer);
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }
}
