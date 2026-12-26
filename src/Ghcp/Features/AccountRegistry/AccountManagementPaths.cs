namespace Ghcp.Features.AccountRegistry;

public sealed record AccountManagementPaths(string ConfigPath, string CredentialsPath, string JournalPath)
{
    public const string ConfigFileName = "config.json";
    public const string CredentialsFileName = "credentials.json";
    public const string JournalFileName = "account-management-transaction.json";

    public static AccountManagementPaths FromAppDirectory(string appDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);
        return new AccountManagementPaths(
            Path.Combine(appDirectory, ConfigFileName),
            Path.Combine(appDirectory, CredentialsFileName),
            Path.Combine(appDirectory, JournalFileName));
    }
}
