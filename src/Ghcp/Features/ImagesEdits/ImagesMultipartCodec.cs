using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Ghcp.Features.ImagesGenerations;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Ghcp.Features.ImagesEdits;

/// <summary>
/// Parses multipart image edit bodies with the BCL MultipartReader, validates them with the exact
/// reference messages and serializes the original parts, file bytes and boundary back unchanged.
/// </summary>
public static class ImagesMultipartCodec
{
    private static readonly HashSet<string> ImageFields = new(StringComparer.Ordinal) { "image", "image[]", "mask" };

    private static readonly HashSet<string> TextFields = new(StringComparer.Ordinal)
    {
        "prompt", "model", "stream", "size", "quality", "n", "background", "output_format",
        "output_compression", "moderation", "partial_images", "response_format", "user",
    };

    public static async ValueTask<ImagesHandler.IImagesMultipartRequest> ParseAsync(
        ReadOnlyMemory<byte> body,
        string contentType,
        CancellationToken cancellationToken)
    {
        string boundary = ReadBoundary(contentType);
        var parts = new List<ImagesMultipartPart>();
        try
        {
            Stream stream = OpenStream(body);
            var reader = new MultipartReader(boundary, stream);
            while (true)
            {
                MultipartSection? section = await reader.ReadNextSectionAsync(cancellationToken);
                if (section is null)
                {
                    break;
                }

                parts.Add(await ReadPartAsync(section, cancellationToken));
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException or ArgumentException)
        {
            throw Malformed();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw Malformed();
        }

        if (parts.Count == 0)
        {
            throw Malformed();
        }

        var form = new ImagesMultipartForm
        {
            Boundary = boundary,
            ContentType = contentType,
            Parts = parts,
        };
        Validate(form);
        return form;
    }

    public static void RewriteModel(ImagesMultipartForm form, string resolvedModel)
    {
        for (int index = 0; index < form.Parts.Count; index++)
        {
            ImagesMultipartPart part = form.Parts[index];
            if (part.IsFile)
            {
                continue;
            }

            if (part.Name == "model")
            {
                form.Parts[index] = part with { Text = resolvedModel };
                break;
            }
        }

        form.Model = resolvedModel;
    }

    public static ReadOnlyMemory<byte> Serialize(ImagesMultipartForm form)
    {
        var output = new ArrayBufferWriter<byte>(1024);
        byte[] boundary = Encoding.UTF8.GetBytes(form.Boundary);
        foreach (ImagesMultipartPart part in form.Parts)
        {
            Write(output, "--"u8);
            Write(output, boundary);
            Write(output, "\r\n"u8);
            Write(output, "Content-Disposition: form-data; name=\""u8);
            Write(output, Encoding.UTF8.GetBytes(part.Name));
            Write(output, "\""u8);
            if (part.IsFile)
            {
                Write(output, "; filename=\""u8);
                Write(output, Encoding.UTF8.GetBytes(part.FileName ?? string.Empty));
                Write(output, "\""u8);
            }

            Write(output, "\r\n"u8);
            if (part.IsFile && !string.IsNullOrEmpty(part.ContentType))
            {
                Write(output, "Content-Type: "u8);
                Write(output, Encoding.UTF8.GetBytes(part.ContentType));
                Write(output, "\r\n"u8);
            }

            Write(output, "\r\n"u8);
            if (part.IsFile)
            {
                byte[] bytes = part.Bytes!;
                Write(output, bytes);
            }
            else if (part.Text is { Length: > 0 } text)
            {
                Write(output, Encoding.UTF8.GetBytes(text));
            }

            Write(output, "\r\n"u8);
        }

        Write(output, "--"u8);
        Write(output, boundary);
        Write(output, "--\r\n"u8);
        return output.WrittenMemory;
    }

    private static void Validate(ImagesMultipartForm form)
    {
        bool hasImage = false;
        bool hasPrompt = false;
        int modelCount = 0;
        int streamCount = 0;
        string? modelValue = null;
        bool streamValue = false;
        foreach (ImagesMultipartPart part in form.Parts)
        {
            if (ImageFields.Contains(part.Name))
            {
                if (!part.IsFile)
                {
                    throw Invalid("Expected an uploaded image file.", part.Name);
                }

                if (part.Name != "mask")
                {
                    hasImage = true;
                }

                continue;
            }

            if (!TextFields.Contains(part.Name))
            {
                continue;
            }

            if (part.IsFile)
            {
                throw Invalid("Expected a text form field.", part.Name);
            }

            string value = part.Text ?? string.Empty;
            if (part.Name == "prompt")
            {
                if (value.Length == 0)
                {
                    throw Invalid("The prompt must not be empty.", "prompt");
                }

                hasPrompt = true;
            }
            else if (part.Name == "model")
            {
                if (++modelCount > 1)
                {
                    throw Invalid("Provide only one model field.", "model");
                }

                if (value.Length == 0)
                {
                    throw Invalid("The model must not be empty.", "model");
                }

                modelValue = value;
            }
            else if (part.Name == "stream")
            {
                if (++streamCount > 1)
                {
                    throw Invalid("Provide only one stream field.", "stream");
                }

                if (value is not ("true" or "false"))
                {
                    throw Invalid("The stream field must be true or false.", "stream");
                }

                streamValue = value == "true";
            }
        }

        if (!hasImage)
        {
            throw Invalid("At least one image file is required.", "image");
        }

        if (!hasPrompt)
        {
            throw Invalid("The prompt field is required.", "prompt");
        }

        form.Model = modelValue;
        form.Stream = streamValue;
    }

    private static async Task<ImagesMultipartPart> ReadPartAsync(
        MultipartSection section,
        CancellationToken cancellationToken)
    {
        string? dispositionText = section.ContentDisposition;
        if (string.IsNullOrEmpty(dispositionText)
            || !ContentDispositionHeaderValue.TryParse(dispositionText, out ContentDispositionHeaderValue? disposition)
            || disposition is null
            || !disposition.Name.HasValue)
        {
            throw Malformed();
        }

        string name = Unquote(disposition.Name.Value ?? string.Empty);
        using var buffer = new MemoryStream();
        await section.Body.CopyToAsync(buffer, cancellationToken);
        byte[] bytes = buffer.ToArray();
        bool isFile = disposition.FileName.HasValue || disposition.FileNameStar.HasValue;
        if (!isFile)
        {
            return ImagesMultipartPart.TextPart(name, Encoding.UTF8.GetString(bytes));
        }

        string fileName = Unquote(disposition.FileNameStar.HasValue
            ? disposition.FileNameStar.Value ?? string.Empty
            : disposition.FileName.Value ?? string.Empty);
        string? contentType = section.ContentType;
        return ImagesMultipartPart.FilePart(name, fileName, contentType, bytes);
    }

    private static string ReadBoundary(string contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? parsed)
            || !string.Equals(parsed.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || !parsed.Boundary.HasValue
            || string.IsNullOrEmpty(parsed.Boundary.Value))
        {
            throw Malformed();
        }

        return Unquote(parsed.Boundary.Value);
    }

    private static MemoryStream OpenStream(ReadOnlyMemory<byte> body)
    {
        if (MemoryMarshal.TryGetArray(body, out ArraySegment<byte> segment) && segment.Array is not null)
        {
            return new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false, publiclyVisible: false);
        }

        return new MemoryStream(body.ToArray(), writable: false);
    }

    private static string Unquote(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal);
        }

        return trimmed;
    }

    private static void Write(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> value)
    {
        value.CopyTo(output.GetSpan(value.Length));
        output.Advance(value.Length);
    }

    private static ProxyErrorException Invalid(string message, string param) =>
        new(new ProxyError(ProxyErrorKind.InvalidRequest, 400, message, Param: param));

    private static ProxyErrorException Malformed() =>
        Invalid("The multipart request body could not be parsed.", "body");
}
