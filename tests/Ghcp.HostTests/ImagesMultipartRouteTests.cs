using System.Text;
using Ghcp.MockUpstream;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class ImagesMultipartRouteTests
{
    private const string Boundary = "0014a-boundary";
    private const string ContentType = "multipart/form-data; boundary=" + Boundary;
    private const string Models = """
        {"data":[
          {"id":"img-edit","supported_endpoints":["/v1/images/edits"]},
          {"id":"img.dot","supported_endpoints":["/v1/images/generations","/v1/images/edits"]}
        ]}
        """;

    private static readonly string ImagesJson = Encoding.UTF8.GetString(MockEndpointMap.ImagesBody);

    private sealed record MultipartFormPart(string Name, string? Text = null, string? FileName = null, string? PartContentType = null, byte[]? Bytes = null);

    private static MultipartFormPart Text(string name, string text) => new(name, Text: text);

    private static MultipartFormPart File(string name, string fileName, string contentType, byte[] bytes) =>
        new(name, FileName: fileName, PartContentType: contentType, Bytes: bytes);

    private static byte[] Multipart(params MultipartFormPart[] parts)
    {
        using var stream = new MemoryStream();
        void Write(string text) => stream.Write(Encoding.UTF8.GetBytes(text));
        foreach (MultipartFormPart part in parts)
        {
            Write("--" + Boundary + "\r\n");
            Write($"Content-Disposition: form-data; name=\"{part.Name}\"");
            if (part.FileName is not null)
            {
                Write($"; filename=\"{part.FileName}\"");
            }

            Write("\r\n");
            if (part.PartContentType is not null)
            {
                Write("Content-Type: " + part.PartContentType + "\r\n");
            }

            Write("\r\n");
            if (part.Bytes is not null)
            {
                stream.Write(part.Bytes);
            }
            else if (part.Text is not null)
            {
                Write(part.Text);
            }

            Write("\r\n");
        }

        Write("--" + Boundary + "--\r\n");
        return stream.ToArray();
    }

    private static async Task<HttpResponseMessage> PostMultipartAsync(
        TestApp app,
        byte[] body,
        string? contentType = ContentType,
        CancellationToken ct = default)
    {
        var content = new ByteArrayContent(body);
        if (contentType is not null)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/images/edits") { Content = content };
        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        ReadOnlySpan<byte> span = haystack;
        ReadOnlySpan<byte> target = needle;
        return span.IndexOf(target) >= 0;
    }

    private static int IndexOf(string text, string value) => text.IndexOf(value, StringComparison.Ordinal);

    private static async Task<string> BodyAsync(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadAsStringAsync(ct);

    [Test]
    public async Task MultipartEditsForwardFileBytesAndBoundary(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        byte[] file = [0x00, 0x0D, 0x0A, 0xFF, 0x80, 0x01, 0x02];
        byte[] body = Multipart(
            Text("model", "img-edit"),
            Text("prompt", "edit it"),
            File("image", "a.bin", "application/octet-stream", file));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await BodyAsync(response, ct)).IsEqualTo(ImagesJson);
        UpstreamRequestCapture.CapturedUpstreamRequest upstream = capture.One(MockEndpointMap.ImagesEditsPath);
        await Assert.That(upstream.Header("content-type")).IsEqualTo(ContentType);
        await Assert.That(upstream.Text.StartsWith("--" + Boundary + "\r\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That(upstream.Text.Contains("name=\"image\"; filename=\"a.bin\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(Contains(upstream.Body, file)).IsTrue();
    }

    [Test]
    public async Task MultipartRepeatedImagesAndUnknownFieldsPreserved(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        byte[] body = Multipart(
            Text("prompt", "edit it"),
            Text("model", "img-edit"),
            File("image", "a.png", "image/png", "AAA"u8.ToArray()),
            File("image[]", "b.png", "image/png", "BBB"u8.ToArray()),
            Text("x-extra", "first-extra"),
            File("image", "c.png", "image/png", "CCC"u8.ToArray()),
            Text("x-extra", "second-extra"));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string forwarded = capture.One(MockEndpointMap.ImagesEditsPath).Text;
        int a = IndexOf(forwarded, "AAA");
        int b = IndexOf(forwarded, "BBB");
        int first = IndexOf(forwarded, "first-extra");
        int c = IndexOf(forwarded, "CCC");
        int second = IndexOf(forwarded, "second-extra");
        await Assert.That(a >= 0 && b > a && first > b && c > first && second > c).IsTrue().Because(forwarded);
        await Assert.That(forwarded.Contains("name=\"image[]\"; filename=\"b.png\"", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task MultipartModelRewrittenInPlace(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        byte[] file = [0x00, 0x0D, 0x0A, 0x2D, 0x2D];
        byte[] body = Multipart(
            Text("prompt", "edit it"),
            Text("model", "img-dot"),
            File("image", "a.png", "image/png", file),
            Text("x-extra", "kept"));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        UpstreamRequestCapture.CapturedUpstreamRequest upstream = capture.One(MockEndpointMap.ImagesEditsPath);
        await Assert.That(upstream.Header("content-type")).IsEqualTo(ContentType);
        await Assert.That(upstream.Text.Contains("name=\"model\"\r\n\r\nimg.dot\r\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That(upstream.Text.Contains("img-dot", StringComparison.Ordinal)).IsFalse();
        await Assert.That(Contains(upstream.Body, file)).IsTrue();
        int prompt = IndexOf(upstream.Text, "prompt");
        int model = IndexOf(upstream.Text, "model");
        int image = IndexOf(upstream.Text, "name=\"image\"");
        int extra = IndexOf(upstream.Text, "kept");
        await Assert.That(prompt < model && model < image && image < extra).IsTrue();
    }

    [Test]
    public async Task MultipartOmittedModelSkipsCatalog(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        app.Control.ResetPathCounts();
        byte[] file = [7, 8, 9];
        byte[] body = Multipart(
            Text("prompt", "edit it"),
            File("image", "a.png", "image/png", file));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(0);
        UpstreamRequestCapture.CapturedUpstreamRequest upstream = capture.One(MockEndpointMap.ImagesEditsPath);
        await Assert.That(upstream.Body.AsSpan().SequenceEqual(body)).IsTrue();
        await Assert.That(upstream.Text.Contains("model", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task MultipartStreamTrueForwardsSse(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        const string frames = "id: 1\nevent: image\ndata: {\"data\":[{\"b64_json\":\"a\"}]}\n\nevent: done\n\n";
        const string expected = "id: 1\nevent: image\ndata: {\"data\":[{\"b64_json\":\"a\"}]}\n\nevent: done\ndata: \n\n";
        app.Control.SetScript(MockEndpointMap.ImagesEditsPath, new MockScriptStep(
            Headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["Content-Type"] = "text/event-stream" },
            Body: frames));
        byte[] body = Multipart(
            Text("model", "img-edit"),
            Text("prompt", "edit it"),
            Text("stream", "true"),
            File("image", "a.png", "image/png", [1, 2]));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(await BodyAsync(response, ct)).IsEqualTo(expected);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesEditsPath)).IsEqualTo(1);
    }

    [Test]
    public async Task MultipartStreamFalseReturnsJson(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        byte[] body = Multipart(
            Text("model", "img-edit"),
            Text("prompt", "edit it"),
            Text("stream", "false"),
            File("image", "a.png", "image/png", [1, 2]));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        await Assert.That(await BodyAsync(response, ct)).IsEqualTo(ImagesJson);
    }

    [Test]
    public async Task MultipartMissingImageRejected(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        app.Control.ResetPathCounts();
        byte[] body = Multipart(Text("model", "img-edit"), Text("prompt", "edit it"));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await BodyAsync(response, ct))
            .IsEqualTo("""{"error":{"message":"At least one image file is required.","type":"invalid_request_error","param":"image"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesEditsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task MultipartImageTextFieldRejected(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        byte[] body = Multipart(
            Text("model", "img-edit"),
            Text("prompt", "edit it"),
            Text("image", "not a file"));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await BodyAsync(response, ct))
            .IsEqualTo("""{"error":{"message":"Expected an uploaded image file.","type":"invalid_request_error","param":"image"}}""");
    }

    [Test]
    public async Task MultipartMalformedBodyRejected(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        app.Control.ResetPathCounts();
        using HttpResponseMessage response = await PostMultipartAsync(
            app, "not a multipart body"u8.ToArray(), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await BodyAsync(response, ct))
            .IsEqualTo("""{"error":{"message":"The multipart request body could not be parsed.","type":"invalid_request_error","param":"body"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesEditsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task MultipartPromptEmptyRejected(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        byte[] body = Multipart(
            Text("model", "img-edit"),
            Text("prompt", ""),
            File("image", "a.png", "image/png", [1, 2]));
        using HttpResponseMessage response = await PostMultipartAsync(app, body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await BodyAsync(response, ct))
            .IsEqualTo("""{"error":{"message":"The prompt must not be empty.","type":"invalid_request_error","param":"prompt"}}""");
    }
}
