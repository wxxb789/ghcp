using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

/// <summary>The pinned image failed its hash or Authenticode check and may be removed.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MsalRuntimeImageRejectedException(string message) : InvalidOperationException(message);
