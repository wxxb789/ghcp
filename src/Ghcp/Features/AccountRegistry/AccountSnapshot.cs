namespace Ghcp.Features.AccountRegistry;

public sealed record AccountSnapshot(
    AccountRoutingSummary Routing,
    IReadOnlyList<AccountSnapshotEntry> Accounts)
{
    public static AccountSnapshot Empty { get; } = new(
        new AccountRoutingSummary(string.Empty, string.Empty, false),
        []);
}
