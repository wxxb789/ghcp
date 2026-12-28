namespace Ghcp.Kernel.Decisions;

/// <summary>A public decisions choice option: string or boolean value plus optional description.</summary>
public sealed class DecisionChoiceOption
{
    private DecisionChoiceOption(bool isBoolean, bool booleanValue, string? stringValue, string? description)
    {
        IsBoolean = isBoolean;
        BooleanValue = booleanValue;
        StringValue = stringValue;
        Description = description;
    }

    public bool IsBoolean { get; }

    public bool BooleanValue { get; }

    public string? StringValue { get; }

    public string? Description { get; }

    public string CanonicalKey =>
        IsBoolean
            ? "boolean:" + (BooleanValue ? "true" : "false")
            : "string:" + StringValue;

    public static DecisionChoiceOption ForString(string value, string? description = null) =>
        new(false, false, value, description);

    public static DecisionChoiceOption ForBoolean(bool value, string? description = null) =>
        new(true, value, null, description);
}
