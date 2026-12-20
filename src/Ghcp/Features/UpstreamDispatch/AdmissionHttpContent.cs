using System.Net;
using Ghcp.Features.UpstreamAdmission;

namespace Ghcp.Features.UpstreamDispatch;

// Releasing only from exchange disposal would keep an already-consumed body in the
// admission count while the caller projects or writes the completed payload.
internal sealed class AdmissionHttpContent : HttpContent
{
    private readonly HttpContent _inner;
    private readonly AdmissionLease _lease;

    internal AdmissionHttpContent(HttpContent inner, AdmissionLease lease)
    {
        _inner = inner;
        _lease = lease;
        foreach (var header in inner.Headers.NonValidated)
        {
            Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        long? known = _inner.Headers.ContentLength;
        length = known.GetValueOrDefault();
        return known.HasValue;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        try
        {
            await _inner.CopyToAsync(stream, context, cancellationToken);
        }
        finally
        {
            _lease.Release();
        }
    }

    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        try
        {
            _inner.CopyTo(stream, context, cancellationToken);
        }
        finally
        {
            _lease.Release();
        }
    }

    protected override Stream CreateContentReadStream(CancellationToken cancellationToken) =>
        new AdmissionReadStream(_inner.ReadAsStream(cancellationToken), _lease);

    protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
        new AdmissionReadStream(await _inner.ReadAsStreamAsync(cancellationToken), _lease);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                _inner.Dispose();
            }
            finally
            {
                _lease.Release();
            }
        }

        base.Dispose(disposing);
    }
}
