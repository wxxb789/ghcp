using System.Text.Json;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelsList;

namespace Ghcp.CodecTests;

public sealed class ModelsListProjectionTests
{
    private const string CatalogJson =
        """
        {"data":[
          {"id":"claude-opus-5.5","vendor":"Anthropic","name":"Claude Opus 5.5","supported_endpoints":["/chat/completions","/v1/messages","/responses"],"capabilities":{"supports":{"tool_calls":true,"vision":true}}},
          {"id":"claude-sonnet-5","name":"Claude Sonnet 5","supported_endpoints":["/chat/completions"]},
          {"id":"claude-sonnet-4.5","vendor":null,"name":"Claude Sonnet 4.5","supported_endpoints":[]}
        ]}
        """;

    [Test]
    public async Task ProjectionMatchesTheFixtureByteForByte()
    {
        byte[] expected = await File.ReadAllBytesAsync(FixturePaths.ModelsList("models.json"));

        byte[] actual = ModelsListProjection.Build(Models(JsonElement.Parse(CatalogJson)));

        await Assert.That(System.Text.Encoding.UTF8.GetString(actual)).IsEqualTo(System.Text.Encoding.UTF8.GetString(expected));
        await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task MissingVendorIsOmittedAndNullStaysNull()
    {
        byte[] actual = ModelsListProjection.Build(Models(JsonElement.Parse(CatalogJson)));
        using JsonDocument document = JsonDocument.Parse(actual);
        JsonElement data = document.RootElement.GetProperty("data");

        await Assert.That(data[1].TryGetProperty("owned_by", out _)).IsFalse();
        await Assert.That(data[2].TryGetProperty("owned_by", out JsonElement ownedBy)).IsTrue();
        await Assert.That(ownedBy.ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(data[2].GetProperty("display_name").GetString()).IsEqualTo("Claude Sonnet 4.5");
    }

    [Test]
    public async Task DuplicateIdsAreListedAsReceivedAndTheTopLevelShapeIsFixed()
    {
        using JsonDocument catalog = JsonDocument.Parse(
            """{"data":[{"id":"dup","vendor":"v","name":"n"},{"id":"dup","vendor":"v","name":"n"}]}""");

        byte[] actual = ModelsListProjection.Build(Models(catalog.RootElement));
        using JsonDocument document = JsonDocument.Parse(actual);

        await Assert.That(document.RootElement.GetProperty("object").GetString()).IsEqualTo("list");
        await Assert.That(document.RootElement.GetProperty("has_more").GetBoolean()).IsFalse();
        await Assert.That(document.RootElement.GetProperty("data").GetArrayLength()).IsEqualTo(2);
        await Assert.That(document.RootElement.GetProperty("data")[0].GetProperty("created").GetInt32()).IsEqualTo(0);
        await Assert.That(document.RootElement.GetProperty("data")[0].GetProperty("created_at").GetString())
            .IsEqualTo("1970-01-01T00:00:00.000Z");
        await Assert.That(document.RootElement.GetProperty("data")[0].GetProperty("type").GetString()).IsEqualTo("model");
    }

    private static List<CopilotModel> Models(JsonElement root)
    {
        var models = new List<CopilotModel>();
        foreach (JsonElement entry in root.GetProperty("data").EnumerateArray())
        {
            var model = new CopilotModel { Id = entry.GetProperty("id").Clone() };
            if (entry.TryGetProperty("vendor", out JsonElement vendor))
            {
                model.Vendor = vendor.Clone();
            }

            if (entry.TryGetProperty("name", out JsonElement name))
            {
                model.Name = name.Clone();
            }

            if (entry.TryGetProperty("supported_endpoints", out JsonElement endpoints))
            {
                model.SupportedEndpoints = endpoints.EnumerateArray().Select(e => e.GetString()!).ToList();
            }

            models.Add(model);
        }

        return models;
    }
}
