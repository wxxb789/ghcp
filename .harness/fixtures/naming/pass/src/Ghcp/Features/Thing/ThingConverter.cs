namespace Ghcp.Features.Thing;

public sealed class ThingConverter<TOut>
    where TOut : class
{
    public string Raw => """
        class NotADeclaration { }
        record Fake(string Name);
        """;

    public string Verbatim => @"class AlsoNot { }";

    // class CommentedOut { }
    /* struct AlsoCommented { } */

    public delegate (int Code, string Text) Descriptor<TValue>(TValue value);

    public delegate void Callback();

    private sealed class Inner
    {
    }

    public TOut Convert<TOut2>(TOut2 value)
        where TOut2 : class, new()
    {
        return default!;
    }
}
