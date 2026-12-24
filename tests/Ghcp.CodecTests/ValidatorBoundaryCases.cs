using System.Text.Json;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

/// <summary>
/// Shared assertions for the generated validator boundary cells: status, dialect, param, envelope type
/// and the ordered (path, code) detail list the zod oracle pins, plus the oracle-plus-deltas identity.
/// </summary>
internal static class ValidatorBoundaryCases
{
    public static IEnumerable<string> Names(string protocol, string folder)
    {
        string directory = FixtureJson.FixtureDirectory(protocol, folder);
        foreach (string path in Directory.GetFiles(directory, "*.in.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".in.json".Length];
        }
    }

    public static async Task AssertCellAsync(
        string protocol,
        string folder,
        string caseName,
        ProxyError? error,
        string context,
        IReadOnlySet<string> allowedDeltas,
        CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory(protocol, folder);
        string name = $"{protocol}/{folder}/{caseName}";
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        JsonElement metaRoot = meta.RootElement;
        int expectedStatus = metaRoot.GetProperty("expectedStatus").GetInt32();
        string expectedText = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".error.json"), ct);
        using JsonDocument expectedDocument = JsonDocument.Parse(expectedText);
        JsonElement expected = expectedDocument.RootElement;

        foreach (JsonElement delta in metaRoot.GetProperty("deltas").EnumerateArray())
        {
            string id = delta.GetProperty("id").GetString()!;
            await Assert.That(allowedDeltas.Contains(id)).IsTrue().Because($"{name}: delta {id}");
        }

        if (expectedStatus == 200)
        {
            await Assert.That(error).IsNull().Because($"{name}: expected acceptance");
            await Assert.That(metaRoot.GetProperty("oracleStatus").GetInt32()).IsEqualTo(200).Because(name);
        }
        else
        {
            await Assert.That(error).IsNotNull().Because($"{name}: expected a rejection");
            JsonElement expectedError = expected.GetProperty("error");
            await Assert.That(error!.HttpStatus).IsEqualTo(expectedStatus).Because(name);
            await Assert.That(error.Param).IsEqualTo(context).Because(name);
            await Assert.That(error.Param).IsEqualTo(expectedError.GetProperty("param").GetString()).Because(name);
            await Assert.That(error.Message).IsEqualTo(expectedError.GetProperty("message").GetString()!).Because(name);
            await Assert.That(ProxyErrorBody.LocalErrorType(error.HttpStatus))
                .IsEqualTo(expectedError.GetProperty("type").GetString())
                .Because($"{name}: dialect");

            JsonElement expectedDetails = expectedError.GetProperty("details");
            IReadOnlyList<ProxyErrorDetail>? details = error.Details;
            await Assert.That(details is not null).IsTrue().Because(name);
            await Assert.That(details!.Count).IsEqualTo(expectedDetails.GetArrayLength()).Because($"{name}: detail count");
            for (int index = 0; index < expectedDetails.GetArrayLength(); index++)
            {
                JsonElement expectedDetail = expectedDetails[index];
                ProxyErrorDetail detail = details[index];
                await Assert.That(detail.Code).IsEqualTo(expectedDetail.GetProperty("code").GetString())
                    .Because($"{name} detail {index} code");
                await AssertPathAsync(detail.Path, expectedDetail.GetProperty("path"), $"{name} detail {index}", ct);
            }
        }

        string oracle = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.json"), ct);
        JsonElement patched = FixtureJson.ApplyDeltaPatches(
            JsonElement.Parse(oracle),
            metaRoot.GetProperty("deltas"));
        await Assert.That(FixtureJson.CanonicalEqual(patched, expected))
            .IsTrue()
            .Because($"{name}: oracle plus deltas must equal the expected body");
        int oracleStatus = metaRoot.GetProperty("oracleStatus").GetInt32();
        if (metaRoot.GetProperty("deltas").GetArrayLength() == 0)
        {
            await Assert.That(oracleStatus).IsEqualTo(expectedStatus).Because($"{name}: status without a delta");
        }

        await Assert.That(oracleStatus is 200 or 400).IsTrue().Because(name);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertPathAsync(
        IReadOnlyList<object> actual,
        JsonElement expected,
        string label,
        CancellationToken ct)
    {
        await Assert.That(actual.Count).IsEqualTo(expected.GetArrayLength()).Because(label);
        for (int index = 0; index < expected.GetArrayLength(); index++)
        {
            JsonElement segment = expected[index];
            object expectedSegment = segment.ValueKind == JsonValueKind.Number ? segment.GetInt32() : segment.GetString()!;
            await Assert.That(actual[index]).IsEqualTo(expectedSegment).Because($"{label} path {index}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
