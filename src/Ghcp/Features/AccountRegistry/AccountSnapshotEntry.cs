using Ghcp.Features.AccountRouting;

namespace Ghcp.Features.AccountRegistry;

public sealed record AccountSnapshotEntry(string Name, string Hostname, bool IsDefault, AccountRuntime Runtime);
