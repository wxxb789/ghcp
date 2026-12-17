using System.Text;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class ProxyErrorBodyTests
{
    /// <summary>
    /// The fallback body is wire bytes, not an object: `{"error":{"message":...,"type":...}}` in that order.
    /// A key swap keeps every JSON assertion green, so this pins the exact bytes (hex comparison, because the
    /// CodecTests also run NativeAOT and the reflection-based collection equivalency is trimmed away).
    /// </summary>
    [Test]
    public async Task EncodeWritesMessageBeforeTypeByteForByte()
    {
        byte[] expected = Encoding.UTF8.GetBytes("""{"error":{"message":"the message","type":"the type"}}""");

        byte[] actual = ProxyErrorBody.Encode("the message", "the type");

        await Assert.That(Convert.ToHexString(actual)).IsEqualTo(Convert.ToHexString(expected));
    }
}
