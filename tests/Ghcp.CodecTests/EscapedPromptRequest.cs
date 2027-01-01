using System.IO.Pipelines;
using System.Text;
using Ghcp.Kernel.Conversation;

namespace Ghcp.CodecTests;

/// <summary>A Messages request whose one system block holds the given raw JSON string content.</summary>
internal static class EscapedPromptRequest
{
    public static byte[] Create(string content) => Encoding.UTF8.GetBytes(
        """{"model":"claude-opus-5.5","max_tokens":10,"system":[{"type":"text","text":" """.TrimEnd()
        + content
        + """
            ","cache_control":{"type":"ephemeral","scope":"x"}}],"messages":[{"role":"user","content":"hi"}]}
            """);

    public static async Task<RequestBufferLease> LeaseAsync(byte[] body, CancellationToken ct)
    {
        using var stream = new MemoryStream(body);
        PipeReader pipe = PipeReader.Create(stream);
        RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, cancellationToken: ct);
        await pipe.CompleteAsync();
        return lease;
    }
}
