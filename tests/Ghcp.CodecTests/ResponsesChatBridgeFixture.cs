using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

internal static class ResponsesChatBridgeFixture
{
    internal static string DirectoryPath(params string[] parts) =>
        FixtureJson.FixtureDirectory(["ResponsesChatBridge", .. parts]);

    internal static IEnumerable<string> Names(string directory, string pattern)
    {
        foreach (string path in Directory.EnumerateFiles(DirectoryPath(directory), pattern).Order(StringComparer.Ordinal))
        {
            string file = Path.GetFileName(path);
            yield return file[..file.IndexOf('.')];
        }
    }

    internal static async Task<ModelResolutionResult> ResolveAsync(
        JsonElement meta,
        string model,
        ModelResolutionScope scope,
        CancellationToken ct)
    {
        ModelResolver resolver = await ClaudeFamilyResolutionTests.CreateResolverAsync(
            meta.GetProperty("catalog"),
            default,
            ct);
        return resolver.Resolve(model, scope);
    }

    internal static async Task<ModelResolver> CatalogResolverAsync(
        JsonElement catalog,
        CancellationToken ct) =>
        await ClaudeFamilyResolutionTests.CreateResolverAsync(catalog, default, ct);

    internal static async Task<ModelResolver> CatalogArrayAsync(string arrayJson, CancellationToken ct)
    {
        using JsonDocument document = JsonDocument.Parse(arrayJson);
        return await ClaudeFamilyResolutionTests.CreateResolverAsync(document.RootElement, default, ct);
    }

    internal static async Task<GhcpOptions> OptionsAsync(string? config, CancellationToken ct)
    {
        using ConfigSandbox sandbox = config is null ? ConfigSandbox.Missing() : ConfigSandbox.Text(config);
        return await GhcpOptionsResolver.ResolveAsync(
            new GhcpOptionInputs(),
            new ConfigPlatformEnvironment(),
            new PlainFileStore(),
            sandbox.ConfigPath,
            static _ => { },
            ct);
    }

    internal static async Task<RequestBufferLease> LeaseAsync(byte[] body, CancellationToken ct)
    {
        PipeReader pipe = PipeReader.Create(new MemoryStream(body), new StreamPipeReaderOptions(leaveOpen: true));
        return await RequestBufferLease.ReadAsync(pipe, ct);
    }

    internal static CopilotRequestContext Context(JsonElement headers)
    {
        var dictionary = new HeaderDictionary();
        foreach (JsonProperty property in headers.EnumerateObject())
        {
            dictionary[property.Name] = property.Value.GetString();
        }

        return CopilotRequestContext.Read(dictionary);
    }

    internal static OpenAiResponsesValidationResult Validate(byte[] body, bool useFunctionApplyPatch) =>
        OpenAiResponsesRequestValidator.Validate(body, "application/json", useFunctionApplyPatch);

    internal static JsonElement Parse(string text) =>
        JsonElement.Parse(text, new JsonDocumentOptions { MaxDepth = 1032 });

    internal static string ReadText(string path) => File.ReadAllText(path, Encoding.UTF8);
}
