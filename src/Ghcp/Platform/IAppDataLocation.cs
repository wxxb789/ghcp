namespace Ghcp.Platform;

public interface IAppDataLocation
{
    string GetAppDirectory();

    string GetGhcProxyDirectory();
}
