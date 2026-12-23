using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

/// <summary>The pinned image failed its hash or Authenticode check and may be removed.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MsalRuntimeImageRejectedException(
    string message, bool removed = false, bool replaced = false)
    : InvalidOperationException(message)
{
    internal bool Removed { get; } = removed;

    /// <summary>True when the path now points to a different file object than the rejected image.</summary>
    internal bool Replaced { get; } = replaced;
}
