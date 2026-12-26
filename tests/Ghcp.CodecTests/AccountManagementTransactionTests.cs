using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Platform;

namespace Ghcp.CodecTests;

public sealed class AccountManagementTransactionTests
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private static AccountManagementPaths NewPaths() =>
        AccountManagementPaths.FromAppDirectory(
            Path.Combine(Path.GetTempPath(), "ghcp-txn-" + Guid.NewGuid().ToString("N")));

    private static AccountManagementTransaction NewTransaction(ScriptedFileStore store, FakeLiveness? liveness = null) =>
        new(store, liveness ?? new FakeLiveness());

    [Test, Timeout(10_000)]
    public async Task BeginSnapshotsExistingFiles(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        byte[] config = Encoding.UTF8.GetBytes("""{"a":1}""");
        byte[] credentials = [.. Bom, .. Encoding.UTF8.GetBytes("{\"version\":1}\n")];
        store.Files[paths.ConfigPath] = config;
        store.Files[paths.CredentialsPath] = credentials;
        AccountManagementTransaction transaction = NewTransaction(store);

        await transaction.BeginAsync(paths, ct);

        byte[] journalBytes = store.Files[paths.JournalPath];
        string journalText = Encoding.UTF8.GetString(journalBytes);
        await Assert.That(journalText.EndsWith('\n')).IsTrue();
        await Assert.That(journalText.EndsWith("\n\n", StringComparison.Ordinal)).IsFalse();
        using JsonDocument journal = JsonDocument.Parse(journalText);
        JsonElement root = journal.RootElement;
        await Assert.That(root.GetProperty("version").GetInt32()).IsEqualTo(2);
        await Assert.That(root.GetProperty("owner").GetProperty("pid").GetInt32()).IsEqualTo(Environment.ProcessId);
        await Assert.That(root.GetProperty("owner").GetProperty("token").GetString()).IsNotEmpty();
        await Assert.That(root.GetProperty("config").GetProperty("exists").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("config").GetProperty("content").GetString()).IsEqualTo("""{"a":1}""");
        await Assert.That(root.GetProperty("credentials").GetProperty("exists").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("credentials").GetProperty("content").GetString())
            .IsEqualTo(Encoding.UTF8.GetString(credentials));
        await transaction.CommitAsync(paths, ct);
    }

    [Test, Timeout(10_000)]
    public async Task BeginSnapshotsAbsentFiles(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        AccountManagementTransaction transaction = NewTransaction(store);

        await transaction.BeginAsync(paths, ct);

        using JsonDocument journal = JsonDocument.Parse(store.Files[paths.JournalPath]);
        await Assert.That(journal.RootElement.GetProperty("config").GetProperty("exists").GetBoolean()).IsFalse();
        await Assert.That(journal.RootElement.GetProperty("credentials").GetProperty("exists").GetBoolean()).IsFalse();
        await transaction.CommitAsync(paths, ct);
    }

    [Test, Timeout(10_000)]
    public async Task BeginRefusesExistingJournalUntouched(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        byte[] existing = Encoding.UTF8.GetBytes("{\"version\":1,\"config\":{\"exists\":false},\"credentials\":{\"exists\":false}}");
        store.Files[paths.JournalPath] = existing;
        AccountManagementTransaction transaction = NewTransaction(store);

        AccountManagementException? caught = null;
        try
        {
            await transaction.BeginAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message)
            .IsEqualTo($"Cannot start account management update while an unfinished account management transaction exists at {paths.JournalPath}.");
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(store.Files[paths.JournalPath].AsSpan().SequenceEqual(existing)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CommitRemovesJournalAndClearsOwnership(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        AccountManagementTransaction transaction = NewTransaction(store);
        await transaction.BeginAsync(paths, ct);
        byte[] journalBytes = store.Files[paths.JournalPath];
        await transaction.CommitAsync(paths, ct);
        await Assert.That(store.Files.ContainsKey(paths.JournalPath)).IsFalse();

        store.Files[paths.JournalPath] = journalBytes;
        AccountManagementException? caught = null;
        try
        {
            await transaction.RecoverAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message)
            .IsEqualTo($"Cannot recover account management transaction at {paths.JournalPath} because it is owned by live process {Environment.ProcessId}. Managed files and journal were left unchanged.");
        await Assert.That(store.Files[paths.JournalPath].AsSpan().SequenceEqual(journalBytes)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CommitWithoutJournalMessage(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        AccountManagementTransaction transaction = NewTransaction(new ScriptedFileStore());

        AccountManagementException? caught = null;
        try
        {
            await transaction.CommitAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message).IsEqualTo("No unfinished account management transaction exists to commit.");
        await Assert.That(caught?.Status).IsEqualTo(409);
    }

    [Test, Timeout(10_000)]
    public async Task CommitRefusesForeignJournal(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        byte[] foreign = Encoding.UTF8.GetBytes(
            "{\n"
            + "  \"version\": 2,\n"
            + $"  \"owner\": {{\n    \"pid\": {Environment.ProcessId},\n    \"token\": \"foreign-token\"\n  }},\n"
            + "  \"config\": {\n    \"exists\": false\n  },\n"
            + "  \"credentials\": {\n    \"exists\": false\n  }\n"
            + "}\n");
        store.Files[paths.JournalPath] = foreign;
        AccountManagementTransaction transaction = NewTransaction(store);

        AccountManagementException? caught = null;
        try
        {
            await transaction.CommitAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message)
            .IsEqualTo($"Cannot commit account management transaction at {paths.JournalPath} because it is not owned by this process.");
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(store.Files[paths.JournalPath].AsSpan().SequenceEqual(foreign)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RollbackRestoresExactTextAndRemovesJournal(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        byte[] config = Encoding.UTF8.GetBytes("""{"x":1}""");
        byte[] credentials = [.. Bom, .. Encoding.UTF8.GetBytes("{\"version\":1}\n")];
        store.Files[paths.ConfigPath] = config;
        store.Files[paths.CredentialsPath] = credentials;
        AccountManagementTransaction transaction = NewTransaction(store);
        await transaction.BeginAsync(paths, ct);
        store.Files[paths.ConfigPath] = Encoding.UTF8.GetBytes("""{"x":2}""");
        store.Files[paths.CredentialsPath] = Encoding.UTF8.GetBytes("changed");

        await transaction.RollbackAsync(paths, ct);

        await Assert.That(store.Files[paths.ConfigPath].AsSpan().SequenceEqual(config)).IsTrue();
        await Assert.That(store.Files[paths.CredentialsPath].AsSpan().SequenceEqual(credentials)).IsTrue();
        await Assert.That(store.Files.ContainsKey(paths.JournalPath)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RollbackDeletesAbsentFiles(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        AccountManagementTransaction transaction = NewTransaction(store);
        await transaction.BeginAsync(paths, ct);
        store.Files[paths.ConfigPath] = Encoding.UTF8.GetBytes("created");
        store.Files[paths.CredentialsPath] = Encoding.UTF8.GetBytes("created");

        await transaction.RollbackAsync(paths, ct);

        await Assert.That(store.Files.ContainsKey(paths.ConfigPath)).IsFalse();
        await Assert.That(store.Files.ContainsKey(paths.CredentialsPath)).IsFalse();
        await Assert.That(store.Files.ContainsKey(paths.JournalPath)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RollbackWithoutJournalMessage(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        AccountManagementTransaction transaction = NewTransaction(new ScriptedFileStore());

        AccountManagementException? caught = null;
        try
        {
            await transaction.RollbackAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message).IsEqualTo("No unfinished account management transaction exists to roll back.");
        await Assert.That(caught?.Status).IsEqualTo(409);
    }

    [Test, Timeout(10_000)]
    public async Task RecoverRestoresExitedOwner(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        var liveness = new FakeLiveness();
        liveness.Set(4242, ProcessLivenessResult.Exited);
        store.Files[paths.ConfigPath] = Encoding.UTF8.GetBytes("changed-config");
        store.Files[paths.CredentialsPath] = Encoding.UTF8.GetBytes("changed-credentials");
        store.Files[paths.JournalPath] = JournalV2(4242, "dead-owner", """{"a":1}""", "{\"version\":1}\n");
        AccountManagementTransaction transaction = NewTransaction(store, liveness);

        bool recovered = await transaction.RecoverAsync(paths, ct);

        await Assert.That(recovered).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(store.Files[paths.ConfigPath])).IsEqualTo("""{"a":1}""");
        await Assert.That(Encoding.UTF8.GetString(store.Files[paths.CredentialsPath])).IsEqualTo("{\"version\":1}\n");
        await Assert.That(store.Files.ContainsKey(paths.JournalPath)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RecoverRefusesLiveOwnerUntouched(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        var liveness = new FakeLiveness();
        liveness.Set(5555, ProcessLivenessResult.Running);
        byte[] config = Encoding.UTF8.GetBytes("""{"live":1}""");
        byte[] credentials = Encoding.UTF8.GetBytes("live-credentials");
        byte[] journal = JournalV2(5555, "live-owner", """{"a":1}""", "{}");
        store.Files[paths.ConfigPath] = config;
        store.Files[paths.CredentialsPath] = credentials;
        store.Files[paths.JournalPath] = journal;
        AccountManagementTransaction transaction = NewTransaction(store, liveness);

        AccountManagementException? caught = null;
        try
        {
            await transaction.RecoverAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message)
            .IsEqualTo($"Cannot recover account management transaction at {paths.JournalPath} because it is owned by live process 5555. Managed files and journal were left unchanged.");
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(store.Files[paths.ConfigPath].AsSpan().SequenceEqual(config)).IsTrue();
        await Assert.That(store.Files[paths.CredentialsPath].AsSpan().SequenceEqual(credentials)).IsTrue();
        await Assert.That(store.Files[paths.JournalPath].AsSpan().SequenceEqual(journal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RecoverRefusesUnknownLiveness(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        var liveness = new FakeLiveness();
        liveness.Set(7777, ProcessLivenessResult.Unavailable(new IOException("permission")));
        byte[] journal = JournalV2(7777, "unknown-owner", """{"a":1}""", "{}");
        store.Files[paths.JournalPath] = journal;
        AccountManagementTransaction transaction = NewTransaction(store, liveness);

        AccountManagementException? caught = null;
        try
        {
            await transaction.RecoverAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message)
            .IsEqualTo($"Could not safely determine whether account management transaction owner process 7777 is still running. Managed files and journal at {paths.JournalPath} were left unchanged.");
        await Assert.That(caught?.Status).IsEqualTo(500);
        await Assert.That(store.Files[paths.JournalPath].AsSpan().SequenceEqual(journal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RecoverAcceptsV1Journal(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        var liveness = new FakeLiveness();
        store.Files[paths.ConfigPath] = Encoding.UTF8.GetBytes("changed");
        store.Files[paths.CredentialsPath] = Encoding.UTF8.GetBytes("changed");
        store.Files[paths.JournalPath] = Encoding.UTF8.GetBytes(
            "{\n"
            + "  \"version\": 1,\n"
            + "  \"config\": {\n    \"exists\": true,\n    \"content\": \"{\\\"a\\\":1}\"\n  },\n"
            + "  \"credentials\": {\n    \"exists\": false\n  }\n"
            + "}\n");
        AccountManagementTransaction transaction = NewTransaction(store, liveness);

        bool recovered = await transaction.RecoverAsync(paths, ct);

        await Assert.That(recovered).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(store.Files[paths.ConfigPath])).IsEqualTo("""{"a":1}""");
        await Assert.That(store.Files.ContainsKey(paths.CredentialsPath)).IsFalse();
        await Assert.That(store.Files.ContainsKey(paths.JournalPath)).IsFalse();
        await Assert.That(liveness.Calls).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task RecoverFalseWithoutJournal(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        AccountManagementTransaction transaction = NewTransaction(store);

        bool recovered = await transaction.RecoverAsync(paths, ct);

        await Assert.That(recovered).IsFalse();
        await Assert.That(store.Files).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidJournalJsonUnchanged(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        byte[] journal = Encoding.UTF8.GetBytes("{bad");
        byte[] config = Encoding.UTF8.GetBytes("""{"keep":1}""");
        store.Files[paths.JournalPath] = journal;
        store.Files[paths.ConfigPath] = config;
        AccountManagementTransaction transaction = NewTransaction(store);

        AccountManagementException? caught = null;
        try
        {
            await transaction.RecoverAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message)
            .IsEqualTo($"Could not safely read account management transaction journal at {paths.JournalPath}. Managed files were left unchanged.");
        await Assert.That(store.Files[paths.JournalPath].AsSpan().SequenceEqual(journal)).IsTrue();
        await Assert.That(store.Files[paths.ConfigPath].AsSpan().SequenceEqual(config)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidJournalSchemaUnchanged(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        byte[] journal = Encoding.UTF8.GetBytes(
            "{\n"
            + "  \"version\": 2,\n"
            + "  \"owner\": {\n    \"pid\": 42,\n    \"token\": \"token\"\n  },\n"
            + "  \"config\": {\n    \"exists\": false\n  },\n"
            + "  \"credentials\": {\n    \"exists\": false\n  },\n"
            + "  \"extra\": 1\n"
            + "}\n");
        byte[] config = Encoding.UTF8.GetBytes("""{"keep":2}""");
        store.Files[paths.JournalPath] = journal;
        store.Files[paths.ConfigPath] = config;
        AccountManagementTransaction transaction = NewTransaction(store);

        AccountManagementException? caught = null;
        try
        {
            await transaction.RecoverAsync(paths, ct);
        }
        catch (AccountManagementException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message)
            .IsEqualTo($"Could not safely read account management transaction journal at {paths.JournalPath}. Managed files were left unchanged.");
        await Assert.That(store.Files[paths.JournalPath].AsSpan().SequenceEqual(journal)).IsTrue();
        await Assert.That(store.Files[paths.ConfigPath].AsSpan().SequenceEqual(config)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task PartialRestoreFailureIsIdempotentRetry(CancellationToken ct)
    {
        AccountManagementPaths paths = NewPaths();
        var store = new ScriptedFileStore();
        var liveness = new FakeLiveness();
        liveness.Set(8888, ProcessLivenessResult.Exited);
        store.Files[paths.JournalPath] = JournalV2(8888, "dead-owner", """{"a":1}""", "{\"credentials\":true}");
        store.Files[paths.ConfigPath] = Encoding.UTF8.GetBytes("changed-config");
        store.Files[paths.CredentialsPath] = Encoding.UTF8.GetBytes("changed-credentials");
        bool failCredentials = true;
        store.WriteFailure = path =>
            failCredentials && path == paths.CredentialsPath ? new IOException("credentials write failed") : null;
        AccountManagementTransaction transaction = NewTransaction(store, liveness);

        IOException? caught = null;
        try
        {
            await transaction.RecoverAsync(paths, ct);
        }
        catch (IOException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message).IsEqualTo("credentials write failed");
        await Assert.That(Encoding.UTF8.GetString(store.Files[paths.ConfigPath])).IsEqualTo("""{"a":1}""");
        await Assert.That(Encoding.UTF8.GetString(store.Files[paths.CredentialsPath])).IsEqualTo("changed-credentials");
        await Assert.That(store.Files.ContainsKey(paths.JournalPath)).IsTrue();

        failCredentials = false;
        bool recovered = await transaction.RecoverAsync(paths, ct);

        await Assert.That(recovered).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(store.Files[paths.ConfigPath])).IsEqualTo("""{"a":1}""");
        await Assert.That(Encoding.UTF8.GetString(store.Files[paths.CredentialsPath])).IsEqualTo("{\"credentials\":true}");
        await Assert.That(store.Files.ContainsKey(paths.JournalPath)).IsFalse();
    }

    private static byte[] JournalV2(int pid, string token, string configContent, string credentialsContent) =>
        Encoding.UTF8.GetBytes(
            "{\n"
            + "  \"version\": 2,\n"
            + $"  \"owner\": {{\n    \"pid\": {pid},\n    \"token\": \"{token}\"\n  }},\n"
            + "  \"config\": {\n    \"exists\": true,\n"
            + "    \"content\": " + Quote(configContent) + "\n  },\n"
            + "  \"credentials\": {\n    \"exists\": true,\n"
            + "    \"content\": " + Quote(credentialsContent) + "\n  }\n"
            + "}\n");

    private static string Quote(string value) =>
        "\"" + JsonEncodedText.Encode(value).ToString() + "\"";

    private sealed class FakeLiveness : IProcessLiveness
    {
        private readonly Dictionary<int, ProcessLivenessResult> _results = [];

        public List<int> Calls { get; } = [];

        public void Set(int pid, ProcessLivenessResult result) => _results[pid] = result;

        public ProcessLivenessResult Probe(int pid)
        {
            Calls.Add(pid);
            return _results.TryGetValue(pid, out ProcessLivenessResult? result)
                ? result
                : ProcessLivenessResult.Running;
        }
    }

    private sealed class ScriptedFileStore : IOwnerOnlyFileStore
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public Func<string, Exception?>? WriteFailure { get; set; }

        public void EnsureDirectory(string directoryPath)
        {
        }

        public Task<byte[]?> ReadAllBytesAsync(
            string filePath,
            Action<string>? onRepairWarning,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Files.TryGetValue(filePath, out byte[]? bytes) ? (byte[]?)bytes.ToArray() : null);
        }

        public async Task WriteAtomicallyAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            Exception? failure = WriteFailure?.Invoke(filePath);
            if (failure is not null)
            {
                throw failure;
            }

            Files[filePath] = await CaptureAsync(writeContent, cancellationToken);
        }

        public async Task<bool> TryWriteAtomicallyIfAbsentAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            if (Files.ContainsKey(filePath))
            {
                return false;
            }

            Files[filePath] = await CaptureAsync(writeContent, cancellationToken);
            return true;
        }

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Files.Remove(filePath);
            return Task.CompletedTask;
        }

        private static async Task<byte[]> CaptureAsync(
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            using var stream = new MemoryStream();
            await writeContent(stream, cancellationToken);
            return stream.ToArray();
        }
    }
}
