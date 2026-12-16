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
        string root = NewTempDirectory();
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

            // Source hashes unchanged
            await Assert.That(SHA256.HashData(await File.ReadAllBytesAsync(srcCred, ct)).AsSpan().SequenceEqual(credHashBefore)).IsTrue();
            await Assert.That(SHA256.HashData(await File.ReadAllBytesAsync(srcConfig, ct)).AsSpan().SequenceEqual(configHashBefore)).IsTrue();

            // config.json copied byte-identical
            byte[] copiedConfig = await File.ReadAllBytesAsync(Path.Combine(destDir, "config.json"), ct);
            await Assert.That(copiedConfig.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(configJson))).IsTrue();

            // Reading back yields decoded token, gheDomain, and unknown fields preserved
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
        string root = NewTempDirectory();
        try
        {
            // 1. Invalid Base64 -> exit 1, names account, dest dir not created
            string src1 = Path.Combine(root, "src1");
            string dst1 = Path.Combine(root, "dst1");
            Directory.CreateDirectory(src1);
            await File.WriteAllTextAsync(Path.Combine(src1, "credentials.json"),
                """{"version":1,"activeAccount":"broken","accounts":{"broken":{"githubToken":"***bad***"}}}""", ct);

            (int exit1, string err1) = await RunImportAsync(src1, dst1);
            await Assert.That(exit1).IsEqualTo(1);
            await Assert.That(err1.Contains("broken", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Directory.Exists(dst1)).IsFalse();

            // 2. Legacy config.json containing githubToken -> exit 1, dest dir not created
            string src2 = Path.Combine(root, "src2");
            string dst2 = Path.Combine(root, "dst2");
            Directory.CreateDirectory(src2);
            await File.WriteAllTextAsync(Path.Combine(src2, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(src2, "config.json"), """{"githubToken":"ghu_legacy"}""", ct);

            (int exit2, string err2) = await RunImportAsync(src2, dst2);
            await Assert.That(exit2).IsEqualTo(1);
            await Assert.That(err2.Contains("run ghc-proxy once to finish its migration", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Directory.Exists(dst2)).IsFalse();

            // 3. Legacy migration backup file present -> exit 1, dest dir not created
            string src3 = Path.Combine(root, "src3");
            string dst3 = Path.Combine(root, "dst3");
            Directory.CreateDirectory(src3);
            await File.WriteAllTextAsync(Path.Combine(src3, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(src3, GhcProxyImporter.LegacyMigrationBackupFileName), "{}", ct);

            (int exit3, string err3) = await RunImportAsync(src3, dst3);
            await Assert.That(exit3).IsEqualTo(1);
            await Assert.That(err3.Contains("run ghc-proxy once to finish its migration", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Directory.Exists(dst3)).IsFalse();

            // 4. Existing dest credentials.json or config.json refused
            string src4 = Path.Combine(root, "src4");
            string dst4 = Path.Combine(root, "dst4");
            Directory.CreateDirectory(src4);
            Directory.CreateDirectory(dst4);
            await File.WriteAllTextAsync(Path.Combine(src4, "credentials.json"),
                """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""", ct);
            await File.WriteAllTextAsync(Path.Combine(dst4, "config.json"), """{"keep":"existing"}""", ct);

            (int exit4, _) = await RunImportAsync(src4, dst4);
            await Assert.That(exit4).IsEqualTo(1);
            await Assert.That(File.Exists(Path.Combine(dst4, "credentials.json"))).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(dst4, "config.json"), ct)).IsEqualTo("""{"keep":"existing"}""");

            // 5. Missing source credentials.json -> exit 1, dest dir not created
            string src5 = Path.Combine(root, "src5");
            string dst5 = Path.Combine(root, "dst5");
            Directory.CreateDirectory(src5);
            (int exit5, _) = await RunImportAsync(src5, dst5);
            await Assert.That(exit5).IsEqualTo(1);
            await Assert.That(Directory.Exists(dst5)).IsFalse();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ImportRemovesFirstWrittenFileWhenSecondWriteFails(CancellationToken ct)
    {
        string root = NewTempDirectory();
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

    private static async Task<(int ExitCode, string Stderr)> RunImportAsync(string src, string dst)
    {
        var env = new TestHostEnvironment(dst, new() { ["GHCP_HOME"] = dst });
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        int exit = await GhcProxyImportCommand.RunAsync(src, env, TimeProvider.System, outWriter, errWriter);
        return (exit, errWriter.ToString());
    }

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ghcp-import-test-{Guid.NewGuid():N}");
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

    private sealed class FailOnSecondWriteFileStore : IOwnerOnlyFileStore
    {
        private int _writes;

        public void EnsureDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

        public async Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken) =>
            File.Exists(filePath) ? await File.ReadAllBytesAsync(filePath, cancellationToken) : null;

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
}
