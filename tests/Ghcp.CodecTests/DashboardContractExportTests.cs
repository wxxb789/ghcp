using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.DashboardContract;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardContractExportTests
{
    private const string Fixture = "DashboardContract/contract-cases.json";

    private static async Task<JsonDocument> FixtureAsync(CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(DashboardContractEvidence.FixturePath(Fixture), ct));

    private static JsonDocument Schema(string fileName) =>
        JsonDocument.Parse(File.ReadAllBytes(DashboardContractEvidence.SchemaPath(fileName)));

    private static string[] Strings(JsonElement element) =>
        [.. element.EnumerateArray().Select(static item => item.GetString()!)];

    private static string[] StringsIncludingNull(JsonElement element) =>
        [.. element.EnumerateArray().Select(static item =>
            item.ValueKind == JsonValueKind.Null ? "null" : item.GetString()!)];

    private static async Task AssertStringsAsync(string[] actual, string[] expected, string because)
    {
        await Assert.That(actual.SequenceEqual(expected)).IsTrue().Because(because + ": " + string.Join(", ", actual));
    }

    private static async Task AssertStringsAsync(JsonElement element, params string[] expected) =>
        await AssertStringsAsync(Strings(element), expected, "enum/required");

    private static JsonElement Resolve(JsonElement root, string path)
    {
        JsonElement current = root;
        foreach (string raw in path.Split('.'))
        {
            string segment = raw;
            bool array = segment.EndsWith("[]", StringComparison.Ordinal);
            if (array)
            {
                segment = segment[..^2];
            }

            current = current.GetProperty("properties").GetProperty(segment);
            if (array)
            {
                current = current.GetProperty("items");
            }
        }

        return current;
    }

    private static JsonElement SchemaRow(JsonDocument fixture, string file)
    {
        foreach (JsonElement row in fixture.RootElement.GetProperty("schemas").EnumerateArray())
        {
            if (string.Equals(row.GetProperty("file").GetString(), file, StringComparison.Ordinal))
            {
                return row;
            }
        }

        throw new InvalidOperationException("missing schema row " + file);
    }

    [Test]
    public async Task CheckedInSetIsExactTenFiles(CancellationToken ct)
    {
        string root = DashboardContractEvidence.Root();
        string directory = Path.Combine(root, DashboardContractEvidence.SchemaRoot);
        string[] files = [.. Directory.EnumerateFiles(directory)
            .Select(Path.GetFileName)
            .OrderBy(static name => name, StringComparer.Ordinal)!];
        string[] expected = [.. DashboardContractCatalog.Entries
            .Select(static entry => entry.FileName)
            .OrderBy(static name => name, StringComparer.Ordinal)];
        await Assert.That(files.Length).IsEqualTo(10);
        await Assert.That(files.SequenceEqual(expected)).IsTrue().Because(string.Join(", ", files));
        await Assert.That(DashboardContractCatalog.Entries.Count).IsEqualTo(10);
        await Assert.That(files).DoesNotContain("dashboard-m365.schema.json");
        await Task.CompletedTask;
    }

    [Test]
    public async Task ExportIsDeterministicAndFormatted(CancellationToken ct)
    {
        IReadOnlyList<(string FileName, byte[] Bytes)> first = DashboardContractSchemaExporter.ExportAll();
        IReadOnlyList<(string FileName, byte[] Bytes)> second = DashboardContractSchemaExporter.ExportAll();
        await Assert.That(first.Count).IsEqualTo(10);
        for (int index = 0; index < first.Count; index++)
        {
            await Assert.That(first[index].FileName).IsEqualTo(second[index].FileName);
            await Assert.That(first[index].Bytes.AsSpan().SequenceEqual(second[index].Bytes)).IsTrue();
            byte[] bytes = first[index].Bytes;
            await Assert.That(bytes.Length > 0 && !(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)).IsTrue();
            string text = Encoding.UTF8.GetString(bytes);
            await Assert.That(text.Contains('\r')).IsFalse();
            await Assert.That(text.EndsWith('\n')).IsTrue();
            await Assert.That(text.Contains("\n  \"$schema\": \"", StringComparison.Ordinal)).IsTrue();
            await Assert.That(text.Contains("\n\t", StringComparison.Ordinal)).IsFalse();
            await Assert.That(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(DashboardContractEvidence.SchemaPath(first[index].FileName)))).IsTrue()
                .Because(first[index].FileName);
        }

        string temp = Directory.CreateTempSubdirectory("ghcp-contract-export-").FullName;
        try
        {
            IReadOnlyList<string> written = DashboardContractSchemaWriter.WriteAll(DashboardContractEvidence.Root(), temp);
            await Assert.That(written.Count).IsEqualTo(10);
            await Assert.That(DashboardContractSchemaWriter.Check(temp)).IsEmpty();
            foreach (string file in written)
            {
                await Assert.That(File.ReadAllBytes(Path.Combine(temp, file)).AsSpan()
                    .SequenceEqual(File.ReadAllBytes(DashboardContractEvidence.SchemaPath(file)))).IsTrue();
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }

        await Task.CompletedTask;
    }

    [Test]
    public async Task EnvelopeAndErrorSchemas(CancellationToken ct)
    {
        using JsonDocument fixture = await FixtureAsync(ct);
        JsonElement dictionary = fixture.RootElement.GetProperty("dictionary");
        string dialect = dictionary.GetProperty("schema").GetString()!;
        int schemaVersion = dictionary.GetProperty("schemaVersionConst").GetInt32();
        string errorType = dictionary.GetProperty("errorTypeConst").GetString()!;

        using (JsonDocument envelope = Schema("dashboard-envelope.schema.json"))
        {
            JsonElement root = envelope.RootElement;
            await Assert.That(root.GetProperty("$schema").GetString()).IsEqualTo(dialect);
            await Assert.That(root.GetProperty("title").GetString()).IsEqualTo("dashboard-envelope.schema");
            await AssertStringsAsync(root.GetProperty("required"), "schemaVersion", "generatedAt");
            JsonElement version = root.GetProperty("properties").GetProperty("schemaVersion");
            await Assert.That(version.GetProperty("const").GetInt32()).IsEqualTo(schemaVersion);
            await Assert.That(root.GetProperty("properties").GetProperty("generatedAt").GetProperty("type").GetString())
                .IsEqualTo("string");
        }

        using (JsonDocument error = Schema("dashboard-error.schema.json"))
        {
            JsonElement root = error.RootElement;
            await Assert.That(root.GetProperty("$schema").GetString()).IsEqualTo(dialect);
            await Assert.That(root.GetProperty("title").GetString()).IsEqualTo("dashboard-error.schema");
            await AssertStringsAsync(root.GetProperty("required"), "error");
            JsonElement body = root.GetProperty("properties").GetProperty("error");
            await AssertStringsAsync(body.GetProperty("required"), "message", "type");
            await Assert.That(body.GetProperty("properties").GetProperty("type").GetProperty("const").GetString())
                .IsEqualTo(errorType);
            await Assert.That(body.GetProperty("properties").GetProperty("message").GetProperty("type").GetString())
                .IsEqualTo("string");
        }

        await Task.CompletedTask;
    }

    [Test]
    public async Task OverviewAndRequestsSchemas(CancellationToken ct)
    {
        using JsonDocument fixture = await FixtureAsync(ct);
        JsonElement dictionary = fixture.RootElement.GetProperty("dictionary");
        foreach (string file in new[] { "dashboard-overview.schema.json", "dashboard-requests.schema.json" })
        {
            JsonElement row = SchemaRow(fixture, file);
            using JsonDocument schema = Schema(file);
            JsonElement root = schema.RootElement;
            await Assert.That(root.GetProperty("$schema").GetString()).IsEqualTo(dictionary.GetProperty("schema").GetString());
            await Assert.That(root.GetProperty("title").GetString()).IsEqualTo(row.GetProperty("title").GetString());
            await Assert.That(Strings(root.GetProperty("required")).SequenceEqual(Strings(row.GetProperty("required")))).IsTrue()
                .Because(file);
            JsonElement properties = root.GetProperty("properties");
            string[] actualProperties = [.. properties.EnumerateObject().Select(static property => property.Name)];
            await Assert.That(actualProperties.SequenceEqual(Strings(row.GetProperty("properties")))).IsTrue()
                .Because(file);
        }

        using (JsonDocument overview = Schema("dashboard-overview.schema.json"))
        {
            JsonElement root = overview.RootElement;
            await AssertStringsAsync(root.GetProperty("properties").GetProperty("status").GetProperty("enum"),
                "ok", "degraded");
            await AssertStringsAsync(Resolve(root, "auth.github.status").GetProperty("enum"),
                "ok", "unknown", "missing", "not_applicable");
            await AssertStringsAsync(Resolve(root, "auth.copilot.status").GetProperty("enum"),
                "ok", "degraded", "missing");
            await AssertStringsAsync(Resolve(root, "quota.status").GetProperty("enum"),
                "ok", "stale", "unavailable", "not_applicable");
        }

        using (JsonDocument requests = Schema("dashboard-requests.schema.json"))
        {
            JsonElement root = requests.RootElement;
            JsonElement path = Resolve(root, "active[].path");
            string[] paths = StringsIncludingNull(path.GetProperty("enum")).Where(static value => value != "null").ToArray();
            await AssertStringsAsync(paths, Strings(dictionary.GetProperty("observedPaths")), "observed paths");
            JsonElement state = Resolve(root, "active[].state");
            await AssertStringsAsync(Strings(state.GetProperty("enum")),
                Strings(dictionary.GetProperty("observedRequestStates")), "observed states");
            await Assert.That(root.GetProperty("properties").GetProperty("recent").GetProperty("items").GetProperty("$ref").GetString())
                .IsEqualTo("#/properties/active/items");
            await Assert.That(root.GetProperty("properties").GetProperty("effectCounts")
                .GetProperty("additionalProperties").GetProperty("type").GetString()).IsEqualTo("integer");
        }

        await Task.CompletedTask;
    }

    [Test]
    public async Task ModelsAndBehaviorSchemas(CancellationToken ct)
    {
        using JsonDocument fixture = await FixtureAsync(ct);
        foreach (string file in new[] { "dashboard-models.schema.json", "dashboard-behavior.schema.json" })
        {
            JsonElement row = SchemaRow(fixture, file);
            using JsonDocument schema = Schema(file);
            JsonElement root = schema.RootElement;
            await Assert.That(root.GetProperty("title").GetString()).IsEqualTo(row.GetProperty("title").GetString());
            await Assert.That(Strings(root.GetProperty("required")).SequenceEqual(Strings(row.GetProperty("required")))).IsTrue()
                .Because(file);
            string[] actual = [.. root.GetProperty("properties").EnumerateObject().Select(static property => property.Name)];
            await Assert.That(actual.SequenceEqual(Strings(row.GetProperty("properties")))).IsTrue().Because(file);
        }

        using (JsonDocument models = Schema("dashboard-models.schema.json"))
        {
            JsonElement root = models.RootElement;
            await Assert.That(Resolve(root, "target.name").GetProperty("type").GetString()).IsEqualTo("string");
            await AssertStringsAsync(Resolve(root, "targets[].upstream").GetProperty("enum"),
                "github", "m365");
            await Assert.That(Resolve(root, "models[].effective.chatTokenParameter").GetProperty("type").GetString())
                .IsEqualTo("string");
            await Assert.That(Resolve(root, "models[].upstream.capabilities.limits").GetProperty("type").GetString())
                .IsEqualTo("object");
            await Assert.That(Resolve(root, "models[].upstream.billing.tokenPrices").GetProperty("type").GetString())
                .IsEqualTo("object");
        }

        using (JsonDocument behavior = Schema("dashboard-behavior.schema.json"))
        {
            JsonElement root = behavior.RootElement;
            await Assert.That(Resolve(root, "modelRouting.familyFallbacks.claudeOpus").GetProperty("type").GetString())
                .IsEqualTo("string");
            await Assert.That(Resolve(root, "strategies.messages").GetProperty("type").GetString()).IsEqualTo("array");
            await Assert.That(Resolve(root, "parameterHandling.responsesFilters[]").GetProperty("type").GetString())
                .IsEqualTo("object");
            await Assert.That(Resolve(root, "contextManagement.defaultCompactThreshold").GetProperty("type").GetString())
                .IsEqualTo("integer");
            await Assert.That(Resolve(root, "toolCompatibility.functionApplyPatch").GetProperty("type").GetString())
                .IsEqualTo("boolean");
            await Assert.That(Resolve(root, "effects[].count").GetProperty("type").GetString()).IsEqualTo("integer");
        }

        await Task.CompletedTask;
    }

    [Test]
    public async Task AccountsAuthRefreshRoutingSchemas(CancellationToken ct)
    {
        using JsonDocument fixture = await FixtureAsync(ct);
        JsonElement dictionary = fixture.RootElement.GetProperty("dictionary");
        foreach (string file in new[]
                 {
                     "dashboard-accounts.schema.json",
                     "dashboard-account-authentication.schema.json",
                     "dashboard-account-routing.schema.json",
                     "dashboard-metadata-refresh.schema.json",
                 })
        {
            JsonElement row = SchemaRow(fixture, file);
            using JsonDocument schema = Schema(file);
            JsonElement root = schema.RootElement;
            await Assert.That(root.GetProperty("title").GetString()).IsEqualTo(row.GetProperty("title").GetString());
            await Assert.That(Strings(root.GetProperty("required")).SequenceEqual(Strings(row.GetProperty("required")))).IsTrue()
                .Because(file);
            string[] actual = [.. root.GetProperty("properties").EnumerateObject().Select(static property => property.Name)];
            await Assert.That(actual.SequenceEqual(Strings(row.GetProperty("properties")))).IsTrue().Because(file);
        }

        using (JsonDocument accounts = Schema("dashboard-accounts.schema.json"))
        {
            JsonElement root = accounts.RootElement;
            string[] defs = [.. root.GetProperty("$defs").EnumerateObject().Select(static property => property.Name)];
            await AssertStringsAsync(defs, ["AddAccountBody", "BootstrapRoutingBody", "SetDefaultAccountBody"], "defs");
            JsonElement add = root.GetProperty("$defs").GetProperty("AddAccountBody");
            await AssertStringsAsync(add.GetProperty("required"), "accountName", "hostname");
            await Assert.That(add.GetProperty("properties").GetProperty("gheDomain").GetProperty("type").ValueKind)
                .IsEqualTo(JsonValueKind.Array);
            await AssertStringsAsync(
                Strings(Resolve(root, "accounts[].github.status").GetProperty("enum")),
                ["ok", "unknown", "missing", "not_applicable"],
                "github health statuses");
            await AssertStringsAsync(Strings(Resolve(root, "accounts[].quota.status").GetProperty("enum")),
                Strings(dictionary.GetProperty("metadataStatuses")), "metadata statuses");
        }

        using (JsonDocument auth = Schema("dashboard-account-authentication.schema.json"))
        {
            await AssertStringsAsync(Strings(Resolve(auth.RootElement, "authentication.state").GetProperty("enum")),
                Strings(dictionary.GetProperty("sessionStates")), "session states");
            await Assert.That(Resolve(auth.RootElement, "authentication.authorization.pollIntervalSeconds").GetProperty("type").GetString())
                .IsEqualTo("integer");
        }

        using (JsonDocument refresh = Schema("dashboard-metadata-refresh.schema.json"))
        {
            JsonElement root = refresh.RootElement;
            await AssertStringsAsync(Strings(root.GetProperty("properties").GetProperty("status").GetProperty("enum")),
                Strings(dictionary.GetProperty("refreshStatuses")), "refresh statuses");
            await AssertStringsAsync(Strings(Resolve(root, "accounts[].github.status").GetProperty("enum")),
                Strings(dictionary.GetProperty("metadataStatuses")), "metadata statuses");
            await AssertStringsAsync(Strings(Resolve(root, "accounts[].models.status").GetProperty("enum")),
                Strings(dictionary.GetProperty("metadataStatuses")), "metadata statuses");
            await AssertStringsAsync(Strings(Resolve(root, "accounts[].quota.status").GetProperty("enum")),
                Strings(dictionary.GetProperty("metadataStatuses")), "metadata statuses");
        }

        using (JsonDocument routing = Schema("dashboard-account-routing.schema.json"))
        {
            await Assert.That(Resolve(routing.RootElement, "routingEnabled").GetProperty("type").GetString())
                .IsEqualTo("boolean");
        }

        await Task.CompletedTask;
    }

    [Test]
    public async Task CatalogCoversEveryMonitorAccountRefreshResponseRoot(CancellationToken ct)
    {
        using JsonDocument fixture = await FixtureAsync(ct);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dashboard-envelope.schema.json"] = "DashboardEnvelope",
            ["dashboard-error.schema.json"] = "DashboardErrorBody",
            ["dashboard-overview.schema.json"] = "DashboardOverviewResponse",
            ["dashboard-requests.schema.json"] = "RequestsResponse",
            ["dashboard-models.schema.json"] = "DashboardModelsResponse",
            ["dashboard-behavior.schema.json"] = "BehaviorResponse",
            ["dashboard-accounts.schema.json"] = "DashboardAccountsResponse",
            ["dashboard-account-authentication.schema.json"] = "DashboardAccountAuthenticationResponse",
            ["dashboard-account-routing.schema.json"] = "DashboardRoutingSummaryResponse",
            ["dashboard-metadata-refresh.schema.json"] = "MetadataRefreshResponse",
        };
        await Assert.That(DashboardContractCatalog.Entries.Count).IsEqualTo(expected.Count);
        foreach (DashboardContractEntry entry in DashboardContractCatalog.Entries)
        {
            await Assert.That(entry.RootType.Name).IsEqualTo(expected[entry.FileName]).Because(entry.FileName);
            await Assert.That(entry.RootType.Namespace).StartsWith("Ghcp.");
            await Assert.That(entry.RootType.Name).DoesNotContain("M365");
        }

        foreach (JsonElement row in fixture.RootElement.GetProperty("schemas").EnumerateArray())
        {
            string file = row.GetProperty("file").GetString()!;
            await Assert.That(expected.ContainsKey(file)).IsTrue().Because(file);
            await Assert.That(row.GetProperty("root").GetString()).IsEqualTo(expected[file]).Because(file);
            string stem = Path.GetFileNameWithoutExtension(file);
            await Assert.That(row.GetProperty("title").GetString()).IsEqualTo(stem).Because(file);
        }

        await Task.CompletedTask;
    }

    [Test]
    public async Task CheckModeFailsOnDrift(CancellationToken ct)
    {
        using JsonDocument fixture = await FixtureAsync(ct);
        string source = Path.Combine(DashboardContractEvidence.Root(), DashboardContractEvidence.SchemaRoot);
        string temp = Directory.CreateTempSubdirectory("ghcp-contract-check-").FullName;
        try
        {
            string CopyFresh()
            {
                if (Directory.Exists(temp))
                {
                    Directory.Delete(temp, recursive: true);
                }

                Directory.CreateDirectory(temp);
                foreach (string file in Directory.EnumerateFiles(source, "*.schema.json"))
                {
                    File.Copy(file, Path.Combine(temp, Path.GetFileName(file)));
                }

                return temp;
            }

            CopyFresh();
            await Assert.That(DashboardContractSchemaWriter.Check(temp)).IsEmpty();

            foreach (JsonElement drift in fixture.RootElement.GetProperty("driftCases").EnumerateArray())
            {
                string name = drift.GetProperty("name").GetString()!;
                string file = drift.GetProperty("file").GetString()!;
                CopyFresh();
                string target = Path.Combine(temp, file);
                if (name == "changedField")
                {
                    JsonNode node = JsonNode.Parse(File.ReadAllText(target))!;
                    node[drift.GetProperty("field").GetString()!] = JsonValue.Create(drift.GetProperty("value").GetString());
                    File.WriteAllText(target, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
                else if (name == "missingFile")
                {
                    File.Delete(target);
                }
                else if (name == "extraFile")
                {
                    File.WriteAllText(target, "{}\n");
                }

                byte[] before = File.Exists(target) ? File.ReadAllBytes(target) : [];
                string[] snapshot = [.. Directory.EnumerateFiles(temp).Select(static path => Path.GetFileName(path)!).OrderBy(static value => value)];
                IReadOnlyList<string> driftPaths = DashboardContractSchemaWriter.Check(temp);
                await Assert.That(driftPaths.Contains(file)).IsTrue()
                    .Because($"{name}: {string.Join(", ", driftPaths)}");
                if (name == "changedField")
                {
                    await Assert.That(File.ReadAllBytes(target).AsSpan().SequenceEqual(before)).IsTrue()
                        .Because("check mode must not write");
                }

                string[] after = [.. Directory.EnumerateFiles(temp).Select(static path => Path.GetFileName(path)!).OrderBy(static value => value)];
                await Assert.That(after.SequenceEqual(snapshot)).IsTrue().Because(name);
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }

        string root = DashboardContractEvidence.Root();
        // 0017a adds the ui/ tree and lets UiContract.fs invoke the programmatic TypeScript
        // generator: only the schema exporter and the export tool stay free of pnpm/Node/ui paths.
        string[] scanned =
        [
            "src/Ghcp/Features/DashboardContract/DashboardContractSchemaExporter.cs",
            "src/Ghcp/Features/DashboardContract/DashboardContractSchemaWriter.cs",
            "src/Ghcp/Features/DashboardContract/DashboardContractCatalog.cs",
            "tools/Ghcp.ContractExport/Program.cs",
            "tools/Ghcp.ContractExport/DashboardContractCommand.cs",
        ];
        foreach (string relative in scanned)
        {
            string content = await File.ReadAllTextAsync(Path.Combine(root, relative), ct);
            await Assert.That(content.Contains("pnpm", StringComparison.OrdinalIgnoreCase)).IsFalse().Because(relative);
            await Assert.That(content.Contains("node_modules", StringComparison.OrdinalIgnoreCase)).IsFalse().Because(relative);
            await Assert.That(content.Contains("ui/", StringComparison.Ordinal)).IsFalse().Because(relative);
        }

        string harness = await File.ReadAllTextAsync(Path.Combine(root, ".harness", "UiContract.fs"), ct);
        await Assert.That(harness.Contains("pnpm", StringComparison.Ordinal)).IsTrue()
            .Because("0017a generates contract.generated.ts through pnpm");
        await Assert.That(harness.Contains("contract.generated.ts", StringComparison.Ordinal)).IsTrue()
            .Because("the generator default target is pinned");
    }
}
