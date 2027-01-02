using System.Diagnostics;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// The test-build counting seam of the A-to-A rule (Goal 0025 C8): every call site is compiled away
/// unless <c>GHCP_TEST_SEAMS</c> is defined, so published and benchmark binaries carry no hook. The tally
/// follows the execution context, so parallel tests do not see each other.
/// </summary>
internal static class JsonParseObserver
{
    public const string Symbol = "GHCP_TEST_SEAMS";

    private static readonly AsyncLocal<JsonParseTally?> Current = new();

    /// <summary>Counts what runs in this execution context from here on.</summary>
    public static JsonParseTally Observe() => Current.Value = new JsonParseTally();

    [Conditional(Symbol)]
    public static void FullDocument() => Current.Value?.AddFullDocument();

    [Conditional(Symbol)]
    public static void SubDocument() => Current.Value?.AddSubDocument();

    [Conditional(Symbol)]
    public static void Node() => Current.Value?.AddNode();

    [Conditional(Symbol)]
    public static void IrDecode() => Current.Value?.AddIrDecode();
}
