using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.DebugCommand;
using Ghcp.Features.SelfcheckCommand;

namespace Ghcp.CodecTests;

public sealed class CliSchemaContractTests
{
    private static readonly string[] NullableInteger = ["integer", "null"];
    private static readonly string[] NullableString = ["string", "null"];

    [Test, Timeout(10_000)]
    public async Task DebugSchemaDistinguishesRequiredAndOptionalFields(CancellationToken ct)
    {
        using JsonDocument schema = await ReadSchemaAsync("debug", ct);
        using JsonDocument oracle = await ReadDebugFixtureAsync("debug-oracle.json", ct);
        JsonElement expected = oracle.RootElement.GetProperty("ghcp");
        string[] required = Strings(expected.GetProperty("requiredFields"));
        string[] optional = Strings(expected.GetProperty("optionalFields"));

        await AssertFieldsAsync(schema.RootElement, required, optional);
        await AssertFieldsAsync(Property(schema.RootElement, "runtime"), Strings(expected.GetProperty("runtimeFields")), []);
        await AssertFieldsAsync(Property(schema.RootElement, "paths"), Strings(expected.GetProperty("pathFields")), []);
        await AssertFieldsAsync(Property(schema.RootElement, "m365"), ["configuredOrder", "lastServingBackend", "backends"], []);
    }

    [Test, Timeout(10_000)]
    public async Task DebugSchemaClosesAvailabilityAndInstallKindEnums(CancellationToken ct)
    {
        using JsonDocument schema = await ReadSchemaAsync("debug", ct);
        using JsonDocument fixture = await ReadDebugFixtureAsync("m365-status-cases.json", ct);
        JsonElement backends = Property(Property(schema.RootElement, "m365"), "backends").GetProperty("items");
        JsonElement availability = Property(backends, "availability");
        JsonElement installKind = Property(Property(backends, "install"), "kind");

        await Assert.That(availability.GetProperty("type").GetString()).IsEqualTo("string");
        await Assert.That(installKind.GetProperty("type").GetString()).IsEqualTo("string");
        await Assert.That(SameNames(Strings(availability.GetProperty("enum")), Strings(fixture.RootElement.GetProperty("availability"))))
            .IsTrue();
        await Assert.That(SameNames(Strings(installKind.GetProperty("enum")), Strings(fixture.RootElement.GetProperty("installKinds"))))
            .IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SelfcheckTokenProbeSchemaHasOptionalCountAndError(CancellationToken ct)
    {
        using JsonDocument schema = await ReadSchemaAsync("selfcheck", ct);
        JsonElement probes = Property(schema.RootElement, "probes");
        await Assert.That(probes.GetProperty("type").GetString()).IsEqualTo("array");
        JsonElement token = probes.GetProperty("items");

        await AssertFieldsAsync(token, ["encoding", "ok"], ["tokenCount", "error"]);
        await Assert.That(Property(token, "encoding").GetProperty("type").GetString()).IsEqualTo("string");
        await Assert.That(Property(token, "ok").GetProperty("type").GetString()).IsEqualTo("boolean");
        await Assert.That(SameNames(Strings(Property(token, "tokenCount").GetProperty("type")), NullableInteger)).IsTrue();
        await Assert.That(SameNames(Strings(Property(token, "error").GetProperty("type")), NullableString)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SelfcheckRuntimeProbeSchemaHasOptionalError(CancellationToken ct)
    {
        using JsonDocument schema = await ReadSchemaAsync("selfcheck", ct);
        JsonElement probes = Property(schema.RootElement, "runtimeProbes");
        await Assert.That(probes.GetProperty("type").GetString()).IsEqualTo("array");
        JsonElement runtime = probes.GetProperty("items");

        await AssertFieldsAsync(runtime, ["name", "ok"], ["error"]);
        await Assert.That(Property(runtime, "name").GetProperty("type").GetString()).IsEqualTo("string");
        await Assert.That(Property(runtime, "ok").GetProperty("type").GetString()).IsEqualTo("boolean");
        await Assert.That(SameNames(Strings(Property(runtime, "error").GetProperty("type")), NullableString)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task BothSchemasRejectAdditionalRootProperties(CancellationToken ct)
    {
        foreach (string name in new[] { "debug", "selfcheck" })
        {
            using JsonDocument schema = await ReadSchemaAsync(name, ct);
            await Assert.That(schema.RootElement.GetProperty("additionalProperties").GetBoolean()).IsFalse().Because(name);
        }
    }

    [Test, Timeout(10_000)]
    public async Task SerializedDebugInfoMatchesSchema(CancellationToken ct)
    {
        using JsonDocument schema = await ReadSchemaAsync("debug", ct);
        using JsonDocument oracle = await ReadDebugFixtureAsync("debug-oracle.json", ct);
        using JsonDocument status = await ReadDebugFixtureAsync("m365-status-cases.json", ct);
        string runtimeName = oracle.RootElement.GetProperty("ghcp").GetProperty("runtimeName").GetString()!;
        var sample = new DebugInfo("1.2.3", new(runtimeName, "1.2.3", "win-x64"),
            new("/app", "/app/config.json", "/app/credentials.json"), true, null, false, false, null,
            new(["winrt", "msal"], null,
            [
                new("winrt", "unavailable", null, new("notApplicable", null, null, null, null), "not supported on this platform"),
                new("msal", "ready", "0.20.7", new("installed", "/app/native/msalruntime.dll", "0.20.7", true, null), null),
            ]));
        using JsonDocument omitted = Serialize(sample);
        using JsonDocument populated = Serialize(sample with
        {
            CredentialError = "credential could not be decrypted",
            GheDomain = "example.test",
        });

        await Assert.That(Validate(omitted.RootElement, schema.RootElement)).IsNull();
        await Assert.That(Validate(populated.RootElement, schema.RootElement)).IsNull();
        await Assert.That(omitted.RootElement.TryGetProperty("credentialError", out _)).IsFalse();
        await Assert.That(omitted.RootElement.TryGetProperty("gheDomain", out _)).IsFalse();
        await Assert.That(populated.RootElement.GetProperty("credentialError").GetString()).IsEqualTo("credential could not be decrypted");
        await Assert.That(populated.RootElement.GetProperty("gheDomain").GetString()).IsEqualTo("example.test");
        await Assert.That(JsonElement.DeepEquals(omitted.RootElement.GetProperty("m365").GetProperty("backends"),
            status.RootElement.GetProperty("backends"))).IsTrue();

        static JsonDocument Serialize(DebugInfo info) => JsonDocument.Parse(
            JsonSerializer.SerializeToUtf8Bytes(info, DebugInfoJsonContext.Default.DebugInfo));
    }

    [Test, Timeout(10_000)]
    public async Task SerializedSelfcheckResultMatchesSchema(CancellationToken ct)
    {
        using JsonDocument schema = await ReadSchemaAsync("selfcheck", ct);
        var sample = new SelfcheckResult(false,
            [new("o200k_base", true, 12), new("cl100k_base", false, Error: "tokenizer failed")],
            [new("server-lifecycle-contract", true), new("m365-installed-runtime-contract", false, "msal: verification failed")], 2);
        using JsonDocument actual = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(sample, SelfcheckJsonContext.Default.SelfcheckResult));

        await AssertFieldsAsync(schema.RootElement, ["ok", "probes", "runtimeProbes", "failedCount"], []);
        await Assert.That(Validate(actual.RootElement, schema.RootElement)).IsNull();
        await Assert.That(actual.RootElement.GetProperty("failedCount").GetInt32()).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task SchemasUseTwoSpaceLfUtf8WithFinalNewlineAndNoBom(CancellationToken ct)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        foreach (string name in new[] { "debug", "selfcheck" })
        {
            byte[] bytes = await File.ReadAllBytesAsync(SchemaPath(name), ct);
            string actual = utf8.GetString(bytes);
            using JsonDocument schema = JsonDocument.Parse(bytes);
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, IndentSize = 2, NewLine = "\n" }))
            {
                schema.RootElement.WriteTo(writer);
            }

            string expected = utf8.GetString(buffer.WrittenSpan) + "\n";
            await Assert.That(actual).IsEqualTo(expected).Because(name);
        }
    }

    private static async Task AssertFieldsAsync(JsonElement schema, string[] required, string[] optional)
    {
        await Assert.That(schema.GetProperty("type").GetString()).IsEqualTo("object");
        await Assert.That(SameNames(Strings(schema.GetProperty("required")), required)).IsTrue().Because("required fields");
        IEnumerable<string> fields = schema.GetProperty("properties").EnumerateObject().Select(static property => property.Name);
        await Assert.That(SameNames(fields, required.Concat(optional))).IsTrue().Because("all fields");
    }

    private static bool SameNames(IEnumerable<string> actual, IEnumerable<string> expected) =>
        actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    // The checked-in schemas use only this subset of JSON Schema for the serialized instances.
    private static string? Validate(JsonElement value, JsonElement schema, string path = "$")
    {
        JsonElement type = schema.GetProperty("type");
        bool matches = type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Any(option => MatchesType(value, option.GetString()!))
            : MatchesType(value, type.GetString()!);
        if (!matches)
        {
            return $"{path}: {value.ValueKind} does not match {type.GetRawText()}";
        }

        if (schema.TryGetProperty("enum", out JsonElement choices) &&
            !choices.EnumerateArray().Any(choice => JsonElement.DeepEquals(choice, value)))
        {
            return $"{path}: {value.GetRawText()} is not an enum value";
        }

        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out JsonElement items))
        {
            int index = 0;
            foreach (JsonElement element in value.EnumerateArray())
            {
                if (Validate(element, items, $"{path}[{index++}]") is { } error)
                {
                    return error;
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonElement field in schema.GetProperty("required").EnumerateArray())
            {
                if (!value.TryGetProperty(field.GetString()!, out _))
                {
                    return $"{path}: {field.GetString()} is required";
                }
            }

            JsonElement properties = schema.GetProperty("properties");
            foreach (JsonProperty property in value.EnumerateObject())
            {
                string propertyPath = $"{path}.{property.Name}";
                if (properties.TryGetProperty(property.Name, out JsonElement propertyRule))
                {
                    if (Validate(property.Value, propertyRule, propertyPath) is { } error)
                    {
                        return error;
                    }
                }
                else if (!schema.GetProperty("additionalProperties").GetBoolean())
                {
                    return $"{propertyPath}: additional property";
                }
            }
        }

        return null;
    }

    private static bool MatchesType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => throw new InvalidDataException($"Unsupported schema type: {type}"),
    };

    private static JsonElement Property(JsonElement schema, string name) => schema.GetProperty("properties").GetProperty(name);

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(static item => item.GetString()!)];

    private static string SchemaPath(string name) => Path.Combine(CliOpsProvenanceTests.RepositoryRoot(), "contract", "cli", $"{name}.schema.json");

    private static async Task<JsonDocument> ReadSchemaAsync(string name, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(SchemaPath(name), ct));

    private static async Task<JsonDocument> ReadDebugFixtureAsync(string name, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DebugCommand", name), ct));
}
