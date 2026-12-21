using System.Text.Json;

namespace Ghcp.CodecTests;

internal static class RegexOracle
{
    public const string PkgverRegex = "EditorVersionResolver.PkgverRegex";

    public const string SemverRegex = "EditorVersionResolver.SemverRegex";

    public const string AccountRoutingNamePattern = "AccountRoutingName.Pattern";

    public const string DnsHostnameDigitsOnly = "DnsHostname.DigitsOnly";

    public const string DnsHostnameHexNumber = "DnsHostname.HexNumber";

    public const string DnsHostnameLabel = "DnsHostname.Label";

    public const string IntegerArgumentsDigitsOnly = "IntegerArguments.DigitsOnly";

    public const string M365EndpointSchemaTrailingSlashes = "M365EndpointSchema.TrailingSlashes";

    public const string GitHubAccountNamePattern = "GitHubAccountName.Pattern";

    private const string GitHubTokenCodecBase64Pattern = "GitHubTokenCodec.Base64Pattern";

    public static async Task VerifyBoolAsync(
        string patternName,
        Func<string, bool> validator,
        CancellationToken ct,
        Func<string, bool, bool>? expectedTransform = null)
    {
        using JsonDocument oracle = await LoadAsync(ct);
        (string[] inputs, JsonElement expected) = ReadCases(oracle.RootElement, patternName);
        var mismatches = new List<string>();
        int checkedCount = 0;

        for (int i = 0; i < inputs.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string input = inputs[i];
            bool expectedValue = expected[i].GetBoolean();
            if (expectedTransform is not null)
            {
                expectedValue = expectedTransform(input, expectedValue);
            }

            bool actual = validator(input);
            checkedCount++;
            if (actual != expectedValue)
            {
                mismatches.Add($"{patternName} input \"{Show(input)}\": actual {actual}, expected {expectedValue}");
            }
        }

        await Assert.That(checkedCount).IsEqualTo(inputs.Length);
        await Assert.That(checkedCount).IsGreaterThan(8000);
        await Assert.That(string.Join('\n', mismatches)).IsEqualTo(string.Empty);
    }

    public static async Task VerifyGroup1Async(string patternName, Func<string, string?> validator, CancellationToken ct)
    {
        using JsonDocument oracle = await LoadAsync(ct);
        (string[] inputs, JsonElement expected) = ReadCases(oracle.RootElement, patternName);
        var mismatches = new List<string>();
        int checkedCount = 0;

        for (int i = 0; i < inputs.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string input = inputs[i];
            string? expectedValue = expected[i].ValueKind == JsonValueKind.Null
                ? null
                : expected[i].GetString();
            string? actual = validator(input);
            checkedCount++;
            if (!string.Equals(actual, expectedValue, StringComparison.Ordinal))
            {
                mismatches.Add(
                    $"{patternName} input \"{Show(input)}\": actual \"{Show(actual)}\", expected \"{Show(expectedValue)}\"");
            }
        }

        await Assert.That(checkedCount).IsEqualTo(inputs.Length);
        await Assert.That(checkedCount).IsGreaterThan(8000);
        await Assert.That(string.Join('\n', mismatches)).IsEqualTo(string.Empty);
    }

    public static async Task VerifyReplacementAsync(string patternName, Func<string, string> validator, CancellationToken ct)
    {
        using JsonDocument oracle = await LoadAsync(ct);
        (string[] inputs, JsonElement expected) = ReadCases(oracle.RootElement, patternName);
        var mismatches = new List<string>();
        int checkedCount = 0;

        for (int i = 0; i < inputs.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string input = inputs[i];
            string expectedValue = expected[i].GetString()!;
            string actual = validator(input);
            checkedCount++;
            if (!string.Equals(actual, expectedValue, StringComparison.Ordinal))
            {
                mismatches.Add(
                    $"{patternName} input \"{Show(input)}\": actual \"{Show(actual)}\", expected \"{Show(expectedValue)}\"");
            }
        }

        await Assert.That(checkedCount).IsEqualTo(inputs.Length);
        await Assert.That(checkedCount).IsGreaterThan(8000);
        await Assert.That(string.Join('\n', mismatches)).IsEqualTo(string.Empty);
    }

    public static async Task VerifyBase64Async(Func<string, bool> isCanonical, Func<string, string?> decode, CancellationToken ct)
    {
        using JsonDocument oracle = await LoadAsync(ct);
        JsonElement root = oracle.RootElement;
        (string[] inputs, JsonElement regexMatches) = ReadCases(root, GitHubTokenCodecBase64Pattern);
        JsonElement base64 = root.GetProperty("base64");
        var nonCanonicalMatches = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement input in base64.GetProperty("nonCanonicalMatches").EnumerateArray())
        {
            nonCanonicalMatches.Add(input.GetString()!);
        }

        JsonElement decoderMatches = base64.GetProperty("decoderMatches");
        var mismatches = new List<string>();

        for (int i = 0; i < inputs.Length; i++)
        {
            Check(inputs[i], regexMatches[i].GetBoolean());
        }

        foreach (JsonElement sample in base64.GetProperty("extensions").EnumerateArray())
        {
            Check(sample.GetProperty("input").GetString()!, sample.GetProperty("regexMatch").GetBoolean());
        }

        await Assert.That(inputs.Length).IsGreaterThan(8000);
        await Assert.That(string.Join('\n', mismatches)).IsEqualTo(string.Empty);

        void Check(string input, bool regexMatch)
        {
            ct.ThrowIfCancellationRequested();
            // The original regex checks the alphabet and padding shape, not the padding bits.
            bool canonicalExpected = regexMatch && !nonCanonicalMatches.Contains(input);
            if (isCanonical(input) != canonicalExpected)
            {
                mismatches.Add($"Base64 syntax for \"{Show(input)}\": expected canonical={canonicalExpected} (regex={regexMatch})");
            }

            // The original full decoder also rejects empty tokens, invalid UTF-8 and trimmed whitespace.
            string? expectedToken = decoderMatches.TryGetProperty(input, out JsonElement token) ? token.GetString() : null;
            string? actualToken = decode(input);
            if (!string.Equals(actualToken, expectedToken, StringComparison.Ordinal))
            {
                mismatches.Add($"Base64 decoder for \"{Show(input)}\": actual \"{Show(actualToken)}\", expected \"{Show(expectedToken)}\"");
            }
        }
    }

    private static async Task<JsonDocument> LoadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using FileStream stream = new(Path.Combine(AppContext.BaseDirectory, "regex-oracle.json"),
            FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true);
        JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (document.RootElement.GetProperty("schema").GetInt32() != 1)
        {
            document.Dispose();
            throw new InvalidOperationException("regex-oracle.json must use schema 1");
        }

        return document;
    }

    private static (string[] Inputs, JsonElement Expected) ReadCases(JsonElement root, string patternName)
    {
        JsonElement inputsElement = root.GetProperty("inputs");
        JsonElement? pattern = null;

        foreach (JsonElement candidate in root.GetProperty("patterns").EnumerateArray())
        {
            if (string.Equals(candidate.GetProperty("name").GetString(), patternName, StringComparison.Ordinal))
            {
                pattern = candidate;
                break;
            }
        }

        if (pattern is null)
        {
            throw new InvalidOperationException("regex-oracle.json has no pattern " + patternName);
        }

        JsonElement expected = pattern.Value.GetProperty("expected");
        if (expected.GetArrayLength() != inputsElement.GetArrayLength())
        {
            throw new InvalidOperationException(
                $"regex-oracle.json pattern {patternName} expected count {expected.GetArrayLength()} does not match input count {inputsElement.GetArrayLength()}");
        }

        string[] inputs = new string[inputsElement.GetArrayLength()];
        int index = 0;
        foreach (JsonElement input in inputsElement.EnumerateArray())
        {
            inputs[index++] = input.GetString()!;
        }

        return (inputs, expected);
    }

    private static string Show(string? value) => value is null
        ? "null"
        : value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal);
}
