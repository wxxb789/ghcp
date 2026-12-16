using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;

namespace Ghcp.HostTests;

public sealed class TestApp : IAsyncDisposable
{
    private readonly WebApplication _graph;
    private readonly WebApplication _mock;

    public TestApp(
        WebApplication graph,
        WebApplication mock,
        HttpClient client,
        string scenariosDirectory,
        MockStreamGate gate)
    {
        _graph = graph;
        _mock = mock;
        Client = client;
        ScenariosDirectory = scenariosDirectory;
        Gate = gate;
    }

    public HttpClient Client { get; }

    public string ScenariosDirectory { get; }

    public MockStreamGate Gate { get; }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _graph.StopAsync();
        await _graph.DisposeAsync();
        await _mock.StopAsync();
        await _mock.DisposeAsync();
    }
}
