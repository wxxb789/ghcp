using Ghcp.Features.M365BrokerCredential;

namespace Ghcp.Features.AccountRouting;

/// <summary>The M365 target settings bound once at startup for every M365 route target.</summary>
public sealed record RoutedM365Settings(M365BrokerOptions Options, Uri Endpoint);
