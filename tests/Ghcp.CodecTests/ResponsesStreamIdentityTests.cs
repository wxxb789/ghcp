using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;

namespace Ghcp.CodecTests;

public sealed class ResponsesStreamIdentityTests
{
    private static string PatchText(ResponsesStreamIdentityPatch patch, string data, string? eventName = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(data);
        return Encoding.UTF8.GetString(patch.Patch(bytes, eventName));
    }

    private static string? Property(string json, string name)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(name).GetString();
    }

    private static JsonElement LastProperty(JsonElement element, string name) =>
        element.EnumerateObject().Last(property => property.Name == name).Value;

    private static int PropertyCount(JsonElement element, string name) =>
        element.EnumerateObject().Count(property => property.Name == name);

    [Test, Timeout(10_000)]
    public async Task FirstResponseIdWinsAndLaterDriftIsRewritten(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        string first = PatchText(patch, """{"type":"response.created","response":{"id":"resp_A"}}""");
        string second = PatchText(patch, """{"type":"response.in_progress","response":{"id":"resp_B"}}""");
        string third = PatchText(patch, """{"type":"response.completed","response":{"id":"resp_C"}}""");
        await Assert.That(Property(first, "type")).IsEqualTo("response.created");
        using JsonDocument b = JsonDocument.Parse(second);
        using JsonDocument c = JsonDocument.Parse(third);
        await Assert.That(b.RootElement.GetProperty("response").GetProperty("id").GetString()).IsEqualTo("resp_A");
        await Assert.That(c.RootElement.GetProperty("response").GetProperty("id").GetString()).IsEqualTo("resp_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PreSeedDeltaItemIdIsUntouchedAndDoesNotSeed(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        string before = PatchText(patch, """{"type":"response.output_text.delta","output_index":0,"item_id":"item_B"}""");
        await Assert.That(Property(before, "item_id")).IsEqualTo("item_B");
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.added");
        string after = PatchText(patch, """{"type":"response.output_text.delta","output_index":0,"item_id":"item_B"}""");
        await Assert.That(Property(after, "item_id")).IsEqualTo("item_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AddedEventSeedsItemIdAndLaterDeltaDriftsToSeed(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.added");
        string delta = PatchText(patch, """{"type":"response.output_text.delta","output_index":0,"item_id":"item_B"}""", "response.output_text.delta");
        await Assert.That(Property(delta, "item_id")).IsEqualTo("item_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DoneEventSeedsItemIdAndDoneDriftIsRewritten(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"type":"response.output_item.done","output_index":3,"item":{"id":"item_X"}}""", "response.output_item.done");
        string drift = PatchText(patch, """{"type":"response.output_item.done","output_index":3,"item":{"id":"item_Y"}}""", "response.output_item.done");
        using JsonDocument document = JsonDocument.Parse(drift);
        await Assert.That(document.RootElement.GetProperty("item").GetProperty("id").GetString()).IsEqualTo("item_X");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FrameWithoutEventNameDoesNotSeedItemId(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        string added = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", eventName: null);
        await Assert.That(Property(added, "type")).IsEqualTo("response.output_item.added");
        string delta = PatchText(patch, """{"type":"response.output_text.delta","output_index":0,"item_id":"item_B"}""");
        await Assert.That(Property(delta, "item_id")).IsEqualTo("item_B");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OutputIndexSeedsAreIndependent(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.added");
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":1,"item":{"id":"item_B"}}""", "response.output_item.added");
        string zero = PatchText(patch, """{"output_index":0,"item_id":"wrong"}""");
        string one = PatchText(patch, """{"output_index":1,"item_id":"wrong"}""");
        await Assert.That(Property(zero, "item_id")).IsEqualTo("item_A");
        await Assert.That(Property(one, "item_id")).IsEqualTo("item_B");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ReAddedItemAtSeededIndexIsRewritten(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.added");
        _ = PatchText(patch, """{"type":"response.output_item.done","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.done");
        string readded = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_B"}}""", "response.output_item.added");
        using JsonDocument document = JsonDocument.Parse(readded);
        await Assert.That(document.RootElement.GetProperty("item").GetProperty("id").GetString()).IsEqualTo("item_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ItemIdWithoutSeedIsUntouchedAndDoesNotCreateSeed(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        string unseeded = PatchText(patch, """{"output_index":5,"item_id":"item_B"}""");
        await Assert.That(Property(unseeded, "item_id")).IsEqualTo("item_B");
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":5,"item":{"id":"item_A"}}""", "response.output_item.added");
        string seeded = PatchText(patch, """{"output_index":5,"item_id":"item_B"}""");
        await Assert.That(Property(seeded, "item_id")).IsEqualTo("item_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SequenceNumberAndOtherFieldsSurviveMutation(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"response":{"id":"resp_A"}}""");
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.added");
        string mutated = PatchText(
            patch,
            """{"type":"response.output_text.delta","sequence_number":42,"output_index":0,"item_id":"item_B","delta":"hi","extra":[1,true]}""");
        using JsonDocument document = JsonDocument.Parse(mutated);
        await Assert.That(document.RootElement.GetProperty("sequence_number").GetInt32()).IsEqualTo(42);
        await Assert.That(document.RootElement.GetProperty("delta").GetString()).IsEqualTo("hi");
        await Assert.That(document.RootElement.GetProperty("item_id").GetString()).IsEqualTo("item_A");
        await Assert.That(document.RootElement.GetProperty("extra")[1].GetBoolean()).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnmutatedFrameKeepsExactBytesAndStillSeedsIdentity(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        const string malformed = """{"response":{"id":"first","id":"invalid"}} []""";
        await Assert.That(PatchText(patch, malformed)).IsEqualTo(malformed);
        const string raw = """{ "type" : "response.created", "response" : { "id" : "first", "id" : "resp_A" } }""";
        await Assert.That(PatchText(patch, raw, "response.created")).IsEqualTo(raw);
        const string again = """{ "type" : "response.in_progress", "response" : { "id" : "resp_A" } }""";
        await Assert.That(PatchText(patch, again, "response.in_progress")).IsEqualTo(again);
        await Assert.That(PatchText(patch, """{"response":{"id":"resp_B"}}"""))
            .IsEqualTo("""{"response":{"id":"resp_A"}}""");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonObjectAndInvalidJsonPassThroughRaw(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        foreach (string raw in new[] { "42", "\"text\"", "[1,2]", "not json", """{"response":"x"}""" })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(raw);
            byte[] result = patch.Patch(bytes, "response.output_item.added");
            await Assert.That(Encoding.UTF8.GetString(result)).IsEqualTo(raw).Because(raw);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyResponseIdDoesNotSeedButFirstNonEmptyDoes(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"response":{"id":""}}""");
        string seeded = PatchText(patch, """{"response":{"id":"resp_B"}}""");
        using JsonDocument b = JsonDocument.Parse(seeded);
        await Assert.That(b.RootElement.GetProperty("response").GetProperty("id").GetString()).IsEqualTo("resp_B");
        string drift = PatchText(patch, """{"response":{"id":"resp_C"}}""");
        using JsonDocument c = JsonDocument.Parse(drift);
        await Assert.That(c.RootElement.GetProperty("response").GetProperty("id").GetString()).IsEqualTo("resp_B");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyItemIdDoesNotSeedLaterNonEmptyDoes(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":""}}""", "response.output_item.added");
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.added");
        string delta = PatchText(patch, """{"output_index":0,"item_id":"item_B"}""");
        await Assert.That(Property(delta, "item_id")).IsEqualTo("item_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResponseIdAndItemIdMutateInOneFrame(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"response":{"id":"resp_A"}}""");
        _ = PatchText(patch, """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""", "response.output_item.added");
        string mutated = PatchText(
            patch,
            """{"type":"response.output_item.done","response":{"id":"resp_B"},"output_index":0,"item":{"id":"item_B"}}""",
            "response.output_item.done");
        using JsonDocument document = JsonDocument.Parse(mutated);
        await Assert.That(document.RootElement.GetProperty("response").GetProperty("id").GetString()).IsEqualTo("resp_A");
        await Assert.That(document.RootElement.GetProperty("item").GetProperty("id").GetString()).IsEqualTo("item_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateResponseIdUsesLastKeyForSeedAndRewrite(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        string seeded = PatchText(patch, """{"response":{"id":"resp_A","id":"resp_B"}}""");
        using (JsonDocument first = JsonDocument.Parse(seeded))
        {
            await Assert.That(LastProperty(first.RootElement.GetProperty("response"), "id").GetString())
                .IsEqualTo("resp_B");
            await Assert.That(PropertyCount(first.RootElement.GetProperty("response"), "id")).IsEqualTo(2);
        }

        const string alreadyStable = """{"response":{"id":"resp_X","id":"resp_B"}}""";
        await Assert.That(PatchText(patch, alreadyStable)).IsEqualTo(alreadyStable);

        string drifted = PatchText(patch, """{"response":{"id":"resp_C","id":"resp_D"}}""");
        using JsonDocument second = JsonDocument.Parse(drifted);
        await Assert.That(LastProperty(second.RootElement.GetProperty("response"), "id").GetString())
            .IsEqualTo("resp_B");
        await Assert.That(PropertyCount(second.RootElement.GetProperty("response"), "id")).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateItemIdAndItemObjectIdUseLastKeyForRewrite(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(
            patch,
            """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""",
            "response.output_item.added");
        string drifted = PatchText(
            patch,
            """{"output_index":0,"item_id":"item_B","item_id":"item_C"}""");
        using (JsonDocument document = JsonDocument.Parse(drifted))
        {
            await Assert.That(LastProperty(document.RootElement, "item_id").GetString()).IsEqualTo("item_A");
            await Assert.That(PropertyCount(document.RootElement, "item_id")).IsEqualTo(1);
        }

        _ = PatchText(
            patch,
            """{"type":"response.output_item.added","output_index":1,"item":{"id":"item_X","id":"item_Y"}}""",
            "response.output_item.added");
        string itemDrift = PatchText(
            patch,
            """{"type":"response.output_item.done","output_index":1,"item":{"id":"item_D","id":"item_E"}}""",
            "response.output_item.done");
        using (JsonDocument document = JsonDocument.Parse(itemDrift))
        {
            await Assert.That(LastProperty(document.RootElement.GetProperty("item"), "id").GetString())
                .IsEqualTo("item_Y");
            await Assert.That(PropertyCount(document.RootElement.GetProperty("item"), "id")).IsEqualTo(1);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModifiedFrameFoldsAllDuplicateKeysWithLastKeyWins(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"response":{"id":"resp_A"}}""");
        _ = PatchText(
            patch,
            """{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A"}}""",
            "response.output_item.added");

        string nested = PatchText(
            patch,
            """{"type":"response.output_item.done","response":{"id":"resp_B","id":"resp_C","meta":{"k":1,"k":2}},"output_index":0,"item":{"id":"item_B","id":"item_C"}}""",
            "response.output_item.done");
        using (JsonDocument document = JsonDocument.Parse(nested))
        {
            JsonElement response = document.RootElement.GetProperty("response");
            await Assert.That(PropertyCount(response, "id")).IsEqualTo(1);
            await Assert.That(response.GetProperty("id").GetString()).IsEqualTo("resp_A");
            await Assert.That(PropertyCount(response.GetProperty("meta"), "k")).IsEqualTo(1);
            await Assert.That(response.GetProperty("meta").GetProperty("k").GetInt32()).IsEqualTo(2);
            JsonElement item = document.RootElement.GetProperty("item");
            await Assert.That(PropertyCount(item, "id")).IsEqualTo(1);
            await Assert.That(item.GetProperty("id").GetString()).IsEqualTo("item_A");
        }

        string containers = PatchText(
            patch,
            """{"response":{"id":"resp_X"},"response":{"id":"resp_Y"},"output_index":0,"item_id":"item_B","item_id":"item_C"}""");
        using (JsonDocument document = JsonDocument.Parse(containers))
        {
            await Assert.That(PropertyCount(document.RootElement, "response")).IsEqualTo(1);
            await Assert.That(document.RootElement.GetProperty("response").GetProperty("id").GetString())
                .IsEqualTo("resp_A");
            await Assert.That(PropertyCount(document.RootElement, "item_id")).IsEqualTo(1);
            await Assert.That(document.RootElement.GetProperty("item_id").GetString()).IsEqualTo("item_A");
        }

        const string unmodifiedDuplicates = """{"response":{"id":"resp_X","id":"resp_A"}}""";
        await Assert.That(PatchText(patch, unmodifiedDuplicates)).IsEqualTo(unmodifiedDuplicates);

        string multiline = PatchText(patch, "{\"response\":{\n\"id\":\"resp_E\",\n\"id\":\"resp_F\"\n}}");
        using (JsonDocument document = JsonDocument.Parse(multiline))
        {
            JsonElement response = document.RootElement.GetProperty("response");
            await Assert.That(PropertyCount(response, "id")).IsEqualTo(1);
            await Assert.That(response.GetProperty("id").GetString()).IsEqualTo("resp_A");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DriftFoldsEscapedDuplicateNamesAcrossNestedArraysWithExactCommaSpans(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"response":{"id":"resp_A"}}""");
        const string raw = "\uFEFF \t"
            + """{"response":{"id":"outside"} , "\u0072esponse":{"id":"miss","i\u0064":"drift"},"extras":[[{"k":1 ,"\u006b":{"x":1,"x":2}, "stay":0,"k":3}],{"k":4},{"🚀":0,"\uD83D\uDE80":1},{"\uD800":0,"�":2,"\ud800":1}]}""";
        const string expected = "\uFEFF \t"
            + """{ "\u0072esponse":{"i\u0064":"resp_A"},"extras":[[{ "stay":0,"k":3}],{"k":4},{"\uD83D\uDE80":1},{"�":2,"\ud800":1}]}""";
        await Assert.That(PatchText(patch, raw)).IsEqualTo(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DriftFoldsEarlyAndLateDuplicatesInWideObject(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(patch, """{"response":{"id":"resp_A"}}""");
        string unique = string.Join(",", Enumerable.Range(0, 40).Select(static index => $"\"key{index}\":{index}"));
        string raw = """{"response":{"id":"drift"},"meta":{"\u0065arly":0, """ + unique + """, "early":{"early":1},"late":2,"late":3}}""";
        string expected = """{"response":{"id":"resp_A"},"meta":{ """ + unique + """, "early":{"early":1},"late":3}}""";
        await Assert.That(PatchText(patch, raw)).IsEqualTo(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateOutputIndexUsesLastKey(CancellationToken ct)
    {
        var patch = new ResponsesStreamIdentityPatch();
        _ = PatchText(
            patch,
            """{"type":"response.output_item.added","output_index":1,"item":{"id":"item_A"}}""",
            "response.output_item.added");
        string frame = PatchText(
            patch,
            """{"output_index":0,"output_index":1,"item_id":"drift"}""");
        using JsonDocument document = JsonDocument.Parse(frame);
        await Assert.That(LastProperty(document.RootElement, "item_id").GetString()).IsEqualTo("item_A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
