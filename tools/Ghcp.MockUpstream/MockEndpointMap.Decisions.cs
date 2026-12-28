using System.Text;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    public const string DecisionsPath = "/v1/decisions";

    public const string SystemOnePath = "/v1/systemone";

    public static byte[] DecisionsBody { get; } =
        Encoding.UTF8.GetBytes(
            """{"model":"mock-model","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"q0","probability":0.5}]}""");

    public static byte[] SystemOneBody { get; } =
        Encoding.UTF8.GetBytes(
            """{"model":"mock-model","answers":{"q0":{"type":"noul","noul":0.5}},"usage":{"input_tokens":1,"output_tokens":2}}""");

    private static void MapDecisions(WebApplication app)
    {
        app.MapPost(DecisionsPath, HandleDecisionsAsync);
        app.MapPost(SystemOnePath, HandleSystemOneAsync);
    }

    private static Task HandleDecisionsAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture) =>
        HandleDecisionWireAsync(context, DecisionsPath, DecisionsBody, control, capture);

    private static Task HandleSystemOneAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture) =>
        HandleDecisionWireAsync(context, SystemOnePath, SystemOneBody, control, capture);

    private static async Task HandleDecisionWireAsync(
        HttpContext context,
        string path,
        byte[] defaultBody,
        MockControlState control,
        MockCaptureWriter capture)
    {
        byte[] requestBody = await ReadBodyAsync(context.Request, context.RequestAborted);
        MockAccount? account = CopilotAccount(context, control);
        bool credentialsValid = CopilotCredentialsValid(context, control, account);
        capture.Append(path, requestBody, context.Request, credentialsValid, account?.Name);
        control.IncrementPath(path);
        if (account is not null)
        {
            control.IncrementAccountPath(account.Name, path);
        }

        if (await TryWriteScriptAsync(context, control, path, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, defaultBody);
    }
}
