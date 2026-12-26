using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.CodecTests.Platform;

public sealed class OwnerOnlyCreateIfAbsentTests
{
    [Test, Timeout(10_000)]
    public async Task CreatesAbsentFileWithOwnerOnlyProtectionAndReturnsTrue(CancellationToken ct)
    {
        string directory = Directory.CreateTempSubdirectory("ghcp-absent-").FullName;
        try
        {
            IOwnerOnlyFileStore store = CreateStore(directory);
            string path = Path.Combine(directory, "created.json");
            byte[] content = "first-owner-only"u8.ToArray();

            bool created = await store.TryWriteAtomicallyIfAbsentAsync(
                path,
                async (stream, token) => await stream.WriteAsync(content, token),
                ct);

            await Assert.That(created).IsTrue();
            await Assert.That((await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(content)).IsTrue();
            if (OperatingSystem.IsWindows())
            {
                await Assert.That(IsOwnerOnlyWindows(path)).IsTrue();
            }
            else
            {
                await Assert.That(File.GetUnixFileMode(path))
                    .IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ExistingFileIsLeftByteIdenticalAndReturnsFalse(CancellationToken ct)
    {
        string directory = Directory.CreateTempSubdirectory("ghcp-absent-").FullName;
        try
        {
            IOwnerOnlyFileStore store = CreateStore(directory);
            string path = Path.Combine(directory, "existing.json");
            byte[] original = "keep-me"u8.ToArray();
            await store.WriteAtomicallyAsync(
                path,
                async (stream, token) => await stream.WriteAsync(original, token),
                ct);

            bool created = await store.TryWriteAtomicallyIfAbsentAsync(
                path,
                async (stream, token) => await stream.WriteAsync("replacement"u8.ToArray(), token),
                ct);

            await Assert.That(created).IsFalse();
            await Assert.That((await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(original)).IsTrue();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task TwoConcurrentCreatesYieldExactlyOneWinner(CancellationToken ct)
    {
        string directory = Directory.CreateTempSubdirectory("ghcp-absent-").FullName;
        try
        {
            IOwnerOnlyFileStore store = CreateStore(directory);
            string path = Path.Combine(directory, "race.json");
            byte[] first = "first-winner"u8.ToArray();
            byte[] second = "second-winner"u8.ToArray();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            Task<bool> firstTask = Task.Run(async () =>
            {
                await gate.Task;
                return await store.TryWriteAtomicallyIfAbsentAsync(
                    path,
                    async (stream, token) => await stream.WriteAsync(first, token),
                    ct);
            }, ct);
            Task<bool> secondTask = Task.Run(async () =>
            {
                await gate.Task;
                return await store.TryWriteAtomicallyIfAbsentAsync(
                    path,
                    async (stream, token) => await stream.WriteAsync(second, token),
                    ct);
            }, ct);

            gate.SetResult();
            bool[] results = await Task.WhenAll(firstTask, secondTask);

            await Assert.That(results.Count(static result => result)).IsEqualTo(1);
            byte[] winner = results[0] ? first : second;
            await Assert.That((await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(winner)).IsTrue();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static IOwnerOnlyFileStore CreateStore(string home)
    {
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(
            services,
            new FakePlatformEnvironment(home: home),
            TimeProvider.System);
        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOwnerOnlyFileStore>();
    }

    [SupportedOSPlatform("windows")]
    private static bool IsOwnerOnlyWindows(string path)
    {
        FileSecurity security = new FileInfo(path).GetAccessControl();
        if (!security.AreAccessRulesProtected)
        {
            return false;
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier currentUser = identity.User!;
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null);
        bool hasUser = false;
        bool hasSystem = false;
        foreach (AuthorizationRule raw in security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            typeof(SecurityIdentifier)))
        {
            if (raw is not FileSystemAccessRule rule || rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if (rule.IdentityReference.Equals(currentUser))
            {
                hasUser = true;
            }
            else if (rule.IdentityReference.Equals(systemSid))
            {
                hasSystem = true;
            }
            else
            {
                return false;
            }
        }

        return hasUser && hasSystem;
    }
}
