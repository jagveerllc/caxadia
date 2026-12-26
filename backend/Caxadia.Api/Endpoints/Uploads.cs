using Caxadia.Domain;
using Microsoft.AspNetCore.Http.Features;

namespace Caxadia.Api;

/// <summary>
/// Reads an upload sent as <c>multipart/form-data</c> with its file in a part named <c>file</c>, never
/// accepting more than the file's cap plus a little for the form: the request body limit (Kestrel's is 512 KiB for
/// everything else) is raised to that for this request only, before anything is read, and a larger file is refused.
/// </summary>
internal static class Uploads
{
    /// <summary>Room for the multipart boundaries, headers and small fields (alt text) around the file.</summary>
    public const long FormOverheadBytes = 64 * 1024;

    public sealed record Upload(IFormCollection Form, string FileName, string? ContentType, byte[] Content);

    /// <param name="tooLarge">The problem to throw for a file over <paramref name="maxBytes"/>.</param>
    /// <exception cref="RuleException">Not a multipart form, malformed, or without a <c>file</c> part (400).</exception>
    public static async Task<Upload> ReadAsync(HttpRequest request, long maxBytes, Func<Exception> tooLarge, CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType)
            throw new RuleException(400, "Send the image as multipart/form-data, in a part named 'file'.");

        var limit = maxBytes + FormOverheadBytes;
        if (request.ContentLength > limit)
            throw tooLarge();
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
            bodySize.MaxRequestBodySize = limit;
        request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions
        {
            MultipartBodyLengthLimit = limit,
            ValueCountLimit = 16
        }));

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(cancellationToken);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw tooLarge();
        }
        catch (InvalidDataException ex) when (ex.Message.StartsWith("Multipart body length limit", StringComparison.Ordinal))
        {
            // The body went past the limit while streaming (no Content-Length, or a false one).
            throw tooLarge();
        }
        catch (InvalidDataException)
        {
            // Too many fields, oversized headers or keys, a malformed body: the client's form, not the file's size.
            throw new RuleException(400, "The form couldn't be read.");
        }

        var file = form.Files.GetFile("file") ?? throw new RuleException(400, "The form has no file part named 'file'.");
        if (file.Length > maxBytes)
            throw tooLarge();

        var content = new byte[file.Length];
        await using (var stream = file.OpenReadStream())
            await stream.ReadExactlyAsync(content, cancellationToken);
        return new Upload(form, file.FileName, file.ContentType, content);
    }
}
