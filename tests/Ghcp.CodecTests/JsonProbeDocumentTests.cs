using System.Text;
using Ghcp.Kernel.JsonProbe;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>The probe accepts exactly what the tree parser with duplicate-key rejection accepts.</summary>
public sealed class JsonProbeDocumentTests
{
    [Test, Timeout(10_000)]
    public async Task ProbeAcceptsExactlyWhatTheParserAccepts(CancellationToken ct)
    {
        var bodies = new List<byte[]>(MessagesValidationBodies.All)
        {
            new byte[] { 0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}' },
            new byte[] { 0xEF, 0xBB, 0xBF },
            new byte[] { (byte)'"', 0xC3, 0x28, (byte)'"' },
            new byte[] { (byte)'"', 0xED, 0xA0, 0x80, (byte)'"' },
            Encoding.UTF8.GetBytes(new string('[', 1024) + new string(']', 1024)),
            Encoding.UTF8.GetBytes(new string('[', 1025) + new string(']', 1025)),
            Encoding.UTF8.GetBytes("""{"a":1,}"""),
            Encoding.UTF8.GetBytes("""{"a":1}//c"""),
            Encoding.UTF8.GetBytes("""{"a":"\x"}"""),
            Encoding.UTF8.GetBytes("""{"a":01}"""),
            Encoding.UTF8.GetBytes(Large(duplicate: false)),
            Encoding.UTF8.GetBytes(Large(duplicate: true)),
        };
        var mismatches = new List<string>();
        int accepted = 0;
        foreach (byte[] body in bodies)
        {
            bool expected = JsonRewriteParser.Parse(body, rejectDuplicateKeys: true).Success;
            using JsonProbeDocument document = JsonProbeDocument.Probe(body);
            accepted += expected ? 1 : 0;
            if (document.Success != expected && mismatches.Count < 10)
            {
                mismatches.Add($"parser={expected}: {Encoding.UTF8.GetString(body)}");
            }
        }

        await Assert.That(string.Join('\n', mismatches)).IsEqualTo(string.Empty);
        await Assert.That(accepted).IsGreaterThan(0);
        await Assert.That(bodies.Count - accepted).IsGreaterThan(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    /// <summary>More properties than the linear scan takes, the last one an escaped repeat of the first.</summary>
    private static string Large(bool duplicate)
    {
        string properties = string.Join(',', Enumerable.Range(0, 2000).Select(static index => $"\"p{index}\":{index}"));
        return "{" + properties + (duplicate ? ",\"\\u0070\\u0030\":1}" : "}");
    }
}
