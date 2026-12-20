namespace Ghcp.Platform;

public interface IApprovalPrompt : IDisposable
{
    void Prompt(string text);

    // Cancellation must end the read before the prompt can be disposed and handed over.
    ValueTask<ApprovalInput> ReadAsync(CancellationToken cancellationToken);
}
