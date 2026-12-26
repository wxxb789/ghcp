using System.Text;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

/// <summary>Writes product-owned store files through the product's owner-only store, as the product itself does.</summary>
public static class HostStoreFixture
{
    public static async Task WriteStoredCredentialAsync(string home, string token)
        => await WriteStoredCredentialAsync(home, accountName: null, token, gheDomain: null);

    public static async Task WriteStoredCredentialAsync(
        string home,
        string? accountName,
        string token,
        string? gheDomain)
    {
        await using ServiceProvider provider = BuildProvider(home);
        var store = new GitHubTokenStore(
            provider.GetRequiredService<IOwnerOnlyFileStore>(),
            provider.GetRequiredService<ICredentialProtector>());
        await store.SaveAccountAsync(
            GitHubTokenStore.CredentialsPath(home),
            accountName,
            token,
            gheDomain,
            onRepairWarning: null,
            CancellationToken.None);
    }

    public static async Task WriteOwnerOnlyConfigAsync(string home, string json)
    {
        await using ServiceProvider provider = BuildProvider(home);
        IOwnerOnlyFileStore store = provider.GetRequiredService<IOwnerOnlyFileStore>();
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        await store.WriteAtomicallyAsync(
            Path.Combine(home, "config.json"),
            async (stream, token) => await stream.WriteAsync(bytes, token),
            CancellationToken.None);
    }

    private static ServiceProvider BuildProvider(string home)
    {
        var environment = new TestHostEnvironment(home, new() { ["GHCP_HOME"] = home });
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);
        return services.BuildServiceProvider();
    }
}
