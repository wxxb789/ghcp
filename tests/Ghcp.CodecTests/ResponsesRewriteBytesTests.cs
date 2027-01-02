using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// Goal 0025 C3: Responses validator errors and upstream request bytes equal those of the base head
/// (c276fac5), and the streaming rewrite equals the DOM rewrite.
/// </summary>
public sealed class ResponsesRewriteBytesTests
{
    [Test, Timeout(10_000)]
    public async Task OutcomesMatchTheBaseHead(CancellationToken ct)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Responses", "rewrite-bytes-base-c276fac5.json");
        using JsonDocument expected = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        int count = 0;
        foreach ((string name, byte[] body) in ResponsesRewriteByteCases.All(RepositoryRoot()))
        {
            await Assert.That(ResponsesRewriteRun.Describe(body))
                .IsEqualTo(expected.RootElement.GetProperty(name).GetString()).Because(name);
            count++;
        }

        await Assert.That(count).IsEqualTo(expected.RootElement.EnumerateObject().Count());
    }

    [Test, Timeout(10_000)]
    public async Task StreamingRewriteEqualsTheDomRewrite(CancellationToken ct)
    {
        int count = 0;
        foreach ((string name, byte[] body) in ResponsesRewriteByteCases.All(RepositoryRoot()))
        {
            OpenAiResponsesValidationResult validation = ResponsesRewriteRun.Validate(body);
            if (validation.Facts is not { } facts)
            {
                continue;
            }

            CopilotResponsesPatchPlan plan = ResponsesRewriteRun.Plan(facts);
            byte[] streamed = ResponsesRewriteRun.Rewrite(body, plan, facts.GenericFacts);
            JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(
                facts.Root, body, facts.HadBom, plan.RequestOps, facts.GenericFacts);

            await Assert.That(Canonical(streamed)).IsEqualTo(Canonical(dom.Body.Span.ToArray())).Because(name);
            count++;
        }

        await Assert.That(count).IsGreaterThan(30);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    // A re-scan per nesting level would take minutes here, not milliseconds.
    [Test, Timeout(10_000)]
    public async Task DeeplyNestedToolSchemaNormalizesInOnePass(CancellationToken ct)
    {
        const int depth = 900;
        string text = new('x', 2_000_000);
        string schema = string.Concat(Enumerable.Repeat("{\"a\":", depth)) + "{\"title\":1,\"d\":\"" + text + "\"}" + new string('}', depth);
        byte[] body = System.Text.Encoding.UTF8.GetBytes(
            "{\"model\":\"gpt-4.1\",\"input\":\"hi\",\"tools\":[{\"type\":\"function\",\"name\":\"f\",\"parameters\":" + schema + "}]}");
        OpenAiResponsesRequestFacts facts = ResponsesRewriteRun.Validate(body).Facts!;

        byte[] rewritten = ResponsesRewriteRun.Rewrite(body, ResponsesRewriteRun.Plan(facts), facts.GenericFacts);

        await Assert.That(rewritten.AsSpan().IndexOf("\"title\""u8)).IsEqualTo(-1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    // The two engines differ only in whitespace and escaping of untouched text, so compare the values.
    private static string Canonical(byte[] json)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(json, rejectDuplicateKeys: false);
        return parsed.Success ? Describe(parsed.Root!) : throw new InvalidOperationException(parsed.Error);
    }

    private static string Describe(JsonRewriteNode node) => node.Kind switch
    {
        JsonRewriteNodeKind.ObjectValue =>
            "{" + string.Join(",", node.Properties!.Select(property => $"{property.Name}:{Describe(property.Value)}")) + "}",
        JsonRewriteNodeKind.Array => "[" + string.Join(",", node.Elements!.Select(Describe)) + "]",
        JsonRewriteNodeKind.StringValue => node.TryGetString(out string? text) ? "\"" + text + "\"" : "?",
        _ => node.Kind == JsonRewriteNodeKind.Number && node.TryGetNumber(out double number) ? $"{number:R}" : node.Kind.ToString(),
    };

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
