using System.Net;

namespace ClipManager.Core;

/// <summary>Datei als Anfrage-Inhalt, meldet beim Hochladen den Fortschritt.</summary>
internal sealed class ProgressContent(Stream file, IProgress<double>? progress) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
    {
        var buffer = new byte[65536];
        var total = Math.Max(1, file.Length);
        long sent = 0;
        int read;
        while ((read = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            sent += read;

            // 100 % erst, wenn die Gegenseite geantwortet hat.
            progress?.Report(Math.Min(0.99, (double)sent / total));
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = file.Length;
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            file.Dispose();
        }

        base.Dispose(disposing);
    }
}
