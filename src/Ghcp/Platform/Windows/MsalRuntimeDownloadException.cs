namespace Ghcp.Platform.Windows;

internal sealed class MsalRuntimeDownloadException(string message, Exception? innerException = null)
    : Exception(message, innerException);
