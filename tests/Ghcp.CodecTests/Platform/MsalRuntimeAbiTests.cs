using System.Runtime.Versioning;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeAbiTests
{
    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task RealPinnedDllSelfCheckStartupAuthParametersAndContext(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        MsalRuntimeModule? module = null;
        try
        {
            string finalPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var loader = new MsalRuntimeLoader(MsalRuntimeNative.Instance);
            module = loader.Load(finalPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            MsalRuntimeLoader.PublishProcessVerifiedPath(finalPath);
            await Assert.That(module.Handle).IsNotEqualTo(0);
            await Assert.That(MsalRuntimeSelfCheck.ExportNames.Length).IsEqualTo(33);
            await Assert.That(MsalRuntimeSelfCheck.Check(MsalRuntimeNative.Instance, module.Handle)).IsNull();
            await Assert.That(MsalRuntimeSelfCheck.Check(
                MsalRuntimeNative.Instance, module.Handle, ["MSALRUNTIME_DoesNotExist"])).IsEqualTo("MSALRUNTIME_DoesNotExist");

            MsalRuntimeAbi abi = MsalRuntimeNative.Instance;
            ProcessStart.RegisterResolver();
            ProcessStart.RegisterResolver();
            string? pathBefore = Environment.GetEnvironmentVariable("PATH");
            nint startup = abi.Startup();
            await Assert.That(startup).IsEqualTo(0);
            try
            {
                await Assert.That(Environment.GetEnvironmentVariable("PATH")).IsEqualTo(pathBefore);
                AbiProbe probe = RunProbe(abi);
                await Assert.That(probe.CreateError).IsEqualTo(0);
                await Assert.That(probe.Parameters).IsNotEqualTo(0);
                await Assert.That(probe.ScopeError).IsEqualTo(0);
                await Assert.That(probe.ReleaseParametersError).IsEqualTo(0);
                await Assert.That(probe.ErrorHandle).IsNotEqualTo(0);
                await Assert.That(probe.Status).IsEqualTo(6);
                await Assert.That(probe.CodeError).IsEqualTo(0);
                await Assert.That(probe.Code).IsEqualTo(0);
                await Assert.That(probe.TagError).IsEqualTo(0);
                await Assert.That(probe.Tag).IsEqualTo(0x2039C1CB);
                await Assert.That(probe.ContextProbeNonZero).IsTrue();
                await Assert.That(probe.ContextSize).IsGreaterThan(0);
                await Assert.That(probe.ContextError).IsEqualTo(0);
                await Assert.That(string.IsNullOrEmpty(probe.Context)).IsFalse();
                await Assert.That(probe.ReleaseErrorResult).IsNotEqualTo(0);
            }
            finally
            {
                module.Handles?.Dispose();
                abi.Shutdown();
            }
        }
        finally
        {
            module?.Handles?.Dispose();
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    private static unsafe AbiProbe RunProbe(MsalRuntimeAbi abi)
    {
        nint createError = abi.CreateAuthParameters(
            M365BrokerParameters.ClientId, M365BrokerParameters.Authority, out nint parameters);
        nint scopeError = 0;
        nint releaseParametersError = 0;
        if (createError == 0)
        {
            scopeError = abi.SetRequestedScopes(parameters, M365BrokerParameters.Scope);
            releaseParametersError = abi.ReleaseAuthParameters(parameters);
        }

        nint error = abi.SetRequestedScopes(0, "x");
        int status = 0;
        long code = -1;
        int tag = 0;
        nint statusError = abi.GetStatus(error, &status);
        if (statusError != 0)
        {
            _ = abi.ReleaseError(statusError);
        }

        nint codeError = abi.GetErrorCode(error, &code);
        if (codeError != 0)
        {
            _ = abi.ReleaseError(codeError);
        }

        nint tagError = abi.GetTag(error, &tag);
        if (tagError != 0)
        {
            _ = abi.ReleaseError(tagError);
        }

        int size = 0;
        nint probeError = abi.GetContext(error, null, &size);
        if (probeError != 0)
        {
            _ = abi.ReleaseError(probeError);
        }

        string context = "";
        nint contextError = -1;
        if (size > 0)
        {
            char[] buffer = new char[size];
            fixed (char* pointer = buffer)
            {
                int capacity = size;
                contextError = abi.GetContext(error, pointer, &capacity);
                if (contextError != 0)
                {
                    _ = abi.ReleaseError(contextError);
                }

                int length = Math.Min(Math.Max(capacity, 0), buffer.Length);
                if (length > 0 && buffer[length - 1] == '\0')
                {
                    length--;
                }

                context = new string(buffer, 0, Math.Max(length, 0));
            }
        }

        int releaseErrorResult = error != 0 ? abi.ReleaseError(error) : 0;
        return new AbiProbe(createError, parameters, scopeError, releaseParametersError, error, status, code, tag,
            codeError, tagError, probeError != 0, size, contextError, context, releaseErrorResult);
    }

    private sealed record AbiProbe(
        nint CreateError,
        nint Parameters,
        nint ScopeError,
        nint ReleaseParametersError,
        nint ErrorHandle,
        int Status,
        long Code,
        int Tag,
        nint CodeError,
        nint TagError,
        bool ContextProbeNonZero,
        int ContextSize,
        nint ContextError,
        string Context,
        int ReleaseErrorResult);
}
