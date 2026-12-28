using System.Text.Json;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

internal static class TranslationEvidenceCases
{
    internal static bool SelfTestRequired =>
        string.Equals(Environment.GetEnvironmentVariable("GHCP_SELFTEST_REQUIRED"), "1", StringComparison.Ordinal);

    internal static string EvidencePath(string root, string name) => Path.Combine(root, "docs", "evidence", Goal, name);

    internal static HashSet<string> Names(JsonDocument document) => document.RootElement.EnumerateArray()
        .Select(item => ReadName(item)).ToHashSet(StringComparer.Ordinal);

    internal static (Dictionary<string, string> Cases, string? Rid)? ReadResults(string root, string kind, string variable)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        if (path is null)
        {
            string artifact = Path.Combine(root, "artifacts", kind + ".json");
            string committed = EvidencePath(root, kind + ".json");
            if (File.Exists(artifact))
            {
                path = artifact;
            }
            else if (kind == "selftest" && SelfTestRequired)
            {
                throw new FileNotFoundException(
                    $"The live self-test artifact is required at {artifact}; the committed fallback is not accepted in CI.",
                    artifact);
            }
            else if (File.Exists(committed))
            {
                path = committed;
            }
            else
            {
                return null;
            }
        }
        else if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException($"{variable} must be an absolute path to the {kind} JSON artifact.");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Supply an actual {kind} result at {path}, or set {variable} to its absolute path.", path);
        }

        using JsonDocument document = FixtureJson.ReadDocument(path);
        bool smoke = kind == "smoke";
        JsonElement report = document.RootElement;
        if (report.GetProperty(smoke ? "schema_version" : "schema").GetInt32() != 1)
        {
            throw new InvalidDataException($"Unexpected evidence schema in {path}.");
        }

        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement item in report.GetProperty(smoke ? "checks" : "cases").EnumerateArray())
        {
            string name = ReadName(item.GetProperty("name"));
            bool notRun = !smoke
                && item.TryGetProperty("notRun", out JsonElement notRunElement)
                && notRunElement.GetBoolean();
            string? status = smoke
                ? item.GetProperty("status").GetString()
                : notRun ? "not-run" : item.GetProperty("passed").GetBoolean() ? "pass" : "fail";
            if (status is not ("pass" or "fail" or "not-run") || !results.TryAdd(name, status))
            {
                throw new InvalidDataException($"Duplicate case or invalid status for {name} in {path}.");
            }
        }

        return (results, smoke ? report.GetProperty("rid").GetString() : null);
    }

    internal static string[] Failures(IEnumerable<string> expected, Dictionary<string, string> results) => expected
        .Order(StringComparer.Ordinal)
        .Select(name => results.TryGetValue(name, out string? status) ? (status == "pass" ? null : $"{name}: {status}") : $"{name}: missing")
        .OfType<string>()
        .ToArray();

    private static string ReadName(JsonElement item) => item.GetString() is { Length: > 0 } name
        ? name
        : throw new InvalidDataException("Evidence names must be nonempty strings.");
}
