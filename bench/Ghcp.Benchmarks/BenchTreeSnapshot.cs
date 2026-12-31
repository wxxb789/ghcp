using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Benchmarks;

/// <summary>
/// Every mutable part of a parsed tree, so a setup can prove that the stage it measures on a shared
/// tree leaves that tree as the parser built it.
/// </summary>
internal static class BenchTreeSnapshot
{
    public static List<object?> Capture(JsonRewriteNode root)
    {
        var state = new List<object?>();
        Add(root, state);
        return state;
    }

    private static void Add(JsonRewriteNode node, List<object?> state)
    {
        state.Add(node);
        state.Add(node.Modified);
        state.Add(node.OriginalIndex);
        state.Add(node.OwnedText);
        state.Add(node.Properties?.Count);
        state.Add(node.Elements?.Count);
        if (node.Properties is { } properties)
        {
            foreach (JsonRewriteProperty property in properties)
            {
                state.Add(property);
                state.Add(property.Name);
                Add(property.Value, state);
            }
        }

        if (node.Elements is { } elements)
        {
            foreach (JsonRewriteNode element in elements)
            {
                Add(element, state);
            }
        }
    }
}
