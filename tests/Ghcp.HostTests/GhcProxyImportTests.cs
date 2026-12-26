using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Ghcp.Features.GhcProxyImport;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class GhcProxyImportTests
{
    [Test, Timeout(10_000)]
    public async Task ImportDecodesReprotectsPreservesUnknownFieldsAndKeepsSourceHashesUnchanged(CancellationToken ct)
    {
        string root = HostFixture.NewTempDirectory("ghcp-import-test");
        string sourceDir = Path.Combine(root, "ghc-proxy");
        string destDir = Path.Combine(root, "ghcp");
        Directory.CreateDirectory(sourceDir);

        try
        {
            string credJson = """
            {
              "version": 1,
              "activeAccount": "work",
              "extraRoot": 42,
              "accounts": {
                "work": {
                  "githubToken": "Z2h1X0ZBS0VfaW1wb3J0XzAwMDE=",
                  "gheDomain": "corp.ghe.com",
                  "extraAccount": "preserved"
                }
              }
            }
            """;
            string configJson = """{"port":4141,"customFlag":true}""";
            string srcCred = Path.Combine(sourceDir, "credentials.json");
            string srcConfig = Path.Combine(sourceDir, "config.json");
            await File.WriteAllTextAsync(srcCred, credJson, ct);
            await File.WriteAllTextAsync(srcConfig, configJson, ct);

            byte[] credHashBefore = SHA256.HashData(await File.ReadAllBytesAsync(srcCred, ct));
            byte[] configHashBefore = SHA256.HashData(await File.ReadAllBytesAsync(srcConfig, ct));

            var env = new TestHostEnvironment(root, new() { ["GHCP_HOME"] = destDir });
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            int exit = await GhcProxyImportCommand.RunAsync(sourceDir, env, TimeProvider.System, outWriter, errWriter, ct);
            await Assert.That(exit).IsEqualTo(0);

            await Assert.That(SHA256.HashData(await File.ReadAllBytesAsync(srcCred, ct)).AsSpan().SequenceEqual(credHashBefore)).IsTrue();
            await Assert.That(SHA256.HashData(await File.ReadAllBytesAsync(srcConfig, ct)).AsSpan().SequenceEqual(configHashBefore)).IsTrue();

            byte[] copiedConfig = await File.ReadAllBytesAsync(Path.Combine(destDir, "config.json"), ct);
            await Assert.That(copiedConfig.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(configJson))).IsTrue();

            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, env, TimeProvider.System);
            services.AddSingleton<GitHubTokenStore>();
            await using ServiceProvider sp = services.BuildServiceProvider();
            GitHubTokenStore store = sp.GetRequiredService<GitHubTokenStore>();

            string destCred = Path.Combine(destDir, "credentials.json");
            GitHubCredentialSnapshot? snapshot = await store.ReadAsync(destCred, null, CancellationToken.None);
            await Assert.That(snapshot!.ActiveAccount).IsEqualTo("work");
            await Assert.That(snapshot.Accounts["work"].GitHubToken).IsEqualTo("ghu_FAKE_import_0001");
            await Assert.That(snapshot.Accounts["work"].GheDomain).IsEqualTo("corp.ghe.com");

            JsonObject rawDest = JsonNode.Parse(await File.ReadAllTextAsync(destCred, ct))!.AsObject();
            await Assert.That(rawDest["extraRoot"]!.GetValue<int>()).IsEqualTo(42);
            await Assert.That(rawDest["accounts"]!["work"]!["extraAccount"]!.GetValue<string>()).IsEqualTo("preserved");

            string storedTokenValue = rawDest["accounts"]!["work"]!["githubToken"]!.GetValue<string>();
            ICredentialProtector protector = sp.GetRequiredService<ICredentialProtector>();
            if (string.Equals(protector.GetType().Name, "WindowsCredentialProtector", StringComparison.Ordinal))
            {
                await Assert.That(storedTokenValue.StartsWith("dpapi:v1:", StringComparison.Ordinal)).IsTrue();
                string canonical = protector.Unprotect(storedTokenValue, "work", destCred);
                string decoded = GitHubTokenCodec.DecodeCanonical(canonical, "work", destCred);
                await Assert.That(decoded).IsEqualTo("ghu_FAKE_import_0001");
            }
            else
            {
                await Assert.That(storedTokenValue).IsEqualTo("Z2h1X0ZBS0VfaW1wb3J0XzAwMDE=");
            }
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ImportRefusesInvalidBase64LegacyConfigBackupAndExistingDestWithoutCreatingDestDir(CancellationToken ct)
    {
        string root = HostFixture.NewTempDirectory("ghcp-import-test");
        try
        {
            string invalidBase64Source = Path.Combine(root, "src-invalid-base64");
            string invalidBase64Dest = Path.Combine(root, "dst-invalid-base64");
            Directory.CreateDirectory(invalidBase64Source);
            await File.WriteAllTextAsync(Path.Combine(invalidBase64Source, "credentials.json"),
                """{"version":1,"activeAccount":"broken","accounts":{"broken":{"githubToken":"***bad***"}}}""", ct);

            (int invalidBase64Exit, string invalidBase64Error) = await RunImportAsync(invalidBase64Source, invalidBase64Dest);
            await Assert.That(invalidBase64Exit).IsEqualTo(1);
            await Assert.That(invalidBase64Error.Contains("broken", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Directory.Exists(invalidBase64Dest)).IsFalse();

            string legacyConfigSource = Path.Combine(root, "src-legacy-config");
            string legacyConfigDest = Path.Combine(root, "dst-legacy-config");
            Directory.CreateDirectory(legacyConfigSource);
            await File.WriteAllTextAsync(Path.Combine(legacyConfigSource, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(legacyConfigSource, "config.json"), """{"githubToken":"ghu_legacy"}""", ct);

            (int legacyConfigExit, string legacyConfigError) = await RunImportAsync(legacyConfigSource, legacyConfigDest);
            await Assert.That(legacyConfigExit).IsEqualTo(1);
            await Assert.That(legacyConfigError.Contains("run ghc-proxy once to finish its migration", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Directory.Exists(legacyConfigDest)).IsFalse();

            string backupSource = Path.Combine(root, "src-backup");
            string backupDest = Path.Combine(root, "dst-backup");
            Directory.CreateDirectory(backupSource);
            await File.WriteAllTextAsync(Path.Combine(backupSource, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(backupSource, "config.json.github-token-migration.bak"), "{}", ct);

            (int backupExit, string backupError) = await RunImportAsync(backupSource, backupDest);
            await Assert.That(backupExit).IsEqualTo(1);
            await Assert.That(backupError.Contains("run ghc-proxy once to finish its migration", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Directory.Exists(backupDest)).IsFalse();

            string existingConfigSource = Path.Combine(root, "src-existing-config");
            string existingConfigDest = Path.Combine(root, "dst-existing-config");
            Directory.CreateDirectory(existingConfigSource);
            Directory.CreateDirectory(existingConfigDest);
            await File.WriteAllTextAsync(Path.Combine(existingConfigSource, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(existingConfigDest, "config.json"), """{"keep":"existing"}""", ct);

            (int existingConfigExit, _) = await RunImportAsync(existingConfigSource, existingConfigDest);
            await Assert.That(existingConfigExit).IsEqualTo(1);
            await Assert.That(File.Exists(Path.Combine(existingConfigDest, "credentials.json"))).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(existingConfigDest, "config.json"), ct)).IsEqualTo("""{"keep":"existing"}""");

            string existingCredentialsSource = Path.Combine(root, "src-existing-credentials");
            string existingCredentialsDest = Path.Combine(root, "dst-existing-credentials");
            Directory.CreateDirectory(existingCredentialsSource);
            Directory.CreateDirectory(existingCredentialsDest);
            await File.WriteAllTextAsync(Path.Combine(existingCredentialsSource, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(existingCredentialsSource, "config.json"), """{"port":4141}""", ct);
            const string existingCredentials = """{"keep":"existing-credentials"}""";
            await File.WriteAllTextAsync(Path.Combine(existingCredentialsDest, "credentials.json"), existingCredentials, ct);

            (int existingCredentialsExit, _) = await RunImportAsync(existingCredentialsSource, existingCredentialsDest);
            await Assert.That(existingCredentialsExit).IsEqualTo(1);
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(existingCredentialsDest, "credentials.json"), ct)).IsEqualTo(existingCredentials);
            await Assert.That(File.Exists(Path.Combine(existingCredentialsDest, "config.json"))).IsFalse();

            string missingSource = Path.Combine(root, "src-missing");
            string missingDest = Path.Combine(root, "dst-missing");
            Directory.CreateDirectory(missingSource);
            (int missingExit, _) = await RunImportAsync(missingSource, missingDest);
            await Assert.That(missingExit).IsEqualTo(1);
            await Assert.That(Directory.Exists(missingDest)).IsFalse();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ALoneSurrogatePropertyNameInSourceConfigUsesTheRawTextFallback(CancellationToken ct)
    {
        string root = HostFixture.NewTempDirectory("ghcp-import-surrogate");
        try
        {
            string plainSource = Path.Combine(root, "src-surrogate-key");
            string plainDest = Path.Combine(root, "dst-surrogate-key");
            Directory.CreateDirectory(plainSource);
            await File.WriteAllTextAsync(Path.Combine(plainSource, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            const string plainConfig = """{"\uD800\uD800\uD800":1,"port":4141}""";
            await File.WriteAllTextAsync(Path.Combine(plainSource, "config.json"), plainConfig, ct);

            (int plainExit, string plainError) = await RunImportAsync(plainSource, plainDest);
            await Assert.That(plainExit).IsEqualTo(0);
            await Assert.That(plainError).IsEqualTo(string.Empty);
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(plainDest, "config.json"), ct)).IsEqualTo(plainConfig);

            string legacySource = Path.Combine(root, "src-surrogate-legacy");
            string legacyDest = Path.Combine(root, "dst-surrogate-legacy");
            Directory.CreateDirectory(legacySource);
            await File.WriteAllTextAsync(Path.Combine(legacySource, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(legacySource, "config.json"),
                """{"\uD800\uD800\uD800":1,"githubToken":"ghu_legacy"}""", ct);

            (int legacyExit, string legacyError) = await RunImportAsync(legacySource, legacyDest);
            await Assert.That(legacyExit).IsEqualTo(1);
            await Assert.That(legacyError.Contains("still contains a legacy githubToken", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Directory.Exists(legacyDest)).IsFalse();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ImportRemovesFirstWrittenFileWhenSecondWriteFails(CancellationToken ct)
    {
        string root = HostFixture.NewTempDirectory("ghcp-import-test");
        string sourceDir = Path.Combine(root, "src");
        string destDir = Path.Combine(root, "dst");
        Directory.CreateDirectory(sourceDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "config.json"), """{"port":4141}""", ct);

            var failingSecondWrite = new FailOnSecondWriteFileStore();
            var store = new GitHubTokenStore(failingSecondWrite, new Ghcp.Platform.Unix.UnixCredentialProtector());
            var importer = new GhcProxyImporter(store, failingSecondWrite);

            await Assert.That(() => importer.ImportAsync(sourceDir, destDir, CancellationToken.None))
                .Throws<GhcProxyImportException>();

            await Assert.That(File.Exists(Path.Combine(destDir, "credentials.json"))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(destDir, "config.json"))).IsFalse();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ImportRemovesFirstWrittenFileWhenSecondWriteIsCanceled(CancellationToken ct)
    {
        string root = HostFixture.NewTempDirectory("ghcp-import-test");
        string sourceDir = Path.Combine(root, "src");
        string destDir = Path.Combine(root, "dst");
        Directory.CreateDirectory(sourceDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "config.json"), """{"port":4141}""", ct);

            var cancelingSecondWrite = new CancelOnSecondWriteFileStore();
            var store = new GitHubTokenStore(cancelingSecondWrite, new Ghcp.Platform.Unix.UnixCredentialProtector());
            var importer = new GhcProxyImporter(store, cancelingSecondWrite);

            await Assert.That(() => importer.ImportAsync(sourceDir, destDir, CancellationToken.None))
                .Throws<OperationCanceledException>();

            await Assert.That(File.Exists(Path.Combine(destDir, "credentials.json"))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(destDir, "config.json"))).IsFalse();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    private static async Task<(int ExitCode, string Stderr)> RunImportAsync(string src, string dst)
    {
        var env = new TestHostEnvironment(dst, new() { ["GHCP_HOME"] = dst });
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        int exit = await GhcProxyImportCommand.RunAsync(src, env, TimeProvider.System, outWriter, errWriter);
        return (exit, errWriter.ToString());
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class FailOnSecondWriteFileStore : IOwnerOnlyFileStore
    {
        private int _writes;

        public void EnsureDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

        public async Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken) =>
            File.Exists(filePath) ? await File.ReadAllBytesAsync(filePath, cancellationToken) : null;

        public async Task<bool> TryWriteAtomicallyIfAbsentAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            if (File.Exists(filePath))
            {
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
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

        public async Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken)
        {
            if (++_writes == 2)
            {
                throw new IOException("simulated failure on config write");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            await using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            await writeContent(stream, cancellationToken);
        }
    }

    private sealed class CancelOnSecondWriteFileStore : IOwnerOnlyFileStore
    {
        private int _writes;

        public void EnsureDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

        public async Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken) =>
            File.Exists(filePath) ? await File.ReadAllBytesAsync(filePath, cancellationToken) : null;

        public Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken)
        {
            if (++_writes == 2)
            {
                return Task.FromException(new OperationCanceledException("simulated cancellation on config write"));
            }

            return WriteAsync(filePath, writeContent, cancellationToken);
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

            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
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

        private static async Task WriteAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            await using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            await writeContent(stream, cancellationToken);
        }
    }
}
