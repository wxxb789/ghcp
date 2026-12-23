using System.Text;

namespace Ghcp.CodecTests.Platform;

public sealed class MsalRuntimeNoticeTests
{
    private const string ExpectedNotice =
        "Declarations transcribed from Microsoft's MSALRuntime*.h headers. " +
        "Copyright (c) Microsoft Corporation. " +
        "Licensed under the MIT License. " +
        "Permission is hereby granted, free of charge, to any person obtaining a copy of this software " +
        "and associated documentation files (the \"Software\"), to deal in the Software without restriction, " +
        "including without limitation the rights to use, copy, modify, merge, publish, distribute, " +
        "sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is " +
        "furnished to do so, subject to the following conditions: " +
        "The above copyright notice and this permission notice shall be included in all copies or " +
        "substantial portions of the Software. " +
        "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT " +
        "NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND " +
        "NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, " +
        "DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, " +
        "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE. " +
        "Source: pymsalruntime-0.15.0a1.tar.gz, build_resources/MSALRuntime*.h " +
        "SHA-256: 7c130097af4364ee7fae4fe8aa7639c81886d571c1a1fafca85278529a78190d";

    [Test, Timeout(10_000)]
    public async Task SourceHeaderAndThirdPartyNoticesCarryTheSameMicrosoftMitNotice(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = MsalRuntimeTestSupport.RepoRoot();
        string source = await File.ReadAllTextAsync(
            Path.Combine(root, "src", "Ghcp", "Platform", "Windows", "MsalRuntimeNative.cs"), ct);
        string notices = await File.ReadAllTextAsync(
            Path.Combine(root, "THIRD_PARTY_NOTICES.md"), ct);
        string normalizedSource = Normalize(source);
        string normalizedNotices = Normalize(notices);
        await Assert.That(normalizedSource.Contains(ExpectedNotice, StringComparison.Ordinal)).IsTrue();
        await Assert.That(normalizedNotices.Contains(ExpectedNotice, StringComparison.Ordinal)).IsTrue();
        await Assert.That(source.StartsWith(
            "// Declarations transcribed from Microsoft's MSALRuntime*.h headers.", StringComparison.Ordinal)).IsTrue();
    }

    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool space = false;
        for (int index = 0; index < text.Length; index++)
        {
            char current = text[index];
            if (index + 1 < text.Length && current == '/' && text[index + 1] == '/')
            {
                index++;
                space = true;
            }
            else if (char.IsWhiteSpace(current))
            {
                space = true;
            }
            else
            {
                if (space && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(current);
                space = false;
            }
        }

        return builder.ToString();
    }
}
