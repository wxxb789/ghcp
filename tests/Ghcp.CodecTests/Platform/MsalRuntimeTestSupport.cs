using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

internal static class MsalRuntimeTestSupport
{
    internal static string RepoRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Ghcp.slnx")))
        {
            root = root.Parent;
        }

        return root?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    internal static string CachedImage(string rid = "win-x64")
    {
        string file = rid == "win-arm64" ? "msalruntime_arm64.dll" : "msalruntime.dll";
        string path = Path.Combine(RepoRoot(), "artifacts", "msalruntime", rid, file);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Run msalruntime-fetch before the Windows tests.", path);
        }

        return path;
    }

    internal static string CachedPackage() =>
        Path.Combine(RepoRoot(), "artifacts", "msalruntime",
            $"microsoft.identity.client.nativeinterop.{MsalRuntimePins.Version}.nupkg");

    internal static string NewAppDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(localAppData))
        {
            throw new InvalidOperationException("Windows test app root requires %LOCALAPPDATA%.");
        }

        string baseDirectory = Path.Combine(localAppData, "ghcp-tests");
        string temp = Path.GetFullPath(Path.GetTempPath());
        if (Path.GetFullPath(baseDirectory).StartsWith(temp, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Windows test app root must not be under Path.GetTempPath(): " + baseDirectory);
        }

        Directory.CreateDirectory(baseDirectory);
        SweepStaleAppDirectories(baseDirectory);
        string appDirectory = Path.Combine(baseDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appDirectory);
        return appDirectory;
    }

    internal static void DeleteAppDirectory(string appDirectory)
    {
        try
        {
            if (Directory.Exists(appDirectory))
            {
                Directory.Delete(appDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void SweepStaleAppDirectories(string baseDirectory)
    {
        DateTime cutoff = DateTime.UtcNow.AddDays(-1);
        foreach (string directory in Directory.EnumerateDirectories(baseDirectory))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(directory) < cutoff)
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [SupportedOSPlatform("windows")]
    internal static string InstallPinnedImage(string appDirectory, string rid = "win-x64")
    {
        MsalRuntimePins.Entry pin = rid == "win-arm64" ? MsalRuntimePins.Arm64 : MsalRuntimePins.X64;
        var user = new SecurityIdentifier(MsalRuntimePathSecurity.CurrentUserSid());
        string directory = appDirectory;
        foreach (string segment in new[] { "native", "msalruntime", MsalRuntimePins.Version, pin.Rid })
        {
            directory = Path.Combine(directory, segment);
            if (!Directory.Exists(directory))
            {
                MsalRuntimePathSecurity.CreateProtectedDirectory(directory, user);
            }
        }

        string finalPath = Path.Combine(directory, Path.GetFileName(pin.ZipPath));
        File.Copy(CachedImage(rid), finalPath, overwrite: true);
        return finalPath;
    }

    internal static byte[] FlipTextSectionByte(string source, string destination)
    {
        byte[] bytes = File.ReadAllBytes(source);
        using (var stream = new MemoryStream(bytes, writable: false))
        using (var pe = new System.Reflection.PortableExecutable.PEReader(stream))
        {
            System.Reflection.PortableExecutable.SectionHeader? text = null;
            foreach (System.Reflection.PortableExecutable.SectionHeader section in pe.PEHeaders.SectionHeaders)
            {
                if (section.Name == ".text")
                {
                    text = section;
                    break;
                }
            }

            if (text is null || text.Value.SizeOfRawData < 2)
            {
                throw new InvalidDataException("The image has no .text section.");
            }

            int offset = text.Value.PointerToRawData + Math.Min(256, text.Value.SizeOfRawData / 2);
            bytes[offset] ^= 0x40;
        }

        File.WriteAllBytes(destination, bytes);
        return SHA256.HashData(bytes);
    }

    [SupportedOSPlatform("windows")]
    internal static bool IsProtectedUserSystemDacl(string path)
    {
        RawSecurityDescriptor descriptor = MsalRuntimePathSecurity.ReadDirectoryDescriptor(path);
        var user = new SecurityIdentifier(MsalRuntimePathSecurity.CurrentUserSid());
        return MsalRuntimePathSecurity.IsNativeDirectoryTrusted(descriptor, user);
    }

    internal static bool IsGCHandleHeld(nint pointer)
    {
        if (pointer == 0)
        {
            return false;
        }

        try
        {
            return GCHandle.FromIntPtr(pointer).Target is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static void CreateJunction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start cmd.");
        string error = process.StandardError.ReadToEnd();
        _ = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"mklink /J failed ({process.ExitCode}): {error}");
        }
    }

    [SupportedOSPlatform("windows")]
    internal static void DeleteJunctionOrDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: false);
            return;
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        try
        {
            var start = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("rmdir");
            start.ArgumentList.Add("/s");
            start.ArgumentList.Add("/q");
            start.ArgumentList.Add(path);
            using Process? process = Process.Start(start);
            process?.WaitForExit();
        }
        catch (IOException)
        {
        }
    }
}
