using System.CodeDom.Compiler;

namespace BannedApiBuildFixture;

[GeneratedCode("Fixture", "1")]
public static class HandwrittenAttribute
{
    public static bool IsDigit(char value) => char.IsDigit(value);
}
