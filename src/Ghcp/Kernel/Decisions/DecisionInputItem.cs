namespace Ghcp.Kernel.Decisions;

/// <summary>One public decisions input item: message, function/custom tool call or tool output.</summary>
public sealed class DecisionInputItem
{
    public enum ItemKind
    {
        Message,
        FunctionCall,
        FunctionCallOutput,
        CustomToolCall,
        CustomToolCallOutput,
    }

    private DecisionInputItem(
        ItemKind kind,
        string? role,
        string? contentText,
        IReadOnlyList<DecisionContentPart>? contentParts,
        string? phase,
        string? arguments,
        string? input,
        string? callId,
        string? name,
        string? id,
        string? namespaceValue,
        string? status,
        string? outputText,
        IReadOnlyList<DecisionContentPart>? outputParts)
    {
        Kind = kind;
        Role = role;
        ContentText = contentText;
        ContentParts = contentParts;
        Phase = phase;
        Arguments = arguments;
        Input = input;
        CallId = callId;
        Name = name;
        Id = id;
        Namespace = namespaceValue;
        Status = status;
        OutputText = outputText;
        OutputParts = outputParts;
    }

    public ItemKind Kind { get; }

    public bool IsMessage => Kind == ItemKind.Message;

    public string? Role { get; }

    public string? ContentText { get; }

    public IReadOnlyList<DecisionContentPart>? ContentParts { get; }

    public string? Phase { get; }

    public string? Arguments { get; }

    public string? Input { get; }

    public string? CallId { get; }

    public string? Name { get; }

    public string? Id { get; }

    public string? Namespace { get; }

    public string? Status { get; }

    public string? OutputText { get; }

    public IReadOnlyList<DecisionContentPart>? OutputParts { get; }

    public static DecisionInputItem ForMessage(
        string role,
        string? contentText,
        IReadOnlyList<DecisionContentPart>? contentParts,
        string? phase = null) =>
        new(ItemKind.Message, role, contentText, contentParts, phase, null, null, null, null, null, null, null, null, null);

    public static DecisionInputItem ForFunctionCall(
        string arguments,
        string callId,
        string name,
        string? id,
        string? namespaceValue,
        string? status) =>
        new(ItemKind.FunctionCall, null, null, null, null, arguments, null, callId, name, id, namespaceValue, status, null, null);

    public static DecisionInputItem ForFunctionCallOutput(
        string callId,
        string? outputText,
        IReadOnlyList<DecisionContentPart>? outputParts,
        string? id,
        string? status) =>
        new(ItemKind.FunctionCallOutput, null, null, null, null, null, null, callId, null, id, null, status, outputText, outputParts);

    public static DecisionInputItem ForCustomToolCall(
        string input,
        string callId,
        string name,
        string? id,
        string? namespaceValue,
        string? status) =>
        new(ItemKind.CustomToolCall, null, null, null, null, null, input, callId, name, id, namespaceValue, status, null, null);

    public static DecisionInputItem ForCustomToolCallOutput(
        string callId,
        string? outputText,
        IReadOnlyList<DecisionContentPart>? outputParts,
        string? id,
        string? status) =>
        new(ItemKind.CustomToolCallOutput, null, null, null, null, null, null, callId, null, id, null, status, outputText, outputParts);
}
