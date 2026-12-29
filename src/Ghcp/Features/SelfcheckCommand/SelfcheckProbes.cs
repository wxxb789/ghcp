using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Credential = Ghcp.Features.M365BrokerCredential.M365BrokerCredential;

namespace Ghcp.Features.SelfcheckCommand;

/// <summary>
/// The two tokenizer probes and the seven runtime probes. Each is self-contained and returns a bounded,
/// token-free error so one failure never prevents the later probes from running.
/// </summary>
public static class SelfcheckProbes
{
    public const string ProbeText = "ghcp selfcheck: probe text for tokenizer chunk load";

    public const string ManifestResourceName = "dashboard/manifest.json";

    private const int ErrorLimit = 400;

    private static readonly string[] Encodings = ["o200k_base", "cl100k_base"];

    public static IReadOnlyList<string> ProbedEncodings => Encodings;

    public static SelfcheckResult.TokenProbe Token(string encoding)
    {
        try
        {
            byte[] body = Encoding.UTF8.GetBytes(
                "{\"model\":\"gpt-4o\",\"messages\":[{\"role\":\"user\",\"content\":\""
                + ProbeText
                + "\"}]}");
            TokenCountResult result = TokenCounter.Count(new TokenCountParameters(body, "gpt-4o")
            {
                RequestedEncoding = encoding,
            });
            return TokenProbeResult(encoding, result.InputTokens);
        }
        catch (Exception exception)
        {
            return new SelfcheckResult.TokenProbe(encoding, false, Error: Bound(exception));
        }
    }

    /// <summary>
    /// A non-empty probe string must count at least one token; zero tokens means the rank data was trimmed.
    /// Kept as a pure seam so the caller never needs a broken tokenizer to prove the gate.
    /// </summary>
    public static SelfcheckResult.TokenProbe TokenProbeResult(string encoding, long tokenCount) =>
        tokenCount > 0
            ? new SelfcheckResult.TokenProbe(encoding, true, tokenCount)
            : new SelfcheckResult.TokenProbe(
                encoding, false, Error: "tokenizer returned zero tokens for non-empty probe text");

    public static ValueTask<SelfcheckResult.RuntimeProbe> ServerLifecycleAsync(CancellationToken cancellationToken) =>
        ServerLifecycleAsync(null, cancellationToken);

    /// <summary>The listener proof seam: <paramref name="onBound"/> observes the bound loopback URI once.</summary>
    public static async ValueTask<SelfcheckResult.RuntimeProbe> ServerLifecycleAsync(
        Action<Uri>? onBound,
        CancellationToken cancellationToken)
    {
        const string name = "server-lifecycle-contract";
        WebApplication? app = null;
        string stage = "build";
        try
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.None);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            stage = "start";
            app = builder.Build();
            app.MapGet("/selfcheck", static () => Results.Text("ok", "text/plain"));
            await app.StartAsync(cancellationToken);

            stage = "address";
            IServer server = app.Services.GetRequiredService<IServer>();
            string? address = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
            if (string.IsNullOrEmpty(address))
            {
                return Failure(name, "server address was not discovered");
            }

            onBound?.Invoke(new Uri(address, UriKind.Absolute));

            stage = "request";
            using HttpClient client = CopilotHttpClientSetup.CreateSelfcheckLoopbackClient();
            using HttpResponseMessage response = await client.GetAsync(address + "/selfcheck", cancellationToken);
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK || text != "ok")
            {
                return Failure(name, $"GET /selfcheck answered {(int)response.StatusCode} '{text}'");
            }

            return new SelfcheckResult.RuntimeProbe(name, true);
        }
        catch (Exception exception)
        {
            return Failure(name, stage + ": " + Bound(exception));
        }
        finally
        {
            if (app is not null)
            {
                try
                {
                    await app.StopAsync(CancellationToken.None);
                }
                catch
                {
                }

                await app.DisposeAsync();
            }
        }
    }

    public static ValueTask<SelfcheckResult.RuntimeProbe> HttpErrorResponseAsync(CancellationToken cancellationToken)
    {
        const string name = "http-error-response-contract";
        return ValueTask.FromResult(RunHttpErrorResponse(name, cancellationToken));
    }

    private static SelfcheckResult.RuntimeProbe RunHttpErrorResponse(string name, CancellationToken cancellationToken)
    {
        try
        {
            var error = ProxyError.Validation(
                "bad field",
                "messages",
                [new ProxyErrorDetail(["messages", 0, "content"], "Required", code: null)]);
            if (ErrorDialect.ForPath("/v1/messages") != ErrorDialectKind.Anthropic
                || ErrorDialect.ForPath("/chat/completions") != ErrorDialectKind.OpenAi)
            {
                return Failure(name, "error dialect path selection");
            }

            byte[] openAi = OpenAiErrorEncoder.Encode(error);
            using JsonDocument openAiDocument = JsonDocument.Parse(openAi);
            JsonElement openAiError = openAiDocument.RootElement.GetProperty("error");
            JsonElement openAiDetail = openAiError.GetProperty("details")[0];
            if (!Matches(openAiError, "message", "bad field")
                || !Matches(openAiError, "param", "messages")
                || openAiDetail.GetProperty("path")[0].GetString() != "messages"
                || !Matches(openAiDetail, "message", "Required"))
            {
                return Failure(name, "openai envelope does not match the reference shape");
            }

            byte[] anthropic = AnthropicErrorEncoder.Encode(error);
            using JsonDocument anthropicDocument = JsonDocument.Parse(anthropic);
            JsonElement root = anthropicDocument.RootElement;
            if (!Matches(root, "type", "error") || !Matches(root.GetProperty("error"), "message", "bad field"))
            {
                return Failure(name, "anthropic envelope does not match the reference shape");
            }

            using var response = new HttpResponseMessage((HttpStatusCode)400)
            {
                Content = new StringContent("""{"error":{"message":"upstream bad"}}""", Encoding.UTF8, "application/json"),
            };
            response.Headers.TryAddWithoutValidation("retry-after", "7");
            UpstreamFailureException failure = UpstreamFailureException
                .FromResponseAsync("Failed to create responses", response, cancellationToken)
                .GetAwaiter().GetResult();
            ProxyError? mapped = ProxyErrorMapping.Map(failure);
            if (mapped is null || mapped.HttpStatus != 400 || mapped.RetryAfter != "7")
            {
                return Failure(name, "terminal mapping lost status or retry-after");
            }

            return new SelfcheckResult.RuntimeProbe(name, true);
        }
        catch (Exception exception)
        {
            return Failure(name, Bound(exception));
        }
    }

    private static bool Matches(JsonElement element, string property, string expected) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() == expected;

    public static ValueTask<SelfcheckResult.RuntimeProbe> ProtocolPayloadAsync(CancellationToken cancellationToken)
    {
        const string name = "protocol-payload-contract";
        return ValueTask.FromResult(RunProtocolPayload(name));
    }

    private static SelfcheckResult.RuntimeProbe RunProtocolPayload(string name)
    {
        const string chatValid = """{"model":"gpt-4o","messages":[{"role":"user","content":"hi"}]}""";
        const string responsesValid = """{"model":"gpt-4.1","input":"hi"}""";
        const string messagesValid =
            """{"model":"claude-sonnet-4","max_tokens":16,"messages":[{"role":"user","content":"hi"}]}""";
        const string malformed = """{"model":""";
        try
        {
            if (OpenAiChatRequestValidator.Validate(Encoding.UTF8.GetBytes(chatValid), "application/json").Error is not null)
            {
                return Failure(name, "openai.chat valid request was rejected");
            }

            if (OpenAiChatRequestValidator.Validate(Encoding.UTF8.GetBytes(malformed), "application/json").Error is null)
            {
                return Failure(name, "openai.chat malformed request was accepted");
            }

            if (OpenAiResponsesRequestValidator.Validate(
                    Encoding.UTF8.GetBytes(responsesValid), "application/json", false, false).Error is not null)
            {
                return Failure(name, "openai.responses valid request was rejected");
            }

            if (OpenAiResponsesRequestValidator.Validate(
                    Encoding.UTF8.GetBytes(malformed), "application/json", false, false).Error is null)
            {
                return Failure(name, "openai.responses malformed request was accepted");
            }

            if (AnthropicMessagesRequestValidator
                .Validate(Encoding.UTF8.GetBytes(messagesValid), "application/json", acceptToolReference: false).Error is not null)
            {
                return Failure(name, "anthropic.messages valid request was rejected");
            }

            if (AnthropicMessagesRequestValidator
                .Validate(Encoding.UTF8.GetBytes(malformed), "application/json", acceptToolReference: false).Error is null)
            {
                return Failure(name, "anthropic.messages malformed request was accepted");
            }

            return new SelfcheckResult.RuntimeProbe(name, true);
        }
        catch (Exception exception)
        {
            return Failure(name, Bound(exception));
        }
    }

    public static ValueTask<SelfcheckResult.RuntimeProbe> ConnectionClassificationAsync(CancellationToken cancellationToken)
    {
        const string name = "connection-error-classification";
        return ValueTask.FromResult(RunConnectionClassification(name));
    }

    private static SelfcheckResult.RuntimeProbe RunConnectionClassification(string name)
    {
        try
        {
            if (ConnectionEstablishmentClassifier.Classify(new SocketException((int)SocketError.HostNotFound)) != "dns")
            {
                return Failure(name, "HostNotFound was not classified as dns");
            }

            if (ConnectionEstablishmentClassifier.Classify(new SocketException((int)SocketError.ConnectionRefused))
                != "connection-refused")
            {
                return Failure(name, "ConnectionRefused was not classified as connection-refused");
            }

            if (ConnectionEstablishmentClassifier.Classify(new SocketException((int)SocketError.TimedOut)) is not null
                || ConnectionEstablishmentClassifier.Classify(new TimeoutException()) is not null)
            {
                return Failure(name, "a timeout must be disqualified, not classified");
            }

            var nested = new AggregateException(
                new InvalidOperationException(),
                new AggregateException(new SocketException((int)SocketError.ConnectionRefused)));
            if (ConnectionEstablishmentClassifier.Classify(nested) != "connection-refused")
            {
                return Failure(name, "nested inner exception was not walked");
            }

            return new SelfcheckResult.RuntimeProbe(name, true);
        }
        catch (Exception exception)
        {
            return Failure(name, Bound(exception));
        }
    }

    public static ValueTask<SelfcheckResult.RuntimeProbe> CallerCancellationAsync(CancellationToken cancellationToken)
    {
        const string name = "caller-cancellation";
        try
        {
            using var source = new CancellationTokenSource();
            source.Cancel();
            using var policy = new UpstreamTimeoutPolicy(TimeProvider.System, TimeSpan.FromSeconds(30), source.Token);
            if (!policy.Token.IsCancellationRequested)
            {
                return ValueTask.FromResult(Failure(name, "the policy token did not observe caller cancellation"));
            }

            bool threw = false;
            try
            {
                source.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                threw = true;
            }

            return ValueTask.FromResult(threw
                ? new SelfcheckResult.RuntimeProbe(name, true)
                : Failure(name, "cancellation did not throw OperationCanceledException"));
        }
        catch (Exception exception)
        {
            return ValueTask.FromResult(Failure(name, Bound(exception)));
        }
    }

    public static ValueTask<SelfcheckResult.RuntimeProbe> DashboardBundleAsync(CancellationToken cancellationToken)
    {
        const string name = "dashboard-bundle-integrity";
        try
        {
            Assembly assembly = typeof(SelfcheckProbes).Assembly;
            string[] names = assembly.GetManifestResourceNames();
            if (!names.Contains(ManifestResourceName, StringComparer.Ordinal))
            {
                return ValueTask.FromResult(new SelfcheckResult.RuntimeProbe(name, true));
            }

            string manifest;
            using (Stream stream = assembly.GetManifestResourceStream(ManifestResourceName)!)
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                manifest = reader.ReadToEnd();
            }

            var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string resource in names)
            {
                // Embedded names keep the build host's directory separator: a Windows build yields
                // dashboard\assets\app.js while the manifest lists dashboard/assets/app.js.
                string normalized = resource.Replace('\\', '/');
                if (normalized == ManifestResourceName || !normalized.StartsWith("dashboard/", StringComparison.Ordinal))
                {
                    continue;
                }

                using Stream stream = assembly.GetManifestResourceStream(resource)!;
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                resources[normalized] = buffer.ToArray();
            }

            (bool ok, string? error) = VerifyDashboardBundle(manifest, resources);
            return ValueTask.FromResult(ok
                ? new SelfcheckResult.RuntimeProbe(name, true)
                : Failure(name, error ?? "dashboard manifest verification failed"));
        }
        catch (Exception exception)
        {
            return ValueTask.FromResult(Failure(name, Bound(exception)));
        }
    }

    /// <summary>
    /// Pure manifest verification over the embedded raw resources. Malformed manifests fail; every listed
    /// file must exist with its declared length and SHA-256, and every embedded file must be listed.
    /// </summary>
    public static (bool Ok, string? Error) VerifyDashboardBundle(
        string manifestJson,
        IReadOnlyDictionary<string, byte[]> resources)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        ArgumentNullException.ThrowIfNull(resources);
        // Windows builds embed dashboard\assets\app.js while the manifest lists dashboard/assets/app.js.
        resources = resources.ToDictionary(
            static entry => entry.Key.Replace('\\', '/'),
            static entry => entry.Value,
            StringComparer.Ordinal);
        try
        {
            using JsonDocument document = JsonDocument.Parse(manifestJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema", out JsonElement schema)
                || schema.ValueKind != JsonValueKind.Number
                || !schema.TryGetInt32(out int version)
                || version != 1
                || !root.TryGetProperty("files", out JsonElement files)
                || files.ValueKind != JsonValueKind.Array)
            {
                return (false, "dashboard/manifest.json is malformed");
            }

            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement file in files.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object
                    || !file.TryGetProperty("path", out JsonElement pathNode)
                    || pathNode.ValueKind != JsonValueKind.String
                    || pathNode.GetString() is not { } path
                    || !file.TryGetProperty("rawSha256", out JsonElement hashNode)
                    || hashNode.ValueKind != JsonValueKind.String
                    || hashNode.GetString() is not { } expectedHash
                    || !file.TryGetProperty("rawBytes", out JsonElement bytesNode)
                    || bytesNode.ValueKind != JsonValueKind.Number
                    || !bytesNode.TryGetInt64(out long expectedBytes))
                {
                    return (false, "dashboard/manifest.json file entry is malformed");
                }

                if (!path.StartsWith('/'))
                {
                    path = "/" + path;
                }

                string resource = path[1..];
                if (!resource.StartsWith("dashboard/", StringComparison.Ordinal)
                    || resource.Contains("..", StringComparison.Ordinal))
                {
                    return (false, "dashboard manifest lists a path outside dashboard/: " + path);
                }

                if (!listed.Add(resource))
                {
                    return (false, "dashboard manifest lists a duplicate path: " + path);
                }

                if (!resources.TryGetValue(resource, out byte[]? bytes))
                {
                    return (false, "dashboard manifest lists a missing resource: " + resource);
                }

                if (bytes.LongLength != expectedBytes)
                {
                    return (false, "dashboard manifest length mismatch: " + resource);
                }

                if (!string.Equals(
                        Convert.ToHexStringLower(SHA256.HashData(bytes)), expectedHash, StringComparison.Ordinal))
                {
                    return (false, "dashboard manifest hash mismatch: " + resource);
                }

                // 0017 embeds the raw file plus its precompressed variants; the manifest pins their
                // hashes in the same entry instead of listing them as separate files.
                foreach ((string suffix, string hashProperty, string bytesProperty) in
                    new[] { (".br", "brSha256", "brBytes"), (".gz", "gzipSha256", "gzipBytes") })
                {
                    string variant = resource + suffix;
                    bool declaredHash = file.TryGetProperty(hashProperty, out JsonElement variantHash)
                        && variantHash.ValueKind == JsonValueKind.String
                        && variantHash.GetString() is not null;
                    if (!resources.TryGetValue(variant, out byte[]? variantBytes))
                    {
                        if (declaredHash)
                        {
                            return (false, "dashboard manifest lists a missing resource: " + variant);
                        }

                        continue;
                    }

                    if (!declaredHash
                        || !file.TryGetProperty(bytesProperty, out JsonElement variantBytesNode)
                        || variantBytesNode.ValueKind != JsonValueKind.Number
                        || !variantBytesNode.TryGetInt64(out long declaredVariantBytes))
                    {
                        return (false, "embedded dashboard resource is not listed: " + variant);
                    }

                    if (variantBytes.LongLength != declaredVariantBytes
                        || !string.Equals(
                            Convert.ToHexStringLower(SHA256.HashData(variantBytes)),
                            variantHash.GetString(),
                            StringComparison.Ordinal))
                    {
                        return (false, "dashboard manifest hash mismatch: " + variant);
                    }
                }
            }

            foreach (string resource in resources.Keys)
            {
                string baseResource = resource.EndsWith(".br", StringComparison.Ordinal)
                    || resource.EndsWith(".gz", StringComparison.Ordinal)
                        ? resource[..^3]
                        : resource;
                if (!listed.Contains(baseResource))
                {
                    return (false, "embedded dashboard resource is not listed: " + resource);
                }
            }

            return (true, null);
        }
        catch (JsonException)
        {
            return (false, "dashboard/manifest.json is not valid JSON");
        }
    }

    public static async ValueTask<SelfcheckResult.RuntimeProbe> M365InstalledRuntimeAsync(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        const string name = "m365-installed-runtime-contract";
        try
        {
            M365BrokerOptions options = M365TargetConfiguration.BrokerOptionsFor(config: null);
            using Credential credential = Credential.Create(services, options, notice: null, stopping: cancellationToken);
            IReadOnlyList<M365BackendInstallState> states = await credential.VerifyInstalledAsync(cancellationToken);
            for (int index = 0; index < states.Count; index++)
            {
                M365BackendInstallState state = states[index];
                string backend = index < options.AuthBackends.Count ? options.AuthBackends[index] : "backend";
                if (state.Kind == M365InstallKind.Failed)
                {
                    return Failure(name, backend + ": " + (state.Cause ?? "install failed"));
                }

                if (state.Kind == M365InstallKind.Installed && state.Verified != true)
                {
                    return Failure(name, backend + ": " + (state.Cause ?? "installed runtime is not verified"));
                }
            }

            return new SelfcheckResult.RuntimeProbe(name, true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Failure(name, Bound(exception));
        }
    }

    internal static SelfcheckResult.RuntimeProbe Failure(string name, string error) =>
        new(name, false, string.IsNullOrWhiteSpace(error) ? "probe failed" : Bound(error));

    internal static string Bound(string text) =>
        text.Length <= ErrorLimit ? text : text[..ErrorLimit];

    internal static string Bound(Exception exception)
    {
        string message = exception.Message;
        return Bound(string.IsNullOrWhiteSpace(message) ? exception.GetType().Name : message);
    }
}
