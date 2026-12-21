using System.Diagnostics;

namespace Ghcp.CodecTests;

internal static class TranslationEvidenceGit
{
    internal static async Task<string> Revision(string root, CancellationToken ct, params string[] arguments)
    {
        using var output = new StringReader(await Read(root, ct, arguments));
        string? sha = output.ReadLine();
        if (sha is not { Length: 40 } || !sha.All(char.IsAsciiHexDigitLower) || output.ReadLine() is not null)
        {
            throw new InvalidDataException($"Expected one Git commit ID from git {string.Join(' ', arguments)}.");
        }

        return sha;
    }

    internal static async Task<string[]> AddedOrModifiedPaths(string root, string baseline, CancellationToken ct)
    {
        string paths = await Read(root, ct, "diff", "--name-only", "-z", "--diff-filter=AM", "--no-renames", baseline, "HEAD", "--");
        return paths.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    internal static async Task<string> Read(string root, CancellationToken ct, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Could not start git.");
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderr = child.StandardError.ReadToEndAsync(ct);
        await child.WaitForExitAsync(ct);
        if (child.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} exited {child.ExitCode}: {await stderr}");
        }

        return await stdout;
    }
}
