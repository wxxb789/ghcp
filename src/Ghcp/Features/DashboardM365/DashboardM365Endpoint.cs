using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.DashboardAccessGuard;
using Ghcp.Features.GhcpConfiguration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;

namespace Ghcp.Features.DashboardM365;

public static class DashboardM365Endpoint
{
    public const string InvalidSignInMessage = "Invalid M365 sign-in request.";
    public const string InvalidTargetPayloadMessage = "Invalid M365 target payload.";
    public const string InvalidAccountSelectionMessage = "Invalid account selection payload.";
    public const string InvalidHostnameMessage = "Invalid hostname payload.";
    public const string InvalidEndpointMessage =
        "Invalid M365 endpoint payload. Use an HTTPS URL on a Microsoft host without credentials, query, or fragment.";
    public const string GenericFailureMessage = "Dashboard request failed.";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/api/m365", HandleStateAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/m365/probe", HandleProbeAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/m365/sign-in", HandleSignInAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/m365/register", HandleRegisterAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/m365/account", HandleAccountAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/m365/hostname", HandleHostnameAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapPost("/dashboard/api/m365/endpoint", HandleEndpointAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleStateAsync(
        HttpContext context,
        DashboardM365Handler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            DashboardM365Response response = handler.BuildState();
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardM365JsonContext.Default.DashboardM365Response);
        });
    }

    private static async Task HandleProbeAsync(
        HttpContext context,
        DashboardM365Handler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            DashboardM365ProbeResponse response = await handler.ProbeAsync(context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardM365JsonContext.Default.DashboardM365ProbeResponse);
        });
    }

    private static async Task HandleSignInAsync(
        HttpContext context,
        DashboardM365Handler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 409, Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!TryParseSignInPayload(body, out string? upn))
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidSignInMessage);
                return;
            }

            DashboardM365SignInResponse response = await handler.SignInAsync(upn, context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardM365JsonContext.Default.DashboardM365SignInResponse);
        });
    }

    private static async Task HandleRegisterAsync(
        HttpContext context,
        DashboardM365Handler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 409, Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!TryParseConfigurePayload(body, out ConfigurePayload parsed))
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidTargetPayloadMessage);
                return;
            }

            DashboardM365Response response = await handler.RegisterAsync(
                new M365TargetInput
                {
                    AccountSpecified = parsed.HasAccount,
                    Account = parsed.Account,
                    Hostname = parsed.Hostname,
                    Endpoint = parsed.Endpoint,
                },
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardM365JsonContext.Default.DashboardM365Response);
        });
    }

    private static async Task HandleAccountAsync(
        HttpContext context,
        DashboardM365Handler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 409, Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!TryParseConfigurePayload(body, out ConfigurePayload parsed))
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidAccountSelectionMessage);
                return;
            }

            DashboardM365Response response = await handler.ConfigureAccountAsync(
                parsed.HasAccount,
                parsed.Account,
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardM365JsonContext.Default.DashboardM365Response);
        });
    }

    private static async Task HandleHostnameAsync(
        HttpContext context,
        DashboardM365Handler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 409, Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!TryParseConfigurePayload(body, out ConfigurePayload parsed) || parsed.Hostname is null)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidHostnameMessage);
                return;
            }

            DashboardM365Response response = await handler.ConfigureHostnameAsync(
                parsed.Hostname,
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardM365JsonContext.Default.DashboardM365Response);
        });
    }

    private static async Task HandleEndpointAsync(
        HttpContext context,
        DashboardM365Handler handler,
        ILoggerFactory loggerFactory)
    {
        await RunAsync(context, loggerFactory, async () =>
        {
            if (!handler.IsAvailable)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 409, Registry.UnavailableMessage);
                return;
            }

            byte[] body = await ReadBodyAsync(context);
            if (!TryParseEndpointPayload(body, out string endpoint, out IReadOnlyList<string>? endpoints))
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 400, InvalidEndpointMessage);
                return;
            }

            DashboardM365Response response = await handler.ConfigureEndpointAsync(
                endpoint,
                endpoints,
                context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardM365JsonContext.Default.DashboardM365Response);
        });
    }

    private static bool TryParseSignInPayload(byte[] payload, out string? upn)
    {
        upn = null;
        if (!TryParseStrictObject(payload, out Dictionary<string, JsonElement>? properties))
        {
            return false;
        }

        foreach (string key in properties!.Keys)
        {
            if (key != "upn")
            {
                return false;
            }
        }

        if (!properties.TryGetValue("upn", out JsonElement value))
        {
            return true;
        }

        if (!TryReadString(value, out string raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        upn = trimmed;
        return true;
    }

    private static bool TryParseConfigurePayload(byte[] payload, out ConfigurePayload parsed)
    {
        parsed = default;
        if (!TryParseStrictObject(payload, out Dictionary<string, JsonElement>? properties))
        {
            return false;
        }

        foreach (string key in properties!.Keys)
        {
            if (key is not ("account" or "hostname" or "endpoint"))
            {
                return false;
            }
        }

        bool hasAccount = false;
        string? account = null;
        if (properties.TryGetValue("account", out JsonElement accountValue))
        {
            hasAccount = true;
            if (accountValue.ValueKind != JsonValueKind.Null)
            {
                if (!TryReadString(accountValue, out string rawAccount))
                {
                    return false;
                }

                account = rawAccount;
            }
        }

        string? hostname = null;
        if (properties.TryGetValue("hostname", out JsonElement hostnameValue))
        {
            if (!TryReadString(hostnameValue, out string rawHostname) || rawHostname.Length == 0)
            {
                return false;
            }

            hostname = rawHostname;
        }

        string? endpoint = null;
        if (properties.TryGetValue("endpoint", out JsonElement endpointValue))
        {
            if (!TryReadString(endpointValue, out string rawEndpoint)
                || !TryValidateEndpoint(rawEndpoint, out endpoint))
            {
                return false;
            }
        }

        parsed = new ConfigurePayload(hasAccount, account, hostname, endpoint);
        return true;
    }

    private static bool TryParseEndpointPayload(
        byte[] payload,
        out string endpoint,
        out IReadOnlyList<string>? endpoints)
    {
        endpoint = string.Empty;
        endpoints = null;
        if (!TryParseStrictObject(payload, out Dictionary<string, JsonElement>? properties))
        {
            return false;
        }

        foreach (string key in properties!.Keys)
        {
            if (key is not ("endpoint" or "endpoints"))
            {
                return false;
            }
        }

        if (!properties.TryGetValue("endpoint", out JsonElement endpointValue)
            || !TryReadString(endpointValue, out string rawEndpoint)
            || !TryValidateEndpoint(rawEndpoint, out endpoint))
        {
            return false;
        }

        if (!properties.TryGetValue("endpoints", out JsonElement endpointsValue))
        {
            return true;
        }

        if (endpointsValue.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var parsed = new List<string>();
        foreach (JsonElement item in endpointsValue.EnumerateArray())
        {
            if (!TryReadString(item, out string raw)
                || !TryValidateEndpoint(raw, out string normalized))
            {
                return false;
            }

            parsed.Add(normalized);
        }

        endpoints = parsed;
        return true;
    }

    private static bool TryValidateEndpoint(string raw, out string normalized)
    {
        normalized = string.Empty;
        try
        {
            normalized = M365EndpointSchema.Parse(raw).OriginalString;
            return true;
        }
        catch (ConfigFieldException)
        {
            return false;
        }
    }

    private static bool TryParseStrictObject(byte[] payload, out Dictionary<string, JsonElement>? properties)
    {
        properties = null;
        if (payload.Length == 0)
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!map.TryAdd(property.Name, property.Value.Clone()))
                {
                    return false;
                }
            }

            properties = map;
            return true;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryReadString(JsonElement element, out string value)
    {
        value = string.Empty;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        try
        {
            string? text = element.GetString();
            if (text is null)
            {
                return false;
            }

            value = text;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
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

    private readonly record struct ConfigurePayload(
        bool HasAccount,
        string? Account,
        string? Hostname,
        string? Endpoint);
}
