using System.Text;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;

namespace Ghcp.HostTests;

public sealed class TestApp : IAsyncDisposable
{
    private readonly WebApplication _graph;
    private readonly WebApplication _mock;
    private readonly HttpClient _mockClient;

    public TestApp(
        WebApplication graph,
        WebApplication mock,
        HttpClient client,
        string scenariosDirectory,
        MockStreamGate gate,
        RemoteIpAccessor accessor,
        MockControlState control,
        HttpClient mockClient)
    {
        _graph = graph;
        _mock = mock;
        _mockClient = mockClient;
        Client = client;
        ScenariosDirectory = scenariosDirectory;
        Gate = gate;
        Accessor = accessor;
        Control = control;
    }

    public HttpClient Client { get; }

    public IServiceProvider Services => _graph.Services;

    public WebApplication Graph => _graph;

    public string ScenariosDirectory { get; }

    public MockStreamGate Gate { get; }

    public RemoteIpAccessor Accessor { get; }

    public MockControlState Control { get; }

    public async Task ControlAsync(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _mockClient.PostAsync(MockEndpointMap.ControlPath, content);
        if (response.StatusCode != System.Net.HttpStatusCode.NoContent)
        {
            throw new InvalidOperationException($"mock control returned {(int)response.StatusCode}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        _mockClient.Dispose();
        await _graph.StopAsync();
        await _graph.DisposeAsync();
        await _mock.StopAsync();
        await _mock.DisposeAsync();
    }
}
