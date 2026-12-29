using System.CommandLine;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.Features.SelfcheckCommand;

public static class SelfcheckCommand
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
            Description = "Write the result as JSON.",
        };

        var command = new Command(
            "selfcheck",
            "Probe the packaged bundle for tokenizer and runtime regressions.");
        command.Options.Add(json);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, environment, timeProvider ?? TimeProvider.System);
            CopilotHttpClientSetup.AddUpstreamClients(services, null, null, null, null);
            configureServices?.Invoke(services);
            await using ServiceProvider provider = services.BuildServiceProvider();
            try
            {
                var handler = new SelfcheckCommandHandler(SelfcheckProbePlan.Default(provider));
                SelfcheckResult result = await handler.RunAsync(cancellationToken);
                SelfcheckCommandWriter.Write(result, parseResult.GetValue(json), output);
                return result.Ok ? 0 : 1;
            }
            catch (AppDataLocationException exception)
            {
                error.WriteLine("ghcp: " + exception.Message);
                return 2;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                error.WriteLine("ghcp: " + exception.Message);
                return 1;
            }
        });

        return command;
    }
}
