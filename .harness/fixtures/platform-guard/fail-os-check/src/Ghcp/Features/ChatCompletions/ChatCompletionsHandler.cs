using System;

namespace Ghcp.Features.ChatCompletions;

public static class ChatCompletionsHandler
{
    public static string RuntimeLabel() => OperatingSystem.IsWindows() ? "windows" : "other";
}
