namespace Ghcp.Platform;

public interface IApprovalPrompt : IDisposable
{
    /// <summary>Renders the prompt; false when the terminal detached and nothing reached the operator.</summary>
    bool Prompt(string text);

    // Cancellation must end the read before the prompt can be disposed and handed over.
    ValueTask<ApprovalInput> ReadAsync(CancellationToken cancellationToken);
}
