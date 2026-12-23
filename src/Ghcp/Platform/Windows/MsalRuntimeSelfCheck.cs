namespace Ghcp.Platform.Windows;

internal static class MsalRuntimeSelfCheck
{
    internal static readonly string[] ExportNames =
    [
        "MSALRUNTIME_Startup",
        "MSALRUNTIME_Shutdown",
        "MSALRUNTIME_SetIsPiiEnabled",
        "MSALRUNTIME_CreateAuthParameters",
        "MSALRUNTIME_SetRequestedScopes",
        "MSALRUNTIME_SetRedirectUri",
        "MSALRUNTIME_SetAdditionalParameter",
        "MSALRUNTIME_ReleaseAuthParameters",
        "MSALRUNTIME_DiscoverAccountsAsync",
        "MSALRUNTIME_GetDiscoverAccountsAt",
        "MSALRUNTIME_GetDiscoverAccountsError",
        "MSALRUNTIME_ReleaseDiscoverAccountsResult",
        "MSALRUNTIME_SignInSilentlyAsync",
        "MSALRUNTIME_AcquireTokenSilentlyAsync",
        "MSALRUNTIME_SignInInteractivelyAsync",
        "MSALRUNTIME_AcquireTokenInteractivelyAsync",
        "MSALRUNTIME_ReleaseAsyncHandle",
        "MSALRUNTIME_CancelAsyncOperation",
        "MSALRUNTIME_GetError",
        "MSALRUNTIME_GetAccessToken",
        "MSALRUNTIME_GetExpiresOn",
        "MSALRUNTIME_GetGrantedScopes",
        "MSALRUNTIME_GetAccount",
        "MSALRUNTIME_ReleaseAuthResult",
        "MSALRUNTIME_GetHomeAccountId",
        "MSALRUNTIME_GetUserName",
        "MSALRUNTIME_GetEnvironment",
        "MSALRUNTIME_ReleaseAccount",
        "MSALRUNTIME_GetStatus",
        "MSALRUNTIME_GetErrorCode",
        "MSALRUNTIME_GetTag",
        "MSALRUNTIME_GetContext",
        "MSALRUNTIME_ReleaseError",
    ];

    internal static string? Check(MsalRuntimeAbi abi, nint module, IReadOnlyList<string>? names = null)
    {
        foreach (string name in names ?? ExportNames)
        {
            if (!abi.TryGetExport(module, name))
            {
                return name;
            }
        }

        return null;
    }
}
