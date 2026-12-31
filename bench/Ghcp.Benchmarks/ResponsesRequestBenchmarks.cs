using BenchmarkDotNet.Attributes;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Benchmarks;

/// <summary>
/// The S7 request side by stage (Goal 0025). <c>S7RequestValidate</c> is the product's whole
/// validation entry (parse, schema walk and scan), so it contains <c>S7RequestScan</c>.
/// </summary>
[JsonExporterAttribute.Full]
[MemoryDiagnoser]
public class ResponsesRequestBenchmarks : IDisposable
{
    private const string ContentType = "application/json";

    private readonly CopilotRequestContext _context = new();
    private RequestBufferLease _lease = null!;
    private JsonRewriteNode _root = null!;
    private OpenAiResponsesRequestFacts _facts = null!;
    private ModelResolutionResult _resolution = null!;
    private ModelProfile _profile = null!;
    private CopilotResponsesPatchPlan _plan = null!;

    [GlobalSetup]
    public async Task SetUp()
    {
        _lease = await BenchScenarios.ReadRequestAsync("s7").ConfigureAwait(false);
        JsonRewriteParseResult parsed = OpenAiResponsesRequestValidator.ParseSyntax(_lease.Memory, ContentType) is { Success: true } result
            ? result
            : throw new InvalidOperationException("The S7 fixture does not parse.");
        _root = parsed.Root!;
        _facts = Validate().Facts ?? throw new InvalidOperationException("The S7 fixture does not validate.");

        List<object?> before = BenchTreeSnapshot.Capture(_root);
        _ = S7RequestScan();
        if (!before.SequenceEqual(BenchTreeSnapshot.Capture(_root)))
        {
            throw new InvalidOperationException("The scan changed the parsed tree; this row must parse per operation.");
        }

        _profile = BenchModels.Gpt();
        _resolution = new ModelResolutionResult(_facts.Model, _facts.Model, model: null);
        _plan = BuildPlan();
        using var buffer = new JsonRewriteBuffer(Math.Max(256, _lease.Memory.Length + 64));
        if (!Rewrite(buffer).BodyChanged)
        {
            throw new InvalidOperationException("The S7 plan did not rewrite the fixture.");
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _lease?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public bool S7RequestValidate() => Validate().Error is null;

    [Benchmark]
    public OpenAiResponsesRequestFacts S7RequestScan() =>
        OpenAiResponsesRequestScanner.Scan(
            _lease.Memory,
            _root,
            hadBom: false,
            inputTokensMode: false,
            useFunctionApplyPatch: true);

    [Benchmark]
    public int S7RequestPlan() => BuildPlan().RequestOps.Count;

    [Benchmark]
    public int S7RequestRewrite()
    {
        using var buffer = new JsonRewriteBuffer(Math.Max(256, _lease.Memory.Length + 64));
        return Rewrite(buffer).Body.Length;
    }

    private OpenAiResponsesValidationResult Validate() =>
        OpenAiResponsesRequestValidator.Validate(
            _lease.Memory,
            ContentType,
            useFunctionApplyPatch: true,
            inputTokensMode: false);

    private CopilotResponsesPatchPlan BuildPlan() =>
        CopilotResponsesPatchPlan.Build(_facts, _resolution, _profile, _context);

    private JsonRewriteResult Rewrite(JsonRewriteBuffer buffer) =>
        JsonStreamRewriter.RewriteInto(
            _lease.Memory,
            _plan.RequestOps,
            _facts.GenericFacts,
            headers: null,
            buffer);
}
