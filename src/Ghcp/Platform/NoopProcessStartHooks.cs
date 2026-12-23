namespace Ghcp.Platform;

internal sealed class NoopProcessStartHooks : IProcessStartHooks
{
    public void RestrictDllSearch()
    {
    }

    public void RegisterResolver()
    {
    }
}
