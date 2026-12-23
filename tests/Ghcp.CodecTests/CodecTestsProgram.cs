using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Ghcp.CodecTests.Platform;
using Ghcp.Platform;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests;

// TUnit0034 is an error, not a warning, and this assembly needs its own Main: the --ghcp-child modes must
// dispatch before the testing platform starts, and a separate entry assembly would have to be published
// beside these tests. Without the pragma the build fails, so the entry point stays declared here.
#pragma warning disable TUnit0034
[SupportedOSPlatform("windows")]
internal static class CodecTestsProgram
{
    internal const int SmokeExitCode = 42;
    private const string ExeDecoy = "decoy-exe.dll";
    private const string CwdDecoy = "decoy-cwd.dll";

    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--ghcp-child")
        {
            return RunChild(args[1], args[2..]);
        }

        return await MicrosoftTestingPlatformApplication.RunAsync(args);
    }

    private static int RunChild(string mode, string[] args)
    {
        try
        {
            return mode switch
            {
                "smoke" => Smoke(),
                "cl8-control" => Cl8(restrict: false),
                "cl8-call" => Cl8(restrict: true),
                "load-decoy" => LoadDecoy(args),
                _ => Fail("unknown child mode " + mode),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ghcp-child-error: " + ex);
            return 99;
        }
    }

    private static int Smoke()
    {
        Console.WriteLine("ghcp-child-smoke");
        return SmokeExitCode;
    }

    private static int Cl8(bool restrict)
    {
        if (restrict)
        {
            ProcessStart.RestrictDllSearch();
        }

        int exeError = ChildNative.LoadBare(ExeDecoy, out bool exeLoaded);
        int cwdError = ChildNative.LoadBare(CwdDecoy, out bool cwdLoaded);
        Console.WriteLine(
            $"exe={(exeLoaded ? "loaded" : exeError.ToString(CultureInfo.InvariantCulture))} " +
            $"cwd={(cwdLoaded ? "loaded" : cwdError.ToString(CultureInfo.InvariantCulture))}");
        if (!restrict)
        {
            return exeLoaded && cwdLoaded ? 0 : 10;
        }

        return !exeLoaded && !cwdLoaded && exeError == 126 && cwdError == 126 ? 0 : 11;
    }

    private static int LoadDecoy(string[] args)
    {
        if (args.Length < 5)
        {
            return Fail("load-decoy expects five paths");
        }

        string fullPath = args[0];
        string cwdImport = args[1];
        string pathImport = args[2];
        string pathMsal = args[3];
        string siblingImport = args[4];

        ProcessStart.RegisterResolver();
        ProcessStart.RegisterResolver();
        Console.WriteLine("resolver-register-twice=ok");

        bool threw = false;
        try
        {
            nint error = MsalRuntimeNative.Instance.ReleaseAuthParameters(0);
            if (error != 0)
            {
                _ = MsalRuntimeNative.Instance.ReleaseError(error);
            }
        }
        catch (DllNotFoundException)
        {
            threw = true;
        }

        Console.WriteLine($"msalruntime-resolver={(threw ? "threw" : "loaded")}");
        bool uninstalledDecoyLoaded = ModuleLoaded(pathMsal);
        Console.WriteLine($"uninstalled-decoy-loaded={(uninstalledDecoyLoaded ? "true" : "false")}");

        bool kernelLoaded = ChildNative.TryLoadAndFreeKernel32();

        Console.WriteLine($"kernel32-default={(kernelLoaded ? "loaded" : "failed")}");
        nint other = MsalRuntimeLoader.ResolveForProcess("kernel32.dll");
        Console.WriteLine($"resolve-other={other.ToString(CultureInfo.InvariantCulture)}");

        bool pinnedLoaded;
        using (var loader = new MsalRuntimeLoader(MsalRuntimeNative.Instance))
        {
            try
            {
                MsalRuntimeModule module = loader.Load(
                    fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, CancellationToken.None);
                pinnedLoaded = module.Handle != 0;
                module.Handles?.Dispose();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("pinned-load-error: " + ex);
                pinnedLoaded = false;
            }
        }

        bool importDecoyLoaded = ModuleLoaded(cwdImport) || ModuleLoaded(pathImport);
        bool siblingDecoyLoaded = ModuleLoaded(siblingImport);
        Console.WriteLine($"pinned-load={(pinnedLoaded ? "ok" : "failed")}");
        Console.WriteLine($"import-decoy-loaded={(importDecoyLoaded ? "true" : "false")}");
        Console.WriteLine($"sibling-decoy-loaded={(siblingDecoyLoaded ? "true" : "false")}");
        return threw && !uninstalledDecoyLoaded && kernelLoaded && other == 0 && pinnedLoaded && !importDecoyLoaded
            && !siblingDecoyLoaded
            ? 0
            : 21;
    }

    private static bool ModuleLoaded(string path)
    {
        string target = Path.GetFullPath(path);
        foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
        {
            string? fileName = module.FileName;
            if (fileName is not null
                && string.Equals(Path.GetFullPath(fileName), target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("ghcp-child-error: " + message);
        return 2;
    }

}
#pragma warning restore TUnit0034
