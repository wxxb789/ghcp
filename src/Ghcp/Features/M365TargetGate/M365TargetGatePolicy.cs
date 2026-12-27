using System.Net;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.LoopbackPeer;

namespace Ghcp.Features.M365TargetGate;

/// <summary>Pure M365 target gate rules: loopback peer, path allowlist, availability and dialect.</summary>
public static class M365TargetGatePolicy
{
    public const string PeerRefusalMessage = "The Microsoft 365 target is reachable from the local machine only.";
    public const string PathRefusalMessage =
        "The Microsoft 365 target serves the Anthropic Messages endpoint and Responses creation only; use /v1/messages or /v1/responses.";
    public const string UnknownCause = "unknown cause";

    public sealed record Refusal(int Status, string Message, ErrorDialectKind Dialect);

    public static string NormalizePath(string? path)
    {
        string value = path ?? string.Empty;
        return value.Length > 1 && value.EndsWith('/') ? value[..^1] : value;
    }

    public static bool IsInferencePath(string? path) =>
        NormalizePath(path) is "/v1/messages" or "/v1/messages/count_tokens" or "/responses" or "/v1/responses";

    public static bool IsNonInferencePath(string? path)
    {
        string normalized = NormalizePath(path);
        return normalized is "/" or "/health" or "/models" or "/v1/models" or "/dashboard"
            || normalized.StartsWith("/dashboard/", StringComparison.Ordinal);
    }

    public static bool IsAllowedPath(string? path) => IsInferencePath(path) || IsNonInferencePath(path);

    public static ErrorDialectKind DialectForPath(string? rawPath) => ErrorDialect.ForPath(rawPath);

    public static Refusal? CheckPeer(IPAddress? peer, string? rawPath = null) =>
        LoopbackPeer.IsLoopback(peer)
            ? null
            : new Refusal(403, PeerRefusalMessage, DialectForPath(rawPath));

    public static Refusal? CheckPath(string? rawPath) =>
        IsAllowedPath(rawPath)
            ? null
            : new Refusal(400, PathRefusalMessage, DialectForPath(rawPath));

    public static Refusal? CheckAvailability(string? rawPath, bool ready, string? cause)
    {
        if (!IsInferencePath(rawPath) || ready)
        {
            return null;
        }

        string message = $"The Microsoft 365 target is unavailable: {(string.IsNullOrEmpty(cause) ? UnknownCause : cause)}";
        return new Refusal(503, message, DialectForPath(rawPath));
    }

    public static Refusal? Evaluate(string? rawPath, IPAddress? peer, bool ready, string? cause) =>
        CheckPeer(peer, rawPath) ?? CheckPath(rawPath) ?? CheckAvailability(rawPath, ready, cause);
}
