namespace Ghcp.Platform;

/// <summary>
/// The per-OS rules of <see cref="ChildProcessRunner"/>. Windows refuses a batch target (Node's
/// <c>execFile</c> refuses one without a shell, CVE-2024-27980); Unix requires the execute bit when a
/// bare name is resolved onto <c>PATH</c>, as <c>execvp</c> does, so a non-executable first hit is
/// skipped instead of ending the search.
/// </summary>
public readonly record struct ChildProcessRules(bool RefuseBatchFiles, bool RequireExecutableBit)
{
    public static ChildProcessRules Windows { get; } = new(RefuseBatchFiles: true, RequireExecutableBit: false);

    public static ChildProcessRules Unix { get; } = new(RefuseBatchFiles: false, RequireExecutableBit: true);
}
