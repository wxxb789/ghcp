using System.Text.Json;
namespace Ghcp.Features.SelfcheckCommand;

/// <summary>The plain and <c>--json</c> forms of <see cref="SelfcheckResult"/>.</summary>
public static class SelfcheckCommandWriter
{
    public static void Write(SelfcheckResult result, bool json, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(output);

        if (json)
        {
            string text = JsonSerializer.Serialize(result, SelfcheckJsonContext.Default.SelfcheckResult);
            output.Write(text.Replace("\r\n", "\n", StringComparison.Ordinal));
            output.Write('\n');
            return;
        }

        output.WriteLine("ghcp selfcheck \u2014 tokenizer dynamic-chunk load");
        foreach (SelfcheckResult.TokenProbe probe in result.Probes)
        {
            output.WriteLine(probe.Ok
                ? "  [ok ] " + probe.Encoding + " tokens=" + probe.TokenCount
                : "  [FAIL] " + probe.Encoding + " error=" + probe.Error);
        }

        output.WriteLine();
        output.WriteLine("ghcp runtime probes");
        foreach (SelfcheckResult.RuntimeProbe probe in result.RuntimeProbes)
        {
            output.WriteLine(probe.Ok
                ? "  [ok ] " + probe.Name
                : "  [FAIL] " + probe.Name + " error=" + probe.Error);
        }

        output.WriteLine();
        int passed = result.Probes.Count(static probe => probe.Ok) + result.RuntimeProbes.Count(static probe => probe.Ok);
        int total = result.Probes.Count + result.RuntimeProbes.Count;
        output.WriteLine((result.Ok ? "PASS" : "FAIL") + " \u2014 " + passed + "/" + total + " probes passed");
    }
}
