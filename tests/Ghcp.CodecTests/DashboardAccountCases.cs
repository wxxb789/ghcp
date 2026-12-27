using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>Loads the hand-authored reference-derived account/session/credential cases fixture.</summary>
internal static class DashboardAccountCases
{
    private static readonly Lazy<JsonDocument> Document = new(Load);

    public static (int Status, string Message) Error(string id, string? account = null, string? hostname = null)
    {
        foreach (JsonElement entry in Document.Value.RootElement.GetProperty("accountErrors").EnumerateArray())
        {
            if (!string.Equals(entry.GetProperty("id").GetString(), id, StringComparison.Ordinal))
            {
                continue;
            }

            string message = entry.GetProperty("message").GetString()!;
            if (account is not null)
            {
                message = message.Replace("{account}", account, StringComparison.Ordinal);
            }

            if (hostname is not null)
            {
                message = message.Replace("{hostname}", hostname, StringComparison.Ordinal);
            }

            return (entry.GetProperty("status").GetInt32(), message);
        }

        throw new InvalidOperationException("Missing account case " + id);
    }

    public static string Failure(string key) =>
        Document.Value.RootElement.GetProperty("failureMessages").GetProperty(key).GetString()!;

    public static string CredentialError(string key, string? path = null, string? account = null, string? active = null)
    {
        string message = Document.Value.RootElement.GetProperty("credentials").GetProperty(key).GetString()!;
        return message
            .Replace("{path}", path ?? string.Empty, StringComparison.Ordinal)
            .Replace("{account}", account ?? string.Empty, StringComparison.Ordinal)
            .Replace("{active}", active ?? string.Empty, StringComparison.Ordinal);
    }

    public static string Session(string key) =>
        Document.Value.RootElement.GetProperty("session").GetProperty(key).GetString()!;

    public static int SessionCap =>
        Document.Value.RootElement.GetProperty("session").GetProperty("cap").GetInt32();

    private static JsonDocument Load() =>
        JsonDocument.Parse(File.ReadAllBytes(DashboardAccountEvidence.FixturePath("account-cases.json")));
}
