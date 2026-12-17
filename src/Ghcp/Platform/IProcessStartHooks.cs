namespace Ghcp.Platform;

internal interface IProcessStartHooks
{
    void RestrictDllSearch();

    void RegisterResolver();
}
