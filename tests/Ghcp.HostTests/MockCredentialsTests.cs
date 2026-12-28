using System.Net.Http.Headers;
using System.Text;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Ghcp.HostTests;

public sealed class MockCredentialsTests
{
    [Test]
    public async Task ChatRequestWithoutAuthorizationIsRejected()
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();

        try
        {
            (int status, byte[] body) = await PostChatAsync(server, authorization: null, MockCredentials.IntegrationId);

            await Assert.That(status).IsEqualTo(401);
            await Assert.That(body.AsSpan().SequenceEqual(MockEndpointMap.UnauthorizedBody)).IsTrue();
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }

    [Test]
    public async Task ChatRequestWithAForeignIntegrationIdIsRejected()
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();

        try
        {
            (int status, byte[] body) = await PostChatAsync(
                server,
                "Bearer " + MockCredentials.CopilotBearer,
                integrationId: "foreign-client");

            await Assert.That(status).IsEqualTo(401);
            await Assert.That(body.AsSpan().SequenceEqual(MockEndpointMap.UnauthorizedBody)).IsTrue();
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }

    private static async Task<(int Status, byte[] Body)> PostChatAsync(
        TestServer server,
        string? authorization,
        string integrationId)
    {
        byte[] requestBytes = Encoding.UTF8.GetBytes(
            """{"model":"gpt-4.1","messages":[{"role":"user","content":"hello"}],"max_completion_tokens":1}""");
        var content = new ByteArrayContent(requestBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, MockEndpointMap.ChatPath) { Content = content };
        request.Headers.TryAddWithoutValidation("copilot-integration-id", integrationId);

        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
        return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync());
    }
}
