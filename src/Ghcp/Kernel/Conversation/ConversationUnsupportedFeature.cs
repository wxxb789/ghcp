namespace Ghcp.Kernel.Conversation;

/// <summary>An IR feature an outbound wire cannot express; a client adapter maps it to its error dialect.</summary>
public enum ConversationUnsupportedFeature
{
    OutputFormat,
    ServiceTier,
    BuiltinTool,
    InlineToolDefinition,
    StopSequences,
    ToolStrict,
    ReasoningEffort,
    StructuredOutput,
    MaxOutputTokens,
    InputImage,
    InputContent,
}
