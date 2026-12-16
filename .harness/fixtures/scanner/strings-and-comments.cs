using System;

namespace Ghcp.ScannerCases.Strings;

// public class CommentedOut { }
/* public record AlsoCommented(int Value);
   public struct AlsoCommentedStruct { } */

public static class Text
{
    public const string Regular = "public class Fake { }";

    public const string Verbatim = @"public record AlsoNot(int Value);";

    public const string Interpolated = $"interface {nameof(Text)} class";

    public const string Raw = """
        public struct NotAType
        """;

    public static string Escape() => "quote \" class Fake2 record";

    public static char Character() => '"';
}
