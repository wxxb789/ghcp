using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.DashboardAccounts;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed partial class DashboardAccountApiTests
{
    private const string Host = "base.localhost";

    private const string ForbiddenBody =
        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}""";

    private const string UnavailableMessage = "Account management is unavailable for this process configuration.";

    private static IReadOnlyList<MockAccount> Accounts() =>
    [
        RoutedHostApp.Account("a"),
        RoutedHostApp.Account("b"),
    ];

    private static MockAccount WorkAccount() => new()
    {
        Name = "work",
        GitHubToken = MockCredentials.DeviceFlowGitHubToken,
        CopilotToken = "mock-copilot-work",
        ModelsBody = RoutedHostApp.Catalog("model-work"),
    };

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? body = null,
        string? contentType = "application/json",
        string? host = Host,
        string? origin = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path);
        if (host is not null)
        {
            request.Headers.TryAddWithoutValidation("Host", host);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (body is not null)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            if (contentType is not null)
            {
                content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            request.Content = content;
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));

    private static async Task AssertBaseHeadersAsync(HttpResponseMessage response)
    {
        await Assert.That(Header(response, "cache-control")).IsEqualTo("no-store");
        await Assert.That(Header(response, "cross-origin-resource-policy")).IsEqualTo("same-origin");
        await Assert.That(Header(response, "referrer-policy")).IsEqualTo("no-referrer");
        await Assert.That(Header(response, "x-content-type-options")).IsEqualTo("nosniff");
        await Assert.That(Header(response, "x-frame-options")).IsEqualTo("DENY");
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out IEnumerable<string>? values)
            ? string.Join(",", values)
            : response.Content.Headers.TryGetValues(name, out IEnumerable<string>? contentValues)
                ? string.Join(",", contentValues)
                : string.Empty;

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        int expectedStatus,
        string expectedMessage,
        string because)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(expectedStatus).Because(because);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json").Because(because);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(expectedMessage).Because(because);
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error").Because(because);
        await AssertBaseHeadersAsync(response);
    }

    private static async Task<string> AuthenticationIdAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using JsonDocument document = await ReadJsonAsync(response, ct);
        return document.RootElement.GetProperty("authentication").GetProperty("id").GetString()!;
    }

    private static async Task<AccountAuthenticationSession> WaitForSessionAsync(
        RoutedHostApp app,
        string id,
        CancellationToken ct)
    {
        AccountAuthenticationOrchestrator orchestrator =
            app.Services.GetRequiredService<AccountAuthenticationOrchestrator>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            AccountAuthenticationSession? session = orchestrator.GetAuthenticationSession(id);
            if (session is null)
            {
                throw new InvalidOperationException("Authentication session was not found.");
            }

            if (!string.Equals(session.State, "pending", StringComparison.Ordinal))
            {
                return session;
            }

            await Task.Yield();
        }
    }

    private static HostTestFileStore CreateWrappedStore(string directory)
    {
        var environment = new TestHostEnvironment(
            directory,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_HOME"] = directory });
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);
        using ServiceProvider provider = services.BuildServiceProvider();
        return new HostTestFileStore(provider.GetRequiredService<IOwnerOnlyFileStore>());
    }

    private static ByteArrayContent JsonContent(string body)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }
}
