namespace Ghcp.Features.AccountRouting;

/// <summary>The compiled routing plus one descriptor per routed GitHub target.</summary>
public sealed record RoutedAccountStartupInput(
    CompiledAccountRouting Routing,
    IReadOnlyList<RoutedAccountDescriptor> Targets,
    RoutedM365Settings? M365 = null);
