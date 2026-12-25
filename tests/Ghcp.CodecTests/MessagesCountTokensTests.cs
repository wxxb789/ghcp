using System.Text.Json;
using Ghcp.Features.MessagesCountTokens;

namespace Ghcp.CodecTests;

/// <summary>
/// The 39 count cases of the contract's R-COUNTS row against the ghc-proxy oracle at `ee0b3d56`. A
/// counter-level case (`chatBody`) is a Chat body no Anthropic request can produce; the two meta flags
/// carry the payload-shape and unchanged-count assertions into the case that needs them, so the class has
/// exactly as many tests as the threshold row lists.
/// </summary>
public sealed class MessagesCountTokensTests
{
    internal static string Directory => FixtureJson.FixtureDirectory("MessagesCountTokens");

    public static IEnumerable<string> CaseIds()
    {
        foreach (string path in System.IO.Directory.GetFiles(Directory, "*.meta.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".meta.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(CaseIds)), Timeout(10_000)]
    public async Task CaseCountsAsTheGhcProxyOracle(string caseId, CancellationToken ct)
    {
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(Directory, caseId + ".meta.json"));
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(Directory, caseId + ".oracle.json"));
        JsonElement expected = oracle.RootElement;
        JsonElement settings = meta.RootElement;
        int expectedStatus = settings.GetProperty("expectedStatus").GetInt32();

        int status;
        string body;
        long counted = -1;
        if (settings.TryGetProperty("chatBody", out _))
        {
            TokenCountResult result = CountTokensRequestRunner.CountChatBody(settings, ct);
            counted = result.TotalTokens;
            status = 200;
            body = "{\"input_tokens\":" + counted + "}";
        }
        else
        {
            byte[] request = await File.ReadAllBytesAsync(Path.Combine(Directory, caseId + ".in.json"), ct);
            if (settings.TryGetProperty("assertPayloadShape", out _))
            {
                (byte[] encoded, _, TokenCountResult built) = await CountTokensRequestRunner.BuildAsync(settings, request, ct);
                await AssertPayloadShapeAsync(encoded, caseId);
                counted = built.TotalTokens;
            }

            (status, body) = await CountTokensRequestRunner.RunAsync(settings, request, ct);
        }

        await Assert.That(status).IsEqualTo(expectedStatus).Because($"{caseId}: {body}");
        using JsonDocument actual = JsonDocument.Parse(body);
        if (expectedStatus == 200)
        {
            long tokens = expected.GetProperty("input_tokens").GetInt64();
            await Assert.That(actual.RootElement.GetProperty("input_tokens").GetInt64()).IsEqualTo(tokens)
                .Because($"{caseId}: {body}");
            if (counted >= 0)
            {
                await Assert.That(actual.RootElement.GetProperty("input_tokens").GetInt64()).IsEqualTo(counted)
                    .Because($"{caseId}: the route and the rebuilt pipeline must agree");
            }
            if (settings.TryGetProperty("sameCountAs", out JsonElement twin))
            {
                using JsonDocument twinOracle = FixtureJson.ReadDocument(
                    Path.Combine(Directory, twin.GetString()! + ".oracle.json"));
                await Assert.That(tokens).IsEqualTo(twinOracle.RootElement.GetProperty("input_tokens").GetInt64())
                    .Because($"{caseId}: must count exactly like {twin.GetString()}");
            }
        }
        else
        {
            JsonElement expectedError = expected.GetProperty("error");
            JsonElement error = actual.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("type").GetString())
                .IsEqualTo(expectedError.GetProperty("type").GetString())
                .Because(caseId);
            if (expectedError.TryGetProperty("param", out JsonElement param))
            {
                await Assert.That(error.GetProperty("param").GetString()).IsEqualTo(param.GetString()).Because(caseId);
            }

            if (expectedError.TryGetProperty("code", out JsonElement code))
            {
                await Assert.That(error.GetProperty("code").GetString()).IsEqualTo(code.GetString()).Because(caseId);
            }

            if (expectedError.TryGetProperty("details", out JsonElement details))
            {
                await Assert.That(error.GetProperty("details").GetArrayLength()).IsEqualTo(details.GetArrayLength())
                    .Because($"{caseId}: detail count");
            }
        }

        foreach (JsonElement delta in settings.GetProperty("deltas").EnumerateArray())
        {
            string id = delta.GetProperty("id").GetString()!;
            await Assert.That(DeltaIds.All.Contains(id)).IsTrue().Because($"{caseId}: delta {id}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static Task AssertPayloadShapeAsync(byte[] encoded, string caseId)
    {
        using JsonDocument payload = JsonDocument.Parse(encoded);
        JsonElement root = payload.RootElement;
        if (root.TryGetProperty("stream_options", out _))
        {
            throw new InvalidOperationException($"{caseId}: the counted payload must not carry stream_options");
        }

        if (root.GetProperty("messages").GetArrayLength() < 2)
        {
            throw new InvalidOperationException($"{caseId}: the counted payload must carry every message");
        }

        if (root.GetProperty("tools").GetArrayLength() != 2)
        {
            throw new InvalidOperationException($"{caseId}: the counted payload must carry both function tools");
        }

        if (!root.TryGetProperty("max_completion_tokens", out _))
        {
            throw new InvalidOperationException($"{caseId}: the counted payload must carry the generation fields");
        }

        foreach (JsonElement message in root.GetProperty("messages").EnumerateArray())
        {
            if (message.TryGetProperty("copilot_cache_control", out _))
            {
                throw new InvalidOperationException($"{caseId}: a counted message must not carry copilot_cache_control");
            }
        }

        foreach (JsonElement tool in root.GetProperty("tools").EnumerateArray())
        {
            if (tool.TryGetProperty("copilot_cache_control", out _))
            {
                throw new InvalidOperationException($"{caseId}: a counted tool must not carry copilot_cache_control");
            }
        }

        return Task.CompletedTask;
    }
}
