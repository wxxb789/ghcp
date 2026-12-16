using System.CommandLine;
using Ghcp.Platform;

namespace Ghcp.Features.GhcProxyImport;

public static class GhcProxyImportCommand
{
    public static Command Create() => Create(Console.Out, Console.Error, ProcessPlatformEnvironment.Instance);

    public static Command Create(TextWriter consoleOut, TextWriter consoleError) =>
        Create(consoleOut, consoleError, ProcessPlatformEnvironment.Instance);

    public static Command Create(TextWriter consoleOut, TextWriter consoleError, IPlatformEnvironment environment)
    {
        var from = new Option<string?>("--from")
        {
            Description = "Source ghc-proxy data directory (defaults to ~/.local/share/ghc-proxy).",
        };

        var command = new Command("import-ghc-proxy", "Import credentials.json and config.json from ghc-proxy.");
        command.Options.Add(from);

        command.SetAction((parseResult, cancellationToken) => RunAsync(
            parseResult.GetValue(from),
            environment,
            TimeProvider.System,
            consoleOut,
            consoleError,
            cancellationToken));

        return command;
    }

    public static async Task<int> RunAsync(
        string? fromDirectory,
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        TextWriter consoleOut,
        TextWriter consoleError,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(consoleError);

        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, timeProvider);
        services.AddSingleton<GitHubTokenStore.GitHubTokenStore>();
        services.AddSingleton<GhcProxyImporter>();

        await using ServiceProvider provider = services.BuildServiceProvider();

        string destinationDirectory;
        string sourceDirectory;
        try
        {
            IAppDataLocation location = provider.GetRequiredService<IAppDataLocation>();
            destinationDirectory = location.GetAppDirectory();
            sourceDirectory = string.IsNullOrWhiteSpace(fromDirectory)
                ? location.GetGhcProxyDirectory()
                : fromDirectory.Trim();
        }
        catch (AppDataLocationException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }

        GhcProxyImporter importer = provider.GetRequiredService<GhcProxyImporter>();
        try
        {
            GhcProxyImportResult result = await importer.ImportAsync(sourceDirectory, destinationDirectory, cancellationToken);
            string configNote = result.ConfigCopied ? " and config.json" : string.Empty;
            consoleOut.WriteLine($"Imported credentials.json{configNote} from {sourceDirectory} into {destinationDirectory}.");
            return 0;
        }
        catch (GhcProxyImportException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
    }
}
