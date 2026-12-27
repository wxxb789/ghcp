using System.Text;
using System.Text.Json.Nodes;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Ghcp.Platform.Unix;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class GitHubTokenStoreMutationTests
{
    private const string Existing = """{"version":1,"activeAccount":"first","accounts":{"first":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""";

    [Test]
    public async Task CreateOnlyWritesNewCredentialPreservingOtherAccountsActiveAndUnknownFields(CancellationToken ct)
    {
        using var context = new StoreContext();
        await File.WriteAllTextAsync(
            context.Path,
            """
            {
              "version": 1,
              "activeAccount": "first",
              "customRootField": { "keep": true },
              "accounts": {
                "first": {
                  "githubToken": "Z2h1X0ZBS0VfMDAwMQ==",
                  "customAccountField": "keep-me"
                }
              }
            }
            """,
            ct);
        await context.TokenStore.WriteNewAccountAsync(
            context.Path,
            "work",
            "ghu_FAKE_0002",
            gheDomain: null,
            onRepairWarning: null,
            ct);

        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(context.Path, ct))!.AsObject();
        await Assert.That(root["activeAccount"]!.GetValue<string>()).IsEqualTo("first");
        await Assert.That(root["customRootField"]!["keep"]!.GetValue<bool>()).IsTrue();
        await Assert.That(root["accounts"]!["first"]!["customAccountField"]!.GetValue<string>()).IsEqualTo("keep-me");
        await Assert.That(root["accounts"]!["first"]!["githubToken"]!.GetValue<string>()).IsEqualTo("Z2h1X0ZBS0VfMDAwMQ==");
        await Assert.That(root["accounts"]!["work"]!["githubToken"]!.GetValue<string>())
            .IsEqualTo(Convert.ToBase64String(Encoding.UTF8.GetBytes("ghu_FAKE_0002")));
        GitHubCredentialSnapshot? snapshot = await context.TokenStore.ReadAsync(context.Path, null, ct);
        await Assert.That(snapshot!.ActiveAccount).IsEqualTo("first");
        await Assert.That(snapshot.Accounts["work"].GitHubToken).IsEqualTo("ghu_FAKE_0002");
    }

    [Test]
    public async Task CreateOnlyExistingAccountFailsLeavingFileUnchanged(CancellationToken ct)
    {
        using var context = new StoreContext(Existing);
        byte[] before = await File.ReadAllBytesAsync(context.Path, ct);
        GitHubTokenStoreException? caught = await CaptureAsync(() =>
            context.TokenStore.WriteNewAccountAsync(
                context.Path,
                "first",
                "ghu_FAKE_NEW",
                gheDomain: null,
                onRepairWarning: null,
                ct));
        await Assert.That(caught?.Message)
            .IsEqualTo(DashboardAccountCases.CredentialError("existingAccount", context.Path, account: "first"));
        await Assert.That((await File.ReadAllBytesAsync(context.Path, ct)).SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task EmptyTokenRefusedLeavingFileUnchanged(CancellationToken ct)
    {
        using var context = new StoreContext(Existing);
        byte[] before = await File.ReadAllBytesAsync(context.Path, ct);
        GitHubTokenStoreException? caught = await CaptureAsync(() =>
            context.TokenStore.WriteNewAccountAsync(
                context.Path,
                "work",
                " \t\n ",
                gheDomain: null,
                onRepairWarning: null,
                ct));
        await Assert.That(caught?.Message).IsEqualTo(DashboardAccountCases.CredentialError("emptyToken"));
        await Assert.That((await File.ReadAllBytesAsync(context.Path, ct)).SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task ReservedM365RefusedLeavingFileUnchanged(CancellationToken ct)
    {
        using var context = new StoreContext(Existing);
        byte[] before = await File.ReadAllBytesAsync(context.Path, ct);
        GitHubTokenStoreException? caught = await CaptureAsync(() =>
            context.TokenStore.WriteNewAccountAsync(
                context.Path,
                "m365",
                "ghu_FAKE_NEW",
                gheDomain: null,
                onRepairWarning: null,
                ct));
        await Assert.That(caught?.Message)
            .IsEqualTo(DashboardAccountCases.CredentialError("reservedM365"));
        await Assert.That((await File.ReadAllBytesAsync(context.Path, ct)).SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task GheDomainSetClearedBase64TwoSpaceLfTrailingNewlineOwnerOnly(CancellationToken ct)
    {
        using var context = new StoreContext();
        await context.TokenStore.WriteNewAccountAsync(
            context.Path,
            "work",
            "  ghu_FAKE_0001 \n",
            gheDomain: "company.ghe.com",
            onRepairWarning: null,
            ct);
        string expectedWork =
            "{\n"
            + "  \"version\": 1,\n"
            + "  \"activeAccount\": \"work\",\n"
            + "  \"accounts\": {\n"
            + "    \"work\": {\n"
            + "      \"githubToken\": \"Z2h1X0ZBS0VfMDAwMQ==\",\n"
            + "      \"gheDomain\": \"company.ghe.com\"\n"
            + "    }\n"
            + "  }\n"
            + "}\n";
        await Assert.That(await File.ReadAllTextAsync(context.Path, ct)).IsEqualTo(expectedWork);
        await Assert.That(context.Files.WrittenPaths).Contains(context.Path);
        await Assert.That((await File.ReadAllBytesAsync(context.Path, ct)).Length).IsGreaterThan(0);

        await context.TokenStore.WriteNewAccountAsync(
            context.Path,
            "plain",
            "ghu_FAKE_0002",
            gheDomain: null,
            onRepairWarning: null,
            ct);
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(context.Path, ct))!.AsObject();
        await Assert.That(root["accounts"]!["plain"]!.AsObject().TryGetPropertyValue("gheDomain", out _)).IsFalse();
        await Assert.That(root["accounts"]!["plain"]!["githubToken"]!.GetValue<string>())
            .IsEqualTo(Convert.ToBase64String(Encoding.UTF8.GetBytes("ghu_FAKE_0002")));
        await Assert.That(root["accounts"]!["work"]!["githubToken"]!.GetValue<string>()).IsEqualTo("Z2h1X0ZBS0VfMDAwMQ==");
        await Assert.That((await File.ReadAllTextAsync(context.Path, ct)).EndsWith("}\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That((await File.ReadAllTextAsync(context.Path, ct)).Contains("\r\n", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task RemoveAccountDeletesEntryPreservingSurvivorsAndActive(CancellationToken ct)
    {
        using var context = new StoreContext(
            """
            {
              "version": 1,
              "activeAccount": "a",
              "customRootField": "keep",
              "accounts": {
                "a": { "githubToken": "Z2h1X0ZBS0VfYQ==", "custom": "keep-a" },
                "b": { "githubToken": "Z2h1X0ZBS0VfYg==" },
                "c": { "githubToken": "Z2h1X0ZBS0VfYw==" }
              }
            }
            """);
        await context.TokenStore.RemoveAccountAsync(context.Path, "b", null, ct);
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(context.Path, ct))!.AsObject();
        await Assert.That(root["activeAccount"]!.GetValue<string>()).IsEqualTo("a");
        await Assert.That(root["customRootField"]!.GetValue<string>()).IsEqualTo("keep");
        await Assert.That(root["accounts"]!["b"]).IsNull();
        await Assert.That(root["accounts"]!["a"]!["custom"]!.GetValue<string>()).IsEqualTo("keep-a");
        await Assert.That(root["accounts"]!["c"]!["githubToken"]!.GetValue<string>()).IsEqualTo("Z2h1X0ZBS0VfYw==");
        GitHubCredentialSnapshot? snapshot = await context.TokenStore.ReadAsync(context.Path, null, ct);
        await Assert.That(snapshot!.Accounts.ContainsKey("b")).IsFalse();
        await Assert.That(snapshot.Accounts["a"].GitHubToken).IsEqualTo("ghu_FAKE_a");

        byte[] beforeMissing = await File.ReadAllBytesAsync(context.Path, ct);
        GitHubTokenStoreException? missing = await CaptureAsync(() =>
            context.TokenStore.RemoveAccountAsync(context.Path, "missing", null, ct));
        await Assert.That(missing?.Message)
            .IsEqualTo(DashboardAccountCases.CredentialError("missingAccount", context.Path, account: "missing"));
        await Assert.That((await File.ReadAllBytesAsync(context.Path, ct)).SequenceEqual(beforeMissing)).IsTrue();
    }

    [Test]
    public async Task RemoveActiveSelectsFirstSortedRemaining(CancellationToken ct)
    {
        using var context = new StoreContext(
            """
            {"version":1,"activeAccount":"active","accounts":{"active":{"githubToken":"Z2h1X0ZBS0VfYQ=="},"a":{"githubToken":"Z2h1X0ZBS0VfYg=="},"B":{"githubToken":"Z2h1X0ZBS0VfYw=="},"c":{"githubToken":"Z2h1X0ZBS0VfZA=="}}}
            """);
        await context.TokenStore.RemoveAccountAsync(context.Path, "active", null, ct);
        GitHubCredentialSnapshot? snapshot = await context.TokenStore.ReadAsync(context.Path, null, ct);
        await Assert.That(snapshot!.ActiveAccount).IsEqualTo("B");
    }

    [Test]
    public async Task RemoveLastDeletesCredentialsFileAndMissingActiveLeavesFileUnchanged(CancellationToken ct)
    {
        using var context = new StoreContext(
            """{"version":1,"activeAccount":"only","accounts":{"only":{"githubToken":"Z2h1X0ZBS0VfYQ=="}}}""");
        await context.TokenStore.RemoveAccountAsync(context.Path, "only", null, ct);
        await Assert.That(File.Exists(context.Path)).IsFalse();

        using var ghost = new StoreContext(
            """{"version":1,"activeAccount":"ghost","accounts":{"only":{"githubToken":"Z2h1X0ZBS0VfYQ=="}}}""");
        byte[] before = await File.ReadAllBytesAsync(ghost.Path, ct);
        GitHubTokenStoreException? caught = await CaptureAsync(() =>
            ghost.TokenStore.RemoveAccountAsync(ghost.Path, "only", null, ct));
        await Assert.That(caught?.Message)
            .IsEqualTo(DashboardAccountCases.CredentialError("missingActive", ghost.Path, active: "ghost"));
        await Assert.That((await File.ReadAllBytesAsync(ghost.Path, ct)).SequenceEqual(before)).IsTrue();
    }

    private static async Task<GitHubTokenStoreException?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (GitHubTokenStoreException ex)
        {
            return ex;
        }
    }

    private sealed class StoreContext : IDisposable
    {
        private readonly string _directory;

        public StoreContext(string? initialContent = null)
        {
            _directory = Directory.CreateTempSubdirectory("ghcp-token-store-").FullName;
            Path = GitHubTokenStore.CredentialsPath(_directory);
            Files = new RecordingStore();
            TokenStore = new GitHubTokenStore(Files, new UnixCredentialProtector());
            if (initialContent is not null)
            {
                File.WriteAllText(Path, initialContent);
            }
        }

        public string Path { get; }

        public RecordingStore Files { get; }

        public GitHubTokenStore TokenStore { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    private sealed class RecordingStore : IOwnerOnlyFileStore
    {
        private readonly AccountRegistryTestStore _inner = new();

        public List<string> WrittenPaths { get; } = [];

        public void EnsureDirectory(string directoryPath) => _inner.EnsureDirectory(directoryPath);

        public Task<byte[]?> ReadAllBytesAsync(
            string filePath,
            Action<string>? onRepairWarning,
            CancellationToken cancellationToken) =>
            _inner.ReadAllBytesAsync(filePath, onRepairWarning, cancellationToken);

        public Task WriteAtomicallyAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            WrittenPaths.Add(filePath);
            return _inner.WriteAtomicallyAsync(filePath, writeContent, cancellationToken);
        }

        public Task<bool> TryWriteAtomicallyIfAbsentAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken) =>
            _inner.TryWriteAtomicallyIfAbsentAsync(filePath, writeContent, cancellationToken);

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken) =>
            _inner.DeleteIfExistsAsync(filePath, cancellationToken);
    }
}
