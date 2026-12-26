using System.Text;
using System.Text.Json.Nodes;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Ghcp.Platform.Unix;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.CodecTests;

public sealed class GitHubTokenStoreTests
{
    [Test]
    public async Task MissingFileReturnsNull()
    {
        string dir = NewTempDirectory();
        try
        {
            var store = new GitHubTokenStore(new TestFileStore(), new UnixCredentialProtector());
            GitHubCredentialSnapshot? snapshot = await store.ReadAsync(
                GitHubTokenStore.CredentialsPath(dir),
                onRepairWarning: null,
                CancellationToken.None);
            await Assert.That(snapshot).IsNull();
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Test]
    [Arguments("{not json", "is not valid JSON. The file was left unchanged.")]
    [Arguments("""{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="},"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMg=="}}}""", "is not valid JSON. The file was left unchanged.")]
    [Arguments("""{"version":2,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", "has unsupported version 2. The file was left unchanged.")]
    [Arguments("""{"version":1,"activeAccount":"","accounts":{}}""", "has an invalid schema. The file was left unchanged.")]
    [Arguments("""{"version":1,"activeAccount":"missing","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", "selects missing account \"missing\". The file was left unchanged.")]
    [Arguments("""{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"not-base64!"}}}""", "contains invalid Base64 for account \"default\". The file was left unchanged.")]
    [Arguments("""{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ==","\uD800":1}}}""", "carries text that is not valid UTF-16. The file was left unchanged.")]
    public async Task CorruptStoreGivesExactMessageAndLeavesFileByteIdentical(string rawContent, string expectedSnippet)
    {
        string dir = NewTempDirectory();
        try
        {
            string path = GitHubTokenStore.CredentialsPath(dir);
            byte[] initial = Encoding.UTF8.GetBytes(rawContent);
            await File.WriteAllBytesAsync(path, initial);

            var store = new GitHubTokenStore(new TestFileStore(), new UnixCredentialProtector());
            GitHubTokenStoreException? caught = null;
            try
            {
                await store.ReadAsync(path, onRepairWarning: null, CancellationToken.None);
            }
            catch (GitHubTokenStoreException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message.Contains(path, StringComparison.Ordinal)).IsTrue();
            await Assert.That(caught.Message.Contains(expectedSnippet, StringComparison.Ordinal)).IsTrue();
            byte[] after = await File.ReadAllBytesAsync(path);
            await Assert.That(after.AsSpan().SequenceEqual(initial)).IsTrue();
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Test]
    public async Task FreshWriteMatchesFixtureByteForByte()
    {
        string dir = NewTempDirectory();
        try
        {
            string path = GitHubTokenStore.CredentialsPath(dir);
            var store = new GitHubTokenStore(new TestFileStore(), new UnixCredentialProtector());
            await store.SaveAccountAsync(path, accountName: null, "ghu_FAKE_0001", gheDomain: null, onRepairWarning: null, CancellationToken.None);

            string fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "GitHubTokenStore", "fresh-default.json");
            byte[] expected = NormalizeLf(await File.ReadAllBytesAsync(fixturePath));
            byte[] actual = await File.ReadAllBytesAsync(path);
            await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Test]
    public async Task UnknownRootAndAccountFieldsSurviveSaveAndActiveAccountIsPreserved()
    {
        string dir = NewTempDirectory();
        try
        {
            string path = GitHubTokenStore.CredentialsPath(dir);
            string initial = """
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
            """;
            await File.WriteAllTextAsync(path, initial);

            var store = new GitHubTokenStore(new TestFileStore(), new UnixCredentialProtector());
            await store.SaveAccountAsync(path, "first", "ghu_FAKE_0002", gheDomain: null, onRepairWarning: null, CancellationToken.None);
            await store.SaveAccountAsync(path, "second", "ghu_FAKE_0003", gheDomain: null, onRepairWarning: null, CancellationToken.None);

            JsonObject parsed = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            await Assert.That(parsed["activeAccount"]!.GetValue<string>()).IsEqualTo("first");
            await Assert.That(parsed["customRootField"]!["keep"]!.GetValue<bool>()).IsTrue();
            await Assert.That(parsed["accounts"]!["first"]!["customAccountField"]!.GetValue<string>()).IsEqualTo("keep-me");

            GitHubCredentialSnapshot? snapshot = await store.ReadAsync(path, onRepairWarning: null, CancellationToken.None);
            await Assert.That(snapshot!.ActiveAccount).IsEqualTo("first");
            await Assert.That(snapshot.Accounts["first"].GitHubToken).IsEqualTo("ghu_FAKE_0002");
            await Assert.That(snapshot.Accounts["second"].GitHubToken).IsEqualTo("ghu_FAKE_0003");
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Test]
    public async Task WriterFailureMidWriteLeavesTargetIntactWithNoTempFiles()
    {
        string dir = NewTempDirectory();
        try
        {
            string path = GitHubTokenStore.CredentialsPath(dir);
            byte[] initial = Encoding.UTF8.GetBytes("{\"keep\":1}\n");
            await File.WriteAllBytesAsync(path, initial);

            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, environment: null, TimeProvider.System);
            await using ServiceProvider sp = services.BuildServiceProvider();
            IOwnerOnlyFileStore fileStore = sp.GetRequiredService<IOwnerOnlyFileStore>();

            string? observedStreamPath = null;
            IOException? caught = null;
            try
            {
                await fileStore.WriteAtomicallyAsync(
                    path,
                    async (stream, ct) =>
                    {
                        observedStreamPath = ((FileStream)stream).Name;
                        await stream.WriteAsync("partial"u8.ToArray(), ct);
                        await stream.FlushAsync(ct);
                        throw new IOException("simulated disk full");
                    },
                    CancellationToken.None);
            }
            catch (IOException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(observedStreamPath).IsNotNull();
            await Assert.That(Path.GetFullPath(observedStreamPath!)).IsNotEqualTo(Path.GetFullPath(path));
            byte[] after = await File.ReadAllBytesAsync(path);
            await Assert.That(after.AsSpan().SequenceEqual(initial)).IsTrue();
            string[] files = Directory.GetFiles(dir);
            await Assert.That(files.Length).IsEqualTo(1);
            await Assert.That(Path.GetFileName(files[0])).IsEqualTo("credentials.json");
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Test]
    public async Task SixteenConcurrentSavesPreserveAllSixteenAccounts()
    {
        string dir = NewTempDirectory();
        try
        {
            string path = GitHubTokenStore.CredentialsPath(dir);
            var store = new GitHubTokenStore(new TestFileStore(), new UnixCredentialProtector());

            Task[] tasks = Enumerable.Range(1, 16)
                .Select(i => store.SaveAccountAsync(
                    path,
                    $"acct-{i:D2}",
                    $"ghu_FAKE_{i:D4}",
                    gheDomain: null,
                    onRepairWarning: null,
                    CancellationToken.None))
                .ToArray();

            await Task.WhenAll(tasks);

            GitHubCredentialSnapshot? snapshot = await store.ReadAsync(path, onRepairWarning: null, CancellationToken.None);
            await Assert.That(snapshot).IsNotNull();
            await Assert.That(snapshot!.Accounts.Count).IsEqualTo(16);

            for (int i = 1; i <= 16; i++)
            {
                string name = $"acct-{i:D2}";
                await Assert.That(snapshot.Accounts.ContainsKey(name)).IsTrue();
                await Assert.That(snapshot.Accounts[name].GitHubToken).IsEqualTo($"ghu_FAKE_{i:D4}");
            }
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    private static byte[] NormalizeLf(byte[] bytes)
    {
        string text = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(text);
    }

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ghcp-store-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class TestFileStore : IOwnerOnlyFileStore
    {
        public void EnsureDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

        public async Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken) =>
            File.Exists(filePath) ? await File.ReadAllBytesAsync(filePath, cancellationToken) : null;

        public async Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string temp = $"{filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await writeContent(stream, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }

                File.Move(temp, filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }

        public async Task<bool> TryWriteAtomicallyIfAbsentAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            if (File.Exists(filePath))
            {
                return false;
            }

            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await writeContent(stream, cancellationToken);
            return true;
        }

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }

            return Task.CompletedTask;
        }
    }
}
