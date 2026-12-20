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
        typeof(ClientAbortPropagationTests),
        typeof(RequestGuardRouteTests),
        typeof(QueueConfigTests),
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
    ];

    internal static bool MustInjectTimeProvider(string sourcePath) =>
        Array.Exists(NewRouteTests, type => type.Name == Path.GetFileNameWithoutExtension(sourcePath));

    [Test, Timeout(10_000)]
    public async Task ChangedHostProofTestsHaveFiniteBounds(CancellationToken ct)
    {
        foreach (Type type in NewRouteTests.Concat(OtherChangedTests))
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                         .Where(static method => method.IsDefined(typeof(TestAttribute), inherit: false)))
            {
                ct.ThrowIfCancellationRequested();
                IEnumerable<CustomAttributeData> attributes = method.CustomAttributes.Concat(type.CustomAttributes);
                bool bounded = attributes.Any(static attribute => attribute.AttributeType == typeof(TimeoutAttribute)
                    && attribute.ConstructorArguments[0].Value is int milliseconds && milliseconds is > 0 and <= 10_000);
                await Assert.That(bounded).IsTrue().Because($"{type.Name}.{method.Name} needs a timeout of at most 10,000 ms");
            }
        }
    }
}
