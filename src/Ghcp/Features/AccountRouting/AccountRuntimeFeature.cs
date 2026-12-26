namespace Ghcp.Features.AccountRouting;

/// <summary>The request-lifetime runtime binding attached to the <see cref="HttpContext"/> features.</summary>
public sealed record AccountRuntimeFeature(AccountRuntime Runtime);
