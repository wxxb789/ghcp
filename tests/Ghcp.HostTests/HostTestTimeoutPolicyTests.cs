using System.Reflection;
using TUnit.Core;

namespace Ghcp.HostTests;

public sealed class HostTestTimeoutPolicyTests
{
    private static readonly Type[] NewRouteTests =
    [
        typeof(UpstreamRecoveryRouteTests),
        typeof(OverloadFallbackRouteTests),
        typeof(UpstreamTimeoutTests),
        typeof(UpstreamProjectionDeadlineTests),
        typeof(ClientAbortPropagationTests),
        typeof(RequestGuardRouteTests),
        typeof(QueueConfigTests),
        typeof(CrossWireOverloadFallbackTests),
        typeof(EmbeddingsRouteTests),
        typeof(ImagesRouteTests),
        typeof(ImagesMultipartRouteTests),
        typeof(DecisionsRouteTests),
        typeof(SystemOneRouteTests),
    ];

    private static readonly Type[] OtherChangedTests =
    [
        typeof(HostTestTimeoutPolicyTests),
        typeof(ErrorRouteTests),
        typeof(ResponsesResourcesTests),
        typeof(ResponsesParityResponseTests),
        typeof(UpstreamFailureTests),
        typeof(OperatorRoutesTests),
        typeof(ChatParityTests),
        typeof(CopilotTokenLifecycleTests),
        typeof(SecretHygieneTests),
        typeof(UpstreamRequestVersionTests),
        typeof(BannerDrainTests),
        typeof(ChatForwardingTests),
        typeof(ConfigCommandTests),
        typeof(EnvProxyTests),
        typeof(GhcpCliTests),
        typeof(MessagesParityTests),
        typeof(MessagesTerminalProofTests),
        typeof(MessagesTranslatedParityTests),
        typeof(MessagesResponsesParityTests),
        typeof(ResponsesChatBridgeParityTests),
        typeof(ResponsesChatBridgeConfigTests),
        typeof(CrossWireParityTests),
        typeof(CrossWireReachOffTests),
        typeof(ResponsesParityTests),
        typeof(CopilotHttpClientDrainTests),
        typeof(UpstreamStreamTerminalTests),
        typeof(AccountRoutingRouteTests),
        typeof(MultiAccountIsolationTests),
        typeof(AccountMigrationStartTests),
        typeof(GheCommandTests),
        typeof(RequestActivityRouteTests),
        typeof(RequestConsoleLogTests),
        typeof(CorsRouteTests),
        typeof(DashboardAccessGuardTests),
        typeof(DashboardMonitorRouteTests),
        typeof(DashboardAccountApiTests),
        typeof(DashboardAccountStartTests),
        typeof(DashboardRefreshRouteTests),
        typeof(M365DashboardApiTests),
        typeof(ModelRoutingPolicyParityTests),
        typeof(M365TargetCredentialAdapterTests),
        typeof(M365TargetTrafficTests),
        typeof(M365TargetGateRouteTests),
        typeof(M365TargetStartTests),
        typeof(RequestPolicyParityTests),
        typeof(ResponsesEmulatorParityTests),
        typeof(ResponsesEmulatorConfigTests),
        typeof(DebugCommandTests),
        typeof(SelfcheckCommandTests),
        typeof(FailedPayloadDumpRouteTests),
        typeof(ClaudeCodeStartTests),
        typeof(ReleaseWorkflowTests),
    ];

    internal static bool MustInjectTimeProvider(string sourcePath) =>
        Array.Exists(NewRouteTests, type => type.Name == Path.GetFileNameWithoutExtension(sourcePath));

    [Test, Timeout(10_000)]
    public async Task ChangedHostProofTestsHaveFiniteBounds(CancellationToken ct)
    {
        TimeSpan maximum = TimeSpan.FromSeconds(10);
        foreach (Type type in NewRouteTests.Concat(OtherChangedTests))
        {
            TimeSpan? classTimeout = type.GetCustomAttribute<TimeoutAttribute>()?.Timeout;
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                         .Where(static method => method.IsDefined(typeof(TestAttribute), inherit: false)))
            {
                ct.ThrowIfCancellationRequested();
                TimeSpan? timeout = method.GetCustomAttribute<TimeoutAttribute>()?.Timeout ?? classTimeout;
                bool bounded = timeout is { } value && value > TimeSpan.Zero && value <= maximum;
                await Assert.That(bounded).IsTrue().Because($"{type.Name}.{method.Name} needs a timeout of at most 10,000 ms");
            }
        }
    }
}
