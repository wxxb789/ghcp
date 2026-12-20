namespace Ghcp.Platform;

public interface IApprovalPrompt : IDisposable
{
    void Prompt(string text);

    ValueTask<ApprovalInput> ReadAsync();
}
