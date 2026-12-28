using System.Text;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    public const string EmbeddingsPath = "/embeddings";

    public static byte[] EmbeddingsBody { get; } =
        Encoding.UTF8.GetBytes(
            """{"object":"list","data":[{"object":"embedding","index":0,"embedding":[0.1,0.2]}],"model":"mock-embedding","usage":{"prompt_tokens":1,"total_tokens":1}}""");

    private static void MapEmbeddings(WebApplication app) =>
        app.MapPost(EmbeddingsPath, HandleEmbeddingsAsync);

    private static async Task HandleEmbeddingsAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture)
    {
        byte[] requestBody = await ReadBodyAsync(context.Request, context.RequestAborted);
        MockAccount? account = CopilotAccount(context, control);
        bool credentialsValid = CopilotCredentialsValid(context, control, account);
        capture.Append(EmbeddingsPath, requestBody, context.Request, credentialsValid, account?.Name);
        control.IncrementPath(EmbeddingsPath);
        if (account is not null)
        {
            control.IncrementAccountPath(account.Name, EmbeddingsPath);
        }

        if (await TryWriteScriptAsync(context, control, EmbeddingsPath, account?.Name))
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

        await WriteJsonAsync(context, StatusCodes.Status200OK, EmbeddingsBody);
    }
}
