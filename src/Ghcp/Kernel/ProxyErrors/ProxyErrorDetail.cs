namespace Ghcp.Kernel.ProxyErrors;

/// <summary>One zod-shaped validation detail: path entries are property names (string) or indices (int).</summary>
public sealed class ProxyErrorDetail
{
    public ProxyErrorDetail(IReadOnlyList<object> path, string message, string? code, string? expected = null)
    {
        Path = path;
        Message = message;
        Code = code;
        Expected = expected;
    }

    public IReadOnlyList<object> Path { get; }

    public string Message { get; }

    public string? Code { get; }

    public string? Expected { get; }
}
