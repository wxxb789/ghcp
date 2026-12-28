using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.M365Target;

/// <summary>The M365 gateway endpoints: default, built-ins, selected endpoint and the served list.</summary>
public static class M365TargetEndpoints
{
    public static readonly Uri Default = new("https://loki.delve.office.com/api/v1/llmapi", UriKind.Absolute);

    public static IReadOnlyList<Uri> BuiltIns { get; } =
    [
        Default,
        new Uri("https://df.loki.delve.office.com/api/v1/llmapi", UriKind.Absolute),
        new Uri("https://msit.loki.delve.office.com/api/v1/llmapi", UriKind.Absolute),
    ];

    public static Uri Selected(M365Config? config) => config?.Endpoint ?? Default;

    public static IReadOnlyList<Uri> Served(M365Config? config)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var served = new List<Uri>();
        foreach (Uri endpoint in BuiltIns)
        {
            Add(endpoint);
        }

        if (config?.Endpoints is { } saved)
        {
            foreach (Uri endpoint in saved)
            {
                Add(endpoint);
            }
        }

        Add(Selected(config));
        return served;

        void Add(Uri endpoint)
        {
            if (seen.Add(endpoint.AbsoluteUri))
            {
                served.Add(endpoint);
            }
        }
    }
}
