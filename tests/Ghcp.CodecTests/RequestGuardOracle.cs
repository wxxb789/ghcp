using System.Text.Json;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

internal static class RequestGuardOracle
{
    internal static async Task<JsonDocument> OpenAsync(string fixture, CancellationToken cancellationToken)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RequestGuard", fixture + ".oracle.json");
        await using var stream = File.OpenRead(path);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    internal static async Task<ProxyError?> OutcomeAsync(Func<ValueTask> acquire)
    {
        try
        {
            await acquire();
            return null;
        }
        catch (ProxyErrorException failure)
        {
            return failure.Error;
        }
    }

    internal static async Task AssertOutcomeAsync(ProxyError? actual, JsonElement expected)
    {
        await Assert.That(actual?.HttpStatus ?? 200).IsEqualTo(expected.GetProperty("status").GetInt32());
        if (actual is not null)
        {
            JsonElement error = expected.GetProperty("body").GetProperty("error");
            await Assert.That(actual.Message).IsEqualTo(error.GetProperty("message").GetString());
            await Assert.That(ProxyErrorBody.TypeFor(actual)).IsEqualTo(error.GetProperty("type").GetString());
            await Assert.That(actual.RetryAfter).IsNull();
        }
    }
}
