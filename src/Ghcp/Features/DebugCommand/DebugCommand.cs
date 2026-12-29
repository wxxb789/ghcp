using System.CommandLine;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.Features.DebugCommand;

public static class DebugCommand
{
    public static Command Create(
        TextWriter output,
        TextWriter error,
        IPlatformEnvironment environment,
        TimeProvider? timeProvider = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var json = new Option<bool>("--json")
        {
            Description = "Write the document as JSON.",
        };

        var command = new Command("debug", "Print debug information about the application.");
        command.Options.Add(json);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            bool asJson = parseResult.GetValue(json);
            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, environment, timeProvider ?? TimeProvider.System);
            configureServices?.Invoke(services);
            await using ServiceProvider provider = services.BuildServiceProvider();
            try
            {
                DebugInfo info = await DebugCommandHandler.CollectAsync(
                    provider,
                    environment,
                    warning => error.WriteLine("ghcp: warning: " + warning),
                    cancellationToken);
                DebugCommandWriter.Write(info, asJson, output);
                return 0;
            }
            catch (GhcpUsageException exception)
            {
                error.WriteLine("ghcp: " + exception.Message);
                return 2;
            }
            catch (Exception exception) when (exception is GhcpConfigurationException or ArgumentException)
            {
                error.WriteLine("ghcp: " + exception.Message);
                return 1;
            }
            catch (AppDataLocationException exception)
            {
                error.WriteLine("ghcp: " + exception.Message);
                return 2;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                error.WriteLine("ghcp: " + exception.Message);
                return 1;
            }
        });

        return command;
    }
}
