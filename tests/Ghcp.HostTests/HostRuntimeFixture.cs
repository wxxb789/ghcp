using Ghcp.Features.AccountRouting;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.HostTests;

internal static class HostRuntimeFixture
{
    public static AccountRuntimeAccessor Accessor(
        IUpstreamBearerSource? bearer = null,
        ModelCatalogCache? catalog = null,
        UpstreamDispatcher? dispatcher = null)
    {
        var table = new AccountRuntimeTable();
        table.ConfigureLegacy(new AccountRuntime
        {
            Name = "test",
            TargetKind = AccountTargetKind.Github,
            GitHubToken = "ghu_test",
            GitHubApiBaseUrl = new Uri("https://github.api.test/"),
            Bearer = bearer ?? null!,
            Catalog = catalog ?? null!,
            Queue = null!,
            Dispatcher = dispatcher ?? null!,
        });
        return new AccountRuntimeAccessor(table);
    }
}
