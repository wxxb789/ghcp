using System.Diagnostics;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class EvidenceClausesTests
{
    private const string Goal = "0007a-canonical-ir-chat-translation";

    [Test, Timeout(10_000)]
    public async Task MapCovers0007aAndAnyAttestationMatches(CancellationToken ct)
    {
        string root = RepositoryRoot();
        string evidence = Path.Combine(root, "docs", "evidence", Goal);
        using JsonDocument map = LoadJson(Path.Combine(evidence, "clauses.json"));
        HashSet<string> requiredIds = new(StringComparer.Ordinal)
        {
            "J.1",
            "J.2",
            "J.3",
            "J.4",
            "J.5",
            "J.6",
            "J.7",
            "J.8",
            "J.9",
            "J.10",
            "Done.1.gate",
            "Done.1.baseline",
            "Done.1.ci",
            "Done.1.aot",
            "Done.1.test-timeout",
            "Done.1.egress",
            "Done.2.self-test",
            "Done.3.counts",
            "Done.3.aot-parity",
            "Done.3.request",
            "Done.3.response",
            "Done.3.stream",
            "Done.3.selector",
            "Done.3.fidelity",
            "Done.3.lease",
            "Done.3.synthetic",
            "Done.3.provenance",
            "Done.3.deprecated",
            "Done.3.pending",
            "Done.3.matrix",
            "Done.3.clauses",
            "Done.3.artifact-tests",
            "Done.3.mutations",
            "Done.3.js-json",
            "Done.3.host",
            "Done.4.matrix",
            "Done.4.adapter-count",
            "Done.4.smoke",
            "Done.4.analyzers",
            "Done.4.deprecated",
            "Done.5.mutations",
            "Done.6.mutations",
            "Done.6.clause-map",
            "Done.6.evidence-only",
            "Done.6.artifacts",
            "Done.6.merge",
            "Done.7.routing",
            "Done.7.cut-line",
            "Done.8.failure-control",
            "Done.9.cut-line",
        };

        HashSet<string> mappedIds = new(StringComparer.Ordinal);
        HashSet<(string Clause, string Test)> mappedTests = [];
        HashSet<(string Clause, string Command)> mappedCommands = [];

        foreach (JsonElement entry in map.RootElement.EnumerateArray())
        {
            await Assert.That(entry.EnumerateObject().Count()).IsEqualTo(2);
            string clause = entry.GetProperty("clause").GetString()!;
            mappedIds.Add(clause);
            bool hasTest = entry.TryGetProperty("testFqn", out JsonElement test);
            bool hasCommand = entry.TryGetProperty("command", out JsonElement command);
            await Assert.That(hasTest ^ hasCommand).IsTrue();
            string? source = (hasTest ? test : command).GetString();
            await Assert.That(string.IsNullOrWhiteSpace(source)).IsFalse();
            await Assert.That(hasTest ? mappedTests.Add((clause, source!)) : mappedCommands.Add((clause, source!))).IsTrue();
        }

        await Assert.That(mappedTests.Count > 0).IsTrue();
        await Assert.That(string.Join(",", requiredIds.Except(mappedIds).Order(StringComparer.Ordinal))).IsEqualTo("");
        await Assert.That(string.Join(",", mappedIds.Except(requiredIds).Order(StringComparer.Ordinal))).IsEqualTo("");
        string checkPath = Path.Combine(evidence, "clauses.check.json");

        // The code commit must produce its TRX before the later evidence commit can include a report.
        // In that phase, this test only validates the map; it is not a CI attestation.
        if (!File.Exists(checkPath))
        {
            return;
        }

        using JsonDocument check = LoadJson(checkPath);
        string commit = check.RootElement.GetProperty("commit").GetString()!;
        long runId = check.RootElement.GetProperty("runId").GetInt64();
        await Assert.That(commit.Length == 40 && commit.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')).IsTrue();
        await Assert.That(runId > 0).IsTrue();

        HashSet<(string Clause, string Test)> checkedTests = [];
        foreach (JsonElement entry in check.RootElement.GetProperty("entries").EnumerateArray())
        {
            await Assert.That(entry.GetProperty("outcome").GetString()).IsEqualTo("Passed");
            await Assert.That(checkedTests.Add((entry.GetProperty("clause").GetString()!, entry.GetProperty("testFqn").GetString()!))).IsTrue();
        }

        await Assert.That(string.Join(",", mappedTests.Except(checkedTests).Order())).IsEqualTo("");
        await Assert.That(string.Join(",", checkedTests.Except(mappedTests).Order())).IsEqualTo("");
        await Assert.That(await GitExitCode(root, ct, "merge-base", "--is-ancestor", commit, "HEAD")).IsEqualTo(0);
    }

    private static JsonDocument LoadJson(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return JsonDocument.Parse(stream);
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Expected the test binary to run inside the Ghcp checkout.");
    }

    private static async Task<int> GitExitCode(string root, CancellationToken ct, params string[] arguments)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = root, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Could not start git.");
        await child.WaitForExitAsync(ct);
        return child.ExitCode;
    }
}
