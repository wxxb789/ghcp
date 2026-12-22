using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsJson;

namespace Ghcp.CodecTests;

public sealed class JsJsonTests
{
    public static IEnumerable<int> NumberRows() => NumberRows(useCutoverCases: false);

    internal static IEnumerable<int> NumberRows(bool useCutoverCases) => Rows("numbers.oracle.json", minimum: 60,
        row => (row.GetProperty("input").GetString() is "1e21" or "1.0000000000000000e+20") == useCutoverCases);

    public static IEnumerable<int> ValueRows() => Rows("keys.oracle.json", minimum: 10);

    [Test, MethodDataSource(nameof(NumberRows)), Timeout(10_000)]
    public Task NumberMatchesOracle(int index, CancellationToken ct) => AssertNumberAsync(index);

    internal static async Task AssertNumberAsync(int index)
    {
        using JsonDocument document = ReadFixture("numbers.oracle.json");
        JsonElement row = document.RootElement[index];
        string input = row.GetProperty("input").GetString()!;
        string expected = row.GetProperty("expected").GetString()!;
        string numberText = row.GetProperty("numberText").GetString()!;
        byte[] source = Encoding.UTF8.GetBytes(input);
        double value = ReadNumber(source);

        await Assert.That(JsJsonWriter.Stringify(source)).IsEqualTo(expected).Because(input);
        await Assert.That(JsNumberText.Format(value)).IsEqualTo(numberText).Because(input);

        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartArray();
        JsJsonWriter.WriteNumber(writer, value);
        writer.WriteEndArray();
        writer.Flush();

        string expectedArray = $"[{expected}]";
        await Assert.That(buffer.WrittenSpan.SequenceEqual(Encoding.UTF8.GetBytes(expectedArray))).IsTrue()
            .Because($"{input} should write {expectedArray}; wrote {Encoding.UTF8.GetString(buffer.WrittenSpan)}");
    }

    [Test, MethodDataSource(nameof(ValueRows)), Timeout(10_000)]
    public async Task ValueMatchesOracle(int index, CancellationToken ct)
    {
        using JsonDocument document = ReadFixture("keys.oracle.json");
        JsonElement row = document.RootElement[index];
        string expected = row.GetProperty("expected").GetString()!;
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);

        if (!row.TryGetProperty("input", out JsonElement inputValue))
        {
            string input = new(row.GetProperty("inputCodeUnits").EnumerateArray().Select(static unit => (char)unit.GetInt32()).ToArray());
            byte[] written = JsJsonWriter.Canonicalize(input);
            await Assert.That(written.AsSpan().SequenceEqual(expectedBytes)).IsTrue()
                .Because($"expected {expected}; wrote {Encoding.UTF8.GetString(written)}");
            return;
        }

        byte[] inputBytes = Encoding.UTF8.GetBytes(inputValue.GetString()!);
        byte[] canonical = JsJsonWriter.Canonicalize(inputBytes);
        await Assert.That(canonical.AsSpan().SequenceEqual(expectedBytes)).IsTrue()
            .Because($"expected {expected}; wrote {Encoding.UTF8.GetString(canonical)}");

        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WritePropertyName("input");
        JsJsonWriter.WriteValue(writer, inputBytes);
        writer.WriteEndObject();
        writer.Flush();

        byte[] expectedEnvelope = Encoding.UTF8.GetBytes("{\"input\":" + expected + "}");
        await Assert.That(buffer.WrittenSpan.SequenceEqual(expectedEnvelope)).IsTrue()
            .Because($"expected {expected} in envelope; wrote {Encoding.UTF8.GetString(buffer.WrittenSpan)}");
    }

    [Test, Timeout(10_000)]
    public async Task RejectsInvalidUtf8EvenInAnOverwrittenProperty(CancellationToken ct)
    {
        byte[] invalid = [.. "{\"x\":\""u8, 0xFF, .. "\",\"x\":2}"u8];
        await Assert.That(() => JsJsonWriter.Canonicalize(invalid)).Throws<JsonException>();
    }

    [Test, Timeout(10_000)]
    public async Task SurrogateRepairDoesNotAcceptAnInvalidEscape(CancellationToken ct)
    {
        const string invalid = "\"\\\uD800\"";
        await Assert.That(() => JsJsonWriter.Canonicalize(invalid)).Throws<JsonException>();
    }

    private static double ReadNumber(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        reader.Read();
        return reader.GetDouble();
    }

    private static IEnumerable<int> Rows(string name, int minimum, Predicate<JsonElement>? select = null)
    {
        using JsonDocument document = ReadFixture(name);
        int count = document.RootElement.GetArrayLength();
        if (count < minimum)
        {
            throw new InvalidDataException($"{name} contains {count} oracle rows; expected at least {minimum}.");
        }

        for (int index = 0; index < count; index++)
        {
            if (select is null || select(document.RootElement[index]))
            {
                yield return index;
            }
        }
    }

    private static JsonDocument ReadFixture(string name) =>
        FixtureJson.ReadDocument(Path.Combine(FixtureJson.FixtureDirectory("JsJson"), name));
}
