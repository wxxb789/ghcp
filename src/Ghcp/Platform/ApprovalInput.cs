namespace Ghcp.Platform;

public readonly record struct ApprovalInput(ApprovalInputKind Kind, ConsoleKeyInfo KeyInfo)
{
    public static ApprovalInput Cancel => new(ApprovalInputKind.Cancel, default);

    public static ApprovalInput EndOfInput => new(ApprovalInputKind.EndOfInput, default);

    public static ApprovalInput Key(ConsoleKey key, char character, ConsoleModifiers modifiers = 0) =>
        new(ApprovalInputKind.Key, new ConsoleKeyInfo(
            character,
            key,
            (modifiers & ConsoleModifiers.Shift) != 0,
            (modifiers & ConsoleModifiers.Alt) != 0,
            (modifiers & ConsoleModifiers.Control) != 0));
}
