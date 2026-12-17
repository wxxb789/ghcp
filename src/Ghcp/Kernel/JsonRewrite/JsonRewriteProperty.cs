namespace Ghcp.Kernel.JsonRewrite;

public sealed class JsonRewriteProperty
{
    public JsonRewriteProperty(string name, JsonRewriteNode value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; set; }

    public JsonRewriteNode Value { get; set; }
}
