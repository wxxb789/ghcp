namespace Ghcp.Kernel.JsonRewrite;

public sealed class JsonRewriteProperty
{
    private object _name;

    public JsonRewriteProperty(string name, JsonRewriteNode value) : this(name, value, default)
    {
    }

    internal JsonRewriteProperty(string name, JsonRewriteNode value, ReadOnlyMemory<byte> originalToken)
    {
        _name = CreateName(name, originalToken);
        Value = value;
    }

    public string Name
    {
        get => _name is string text ? text : ((EscapedPropertyName)_name).Text;
        set => _name = CreateName(value, default);
    }

    public JsonRewriteNode Value { get; set; }

    internal ReadOnlyMemory<byte> EscapedName => _name is EscapedPropertyName escaped ? escaped.Token : default;

    private static object CreateName(string name, ReadOnlyMemory<byte> originalToken) =>
        JsonWireString.FindUnpairedSurrogate(name) < 0
            ? name
            : new EscapedPropertyName(name, originalToken.IsEmpty ? JsonWireString.Encode(name) : originalToken);

    private sealed record EscapedPropertyName(string Text, ReadOnlyMemory<byte> Token);
}
