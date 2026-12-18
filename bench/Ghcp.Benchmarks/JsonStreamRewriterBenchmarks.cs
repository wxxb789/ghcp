using System;
using System.IO;
using System.Text;
using BenchmarkDotNet.Attributes;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Benchmarks;

/// <summary>
/// The two per-request work units of the passthrough-patched Chat tier: the S1 request through the
/// whole <see cref="CopilotChatPatchPlan"/> op list, and one S2 chunk through the stream projection.
/// The plan is built once because it is a function of the facts scan, not of the request bytes; the
/// measured section is the rewrite, charged exactly as <c>GenerativePipelineRunner</c> charges it: a
/// fresh pooled buffer per request and no reuse of the projection's writer state beyond its instance.
/// </summary>
[MemoryDiagnoser]
public class JsonStreamRewriterBenchmarks : IDisposable
{
    private const string DataPrefix = "data: ";

    /// <summary>Written by the cache-checkpoint op; the S1 request carries no such field, so a rewrite
    /// that never ran cannot produce it.</summary>
    private static readonly byte[] CacheControlMarker = "\"copilot_cache_control\""u8.ToArray();

    private static readonly byte[] DeltaMarker = "\"delta\""u8.ToArray();

    private byte[] _s1Request = [];
    private byte[] _s2Chunk = [];
    private CopilotChatPatchPlan _plan = null!;
    private RequestFacts? _facts;
    private CopilotChatStreamProjection _projection = null!;

    [GlobalSetup]
    public void Setup()
    {
        string root = RepositoryRoot();
        _s1Request = File.ReadAllBytes(Path.Combine(root, "bench", "scenarios", "s1", "request.json"));

        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(_s1Request, "application/json");
        if (validation.Error is not null || validation.Facts is null)
        {
            throw new InvalidOperationException("the S1 request does not pass chat validation");
        }

        OpenAiChatRequestFacts facts = validation.Facts;
        ModelResolutionResult resolution = new(facts.Model, facts.Model, model: null);
        _plan = CopilotChatPatchPlan.Build(facts, resolution, new CopilotRequestContext());
        _facts = facts.GenericFacts;
        _s2Chunk = FirstDataFrame(Path.Combine(root, "bench", "scenarios", "s2", "response.sse"));
        _projection = new CopilotChatStreamProjection();
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    [Benchmark]
    public int S1RequestThroughFullPlan()
    {
        using var buffer = new JsonRewriteBuffer(Math.Max(256, _s1Request.Length + 64));

        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(_s1Request, _plan.RequestOps, _facts, headers: null, buffer);

        ReadOnlyMemory<byte> body = rewritten.Body;
        if (!rewritten.BodyChanged || body.Span.IndexOf(CacheControlMarker) < 0)
        {
            throw new InvalidOperationException("the CopilotChatWire plan did not rewrite the S1 request");
        }

        return body.Length;
    }

    [Benchmark]
    public int S2ChunkProjection()
    {
        if (!_projection.TryProject(_s2Chunk, out ReadOnlyMemory<byte> projected)
            || projected.Span.IndexOf(DeltaMarker) < 0)
        {
            throw new InvalidOperationException("the S2 chunk did not project");
        }

        return projected.Length;
    }

    private static byte[] FirstDataFrame(string path)
    {
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith(DataPrefix, StringComparison.Ordinal))
            {
                return Encoding.UTF8.GetBytes(line[DataPrefix.Length..]);
            }
        }

        throw new InvalidOperationException("bench/scenarios/s2/response.sse has no data frame");
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("could not locate the repository root above " + AppContext.BaseDirectory);
    }

    public void Dispose()
    {
        _projection?.Dispose();
        GC.SuppressFinalize(this);
    }
}
