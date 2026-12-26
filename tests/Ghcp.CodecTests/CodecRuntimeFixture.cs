using Ghcp.Features.AccountRouting;
using Ghcp.Features.ModelCatalog;

namespace Ghcp.CodecTests;

internal static class CodecRuntimeFixture
{
    public static AccountRuntimeAccessor Accessor(ModelCatalog catalog)
    {
        var table = new AccountRuntimeTable();
        table.ConfigureLegacy(new AccountRuntime
        {
            Name = "test",
            TargetKind = AccountTargetKind.Github,
            GitHubToken = "ghu_test",
            GitHubApiBaseUrl = new Uri("https://github.api.test/"),
            Bearer = null!,
            Catalog = catalog,
            Queue = null!,
            Dispatcher = null!,
        });
        return new AccountRuntimeAccessor(table);
    }
}
