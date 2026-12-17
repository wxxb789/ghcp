using System.CommandLine;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Credential = Ghcp.Features.M365BrokerCredential.M365BrokerCredential;

namespace Ghcp.Features.M365Command;

public static class M365Command
{
    public static Command Create(
        Func<M365BrokerOptions, Credential>? credentialFactory = null,
        TextWriter? output = null, TextWriter? error = null)
    {
        var command = new Command("m365", "Inspect or sign in to the Microsoft 365 token broker.");
        Add("status", "Show availability and install state.", acceptsAccount: false);
        Add("accounts", "List broker accounts.", acceptsAccount: true);
        Add("token", "Acquire a token silently and report its expiry.", acceptsAccount: true);
        Add("login", "Sign in interactively and report token expiry.", acceptsAccount: true);
        return command;

        void Add(string name, string description, bool acceptsAccount)
        {
            var action = new Command(name, description);
            var authBackends = new Option<string?>("--auth-backends") { Description = "Ordered comma-separated broker names." };
            var account = new Option<string?>("--account") { Description = "Account username or home account ID." };
            var json = new Option<bool>("--json") { Description = "Write JSON output." };
            action.Options.Add(authBackends);
            action.Options.Add(json);
            if (acceptsAccount)
            {
                action.Options.Add(account);
            }

            action.SetAction(async (parsed, ct) =>
            {
                M365BrokerOptions options = M365BrokerOptions.Default with
                {
                    AuthBackends = parsed.GetValue(authBackends)?.Split(',') ?? M365BrokerOptions.Default.AuthBackends,
                    MscAuthAccount = acceptsAccount ? parsed.GetValue(account) : null,
                };
                TextWriter consoleOut = output ?? Console.Out;
                TextWriter consoleError = error ?? Console.Error;
                if (options.Validate() is { } message)
                {
                    consoleError.WriteLine("ghcp: " + message);
                    return 2;
                }

                if (credentialFactory is not null)
                {
                    return await RunAsync(name, credentialFactory(options), parsed.GetValue(json), consoleOut, consoleError, ct);
                }

                var services = new ServiceCollection();
                PlatformRegistration.AddGhcpPlatform(services);
                await using ServiceProvider provider = services.BuildServiceProvider();
                Credential credential = Credential.Create(provider, options);
                return await RunAsync(name, credential, parsed.GetValue(json), consoleOut, consoleError, ct);
            });

            command.Subcommands.Add(action);
        }
    }

    private static async Task<int> RunAsync(string action, Credential credential, bool json,
        TextWriter output, TextWriter error, CancellationToken ct)
    {
        switch (action)
        {
            case "status":
                M365CommandOutput.Status(output, json, await credential.StatusAsync(ct));
                return 0;
            case "accounts":
                M365BrokerResult<IReadOnlyList<M365BrokerAccount>> accounts = await credential.AccountsAsync(ct);
                if (accounts.Failure is { } failure)
                {
                    return M365CommandOutput.Failure(output, error, json, failure);
                }

                M365CommandOutput.Accounts(output, json, accounts.Value!);
                return 0;
            default:
                M365BrokerResult<M365BrokerToken> result = action == "login"
                    ? await credential.SignInAsync(ct)
                    : await credential.TokenAsync(ct);
                if (result.Failure is { } tokenFailure)
                {
                    return M365CommandOutput.Failure(output, error, json, tokenFailure);
                }

                M365CommandOutput.Token(output, json, result.Value!);
                return 0;
        }
    }
}
