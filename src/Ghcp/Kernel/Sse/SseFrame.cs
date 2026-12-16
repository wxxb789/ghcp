namespace Ghcp.Kernel.Sse;

/// <summary>One dispatched server-sent event.</summary>
public sealed class SseFrame
{
    /// <summary>The <c>event</c> field, or <see langword="null"/> when the frame declares none.</summary>
    public string? Event { get; init; }

    /// <summary>The <c>id</c> field, or <see langword="null"/> when the frame declares none.</summary>
    public string? Id { get; init; }

    /// <summary>The <c>retry</c> field in milliseconds, or <see langword="null"/> when absent or invalid.</summary>
    public int? Retry { get; init; }

    /// <summary>The <c>data</c> field: its lines joined with <c>\n</c>, empty when none were sent.</summary>
    public string Data { get; init; } = string.Empty;
}
