using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;

namespace Ghcp.Features.M365Command;

internal static class M365CommandOutput
{
    internal static void Status(TextWriter output, bool json, IReadOnlyList<M365BackendStatus> status)
    {
        if (!json)
        {
            foreach (M365BackendStatus state in status)
            {
                output.WriteLine($"{state.Backend}: {state.Availability} ({state.InstallState.Kind}) {state.Cause}");
            }

            return;
        }

        Json(output, writer =>
        {
            writer.WriteStartArray();
            foreach (M365BackendStatus state in status)
            {
                writer.WriteStartObject();
                writer.WriteString("backend"u8, state.Backend);
                writer.WriteString("availability"u8, state.Availability.ToString());
                writer.WriteString("cause"u8, state.Cause);
                writer.WriteStartObject("installState"u8);
                writer.WriteString("kind"u8, state.InstallState.Kind.ToString());
                writer.WriteString("path"u8, state.InstallState.Path);
                writer.WriteString("version"u8, state.InstallState.Version);
                if (state.InstallState.Verified is { } verified)
                {
                    writer.WriteBoolean("verified"u8, verified);
                }
                else
                {
                    writer.WriteNull("verified"u8);
                }

                writer.WriteString("cause"u8, state.InstallState.Cause);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    internal static void Accounts(TextWriter output, bool json, IReadOnlyList<M365BrokerAccount> accounts)
    {
        if (!json)
        {
            foreach (M365BrokerAccount account in accounts)
            {
                output.WriteLine($"{account.HomeAccountId}\t{account.Username}\t{account.Environment}");
            }

            return;
        }

        Json(output, writer =>
        {
            writer.WriteStartArray();
            foreach (M365BrokerAccount account in accounts)
            {
                writer.WriteStartObject();
                writer.WriteString("homeAccountId"u8, account.HomeAccountId);
                writer.WriteString("username"u8, account.Username);
                writer.WriteString("environment"u8, account.Environment);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    internal static void Token(TextWriter output, bool json, M365BrokerToken token)
    {
        if (!json)
        {
            string expiry = token.ExpiresAt.ToString("O", CultureInfo.InvariantCulture);
            output.WriteLine($"{token.ServingBackend}: token length {token.Value.Length}, expires {expiry}");
            return;
        }

        Json(output, writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("backend"u8, token.ServingBackend);
            writer.WriteNumber("tokenLength"u8, token.Value.Length);
            writer.WriteString("expiresAt"u8, token.ExpiresAt);
            writer.WriteEndObject();
        });
    }

    internal static void Install(TextWriter output, bool json, M365BackendInstallState state)
    {
        if (!json)
        {
            output.WriteLine($"msal: {state.Kind} {state.Path} ({state.Version})");
            return;
        }

        Json(output, writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("backend"u8, "msal");
            writer.WriteStartObject("installState"u8);
            writer.WriteString("kind"u8, state.Kind.ToString());
            writer.WriteString("path"u8, state.Path);
            writer.WriteString("version"u8, state.Version);
            if (state.Verified is { } verified)
            {
                writer.WriteBoolean("verified"u8, verified);
            }
            else
            {
                writer.WriteNull("verified"u8);
            }

            writer.WriteString("cause"u8, state.Cause);
            writer.WriteEndObject();
            writer.WriteEndObject();
        });
    }

    internal static int Failure(TextWriter output, TextWriter error, bool json, M365BrokerFailure failure)
    {
        IReadOnlyList<M365BackendFailure> entries = failure.Entries ?? [];
        if (!json)
        {
            error.WriteLine($"ghcp: {failure.Class} (class {failure.ExitClass}): {failure.Cause}");
            foreach (M365BackendFailure entry in entries)
            {
                error.WriteLine($"  {entry.Backend}: {entry.Class} ({entry.Code}): {entry.Cause}");
            }

            return 1;
        }

        Json(output, writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("class"u8, failure.Class.ToString());
            writer.WriteNumber("exitClass"u8, failure.ExitClass);
            writer.WriteString("cause"u8, failure.Cause);
            writer.WriteStartArray("entries"u8);
            foreach (M365BackendFailure entry in entries)
            {
                writer.WriteStartObject();
                writer.WriteString("backend"u8, entry.Backend);
                writer.WriteString("class"u8, entry.Class.ToString());
                if (entry.Code is { } code)
                {
                    writer.WriteNumber("code"u8, code);
                }
                else
                {
                    writer.WriteNull("code"u8);
                }

                writer.WriteString("cause"u8, entry.Cause);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
        return 1;
    }

    private static void Json(TextWriter output, Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        write(writer);
        writer.Flush();
        output.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
    }
}
