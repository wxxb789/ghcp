using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Platform;
using Microsoft.Extensions.Logging;

namespace Ghcp.CodecTests;

public sealed class ConfigFileStoreTests
{
    [Test, Timeout(10_000)]
    public async Task WritesTwoSpaceLfNoTrailingNewline(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"existing":1}""");
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("existing", JsonValue.Create(2), failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"existing\": 2\n}");
    }

    [Test, Timeout(10_000)]
    public async Task NewKeyIsAppendedAfterExistingKeys(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"a":1,"b":2}""");
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("c", JsonValue.Create(3), failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}");
    }

    [Test, Timeout(10_000)]
    public async Task ExistingKeyUpdateKeepsPosition(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"a":1,"b":2,"c":3}""");
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("b", JsonValue.Create(9), failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"a\": 1,\n  \"b\": 9,\n  \"c\": 3\n}");
    }

    [Test, Timeout(10_000)]
    public async Task AbsentUpdateRemovesKey(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"a":1,"b":2}""");
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("a", null, failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"b\": 2\n}");
    }

    [Test, Timeout(10_000)]
    public async Task RemovingLastKeyWritesEmptyObject(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"a":1}""");
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("a", null, failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo("{}");
    }

    [Test, Timeout(10_000)]
    public async Task UnknownLexemesAndEscapesArePreserved(CancellationToken ct)
    {
        const string input =
            """{"num":1.0,"exp":1e2,"exp2":1E+2,"big":12345678901234567890,"esc":"\u00e9\/","raw":"é","nested":{"b":true,"a":[1, 2 , null]},"gheDomain":"old"}""";
        using ConfigSandbox sandbox = ConfigSandbox.Text(input);
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("gheDomain", JsonValue.Create("company.ghe.com"), failOnReadError: true, ct);

        const string expected =
            "{\n"
            + "  \"num\": 1.0,\n"
            + "  \"exp\": 1e2,\n"
            + "  \"exp2\": 1E+2,\n"
            + "  \"big\": 12345678901234567890,\n"
            + "  \"esc\": \"\\u00e9\\/\",\n"
            + "  \"raw\": \"é\",\n"
            + "  \"nested\": {\"b\":true,\"a\":[1, 2 , null]},\n"
            + "  \"gheDomain\": \"company.ghe.com\"\n"
            + "}";
        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task IntegerLikeKeyOrderIsPreserved(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"10":"ten","2":"two","a":"a"}""");
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("a", JsonValue.Create("b"), failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"10\": \"ten\",\n  \"2\": \"two\",\n  \"a\": \"b\"\n}");
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateKeysCollapseToFirstPositionWithLastValue(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"a":1,"b":2,"a":3}""");
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("b", JsonValue.Create(4), failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"a\": 3,\n  \"b\": 4\n}");
    }

    [Test, Timeout(10_000)]
    public async Task UpdatedAccountRoutingSerializesCanonicalKeyOrder(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text(
            """{"before":"x","accountRouting":{"defaultAccount":"a","baseHostname":"old.localhost","hostnames":{}},"after":1}""");
        ConfigFileStore store = CreateStore(sandbox, out _);
        var updated = new JsonObject
        {
            ["baseHostname"] = "localhost",
            ["defaultAccount"] = "default",
            ["hostnames"] = new JsonObject { ["default-account.localhost"] = "default" },
        };

        await store.WriteFieldAsync("accountRouting", updated, failOnReadError: true, ct);

        string expected =
            "{\n"
            + "  \"before\": \"x\",\n"
            + "  \"accountRouting\": {\n"
            + "    \"baseHostname\": \"localhost\",\n"
            + "    \"defaultAccount\": \"default\",\n"
            + "    \"hostnames\": {\n"
            + "      \"default-account.localhost\": \"default\"\n"
            + "    }\n"
            + "  },\n"
            + "  \"after\": 1\n"
            + "}";
        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo(expected);
        await Assert.That(store.Current.AccountRouting?.BaseHostname).IsEqualTo("localhost");
    }

    [Test, Timeout(10_000)]
    public async Task UpdateExceptionLeavesFileUnchanged(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"keep":true}""");
        var logger = new ConfigFileStoreRecordingLogger();
        ConfigFileStore store = CreateStore(sandbox, out _, logger);
        byte[] before = await File.ReadAllBytesAsync(sandbox.ConfigPath, ct);

        InvalidOperationException? caught = null;
        try
        {
            await store.UpdateFieldAsync(
                "a",
                _ => throw new InvalidOperationException("boom"),
                failOnReadError: true,
                ct);
        }
        catch (InvalidOperationException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message).IsEqualTo("boom");
        await Assert.That((await File.ReadAllBytesAsync(sandbox.ConfigPath, ct)).AsSpan().SequenceEqual(before)).IsTrue();
        await Assert.That(logger.Messages).Contains("Failed to write config.json: boom");
    }

    [Test, Timeout(10_000)]
    public async Task MissingFileStartsFreshWithoutWarning(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Missing();
        ConfigFileStore store = CreateStore(sandbox, out List<string> warnings);

        await store.WriteFieldAsync("gheDomain", JsonValue.Create("company.ghe.com"), failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"gheDomain\": \"company.ghe.com\"\n}");
        await Assert.That(warnings).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyWhitespaceAndBomOnlyStartFresh(CancellationToken ct)
    {
        foreach (ConfigSandbox sandbox in new[]
        {
            ConfigSandbox.Text(string.Empty),
            ConfigSandbox.Text("  \n\t "),
            ConfigSandbox.Text(string.Empty, bom: true),
        })
        {
            using (sandbox)
            {
                ConfigFileStore store = CreateStore(sandbox, out List<string> warnings);

                await store.WriteFieldAsync("gheDomain", JsonValue.Create("company.ghe.com"), failOnReadError: true, ct);

                await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
                    .IsEqualTo("{\n  \"gheDomain\": \"company.ghe.com\"\n}");
                await Assert.That(warnings).IsEmpty();
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task MalformedJsonWithFailOnReadErrorThrows(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("{bad");
        ConfigFileStore store = CreateStore(sandbox, out _);
        byte[] before = await File.ReadAllBytesAsync(sandbox.ConfigPath, ct);

        ConfigFileStoreException? caught = null;
        try
        {
            await store.WriteFieldAsync("a", JsonValue.Create(1), failOnReadError: true, ct);
        }
        catch (ConfigFileStoreException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.Message.StartsWith("Could not read existing config.json: ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(caught.Message.EndsWith('.')).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(sandbox.ConfigPath, ct)).AsSpan().SequenceEqual(before)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task NonObjectWithFailOnReadErrorThrows(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("[1,2]");
        ConfigFileStore store = CreateStore(sandbox, out _);

        ConfigFileStoreException? caught = null;
        try
        {
            await store.WriteFieldAsync("a", JsonValue.Create(1), failOnReadError: true, ct);
        }
        catch (ConfigFileStoreException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message).IsEqualTo("Could not read existing config.json: config.json is not a JSON object.");
        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo("[1,2]");
    }

    [Test, Timeout(10_000)]
    public async Task UnreadableWithFailOnReadErrorThrows(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"a":1}""");
        var failing = new UnreadableFileStore();
        var logger = new ConfigFileStoreRecordingLogger();
        var store = new ConfigFileStore(
            sandbox.ConfigPath,
            failing,
            _ => { },
            logger);

        ConfigFileStoreException? caught = null;
        try
        {
            await store.WriteFieldAsync("a", JsonValue.Create(2), failOnReadError: true, ct);
        }
        catch (ConfigFileStoreException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message).IsEqualTo("Could not read existing config.json: read boom.");
        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo("{\"a\":1}");
        await Assert.That(logger.Messages)
            .Contains("Failed to write config.json: Could not read existing config.json: read boom.");
    }

    [Test, Timeout(10_000)]
    public async Task MalformedWithoutFailOnReadErrorWarnsAndStartsFresh(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("{bad");
        ConfigFileStore store = CreateStore(sandbox, out List<string> warnings);

        await store.WriteFieldAsync("gheDomain", JsonValue.Create("company.ghe.com"), failOnReadError: false, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"gheDomain\": \"company.ghe.com\"\n}");
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].StartsWith("Could not read existing config.json: ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].EndsWith(". Starting fresh.", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task BomIsStrippedAndNotRewritten(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"a":1}""", bom: true);
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("a", JsonValue.Create(2), failOnReadError: true, ct);

        byte[] bytes = await File.ReadAllBytesAsync(sandbox.ConfigPath, ct);
        await Assert.That(bytes[0]).IsEqualTo((byte)'{');
        await Assert.That(Encoding.UTF8.GetString(bytes)).IsEqualTo("{\n  \"a\": 2\n}");
    }

    [Test, Timeout(10_000)]
    public async Task InvalidUtf8IsReplaced(CancellationToken ct)
    {
        byte[] initial = [.. "{\"a\":\""u8, 0xFF, .. "\"}"u8];
        using ConfigSandbox sandbox = new(initial);
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.WriteFieldAsync("b", JsonValue.Create(1), failOnReadError: true, ct);

        string expected = "{\n  \"a\": \"\uFFFD\",\n  \"b\": 1\n}";
        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task DepthOver1024IsReadError(CancellationToken ct)
    {
        string deep = "{\"a\":" + new string('[', 1025) + new string(']', 1025) + "}";
        using ConfigSandbox sandbox = ConfigSandbox.Text(deep);
        ConfigFileStore store = CreateStore(sandbox, out _);

        ConfigFileStoreException? caught = null;
        try
        {
            await store.WriteFieldAsync("b", JsonValue.Create(1), failOnReadError: true, ct);
        }
        catch (ConfigFileStoreException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.Message.StartsWith("Could not read existing config.json: ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo(deep);
    }

    [Test, Timeout(10_000)]
    public async Task ConcurrentUpdatesAreSerializedThroughTheGate(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Missing();
        var gated = new GatedFileStore();
        ConfigFileStore firstStore = CreateStore(sandbox, gated);
        ConfigFileStore secondStore = CreateStore(sandbox, gated);

        Task first = firstStore.WriteFieldAsync("a", JsonValue.Create(1), failOnReadError: true, ct);
        await gated.FirstWriteEntered.Task;
        Task second = secondStore.WriteFieldAsync("b", JsonValue.Create(2), failOnReadError: true, ct);

        await Assert.That(second.IsCompleted).IsFalse();
        gated.Release.TrySetResult();

        await Task.WhenAll(first, second);
        await Assert.That(gated.WriteCount).IsEqualTo(2);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(sandbox.ConfigPath, ct));
        await Assert.That(document.RootElement.GetProperty("a").GetInt32()).IsEqualTo(1);
        await Assert.That(document.RootElement.GetProperty("b").GetInt32()).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task OwnerOnlyStoreFailedWriteLeavesOldBytes(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"keep":1}""");
        var failing = new FailingWriteFileStore();
        var logger = new ConfigFileStoreRecordingLogger();
        var store = new ConfigFileStore(sandbox.ConfigPath, failing, _ => { }, logger);
        GhcpConfigFile beforeSnapshot = store.Current;

        IOException? caught = null;
        try
        {
            await store.WriteFieldAsync("a", JsonValue.Create(2), failOnReadError: true, ct);
        }
        catch (IOException ex)
        {
            caught = ex;
        }

        await Assert.That(caught?.Message).IsEqualTo("write boom");
        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct)).IsEqualTo("{\"keep\":1}");
        await Assert.That(ReferenceEquals(store.Current, beforeSnapshot)).IsTrue();
        await Assert.That(logger.Messages).Contains("Failed to write config.json: write boom");
    }

    [Test, Timeout(10_000)]
    public async Task UpdateReceivesRawStoredValueOrNull(CancellationToken ct)
    {
        using ConfigSandbox sandbox = ConfigSandbox.Text("""{"num":1.50,"obj":{"x":1}}""");
        var plain = new PlainFileStore();
        var store = new ConfigFileStore(sandbox.ConfigPath, plain, _ => { });
        string? objRaw = null;
        string? numRaw = null;
        bool absentWasNull = false;

        await store.UpdateFieldAsync(
            "obj",
            stored =>
            {
                objRaw = stored?.GetRawText();
                return JsonValue.Create("new");
            },
            failOnReadError: true,
            ct);
        await store.UpdateFieldAsync(
            "num",
            stored =>
            {
                numRaw = stored?.GetRawText();
                return JsonValue.Create("kept");
            },
            failOnReadError: true,
            ct);
        await store.UpdateFieldAsync(
            "missing",
            stored =>
            {
                absentWasNull = stored is null;
                return null;
            },
            failOnReadError: true,
            ct);

        await Assert.That(objRaw).IsEqualTo("{\"x\":1}");
        await Assert.That(numRaw).IsEqualTo("1.50");
        await Assert.That(absentWasNull).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey(CancellationToken ct)
    {
        const string input =
            """{"before":1,"m365":{"account":"old@example.test","endpoint":"https://loki.delve.office.com/api/v1/llmapi","futureKey":{"nested":true,"list":[1,2]}},"after":2}""";
        using ConfigSandbox sandbox = ConfigSandbox.Text(input);
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.UpdateM365Async(
            new M365ConfigUpdate
            {
                HasAccount = true,
                Account = "new@example.test",
                HasEndpoint = true,
                Endpoint = new Uri("https://df.loki.delve.office.com/api/v1/llmapi"),
                HasEndpoints = true,
                Endpoints =
                [
                    new Uri("https://loki.delve.office.com/api/v1/llmapi"),
                    new Uri("https://df.loki.delve.office.com/api/v1/llmapi"),
                    new Uri("https://loki.delve.office.com/api/v1/llmapi"),
                ],
                HasAuthBackends = true,
                AuthBackends = ["winrt", "msal"],
            },
            failOnReadError: true,
            ct);

        string text = await File.ReadAllTextAsync(sandbox.ConfigPath, ct);
        const string expected =
            "{\n"
            + "  \"before\": 1,\n"
            + "  \"m365\": {\n"
            + "    \"account\": \"new@example.test\",\n"
            + "    \"endpoint\": \"https://df.loki.delve.office.com/api/v1/llmapi\",\n"
            + "    \"futureKey\": {\n"
            + "      \"nested\": true,\n"
            + "      \"list\": [\n"
            + "        1,\n"
            + "        2\n"
            + "      ]\n"
            + "    },\n"
            + "    \"endpoints\": [\n"
            + "      \"https://loki.delve.office.com/api/v1/llmapi\",\n"
            + "      \"https://df.loki.delve.office.com/api/v1/llmapi\"\n"
            + "    ],\n"
            + "    \"authBackends\": [\n"
            + "      \"winrt\",\n"
            + "      \"msal\"\n"
            + "    ]\n"
            + "  },\n"
            + "  \"after\": 2\n"
            + "}";
        await Assert.That(text).IsEqualTo(expected);
        M365Config? parsed = store.Current.M365;
        await Assert.That(parsed).IsNotNull();
        await Assert.That(parsed!.Account).IsEqualTo("new@example.test");
        await Assert.That(parsed.Endpoint?.AbsoluteUri).IsEqualTo("https://df.loki.delve.office.com/api/v1/llmapi");
        await Assert.That(parsed.Endpoints).IsNotNull();
        await Assert.That(parsed.Endpoints!.Count).IsEqualTo(2);
        await Assert.That(parsed.AuthBackends is not null && parsed.AuthBackends.SequenceEqual(["winrt", "msal"])).IsTrue();
        await Assert.That(parsed.Extensions.ContainsKey("futureKey")).IsTrue();
        await Assert.That(parsed.Extensions["futureKey"].ValueKind).IsEqualTo(JsonValueKind.Object);
        await Assert.That(parsed.Extensions["futureKey"].GetProperty("nested").GetBoolean()).IsTrue();
        await Assert.That(parsed.Extensions["futureKey"].GetProperty("list").GetArrayLength()).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey(CancellationToken ct)
    {
        const string input =
            """{"keep":1,"m365":{"account":"old@example.test","upn":"old@example.test","endpoint":"https://loki.delve.office.com/api/v1/llmapi","futureKey":{"x":1}}}""";
        using ConfigSandbox sandbox = ConfigSandbox.Text(input);
        ConfigFileStore store = CreateStore(sandbox, out _);

        await store.UpdateM365Async(
            new M365ConfigUpdate
            {
                HasAccount = true,
                Account = null,
                HasUpn = true,
                Upn = null,
            },
            failOnReadError: true,
            ct);

        string text = await File.ReadAllTextAsync(sandbox.ConfigPath, ct);
        using (JsonDocument document = JsonDocument.Parse(text))
        {
            JsonElement m365 = document.RootElement.GetProperty("m365");
            await Assert.That(m365.TryGetProperty("account", out _)).IsFalse();
            await Assert.That(m365.TryGetProperty("upn", out _)).IsFalse();
            await Assert.That(m365.GetProperty("futureKey").GetProperty("x").GetInt32()).IsEqualTo(1);
        }

        M365Config? cleared = store.Current.M365;
        await Assert.That(cleared).IsNotNull();
        await Assert.That(cleared!.Account).IsNull();
        await Assert.That(cleared.Upn).IsNull();
        await Assert.That(cleared.Extensions.ContainsKey("futureKey")).IsTrue();

        await store.UpdateM365Async(null, failOnReadError: true, ct);

        await Assert.That(await File.ReadAllTextAsync(sandbox.ConfigPath, ct))
            .IsEqualTo("{\n  \"keep\": 1\n}");
        await Assert.That(store.Current.M365).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task M365UpdateValidatesMergedConfigAndLeavesFileUnchanged(CancellationToken ct)
    {
        const string input = """{"m365":{"account":"old@example.test","futureKey":{"keep":true}}}""";
        using ConfigSandbox sandbox = ConfigSandbox.Text(input);
        ConfigFileStore store = CreateStore(sandbox, out _);
        byte[] before = await File.ReadAllBytesAsync(sandbox.ConfigPath, ct);

        ConfigFieldException? endpointError = null;
        try
        {
            await store.UpdateM365Async(
                new M365ConfigUpdate
                {
                    HasEndpoint = true,
                    Endpoint = new Uri("http://evil.example/v1"),
                },
                failOnReadError: true,
                ct);
        }
        catch (ConfigFieldException ex)
        {
            endpointError = ex;
        }

        await Assert.That(endpointError).IsNotNull();
        await Assert.That(endpointError!.Message.StartsWith("config.json m365 is invalid: ", StringComparison.Ordinal)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(sandbox.ConfigPath, ct)).AsSpan().SequenceEqual(before)).IsTrue();

        ConfigFieldException? backendError = null;
        try
        {
            await store.UpdateM365Async(
                new M365ConfigUpdate
                {
                    HasAuthBackends = true,
                    AuthBackends = ["bogus"],
                },
                failOnReadError: true,
                ct);
        }
        catch (ConfigFieldException ex)
        {
            backendError = ex;
        }

        await Assert.That(backendError).IsNotNull();
        await Assert.That(backendError!.Message).IsEqualTo(
            "config.json m365 is invalid: m365.authBackends accepts only winrt and msal, in lowercase and without whitespace.");
        await Assert.That((await File.ReadAllBytesAsync(sandbox.ConfigPath, ct)).AsSpan().SequenceEqual(before)).IsTrue();

        using ConfigSandbox invalidStored = ConfigSandbox.Text("""{"m365":{"account":123}}""");
        ConfigFileStore invalidStore = CreateStore(invalidStored, out _);
        byte[] invalidBefore = await File.ReadAllBytesAsync(invalidStored.ConfigPath, ct);
        ConfigFieldException? storedError = null;
        try
        {
            await invalidStore.UpdateM365Async(
                new M365ConfigUpdate { HasUpn = true, Upn = "upn@example.test" },
                failOnReadError: true,
                ct);
        }
        catch (ConfigFieldException ex)
        {
            storedError = ex;
        }

        await Assert.That(storedError).IsNotNull();
        await Assert.That(storedError!.Message.StartsWith("config.json m365 is invalid: ", StringComparison.Ordinal)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(invalidStored.ConfigPath, ct)).AsSpan().SequenceEqual(invalidBefore)).IsTrue();
    }

    private static ConfigFileStore CreateStore(
        ConfigSandbox sandbox,
        out List<string> warnings,
        ConfigFileStoreRecordingLogger? logger = null)
    {
        var collected = new List<string>();
        warnings = collected;
        return new ConfigFileStore(
            sandbox.ConfigPath,
            new PlainFileStore(),
            warning => collected.Add(warning),
            logger);
    }

    private static ConfigFileStore CreateStore(ConfigSandbox sandbox, GatedFileStore store) =>
        new(sandbox.ConfigPath, store, _ => { });

    private sealed class ConfigFileStoreRecordingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private sealed class UnreadableFileStore : IOwnerOnlyFileStore
    {
        public void EnsureDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

        public Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken) =>
            Task.FromException<byte[]?>(new IOException("read boom"));

        public Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<bool> TryWriteAtomicallyIfAbsentAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FailingWriteFileStore : IOwnerOnlyFileStore
    {
        private readonly PlainFileStore _inner = new();

        public void EnsureDirectory(string directoryPath) => _inner.EnsureDirectory(directoryPath);

        public Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken) =>
            _inner.ReadAllBytesAsync(filePath, onRepairWarning, cancellationToken);

        public Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("write boom"));

        public Task<bool> TryWriteAtomicallyIfAbsentAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken) =>
            _inner.TryWriteAtomicallyIfAbsentAsync(filePath, writeContent, cancellationToken);

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken) =>
            _inner.DeleteIfExistsAsync(filePath, cancellationToken);
    }

    private sealed class GatedFileStore : IOwnerOnlyFileStore
    {
        private readonly PlainFileStore _inner = new();
        private int _writeCount;
        private int _gateArmed = 1;

        public TaskCompletionSource FirstWriteEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int WriteCount => Volatile.Read(ref _writeCount);

        public void EnsureDirectory(string directoryPath) => _inner.EnsureDirectory(directoryPath);

        public Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken cancellationToken) =>
            _inner.ReadAllBytesAsync(filePath, onRepairWarning, cancellationToken);

        public async Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken)
        {
            int count = Interlocked.Increment(ref _writeCount);
            if (count == 1 && Interlocked.Exchange(ref _gateArmed, 0) == 1)
            {
                FirstWriteEntered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            await _inner.WriteAtomicallyAsync(filePath, writeContent, cancellationToken);
        }

        public Task<bool> TryWriteAtomicallyIfAbsentAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken cancellationToken) =>
            _inner.TryWriteAtomicallyIfAbsentAsync(filePath, writeContent, cancellationToken);

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken) =>
            _inner.DeleteIfExistsAsync(filePath, cancellationToken);
    }
}
