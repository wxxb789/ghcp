using System.Text;
using Ghcp.Features.ImagesEdits;
using Ghcp.Features.ImagesGenerations;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ImagesMultipartTests
{
    private const string Boundary = "boundary-0014a";
    private const string ContentType = "multipart/form-data; boundary=" + Boundary;

    private static byte[] Build(params MultipartPartSpec[] parts)
    {
        using var stream = new MemoryStream();
        void Write(string text) => stream.Write(Encoding.UTF8.GetBytes(text));
        foreach (MultipartPartSpec part in parts)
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

    private static async Task<ImagesMultipartForm> ParseAsync(byte[] body)
    {
        ImagesHandler.IImagesMultipartRequest parsed =
            await ImagesMultipartCodec.ParseAsync(body, ContentType, CancellationToken.None);
        return (ImagesMultipartForm)parsed;
    }

    private static async Task<ProxyError> ErrorAsync(byte[] body)
    {
        try
        {
            _ = await ParseAsync(body);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected multipart validation error");
    }

    private sealed record MultipartPartSpec(string Name, string? Text = null, string? FileName = null, string? PartContentType = null, byte[]? Bytes = null);

    private static MultipartPartSpec File(string name, string fileName, string contentType, byte[] bytes) =>
        new(name, FileName: fileName, PartContentType: contentType, Bytes: bytes);

    private static MultipartPartSpec Text(string name, string text) => new(name, Text: text);

    [Test]
    public async Task FileBytesPreservedExactly(CancellationToken ct)
    {
        _ = ct;
        byte[] bytes = [0x00, 0x0D, 0x0A, 0x2D, 0x2D, 0xFF, 0x80, 0x41, 0x00];
        ImagesMultipartForm form = await ParseAsync(Build(
            Text("prompt", "edit it"),
            File("image", "a.bin", "application/octet-stream", bytes)));
        byte[] serialized = form.Serialize().ToArray();
        ImagesMultipartForm reparsed = await ParseAsync(serialized);
        ImagesMultipartPart file = reparsed.Parts.Single(part => part.IsFile);
        await Assert.That(file.Bytes!.AsSpan().SequenceEqual(bytes)).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(serialized).Contains("--" + Boundary + "\r\n", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task RepeatedImagesAndUnknownFieldsPreserveOrder(CancellationToken ct)
    {
        _ = ct;
        ImagesMultipartForm form = await ParseAsync(Build(
            Text("prompt", "edit it"),
            File("image", "a.png", "image/png", [1, 2]),
            Text("x-extra", "first"),
            File("image[]", "b.png", "image/png", [3, 4]),
            Text("x-extra", "second")));
        await Assert.That(form.Parts.Select(static part => part.Name).SequenceEqual(
            ["prompt", "image", "x-extra", "image[]", "x-extra"])).IsTrue();
        await Assert.That(form.Parts[2].Text).IsEqualTo("first");
        await Assert.That(form.Parts[4].Text).IsEqualTo("second");
        await Assert.That(form.Parts[3].Bytes!.SequenceEqual(new byte[] { 3, 4 })).IsTrue();
    }

    [Test]
    public async Task ImageAndImageArrayBothAccepted(CancellationToken ct)
    {
        _ = ct;
        ImagesMultipartForm form = await ParseAsync(Build(
            Text("prompt", "p"),
            File("image", "a.png", "image/png", [1]),
            File("image[]", "b.png", "image/png", [2])));
        await Assert.That(form.Parts.Count(static part => part.IsFile)).IsEqualTo(2);
    }

    [Test]
    public async Task ModelRewriteKeepsPartsAndBoundary(CancellationToken ct)
    {
        _ = ct;
        byte[] bytes = [9, 8, 7, 0, 13, 10];
        ImagesMultipartForm form = await ParseAsync(Build(
            Text("model", "old-model"),
            Text("prompt", "p"),
            File("image", "a.png", "image/png", bytes)));
        form.RewriteModel("new-model");
        byte[] serialized = form.Serialize().ToArray();
        ImagesMultipartForm reparsed = await ParseAsync(serialized);
        await Assert.That(reparsed.Parts.Select(static part => part.Name).SequenceEqual(
            ["model", "prompt", "image"])).IsTrue();
        await Assert.That(reparsed.Parts[0].Text).IsEqualTo("new-model");
        await Assert.That(reparsed.Parts[2].Bytes!.AsSpan().SequenceEqual(bytes)).IsTrue();
    }

    [Test]
    public async Task MissingImageRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = await ErrorAsync(Build(Text("prompt", "p")));
        await Assert.That(error.Message).IsEqualTo("At least one image file is required.");
        await Assert.That(error.Param).IsEqualTo("image");
    }

    [Test]
    public async Task ImageTextFieldRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = await ErrorAsync(Build(Text("image", "not a file"), Text("prompt", "p")));
        await Assert.That(error.Message).IsEqualTo("Expected an uploaded image file.");
        await Assert.That(error.Param).IsEqualTo("image");
    }

    [Test]
    public async Task EmptyPromptRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = await ErrorAsync(Build(
            File("image", "a.png", "image/png", [1]),
            Text("prompt", "")));
        await Assert.That(error.Message).IsEqualTo("The prompt must not be empty.");
        await Assert.That(error.Param).IsEqualTo("prompt");
    }

    [Test]
    public async Task DuplicateModelRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = await ErrorAsync(Build(
            File("image", "a.png", "image/png", [1]),
            Text("prompt", "p"),
            Text("model", "one"),
            Text("model", "two")));
        await Assert.That(error.Message).IsEqualTo("Provide only one model field.");
        await Assert.That(error.Param).IsEqualTo("model");
    }

    [Test]
    public async Task DuplicateStreamRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = await ErrorAsync(Build(
            File("image", "a.png", "image/png", [1]),
            Text("prompt", "p"),
            Text("stream", "true"),
            Text("stream", "false")));
        await Assert.That(error.Message).IsEqualTo("Provide only one stream field.");
        await Assert.That(error.Param).IsEqualTo("stream");
    }

    [Test]
    public async Task StreamNotBooleanRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = await ErrorAsync(Build(
            File("image", "a.png", "image/png", [1]),
            Text("prompt", "p"),
            Text("stream", "yes")));
        await Assert.That(error.Message).IsEqualTo("The stream field must be true or false.");
        await Assert.That(error.Param).IsEqualTo("stream");
    }
}
