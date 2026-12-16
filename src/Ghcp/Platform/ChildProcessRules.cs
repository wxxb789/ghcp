namespace Ghcp.Platform;

/// <summary>
/// The per-OS rules of <see cref="ChildProcessRunner"/>. Windows starts only a literal `.exe` target
/// (Node's <c>execFile</c> never starts a batch file without a shell, CVE-2024-27980); Unix requires
/// the execute bit when a bare name is resolved onto <c>PATH</c>, as <c>execvp</c> does, so a
/// non-executable first hit is skipped instead of ending the search.
/// </summary>
public readonly record struct ChildProcessRules(bool RequireExeSuffix, bool RequireExecutableBit)
{
    public static ChildProcessRules Windows { get; } = new(RequireExeSuffix: true, RequireExecutableBit: false);

    public static ChildProcessRules Unix { get; } = new(RequireExeSuffix: false, RequireExecutableBit: true);
}
