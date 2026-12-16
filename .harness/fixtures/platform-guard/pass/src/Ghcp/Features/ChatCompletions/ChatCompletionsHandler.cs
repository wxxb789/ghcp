using System;

namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler
{
    // OperatingSystem.IsWindows() belongs in src/Ghcp/Platform, never in a feature.
    private const string Hint = "OperatingSystem.IsWindows() would be a platform leak";

    public static string Describe() => Hint;
}
