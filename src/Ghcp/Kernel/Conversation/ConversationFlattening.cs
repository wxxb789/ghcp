using System.Text;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Kernel.Conversation;

/// <summary>
/// The text forms a wire uses when it cannot carry a part structurally
/// (ghc-proxy `formatDocumentBlock`, `formatSearchResultBlock`, `formatToolReferenceBlock`
/// and `systemContentBlockText`). Shared by the Chat and Responses encoders so the two
/// tiers flatten a part identically.
/// </summary>
public static class ConversationFlattening
{
    /// <summary>
    /// Chat's placeholder for a document outside a tool result, and the inlined form inside
    /// one: the text when the source carried text, else a reference label.
    /// </summary>
    public static string FormatDocument(ConversationPart.DocumentPart document, bool inToolResult)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!inToolResult)
        {
            return $"[document attachment omitted: {document.SourceType.Decode()}]";
        }

        if (document.Text is { } content)
        {
            string value = TrimJs(content.Decode());
            return value.Length == 0 ? "[document]" : "[document]\n" + value;
        }

        return Reference(document) is { } reference ? $"[document: {reference.Decode()}]" : "[document]";
    }

    /// <summary>The document's own source reference: url, then file id, then media type.</summary>
    public static ConversationText? Reference(ConversationPart.DocumentPart document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Url ?? document.FileId ?? document.MediaType;
    }

    public static string FormatSearchResult(ConversationPart.SearchResultPart search)
    {
        ArgumentNullException.ThrowIfNull(search);
        var text = new StringBuilder("[search result]\nTitle: ");
        text.Append(search.Title.Decode()).Append("\nSource: ").Append(search.Source.Decode());
        string separator = "\nContent:\n";
        foreach (ConversationText content in search.Content)
        {
            string part = TrimJs(content.Decode());
            if (part.Length != 0)
            {
                text.Append(separator).Append(part);
                separator = "\n";
            }
        }

        return text.ToString();
    }

    public static string ToolReference(ConversationPart.ToolReferencePart reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return $"[tool reference: {reference.Name.Decode()}]";
    }

    public static string ToolRemoval(ConversationPart.ToolRemovalPart removal)
    {
        ArgumentNullException.ThrowIfNull(removal);
        string? server = removal.ServerName?.Decode();
        string name = removal.Name.Decode();
        string label = string.IsNullOrEmpty(server)
            ? (name.Length == 0 ? "unknown tool" : name)
            : (name.Length == 0 ? server : $"{server}/{name}");
        return $"[tool removed: {label}]";
    }

    private static string TrimJs(string value) => SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(value));
}
