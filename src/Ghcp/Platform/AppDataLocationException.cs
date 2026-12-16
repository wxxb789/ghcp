namespace Ghcp.Platform;

public sealed class AppDataLocationException : Exception
{
    public AppDataLocationException(string message)
        : base(message)
    {
    }
}
