using Ghcp.Features.AccountRegistry;
using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;

namespace Ghcp.Features.DashboardAccounts;

public static class DashboardAccountsEndpoint
{
    public const string InvalidAddMessage = "Invalid account authentication request.";
    public const string InvalidBootstrapMessage = "Invalid account routing bootstrap request.";
    public const string InvalidDefaultMessage = "Invalid default account request.";
    public const string GenericFailureMessage = "Account management request failed.";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/api/accounts", HandleAccountsAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/accounts", HandleAddAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/accounts/bootstrap", HandleBootstrapAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapGet("/dashboard/api/account-auth/{id}", HandleSessionAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/accounts/default", HandleDefaultAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapDelete("/dashboard/api/accounts/{accountName}", HandleDeleteAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleAccountsAsync(
        HttpContext context,
        DashboardAccountsHandler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    409,
                    Registry.UnavailableMessage);
                return;
            }

            DashboardAccountsResponse response = await handler.BuildAccountsAsync(context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardAccountsJsonContext.Default.DashboardAccountsResponse);
        });
    }

    private static async Task HandleAddAsync(
        HttpContext context,
        DashboardAccountsHandler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    409,
                    Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!DashboardAccountsRequestSchemas.TryParseAddAccount(body, out DashboardAccountsRequestSchemas.AddAccountBody? parsed)
                || parsed is null)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidAddMessage);
                return;
            }

            DashboardAccountAuthenticationResponse response = await handler.BeginAddAccountAsync(
                new AccountAuthenticationRequest(parsed.AccountName, parsed.Hostname, parsed.GheDomain),
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardAccountsJsonContext.Default.DashboardAccountAuthenticationResponse,
                StatusCodes.Status202Accepted);
        });
    }

    private static async Task HandleSessionAsync(
        HttpContext context,
        DashboardAccountsHandler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    409,
                    Registry.UnavailableMessage);
                return;
            }

            string id = context.Request.RouteValues["id"]?.ToString() ?? string.Empty;
            DashboardAccountAuthenticationResponse? response = handler.GetAuthenticationResponse(id);
            if (response is null)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    404,
                    AccountAuthenticationOrchestrator.SessionNotFoundMessage);
                return;
            }

            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardAccountsJsonContext.Default.DashboardAccountAuthenticationResponse);
        });
    }

    private static async Task HandleBootstrapAsync(
        HttpContext context,
        DashboardAccountsHandler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    409,
                    Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!DashboardAccountsRequestSchemas.TryParseBootstrapRouting(body, out DashboardAccountsRequestSchemas.BootstrapRoutingBody? parsed)
                || parsed is null)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidBootstrapMessage);
                return;
            }

            DashboardRoutingSummaryResponse response = await handler.BootstrapAccountRoutingAsync(
                new AccountBootstrapRequest(parsed.Hostname),
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardAccountsJsonContext.Default.DashboardRoutingSummaryResponse);
        });
    }

    private static async Task HandleDefaultAsync(
        HttpContext context,
        DashboardAccountsHandler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    409,
                    Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!DashboardAccountsRequestSchemas.TryParseSetDefaultAccount(body, out DashboardAccountsRequestSchemas.SetDefaultAccountBody? parsed)
                || parsed is null)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidDefaultMessage);
                return;
            }

            DashboardRoutingSummaryResponse response = await handler.SetDefaultAccountAsync(
                new AccountRegistryDefaultRequest(parsed.AccountName),
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardAccountsJsonContext.Default.DashboardRoutingSummaryResponse);
        });
    }

    private static async Task HandleDeleteAsync(
        HttpContext context,
        DashboardAccountsHandler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    409,
                    Registry.UnavailableMessage);
                return;
            }

            string accountName = context.Request.RouteValues["accountName"]?.ToString() ?? string.Empty;
            DashboardRoutingSummaryResponse response = await handler.RemoveAccountAsync(
                new AccountRegistryRemoveRequest(accountName),
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardAccountsJsonContext.Default.DashboardRoutingSummaryResponse);
        });
    }

    private static async Task RunAsync(
        HttpContext context,
        ILoggerFactory loggerFactory,
        Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (AccountManagementException exception)
        {
            if (!context.Response.HasStarted)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, exception.Status, exception.Message);
            }
        }
        catch (Exception exception)
        {
            DashboardErrorResponses.LogRequestFailure(loggerFactory, exception);
            if (!context.Response.HasStarted)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 500, GenericFailureMessage);
            }
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContext context)
    {
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
        return buffer.ToArray();
    }
}
