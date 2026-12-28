using System.Collections.Frozen;

namespace Ghcp.CodecTests;

internal static class DeltaIds
{
    public static FrozenSet<string> ChatWire { get; } = Set(
        "chat-token-field", "legacy-upgrade", "chat-validation-current-fields", "chat-duplicate-keys",
        "chat-invalid-utf8", "chat-content-type", "chat-response-no-choices");

    public static FrozenSet<string> ChatFrames { get; } = Set(
        "chat-token-field", "legacy-upgrade", "chat-validation-current-fields", "chat-duplicate-keys",
        "chat-invalid-utf8", "chat-content-type", "chat-response-no-choices");

    public static FrozenSet<string> ChatValidator { get; } = Set(
        "chat-validation-current-fields", "chat-duplicate-keys", "chat-invalid-utf8", "chat-content-type", "legacy-upgrade");

    public static FrozenSet<string> MessagesWire { get; } = Set(
        "legacy-upgrade", "messages-duplicate-keys", "messages-invalid-utf8", "messages-content-type",
        "messages-response-bytes", "messages-sse-multiline", "messages-family-native",
        "diagnostic-headers", "runtime-error-message", "chat-response-no-choices");

    public static FrozenSet<string> ResponsesWire { get; } = Set(
        "legacy-upgrade", "deprecated-dropped", "responses-schema-annotation-scope", "responses-duplicate-keys",
        "responses-invalid-utf8", "responses-content-type", "responses-response-bytes", "responses-sse-multiline",
        "diagnostic-headers", "runtime-error-message");

    public static FrozenSet<string> ErrorRoute { get; } = Set(
        "legacy-upgrade", "messages-duplicate-keys", "messages-invalid-utf8", "messages-content-type",
        "messages-chat-no-choices", "messages-response-bytes", "messages-sse-multiline",
        "messages-family-native",
        "diagnostic-headers", "runtime-error-message", "chat-response-no-choices");

    public static FrozenSet<string> ResponsesResources { get; } = Set(
        "legacy-upgrade", "deprecated-dropped", "runtime-error-message", "diagnostic-headers", "responses-response-bytes");

    // Mirrors the fixture-relevant IDs in the parity matrix's delta table.
    public static FrozenSet<string> All { get; } = Set(
        "chat-token-field", "legacy-upgrade", "deprecated-dropped",
        "messages-chat-no-choices",
        "messages-duplicate-keys", "messages-invalid-utf8", "messages-content-type", "messages-response-bytes",
        "messages-sse-multiline", "messages-family-native", "runtime-error-message", "chat-validation-current-fields",
        "chat-duplicate-keys", "chat-invalid-utf8", "chat-content-type", "chat-response-no-choices", "diagnostic-headers",
        "responses-schema-annotation-scope", "responses-duplicate-keys", "responses-invalid-utf8", "responses-content-type",
        "responses-response-bytes", "responses-sse-multiline",
        "lossy-counted", "messages-schema-precision", "tokenizer",
        "messages-responses-stream-json-error", "messages-responses-stream-shape-error",
        "count-tokens-special-tokens",
        "auxiliary-json-safety", "auxiliary-content-type", "auxiliary-response-bytes", "request-body-caps");

    private static FrozenSet<string> Set(params string[] ids) => ids.ToFrozenSet(StringComparer.Ordinal);
}
