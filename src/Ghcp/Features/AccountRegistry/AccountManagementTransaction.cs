using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Platform;

namespace Ghcp.Features.AccountRegistry;

/// <summary>
/// Crash-safe account-management journal (<c>src/lib/account-management-transaction.ts:47-249</c>).
/// Writes are v2 (owner pid + token), recovery also accepts ghc-proxy v1 journals, and the journal
/// is created exclusively through <see cref="IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync"/>.
/// </summary>
public sealed class AccountManagementTransaction
{
    private const int CurrentVersion = 2;
    private const double MaximumSafeInteger = 9007199254740991d;

    private static readonly ConcurrentDictionary<string, string> OwnedTransactions =
        new(StringComparer.Ordinal);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonWriterOptions JournalWriterOptions = new()
    {
        Indented = true,
        IndentCharacter = ' ',
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IOwnerOnlyFileStore _fileStore;
    private readonly IProcessLiveness _processLiveness;

    public AccountManagementTransaction(IOwnerOnlyFileStore fileStore, IProcessLiveness processLiveness)
    {
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(processLiveness);
        _fileStore = fileStore;
        _processLiveness = processLiveness;
    }

    public async Task BeginAsync(AccountManagementPaths paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);

        string ownerToken = Guid.NewGuid().ToString("D");
        Snapshot config = await ReadSnapshotAsync(paths.ConfigPath, cancellationToken);
        Snapshot credentials = await ReadSnapshotAsync(paths.CredentialsPath, cancellationToken);
        byte[] journalBytes = SerializeJournal(
            CurrentVersion,
            Environment.ProcessId,
            ownerToken,
            config,
            credentials);

        bool created = await _fileStore.TryWriteAtomicallyIfAbsentAsync(
            paths.JournalPath,
            async (stream, token) => await stream.WriteAsync(journalBytes, token),
            cancellationToken);
        if (!created)
        {
            throw new AccountManagementException(
                $"Cannot start account management update while an unfinished account management transaction exists at {paths.JournalPath}.",
                409);
        }

        OwnedTransactions[TransactionKey(paths)] = ownerToken;
    }

    public async Task CommitAsync(AccountManagementPaths paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);

        Journal? journal = await ReadJournalAsync(paths, cancellationToken);
        if (journal is null)
        {
            throw new AccountManagementException(
                "No unfinished account management transaction exists to commit.",
                409);
        }

        string? ownerToken = OwnedTransactions.TryGetValue(TransactionKey(paths), out string? token)
            ? token
            : null;
        if (journal.Version != CurrentVersion || !IsOwnedTransaction(paths, journal, ownerToken))
        {
            throw new AccountManagementException(
                $"Cannot commit account management transaction at {paths.JournalPath} because it is not owned by this process.",
                409);
        }

        await _fileStore.DeleteIfExistsAsync(paths.JournalPath, cancellationToken);
        ClearOwnedTransaction(paths, journal);
    }

    public async Task RollbackAsync(AccountManagementPaths paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);

        string? ownerToken = OwnedTransactions.TryGetValue(TransactionKey(paths), out string? token)
            ? token
            : null;
        bool recovered = await RecoverCoreAsync(paths, ownerToken, cancellationToken);
        if (!recovered)
        {
            throw new AccountManagementException(
                "No unfinished account management transaction exists to roll back.",
                409);
        }
    }

    public Task<bool> RecoverAsync(AccountManagementPaths paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string? ownerToken = OwnedTransactions.TryGetValue(TransactionKey(paths), out string? token)
            ? token
            : null;
        return RecoverCoreAsync(paths, ownerToken, cancellationToken);
    }

    private async Task<bool> RecoverCoreAsync(
        AccountManagementPaths paths,
        string? ownerToken,
        CancellationToken cancellationToken)
    {
        Journal? journal = await ReadJournalAsync(paths, cancellationToken);
        if (journal is null)
        {
            return false;
        }

        if (journal.Version == CurrentVersion && !IsOwnedTransaction(paths, journal, ownerToken))
        {
            AssertOwnerExited(paths, journal.OwnerPid);
        }

        await RestoreSnapshotAsync(paths.ConfigPath, journal.Config, cancellationToken);
        await RestoreSnapshotAsync(paths.CredentialsPath, journal.Credentials, cancellationToken);
        await _fileStore.DeleteIfExistsAsync(paths.JournalPath, cancellationToken);
        ClearOwnedTransaction(paths, journal);
        return true;
    }

    private void AssertOwnerExited(AccountManagementPaths paths, int ownerPid)
    {
        ProcessLivenessResult result = _processLiveness.Probe(ownerPid);
        switch (result.State)
        {
            case ProcessLivenessState.Exited:
                return;
            case ProcessLivenessState.Running:
                throw new AccountManagementException(
                    $"Cannot recover account management transaction at {paths.JournalPath} because it is owned by live process {ownerPid}. Managed files and journal were left unchanged.",
                    409);
            default:
                throw new AccountManagementException(
                    $"Could not safely determine whether account management transaction owner process {ownerPid} is still running. Managed files and journal at {paths.JournalPath} were left unchanged.",
                    500,
                    result.Cause);
        }
    }

    private async Task<Snapshot> ReadSnapshotAsync(string filePath, CancellationToken cancellationToken)
    {
        byte[]? bytes;
        try
        {
            bytes = await _fileStore.ReadAllBytesAsync(filePath, null, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            bytes = null;
        }
        catch (DirectoryNotFoundException)
        {
            bytes = null;
        }

        return bytes is null
            ? new Snapshot(false, null)
            : new Snapshot(true, Encoding.UTF8.GetString(bytes));
    }

    private async Task RestoreSnapshotAsync(string filePath, Snapshot snapshot, CancellationToken cancellationToken)
    {
        if (snapshot.Exists)
        {
            byte[] bytes = Utf8NoBom.GetBytes(snapshot.Content ?? string.Empty);
            await _fileStore.WriteAtomicallyAsync(
                filePath,
                async (stream, token) => await stream.WriteAsync(bytes, token),
                cancellationToken);
            return;
        }

        await _fileStore.DeleteIfExistsAsync(filePath, cancellationToken);
    }

    private async Task<Journal?> ReadJournalAsync(AccountManagementPaths paths, CancellationToken cancellationToken)
    {
        byte[]? bytes = await _fileStore.ReadAllBytesAsync(paths.JournalPath, null, cancellationToken);
        if (bytes is null)
        {
            return null;
        }

        string text = Encoding.UTF8.GetString(bytes);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                MaxDepth = ConfigFileReaderMaximumDepth,
            });
            return ParseJournal(paths, document.RootElement);
        }
        catch (JsonException ex)
        {
            throw InvalidJournal(paths, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw InvalidJournal(paths, ex);
        }
    }

    private const int ConfigFileReaderMaximumDepth = 1024;

    private static Journal ParseJournal(AccountManagementPaths paths, JsonElement root)
    {
        Dictionary<string, JsonElement> top = ReadStrictObject(paths, root);
        if (!top.TryGetValue("version", out JsonElement versionElement)
            || versionElement.ValueKind != JsonValueKind.Number
            || !versionElement.TryGetInt32(out int version)
            || version is not (1 or 2))
        {
            throw InvalidJournal(paths, null);
        }

        string[] expectedKeys = version == CurrentVersion
            ? ["version", "owner", "config", "credentials"]
            : ["version", "config", "credentials"];
        if (top.Count != expectedKeys.Length || !expectedKeys.All(top.ContainsKey))
        {
            throw InvalidJournal(paths, null);
        }

        int ownerPid = 0;
        string? ownerToken = null;
        if (version == CurrentVersion)
        {
            Dictionary<string, JsonElement> owner = ReadStrictObject(paths, top["owner"]);
            if (owner.Count != 2
                || !owner.TryGetValue("pid", out JsonElement pidElement)
                || !owner.TryGetValue("token", out JsonElement tokenElement)
                || pidElement.ValueKind != JsonValueKind.Number
                || !pidElement.TryGetDouble(out double pidValue)
                || double.IsNaN(pidValue)
                || double.IsInfinity(pidValue)
                || Math.Floor(pidValue) != pidValue
                || pidValue < 1
                || pidValue > MaximumSafeInteger)
            {
                throw InvalidJournal(paths, null);
            }

            if (tokenElement.ValueKind != JsonValueKind.String)
            {
                throw InvalidJournal(paths, null);
            }

            ownerToken = tokenElement.GetString();
            if (string.IsNullOrEmpty(ownerToken))
            {
                throw InvalidJournal(paths, null);
            }

            ownerPid = (int)pidValue;
        }

        Snapshot config = ParseSnapshot(paths, top["config"]);
        Snapshot credentials = ParseSnapshot(paths, top["credentials"]);
        return new Journal(version, ownerPid, ownerToken, config, credentials);
    }

    private static Snapshot ParseSnapshot(AccountManagementPaths paths, JsonElement element)
    {
        Dictionary<string, JsonElement> snapshot = ReadStrictObject(paths, element);
        if (!snapshot.TryGetValue("exists", out JsonElement existsElement)
            || existsElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw InvalidJournal(paths, null);
        }

        if (existsElement.ValueKind == JsonValueKind.False)
        {
            if (snapshot.Count != 1)
            {
                throw InvalidJournal(paths, null);
            }

            return new Snapshot(false, null);
        }

        if (snapshot.Count != 2
            || !snapshot.TryGetValue("content", out JsonElement contentElement)
            || contentElement.ValueKind != JsonValueKind.String)
        {
            throw InvalidJournal(paths, null);
        }

        string content = contentElement.GetString()!;
        return new Snapshot(true, content);
    }

    private static Dictionary<string, JsonElement> ReadStrictObject(
        AccountManagementPaths paths,
        JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw InvalidJournal(paths, null);
        }

        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            string name;
            try
            {
                name = property.Name;
            }
            catch (InvalidOperationException ex)
            {
                throw InvalidJournal(paths, ex);
            }

            map[name] = property.Value;
        }

        return map;
    }

    private static byte[] SerializeJournal(
        int version,
        int ownerPid,
        string ownerToken,
        Snapshot config,
        Snapshot credentials)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, JournalWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", version);
            writer.WriteStartObject("owner");
            writer.WriteNumber("pid", ownerPid);
            writer.WriteString("token", ownerToken);
            writer.WriteEndObject();
            WriteSnapshot(writer, "config", config);
            WriteSnapshot(writer, "credentials", credentials);
            writer.WriteEndObject();
        }

        byte[] bytes = new byte[buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(bytes);
        bytes[^1] = (byte)'\n';
        return bytes;
    }

    private static void WriteSnapshot(Utf8JsonWriter writer, string name, Snapshot snapshot)
    {
        writer.WriteStartObject(name);
        writer.WriteBoolean("exists", snapshot.Exists);
        if (snapshot.Exists)
        {
            writer.WriteString("content", snapshot.Content ?? string.Empty);
        }

        writer.WriteEndObject();
    }

    private static bool IsOwnedTransaction(
        AccountManagementPaths paths,
        Journal journal,
        string? ownerToken)
    {
        return journal.OwnerPid == Environment.ProcessId
            && ownerToken is not null
            && string.Equals(ownerToken, journal.OwnerToken, StringComparison.Ordinal)
            && OwnedTransactions.TryGetValue(TransactionKey(paths), out string? stored)
            && string.Equals(stored, ownerToken, StringComparison.Ordinal);
    }

    private static void ClearOwnedTransaction(AccountManagementPaths paths, Journal journal)
    {
        if (journal.Version == CurrentVersion
            && journal.OwnerToken is not null
            && OwnedTransactions.TryGetValue(TransactionKey(paths), out string? stored)
            && string.Equals(stored, journal.OwnerToken, StringComparison.Ordinal))
        {
            OwnedTransactions.TryRemove(TransactionKey(paths), out _);
        }
    }

    private static string TransactionKey(AccountManagementPaths paths) =>
        Path.GetFullPath(paths.JournalPath);

    private static AccountManagementException InvalidJournal(AccountManagementPaths paths, Exception? cause) =>
        new(
            $"Could not safely read account management transaction journal at {paths.JournalPath}. Managed files were left unchanged.",
            500,
            cause);

    private sealed record Snapshot(bool Exists, string? Content);

    private sealed record Journal(
        int Version,
        int OwnerPid,
        string? OwnerToken,
        Snapshot Config,
        Snapshot Credentials);
}
