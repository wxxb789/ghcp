namespace Ghcp.Platform.Windows;

internal static class WinRtIds
{
    internal const string AuthenticationClass = "Windows.Security.Authentication.Web.Core.WebAuthenticationCoreManager";
    internal const string RequestClass = "Windows.Security.Authentication.Web.Core.WebTokenRequest";

    internal static readonly Guid Statics = new("6aca7c92-a581-4479-9c10-752eff44fd34");
    internal static readonly Guid Statics4 = new("54e633fe-96e0-41e8-9832-1298897c2aaf");
    internal static readonly Guid RequestFactory = new("6cf2141c-0ff0-4c67-b84f-99ddbe4a72c9");
    internal static readonly Guid AsyncInfo = new("00000036-0000-0000-c000-000000000046");
    internal static readonly Guid ProviderCompleted = new("9477622b-1340-5574-81fc-5013581f57c9");
    internal static readonly Guid AccountsCompleted = new("5de9ba5e-0ade-5344-9fe4-987f1d387ef7");
    internal static readonly Guid TokenCompleted = new("deb54b22-70f2-55ab-97c0-6cbdc5ddb6f0");
    internal static readonly Guid TokenOperation = new("0a815852-7c44-5674-b3d2-fa2e4c1e46c9");
    internal static readonly Guid WebAccount2 = new("7b56d6f8-990b-4eb5-94a7-5621f3a8b824");

    // Windows SDK 10.0.26100, WebAuthenticationCoreManagerInterop.h: IInspectable-derived.
    internal static readonly Guid Interop = new("f4b8e804-811e-4436-b69c-44cb67b72084");
    internal static readonly int RequestForWindow = 6;
    internal static readonly int RequestWithAccountForWindow = 7;

    internal const int FindProvider = 12;
    internal const int FindAccounts = 7;
    internal const int SilentWithAccount = 7;
    internal const int CreateRequest = 6;
    internal const int RequestProperties = 10;
    internal const int AccountProperties = 7;
    internal const int Accounts = 6;
    internal const int AccountsStatus = 7;
    internal const int AccountsError = 8;
    internal const int TokenResponses = 6;
    internal const int TokenStatus = 7;
    internal const int TokenError = 8;
    internal const int TokenValue = 6;
    internal const int TokenProperties = 9;
    internal const int ProviderErrorCode = 6;
    internal const int VectorGetAt = 6;
    internal const int VectorSize = 7;
    internal const int MapLookup = 6;
    internal const int MapInsert = 10;
    internal const int AsyncError = 8;
    internal const int AsyncCancel = 9;
    internal const int AsyncClose = 10;
    internal const int PutCompleted = 6;
    internal const int GetResults = 8;
}
