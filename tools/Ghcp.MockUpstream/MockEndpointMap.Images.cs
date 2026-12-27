using System.Text;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    public const string ImagesGenerationsPath = "/v1/images/generations";

    public const string ImagesEditsPath = "/v1/images/edits";

    public static byte[] ImagesBody { get; } =
        Encoding.UTF8.GetBytes(
            """{"created":1,"data":[{"b64_json":"aW1hZ2U="}]}""");

    private static void MapImages(WebApplication app)
    {
        app.MapPost(ImagesGenerationsPath, HandleImagesGenerationsAsync);
        app.MapPost(ImagesEditsPath, HandleImagesEditsAsync);
    }

    private static Task HandleImagesGenerationsAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture) =>
        HandleImagesAsync(context, ImagesGenerationsPath, control, capture);

    private static Task HandleImagesEditsAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture) =>
        HandleImagesAsync(context, ImagesEditsPath, control, capture);

    private static async Task HandleImagesAsync(
        HttpContext context,
        string path,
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

        await WriteJsonAsync(context, StatusCodes.Status200OK, ImagesBody);
    }
}
