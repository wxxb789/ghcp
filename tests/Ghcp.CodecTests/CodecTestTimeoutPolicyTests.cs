using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core;

namespace Ghcp.CodecTests;

public sealed class CodecTestTimeoutPolicyTests
{
    [Test, Timeout(10_000)]
    public async Task Goal0012CasesHaveExplicitBoundedTimeouts(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var violations = new List<string>();
        Inspect(typeof(CodecTestTimeoutPolicyTests), violations);
        Inspect(typeof(ChatRequestFactsDifferentialTests), violations);
        Inspect(typeof(GhcpConfigResilienceTests), violations);
        Inspect(typeof(GhcpOptionsResolverTests), violations);
        Inspect(typeof(PendingTextFixtureTests), violations);
        Inspect(typeof(Platform.ExternalProcessLauncherTests), violations);
        Inspect(typeof(AdmissionStressTests), violations);
        Inspect(typeof(UpstreamAdmissionQueueTests), violations);
        Inspect(typeof(UpstreamAdmissionScheduleTests), violations);
        Inspect(typeof(RetryAfterValueTests), violations);
        Inspect(typeof(UpstreamRecoveryPolicyTests), violations);
        Inspect(typeof(UpstreamRecoveryClientTimeoutTests), violations);
        Inspect(typeof(UpstreamDispatcherBoundaryTests), violations);
        Inspect(typeof(UpstreamDispatchRecoveryBoundaryTests), violations);
        Inspect(typeof(SseOutputTests), violations);
        Inspect(typeof(OverloadFallbackEligibilityTests), violations);
        Inspect(typeof(OverloadFallbackDisclosureTests), violations);
        Inspect(typeof(RequestRateLimiterTests), violations);
        Inspect(typeof(ManualApprovalTests), violations);
        Inspect(typeof(StandardErrorTextWriterTests), violations);
        Inspect(typeof(OracleProvenanceTests), violations);
        Inspect(typeof(DeltaRegistryTests), violations);
        Inspect(typeof(ErrorDialectTests), violations);
        Inspect(typeof(ModelCatalogTests), violations);
        Inspect(typeof(CopilotChatWireRequestTests), violations);
        Inspect(typeof(CopilotChatFrameProjectionTests), violations);
        Inspect(typeof(AnthropicToChatStreamTests), violations);
        Inspect(typeof(OpenAiChatRequestValidatorTests), violations);
        Inspect(typeof(CopilotMessagesWireRequestTests), violations);
        Inspect(typeof(CopilotResponsesWireRequestTests), violations);
        Inspect(typeof(EditorVersionResolverTests), violations);
        Inspect(typeof(AccountHostnameRoutingTests), violations);
        Inspect(typeof(AccountRoutingRuntimeTableTests), violations);
        Inspect(typeof(AccountRoutingThresholdsTests), violations);
        Inspect(typeof(AccountRoutingMutationPlanTests), violations);
        Inspect(typeof(AccountRoutingProvenanceTests), violations);
        Inspect(typeof(ConfigFileStoreTests), violations);
        Inspect(typeof(AccountManagementTransactionTests), violations);
        Inspect(typeof(AccountManagementMutationTests), violations);
        Inspect(typeof(LegacyAccountMigrationTests), violations);
        Inspect(typeof(GheDomainTests), violations);
        Inspect(typeof(Platform.OwnerOnlyCreateIfAbsentTests), violations);
        Inspect(typeof(Platform.ProcessLivenessTests), violations);
        Inspect(typeof(AccountRegistryThresholdsTests), violations);
        Inspect(typeof(AccountRegistryMutationPlanTests), violations);
        Inspect(typeof(AccountRegistryProvenanceTests), violations);
        Inspect(typeof(RequestActivityStoreTests), violations);
        Inspect(typeof(RequestActivitySanitizerTests), violations);
        Inspect(typeof(RequestEffectCatalogTests), violations);
        Inspect(typeof(RequestCorrelationTests), violations);
        Inspect(typeof(DashboardQuotaCacheTests), violations);
        Inspect(typeof(DashboardModelsProjectionTests), violations);
        Inspect(typeof(DashboardBehaviorProjectionTests), violations);
        Inspect(typeof(DashboardMonitorThresholdsTests), violations);
        Inspect(typeof(DashboardMonitorMutationPlanTests), violations);
        Inspect(typeof(DashboardMonitorProvenanceTests), violations);
        Inspect(typeof(DashboardAccountMutationTests), violations);
        Inspect(typeof(DashboardAccountReviewTests), violations);
        Inspect(typeof(GitHubTokenStoreMutationTests), violations);
        Inspect(typeof(DashboardAccountSessionTests), violations);
        Inspect(typeof(DashboardAccountThresholdsTests), violations);
        Inspect(typeof(DashboardAccountMutationPlanTests), violations);
        Inspect(typeof(DashboardAccountProvenanceTests), violations);
        Inspect(typeof(DashboardMetadataRefreshTests), violations);
        Inspect(typeof(DashboardContractExportTests), violations);
        Inspect(typeof(DashboardContractThresholdsTests), violations);
        Inspect(typeof(DashboardContractMutationPlanTests), violations);
        Inspect(typeof(DashboardContractProvenanceTests), violations);
        Inspect(typeof(DashboardShellThresholdsTests), violations);
        Inspect(typeof(DashboardShellMutationPlanTests), violations);
        Inspect(typeof(DashboardShellProvenanceTests), violations);
        Inspect(typeof(DashboardShellMatrixCoverageTests), violations);
        Inspect(typeof(DashboardRequestsThresholdsTests), violations);
        Inspect(typeof(DashboardRequestsMutationPlanTests), violations);
        Inspect(typeof(DashboardRequestsProvenanceTests), violations);
        Inspect(typeof(DashboardRequestsMatrixCoverageTests), violations);
        Inspect(typeof(DashboardConfigureThresholdsTests), violations);
        Inspect(typeof(DashboardConfigureMutationPlanTests), violations);
        Inspect(typeof(DashboardConfigureProvenanceTests), violations);
        Inspect(typeof(DashboardConfigureMatrixCoverageTests), violations);
        Inspect(typeof(DashboardM365PanelThresholdsTests), violations);
        Inspect(typeof(DashboardM365PanelMutationPlanTests), violations);
        Inspect(typeof(DashboardM365PanelProvenanceTests), violations);
        Inspect(typeof(DashboardM365PanelMatrixCoverageTests), violations);
        Inspect(typeof(ModelRewritePolicyTests), violations);
        Inspect(typeof(ModelFamilyFallbackScopeTests), violations);
        Inspect(typeof(CompactModelRoutingTests), violations);
        Inspect(typeof(ModelRoutingTraceTests), violations);
        Inspect(typeof(ModelRoutingConfigTests), violations);
        Inspect(typeof(ModelRoutingThresholdsTests), violations);
        Inspect(typeof(ModelRoutingMutationPlanTests), violations);
        Inspect(typeof(ModelRoutingProvenanceTests), violations);
        Inspect(typeof(ModelRoutingMatrixCoverageTests), violations);
        Inspect(typeof(M365CatalogTests), violations);
        Inspect(typeof(M365HeaderTests), violations);
        Inspect(typeof(M365ModelResolutionTests), violations);
        Inspect(typeof(M365TargetGateTests), violations);
        Inspect(typeof(M365TargetThresholdsTests), violations);
        Inspect(typeof(M365TargetMutationPlanTests), violations);
        Inspect(typeof(M365TargetProvenanceTests), violations);
        Inspect(typeof(M365TargetMatrixCoverageTests), violations);
        Inspect(typeof(M365DashboardThresholdsTests), violations);
        Inspect(typeof(M365DashboardMutationPlanTests), violations);
        Inspect(typeof(M365DashboardProvenanceTests), violations);
        Inspect(typeof(M365DashboardMatrixCoverageTests), violations);
        Inspect(typeof(CrossWireOverloadEligibilityTests), violations);
        Inspect(typeof(CrossWireOverloadTraceTests), violations);
        Inspect(typeof(CrossWireOverloadThresholdsTests), violations);
        Inspect(typeof(CrossWireOverloadMutationPlanTests), violations);
        Inspect(typeof(CrossWireOverloadProvenanceTests), violations);
        Inspect(typeof(CrossWireOverloadMatrixCoverageTests), violations);
        Inspect(typeof(ModelReasoningEffortPolicyTests), violations);
        Inspect(typeof(AcceptToolReferencePolicyTests), violations);
        Inspect(typeof(ResponsesCompactionTests), violations);
        Inspect(typeof(ResponsesContextManagementTests), violations);
        Inspect(typeof(ResponsesParameterFilterPolicyTests), violations);
        Inspect(typeof(RequestPolicyConfigTests), violations);
        Inspect(typeof(RequestPolicyThresholdsTests), violations);
        Inspect(typeof(RequestPolicyMutationPlanTests), violations);
        Inspect(typeof(RequestPolicyProvenanceTests), violations);
        Inspect(typeof(RequestPolicyMatrixCoverageTests), violations);
        Inspect(typeof(EmbeddingsValidationTests), violations);
        Inspect(typeof(EmbeddingsRequestRewriteTests), violations);
        Inspect(typeof(ImagesValidationTests), violations);
        Inspect(typeof(ImagesMultipartTests), violations);
        Inspect(typeof(ImagesStreamTests), violations);
        Inspect(typeof(ImageModelAdmissionTests), violations);
        Inspect(typeof(EmbeddingsImageFixtureManifestTests), violations);
        Inspect(typeof(EmbeddingsImageThresholdsTests), violations);
        Inspect(typeof(EmbeddingsImageMutationPlanTests), violations);
        Inspect(typeof(EmbeddingsImageProvenanceTests), violations);
        Inspect(typeof(EmbeddingsImageMatrixCoverageTests), violations);
        Inspect(typeof(ResponsesEmulatorStateTests), violations);
        Inspect(typeof(ResponsesEmulatorPrepareTests), violations);
        Inspect(typeof(ResponsesEmulatorDecorateTests), violations);
        Inspect(typeof(ResponsesEmulatorResourcesTests), violations);
        Inspect(typeof(ResponsesEmulatorInputTokensTests), violations);
        Inspect(typeof(ResponsesEmulatorSelectionTests), violations);
        Inspect(typeof(ResponsesEmulatorProvenanceTests), violations);
        Inspect(typeof(ResponsesEmulatorThresholdsTests), violations);
        Inspect(typeof(ResponsesEmulatorMutationPlanTests), violations);
        Inspect(typeof(ResponsesEmulatorMatrixCoverageTests), violations);
        Inspect(typeof(DecisionsValidationTests), violations);
        Inspect(typeof(DecisionsNativeTests), violations);
        Inspect(typeof(DecisionsRequestTranslationTests), violations);
        Inspect(typeof(DecisionsResponseTranslationTests), violations);
        Inspect(typeof(DecisionsErrorNormalizationTests), violations);
        Inspect(typeof(SystemOneValidationTests), violations);
        Inspect(typeof(SystemOneResponseTests), violations);
        Inspect(typeof(DecisionsModelAdmissionTests), violations);
        Inspect(typeof(DecisionsAdapterCountTests), violations);
        Inspect(typeof(DecisionsFixtureManifestTests), violations);
        Inspect(typeof(DecisionsThresholdsTests), violations);
        Inspect(typeof(DecisionsMutationPlanTests), violations);
        Inspect(typeof(DecisionsProvenanceTests), violations);
        Inspect(typeof(DecisionsMatrixCoverageTests), violations);
        Inspect(typeof(FailedPayloadDumpTests), violations);
        Inspect(typeof(SelfcheckProbeContractTests), violations);
        Inspect(typeof(CliSchemaContractTests), violations);
        Inspect(typeof(CliOpsThresholdsTests), violations);
        Inspect(typeof(CliOpsMutationPlanTests), violations);
        Inspect(typeof(CliOpsProvenanceTests), violations);
        Inspect(typeof(CliOpsMatrixCoverageTests), violations);
        Inspect(typeof(ClaudeCodeLaunchLineTests), violations);
        Inspect(typeof(ClaudeCodeShellDetectionTests), violations);
        Inspect(typeof(ClaudeCodeModelChoiceTests), violations);
        Inspect(typeof(CliReleaseThresholdsTests), violations);
        Inspect(typeof(CliReleaseMutationPlanTests), violations);
        Inspect(typeof(CliReleaseProvenanceTests), violations);
        Inspect(typeof(CliReleaseMatrixCoverageTests), violations);

        await Assert.That(violations).IsEmpty();
    }

    private static void Inspect(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
        List<string> violations)
    {
        TimeSpan? classTimeout = type.GetCustomAttribute<TimeoutAttribute>()?.Timeout;
        TimeSpan maximum = TimeSpan.FromSeconds(10);
        foreach (MethodInfo method in type.GetMethods())
        {
            if (!method.IsDefined(typeof(TestAttribute)))
            {
                continue;
            }

            TimeSpan? timeout = method.GetCustomAttribute<TimeoutAttribute>()?.Timeout ?? classTimeout;
            if (timeout is null || timeout <= TimeSpan.Zero || timeout > maximum)
            {
                violations.Add($"{type.Name}.{method.Name}: timeout must be at most 10 seconds");
            }
        }
    }
}
