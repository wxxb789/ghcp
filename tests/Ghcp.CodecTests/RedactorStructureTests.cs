using System.Diagnostics;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The redactor's structural proofs, run through the harness command `corpus-redact` so the test asserts the
/// production rules instead of a second implementation.
/// </summary>
public sealed class RedactorStructureTests
{
    private static readonly Lazy<Dictionary<string, (bool Passed, string Detail)>> Proofs = new(RunProofs);

    /// <summary>
    /// The proof run starts a `dotnet fsi` child, which costs far more than the 10 s per-test bound that
    /// `test-timeout` enforces: force it once here so each test only asserts on the parsed result.
    /// </summary>
    [Before(Class)]
    public static void RunTheHarnessOnce()
    {
        _ = Proofs.Value;
    }

    [Test, Timeout(10_000)]
    public async Task CleanBodyRedactsToIdenticalBytes(CancellationToken ct)
    {
        var proof = await Proof("identity", ct);
        await Assert.That(proof.Passed).IsTrue().Because(proof.Detail);
    }

    [Test, Timeout(10_000)]
    public async Task ProseFillKeepsStructureBlockOrderAndCacheControl(CancellationToken ct)
    {
        var proof = await Proof("structure", ct);
        await Assert.That(proof.Passed).IsTrue().Because(proof.Detail);
    }

    [Test, Timeout(10_000)]
    public async Task RunTimeValuesAreSubstitutedAndNeverLeak(CancellationToken ct)
    {
        var proof = await Proof("substitution", ct);
        await Assert.That(proof.Passed).IsTrue().Because(proof.Detail);
    }

    private static async Task<(bool Passed, string Detail)> Proof(string name, CancellationToken ct)
    {
        await Task.CompletedTask;
        return Proofs.Value.TryGetValue(name, out var proof) ? proof : (false, "the proof did not run");
    }

    private static Dictionary<string, (bool Passed, string Detail)> RunProofs()
    {
        string root = TranslationOracleFiles.RepoRoot();
        string output = Path.Combine(Path.GetTempPath(), "ghcp-redact-proof-" + Guid.NewGuid().ToString("N") + ".json");

        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("fsi");
        info.ArgumentList.Add("build.fsx");
        info.ArgumentList.Add("corpus-redact");
        info.ArgumentList.Add("--json");
        info.ArgumentList.Add(output);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

        using (Process process = Process.Start(info)!)
        {
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();

            if (!process.WaitForExit(280_000))
            {
                process.Kill(true);
                throw new InvalidOperationException("corpus-redact did not finish");
            }

            if (process.ExitCode != 0 && !File.Exists(output))
            {
                throw new InvalidOperationException(
                    $"corpus-redact exited {process.ExitCode}: {stderr}{stdout}");
            }
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(output));
        File.Delete(output);

        var proofs = new Dictionary<string, (bool, string)>(StringComparer.Ordinal);
        foreach (JsonElement item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            proofs[item.GetProperty("name").GetString()!] =
                (item.GetProperty("passed").GetBoolean(), item.GetProperty("detail").GetString() ?? "");
        }

        return proofs;
    }
}
