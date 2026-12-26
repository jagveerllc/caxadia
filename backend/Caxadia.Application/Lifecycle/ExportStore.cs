using Caxadia.Application.Abstractions;
using Caxadia.Application.Media;
using Caxadia.Application.Retention;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Lifecycle;

/// <summary>
/// Where export files live: the media storage provider (<c>Storage:Provider</c>), as media are kept, in
/// parts of <see cref="ExportFile.PartBytes"/> so that neither building nor downloading one holds the whole file in memory.
/// With an object store a part is an object <c>exports/{id}/{part}</c>; with <c>database</c> an <see cref="ExportBlob"/> row.
/// Never a <see cref="MediaObject"/>, so no media URL can reach an export and media cleanup never sees one; the only way out
/// is the requester's download route.
/// </summary>
public sealed class ExportStore(ICaxadiaDbContext db, IOptions<StorageOptions> storage, IObjectStore objects, ILogger<ExportStore> logger)
{
    public static string KeyFor(Guid exportId) => $"exports/{exportId:N}";

    /// <summary>The file to build the ZIP into. <see cref="Record"/> writes it on the export once it is complete.</summary>
    public ExportFile Create(Export export) => new((part, content, ct) => StorePartAsync(export.Id, part, content, ct));

    /// <summary>Records a complete file on its export, saved with the caller's SaveChanges.</summary>
    public void Record(Export export, ExportFile file) =>
        (export.ByteLength, export.Parts, export.StorageKey) = (file.Length, file.Parts, storage.Value.UsesObjects ? KeyFor(export.Id) : null);

    /// <summary>The export's file as one stream, which reads one part at a time.</summary>
    public async Task<Stream> OpenReadAsync(Export export, CancellationToken ct)
    {
        var first = await OpenPartAsync(export, 0, ct);
        return new PartsStream(first, export.Parts!.Value, (part, token) => OpenPartAsync(export, part, token));
    }

    /// <summary>
    /// Erases an export's file wherever it is: its rows, and every object under its key, so those of a build that never
    /// committed go too. False (logged) when the object store fails; the caller keeps the row and tries again.
    /// </summary>
    public async Task<bool> TryEraseAsync(Export export, CancellationToken ct)
    {
        await db.ExportBlobs.Where(b => b.ExportId == export.Id).ExecuteDeleteAsync(ct);
        if (export.StorageKey is null && !storage.Value.UsesObjects)
            return true;
        try
        {
            await objects.DeletePrefixAsync(export.StorageKey ?? KeyFor(export.Id), ct);
            return true;
        }
        catch (StorageUnavailableException ex)
        {
            logger.LogWarning("Couldn't delete export {ExportId} from the object store; trying again later: {Message}", export.Id, ex.Message);
            return false;
        }
    }

    private static string PartKey(string key, int part) => $"{key}/{part:D5}";

    private async Task StorePartAsync(Guid exportId, int part, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        if (storage.Value.UsesObjects)
        {
            using var body = new MemoryStream(content.ToArray(), writable: false);
            await objects.PutAsync(PartKey(KeyFor(exportId), part), body, "application/zip", ct);
            return;
        }
        // A plain insert: a tracked row would keep the part in memory until the job ends.
        await db.Database.ExecuteSqlAsync($"""INSERT INTO "ExportBlobs" ("ExportId", "Part", "Bytes") VALUES ({exportId}, {part}, {content.ToArray()})""", ct);
    }

    private async Task<Stream> OpenPartAsync(Export export, int part, CancellationToken ct)
    {
        if (export.StorageKey is { } key)
            return await objects.OpenReadAsync(PartKey(key, part), ct);
        var bytes = await db.ExportBlobs.AsNoTracking().Where(b => b.ExportId == export.Id && b.Part == part).Select(b => b.Bytes).SingleOrDefaultAsync(ct)
            ?? throw new StorageUnavailableException("The export's file is missing.");
        return new MemoryStream(bytes, writable: false);
    }
}

/// <summary>
/// The ZIP being built: a write-only stream cut into parts. Writing only fills memory; <see cref="StoreFullPartsAsync"/>,
/// called between entries, stores what is full.
/// </summary>
public sealed class ExportFile(Func<int, ReadOnlyMemory<byte>, CancellationToken, Task> store) : Stream
{
    public const int PartBytes = 8 * 1024 * 1024;

    private readonly Queue<byte[]> full = new();
    private byte[] current = new byte[PartBytes];
    private int used;
    private long length;

    /// <summary>Parts stored so far.</summary>
    public int Parts { get; private set; }

    public async Task StoreFullPartsAsync(CancellationToken cancellationToken)
    {
        while (full.TryDequeue(out var part))
            await store(Parts++, part, cancellationToken);
    }

    /// <summary>Stores everything left. Nothing may be written afterwards.</summary>
    public async Task FinishAsync(CancellationToken cancellationToken)
    {
        await StoreFullPartsAsync(cancellationToken);
        if (used > 0 || Parts == 0)
            await store(Parts++, current.AsMemory(0, used), cancellationToken);
        (current, used) = ([], 0);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            var count = Math.Min(buffer.Length, PartBytes - used);
            buffer[..count].CopyTo(current.AsSpan(used));
            buffer = buffer[count..];
            used += count;
            length += count;
            if (used < PartBytes) continue;
            full.Enqueue(current);
            (current, used) = (new byte[PartBytes], 0);
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer.AsSpan(offset, count));
        return Task.CompletedTask;
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => length;
    public override long Position { get => length; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>A file's parts read one after another; each is opened only when the one before it is used up.</summary>
internal sealed class PartsStream(Stream first, int parts, Func<int, CancellationToken, Task<Stream>> open) : Stream
{
    private Stream? current = first;
    private int part;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (current is not null)
        {
            var read = await current.ReadAsync(buffer, cancellationToken);
            if (read > 0 || buffer.Length == 0) return read;
            await current.DisposeAsync();
            current = null;
            if (++part < parts) current = await open(part, cancellationToken);
        }
        return 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing) current?.Dispose();
        current = null;
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read an export asynchronously.");
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Times the lifecycle stores.</summary>
public static class LifecycleTime
{
    /// <summary>
    /// Now, at PostgreSQL's precision (microseconds), so a response made from the value just written (a new
    /// export's <c>createdAt</c>) equals what every later read returns.
    /// </summary>
    public static DateTimeOffset Now(TimeProvider time)
    {
        var now = time.GetUtcNow();
        return now.AddTicks(-(now.Ticks % 10));
    }
}
