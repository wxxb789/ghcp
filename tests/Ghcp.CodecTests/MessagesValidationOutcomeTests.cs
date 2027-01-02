using System.Security.Cryptography;
using System.Text;

namespace Ghcp.CodecTests;

/// <summary>
/// Outcomes and facts are those of the base head of Goal 0025 C8a (c276fac5), which parsed a tree for
/// every request: the committed hash of each shard was computed there by this same code.
/// </summary>
public sealed class MessagesValidationOutcomeTests
{
    private const int Shards = 8;

    [Test, NotInParallel, Timeout(10_000)]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    [Arguments(7)]
    public async Task OutcomesAndFactsMatchTheBaseHead(int shard, CancellationToken ct)
    {
        IReadOnlyList<byte[]> bodies = MessagesValidationBodies.Handwritten;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int cases = 0;
        for (int index = shard; index < bodies.Count; index += Shards)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(MessagesValidationOutcome.Of(bodies[index])));
            cases++;
        }

        string[] expected = await File.ReadAllLinesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "AnthropicMessagesProtocol", "base-outcomes.txt"), ct);
        string actual = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{shard} {cases} {Convert.ToHexStringLower(hash.GetHashAndReset())}");

        Console.WriteLine("VALIDATOR-BASE-OUTCOMES: " + actual);
        await Assert.That(actual).IsEqualTo(expected[shard]);
    }
}
