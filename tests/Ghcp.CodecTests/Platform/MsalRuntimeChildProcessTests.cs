using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeChildProcessTests
{
    private const string ExeDecoy = "decoy-exe.dll";
    private const string CwdDecoy = "decoy-cwd.dll";
    private const string ImportDecoy = "WININET.dll";
    private const int SmokeExitCode = 42;

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task SetDefaultDllDirectoriesBlocksExeDirAndCwdDecoysInChildren(CancellationToken ct)
    {
        ChildResult smoke = await RunChildAsync("smoke", [], null, null, ct);
        await Assert.That(smoke.ExitCode).IsEqualTo(SmokeExitCode);
        await Assert.That(smoke.Stdout).Contains("ghcp-child-smoke");
        await Assert.That(smoke.Stderr).IsEqualTo("");

        string executable = ChildExecutable();
        string exeDirectory = Path.GetDirectoryName(executable)!;
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        string cwdDirectory = Path.Combine(appDirectory, "cwd");
        Directory.CreateDirectory(cwdDirectory);
        string exeDecoy = Path.Combine(exeDirectory, ExeDecoy);
        string cwdDecoy = Path.Combine(cwdDirectory, CwdDecoy);
        try
        {
            File.Copy(MsalRuntimeTestSupport.CachedImage(), exeDecoy, overwrite: true);
            File.Copy(MsalRuntimeTestSupport.CachedImage(), cwdDecoy, overwrite: true);

            ChildResult control = await RunChildAsync("cl8-control", [], cwdDirectory, null, ct,
                requireExecutableDirectory: true);
            await Assert.That(control.ExitCode).IsEqualTo(0);
            await Assert.That(control.Stdout).Contains("exe=loaded cwd=loaded");

            ChildResult call = await RunChildAsync("cl8-call", [], cwdDirectory, null, ct,
                requireExecutableDirectory: true);
            await Assert.That(call.ExitCode).IsEqualTo(0);
            await Assert.That(call.Stdout).Contains("exe=126 cwd=126");
        }
        finally
        {
            TryDelete(exeDecoy);
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task LoadDecoyChildNeverMapsUninstalledOrImportDecoys(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
        string cwdDirectory = Path.Combine(appDirectory, "cwd");
        string pathDirectory = Path.Combine(appDirectory, "path");
        Directory.CreateDirectory(cwdDirectory);
        Directory.CreateDirectory(pathDirectory);
        string cwdImport = Path.Combine(cwdDirectory, ImportDecoy);
        string pathImport = Path.Combine(pathDirectory, ImportDecoy);
        string pathMsal = Path.Combine(pathDirectory, "msalruntime.dll");
        string siblingImport = Path.Combine(Path.GetDirectoryName(fullPath)!, ImportDecoy);
        try
        {
            byte[] pinned = await File.ReadAllBytesAsync(MsalRuntimeTestSupport.CachedImage(), ct);
            await File.WriteAllBytesAsync(cwdImport, pinned, ct);
            await File.WriteAllBytesAsync(pathImport, pinned, ct);
            await File.WriteAllBytesAsync(pathMsal, pinned, ct);
            // A dependency decoy sitting next to the verified image: LoadLibrarySearchSystem32 only
            // means the image's own directory is never searched, so this file must stay unmapped.
            await File.WriteAllBytesAsync(siblingImport, pinned, ct);
            string oldPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["PATH"] = pathDirectory + ";" + oldPath,
            };

            ChildResult result = await RunChildAsync(
                "load-decoy", [fullPath, cwdImport, pathImport, pathMsal, siblingImport], cwdDirectory, environment, ct);

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"load-decoy exited {result.ExitCode}: stdout={result.Stdout} stderr={result.Stderr}");
            }

            await Assert.That(result.Stdout).Contains("resolver-register-twice=ok");
            await Assert.That(result.Stdout).Contains("msalruntime-resolver=threw");
            await Assert.That(result.Stdout).Contains("uninstalled-decoy-loaded=false");
            await Assert.That(result.Stdout).Contains("kernel32-default=loaded");
            await Assert.That(result.Stdout).Contains("resolve-other=0");
            await Assert.That(result.Stdout).Contains("pinned-load=ok");
            await Assert.That(result.Stdout).Contains("import-decoy-loaded=false");
            await Assert.That(result.Stdout).Contains("sibling-decoy-loaded=false");
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    private static string ChildExecutable()
    {
        (string fileName, _) = ChildCommand(requireExecutableDirectory: true);
        string resolved = Path.GetFullPath(fileName);
        if (!File.Exists(resolved))
        {
            throw new InvalidOperationException("child executable not found: " + resolved);
        }

        if (!RuntimeFeature.IsDynamicCodeSupported && resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return resolved;
        }

        if (resolved.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string appHost = Path.ChangeExtension(resolved, ".exe");
            if (File.Exists(appHost))
            {
                return appHost;
            }
        }

        if (resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return resolved;
        }

        throw new InvalidOperationException("JIT child apphost not found next to " + resolved);
    }

    private static (string FileName, string[] Prefix) ChildCommand(bool requireExecutableDirectory)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            string? process = Environment.ProcessPath;
            if (string.IsNullOrEmpty(process))
            {
                throw new InvalidOperationException("AOT child process path unavailable");
            }

            return (process, []);
        }

        string directory = AppContext.BaseDirectory;
        string assemblyName = typeof(MsalRuntimeChildProcessTests).Assembly.GetName().Name!;
        string appHost = Path.Combine(directory, assemblyName + ".exe");
        string assembly = Path.Combine(directory, assemblyName + ".dll");
        return requireExecutableDirectory && File.Exists(appHost) ? (appHost, []) : ("dotnet", [assembly]);
    }

    private static async Task<ChildResult> RunChildAsync(
        string mode,
        string[] arguments,
        string? workingDirectory,
        Dictionary<string, string>? environment,
        CancellationToken ct,
        bool requireExecutableDirectory = false)
    {
        (string fileName, string[] prefix) = ChildCommand(requireExecutableDirectory);
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in prefix)
        {
            start.ArgumentList.Add(argument);
        }

        start.ArgumentList.Add("--ghcp-child");
        start.ArgumentList.Add(mode);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (workingDirectory is not null)
        {
            start.WorkingDirectory = workingDirectory;
        }

        if (environment is not null)
        {
            foreach ((string name, string value) in environment)
            {
                start.Environment[name] = value;
            }
        }

        using var process = new Process { StartInfo = start };
        if (!process.Start())
        {
            throw new InvalidOperationException("could not start child process");
        }

        Task<string> stdout = process.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
            return new ChildResult(process.ExitCode, await stdout, await stderr);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record ChildResult(int ExitCode, string Stdout, string Stderr);
}
