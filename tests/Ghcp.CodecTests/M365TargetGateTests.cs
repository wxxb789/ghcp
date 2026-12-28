using System.Net;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365TargetGate;
using Ghcp.Kernel.ErrorDialect;

namespace Ghcp.CodecTests;

public sealed class M365TargetGateTests
{
    private static readonly IPAddress Loopback = IPAddress.Loopback;

    [Test, Timeout(10_000)]
    public async Task AllowsMessagesPaths(CancellationToken ct)
    {
        foreach (string path in new[] { "/v1/messages", "/v1/messages/", "/v1/messages/count_tokens", "/v1/messages/count_tokens/" })
        {
            await Assert.That(M365TargetGatePolicy.CheckPath(path)).IsNull().Because(path);
            await Assert.That(M365TargetGatePolicy.IsInferencePath(path)).IsTrue().Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AllowsResponsesCreationPaths(CancellationToken ct)
    {
        foreach (string path in new[] { "/responses", "/responses/", "/v1/responses", "/v1/responses/" })
        {
            await Assert.That(M365TargetGatePolicy.CheckPath(path)).IsNull().Because(path);
            await Assert.That(M365TargetGatePolicy.IsInferencePath(path)).IsTrue().Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AllowsNonInferencePaths(CancellationToken ct)
    {
        foreach (string path in new[] { "/", "/health", "/health/", "/models", "/v1/models", "/dashboard", "/dashboard/", "/dashboard/api/models" })
        {
            await Assert.That(M365TargetGatePolicy.CheckPath(path)).IsNull().Because(path);
            await Assert.That(M365TargetGatePolicy.IsInferencePath(path)).IsFalse().Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectsChatCompletions(CancellationToken ct)
    {
        foreach (string path in new[] { "/chat/completions", "/v1/chat/completions", "/chat/completions/" })
        {
            M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPath(path);
            await Assert.That(refusal).IsNotNull().Because(path);
            await Assert.That(refusal!.Status).IsEqualTo(400).Because(path);
            await Assert.That(refusal.Message).IsEqualTo(M365TargetGatePolicy.PathRefusalMessage);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectsResponsesResources(CancellationToken ct)
    {
        foreach (string path in new[]
                 {
                     "/responses/input_tokens",
                     "/v1/responses/input_tokens",
                     "/responses/resp_1",
                     "/v1/responses/resp_1",
                     "/responses/resp_1/input_items",
                     "/v1/responses/resp_1/input_items",
                 })
        {
            M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPath(path);
            await Assert.That(refusal).IsNotNull().Because(path);
            await Assert.That(refusal!.Status).IsEqualTo(400).Because(path);
            await Assert.That(refusal.Message).IsEqualTo(M365TargetGatePolicy.PathRefusalMessage);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectsTokenAndUsage(CancellationToken ct)
    {
        foreach (string path in new[] { "/token", "/token/", "/usage", "/usage/" })
        {
            M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPath(path);
            await Assert.That(refusal).IsNotNull().Because(path);
            await Assert.That(refusal!.Status).IsEqualTo(400).Because(path);
            await Assert.That(refusal.Message).IsEqualTo(M365TargetGatePolicy.PathRefusalMessage);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectsEmbeddingsDecisionsUnknown(CancellationToken ct)
    {
        foreach (string path in new[]
                 {
                     "/embeddings",
                     "/v1/embeddings",
                     "/decisions",
                     "/v1/decisions",
                     "/systemone",
                     "/v1/systemone",
                     "/unknown",
                 })
        {
            M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPath(path);
            await Assert.That(refusal).IsNotNull().Because(path);
            await Assert.That(refusal!.Status).IsEqualTo(400).Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectsDoubleSlashMessagesPath(CancellationToken ct)
    {
        M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPath("/v1/messages//");

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!.Status).IsEqualTo(400);
        await Assert.That(refusal.Message).IsEqualTo(M365TargetGatePolicy.PathRefusalMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AcceptsIpv4LoopbackPeer(CancellationToken ct)
    {
        await Assert.That(M365TargetGatePolicy.CheckPeer(IPAddress.Parse("127.0.0.1"), "/v1/messages")).IsNull();
        await Assert.That(M365TargetGatePolicy.CheckPeer(IPAddress.Parse("127.1.2.3"), "/v1/messages")).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AcceptsIpv6AndMappedLoopbackPeer(CancellationToken ct)
    {
        await Assert.That(M365TargetGatePolicy.CheckPeer(IPAddress.IPv6Loopback, "/v1/messages")).IsNull();
        await Assert.That(M365TargetGatePolicy.CheckPeer(IPAddress.Parse("::ffff:127.0.0.1"), "/v1/messages")).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectsNonLoopbackPeerWith403(CancellationToken ct)
    {
        foreach (IPAddress peer in new[] { IPAddress.Parse("192.168.1.20"), IPAddress.Parse("8.8.8.8"), IPAddress.Parse("::ffff:10.0.0.1") })
        {
            M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPeer(peer, "/v1/messages");
            await Assert.That(refusal).IsNotNull().Because(peer.ToString());
            await Assert.That(refusal!.Status).IsEqualTo(403);
            await Assert.That(refusal.Message).IsEqualTo(M365TargetGatePolicy.PeerRefusalMessage);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectsNullPeerFailClosed(CancellationToken ct)
    {
        M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPeer(null, "/responses");

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!.Status).IsEqualTo(403);
        await Assert.That(refusal.Message).IsEqualTo(M365TargetGatePolicy.PeerRefusalMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnavailableInferenceReturns503WithCause(CancellationToken ct)
    {
        M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckAvailability(
            "/v1/messages",
            ready: false,
            "M365 requires the Windows token broker");

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!.Status).IsEqualTo(503);
        await Assert.That(refusal.Message).IsEqualTo(
            "The Microsoft 365 target is unavailable: M365 requires the Windows token broker");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnavailableInferenceWithoutCauseUsesUnknownCause(CancellationToken ct)
    {
        M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckAvailability(
            "/responses",
            ready: false,
            cause: null);

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!.Status).IsEqualTo(503);
        await Assert.That(refusal.Message).IsEqualTo("The Microsoft 365 target is unavailable: unknown cause");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ReadyInferencePasses(CancellationToken ct)
    {
        await Assert.That(M365TargetGatePolicy.CheckAvailability("/v1/messages", true, null)).IsNull();
        await Assert.That(M365TargetGatePolicy.CheckAvailability("/responses", true, "stale")).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonInferencePathsNeverRequireAvailability(CancellationToken ct)
    {
        foreach (string path in new[] { "/", "/health", "/models", "/v1/models", "/dashboard", "/dashboard/api/models" })
        {
            await Assert.That(M365TargetGatePolicy.CheckAvailability(path, false, "broker down")).IsNull().Because(path);
            await Assert.That(M365TargetGatePolicy.Evaluate(path, Loopback, false, "broker down")).IsNull().Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesPathsUseAnthropicDialect(CancellationToken ct)
    {
        foreach (string path in new[] { "/v1/messages", "/v1/messages/count_tokens" })
        {
            M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckAvailability(path, false, "down");
            await Assert.That(refusal!.Dialect).IsEqualTo(ErrorDialectKind.Anthropic).Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesAndOtherPathsUseOpenAiDialect(CancellationToken ct)
    {
        await Assert.That(M365TargetGatePolicy.CheckAvailability("/responses", false, "down")!.Dialect)
            .IsEqualTo(ErrorDialectKind.OpenAi);
        await Assert.That(M365TargetGatePolicy.CheckAvailability("/v1/responses", false, "down")!.Dialect)
            .IsEqualTo(ErrorDialectKind.OpenAi);
        await Assert.That(M365TargetGatePolicy.CheckPath("/chat/completions")!.Dialect)
            .IsEqualTo(ErrorDialectKind.OpenAi);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DoubleSlashMessagesRefusalUsesOpenAiDialect(CancellationToken ct)
    {
        M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPath("/v1/messages//");

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!.Dialect).IsEqualTo(ErrorDialectKind.OpenAi);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PeerRefusalUsesPathDialect(CancellationToken ct)
    {
        IPAddress remote = IPAddress.Parse("192.168.1.20");
        await Assert.That(M365TargetGatePolicy.CheckPeer(remote, "/v1/messages")!.Dialect)
            .IsEqualTo(ErrorDialectKind.Anthropic);
        await Assert.That(M365TargetGatePolicy.CheckPeer(remote, "/responses")!.Dialect)
            .IsEqualTo(ErrorDialectKind.OpenAi);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task M365OnlyBindsLoopbackIgnoringNonLoopbackHost(CancellationToken ct)
    {
        await Assert.That(M365TargetGateBind.ResolveHost("0.0.0.0", loopbackOnly: true)).IsEqualTo("127.0.0.1");
        await Assert.That(M365TargetGateBind.ResolveHost("192.168.1.10", loopbackOnly: true)).IsEqualTo("127.0.0.1");
        await Assert.That(M365TargetGateBind.ResolveHost("localhost", loopbackOnly: true)).IsEqualTo("127.0.0.1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task M365OnlyNonLoopbackHostWarningIsExact(CancellationToken ct)
    {
        const string expected =
            "Ignoring --host \"0.0.0.0\": an M365-only target listens on 127.0.0.1 because its credential is bound to this machine.";

        await Assert.That(M365TargetGateBind.Warning("0.0.0.0", loopbackOnly: true)).IsEqualTo(expected);
        await Assert.That(M365TargetGateBind.Warning("192.168.1.10", loopbackOnly: true)).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task M365OnlyLoopbackHostHasNoWarning(CancellationToken ct)
    {
        await Assert.That(M365TargetGateBind.Warning("127.0.0.1", loopbackOnly: true)).IsNull();
        await Assert.That(M365TargetGateBind.Warning("localhost", loopbackOnly: true)).IsNull();
        await Assert.That(M365TargetGateBind.Warning(null, loopbackOnly: true)).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MixedRoutingKeepsConfiguredBindHost(CancellationToken ct)
    {
        await Assert.That(M365TargetGateBind.ResolveHost("0.0.0.0", loopbackOnly: false)).IsEqualTo("0.0.0.0");
        await Assert.That(M365TargetGateBind.Warning("0.0.0.0", loopbackOnly: false)).IsNull();

        var m365Only = new AccountRoutingConfig(
            "localhost",
            AccountRoutingCompiler.ReservedM365Target,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["m365.localhost"] = AccountRoutingCompiler.ReservedM365Target });
        var mixed = new AccountRoutingConfig(
            "localhost",
            "a",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.localhost"] = "a",
                ["m365.localhost"] = AccountRoutingCompiler.ReservedM365Target,
            });
        await Assert.That(M365TargetGateBind.IsM365OnlyRouting(m365Only.DefaultAccount, m365Only.Hostnames.Values)).IsTrue();
        await Assert.That(M365TargetGateBind.IsM365OnlyRouting(mixed.DefaultAccount, mixed.Hostnames.Values)).IsFalse();
        CompiledAccountRouting compiledMixed = AccountRoutingCompiler.Compile(mixed, ["a"]);
        await Assert.That(M365TargetGateBind.IsM365OnlyRouting(compiledMixed)).IsFalse();
        await Assert.That(M365TargetGateBind.IsM365OnlyRouting((CompiledAccountRouting?)null)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
