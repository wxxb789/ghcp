using System.Text.Json;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class HostMockServerTests
{
    [Test, Timeout(30_000)]
    public async Task EphemeralPortIsReportedAsTheCopilotApiBase(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, mock.Url + MockEndpointMap.TokenPath);
        request.Headers.TryAddWithoutValidation("Authorization", "token " + MockCredentials.GitHubToken);

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        await Assert.That(response.IsSuccessStatusCode).IsTrue();
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        string? api = document.RootElement.GetProperty("endpoints").GetProperty("api").GetString();
        await Assert.That(api).IsEqualTo(mock.Url);
        await Assert.That(new Uri(mock.Url).Port).IsGreaterThan(0);
    }
}
