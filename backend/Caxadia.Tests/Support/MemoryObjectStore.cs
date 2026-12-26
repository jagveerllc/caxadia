using System.Collections.Concurrent;
using Caxadia.Application.Media;
using Jagveer.Platform.Runtime.Storage;

namespace Caxadia.Tests;

// An object store in memory. Fails, when set, makes calls for the keys it picks fail as an unreachable store does.
public sealed class MemoryObjectStore : IObjectStore
{
    public ConcurrentDictionary<string, byte[]> Objects { get; } = new();
    public Func<string, Task>? BeforeDelete { get; set; }
    public Func<string, bool> Fails { get; set; } = _ => false;

    public IEnumerable<string> Keys => Objects.Keys.Order(StringComparer.Ordinal);

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken)
    {
        Check(key);
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, cancellationToken);
        Objects[key] = copy.ToArray();
    }

    public Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        Check(key);
        return Task.FromResult<Stream>(new MemoryStream(Objects.TryGetValue(key, out var bytes) ? bytes : throw new StorageUnavailableException("No such object."), writable: false));
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        if (BeforeDelete is not null) await BeforeDelete(key);
        Check(key);
        Objects.TryRemove(key, out _);
    }

    public Task DeletePrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        Check(prefix);
        foreach (var key in Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))) Objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    private void Check(string key)
    {
        if (Fails(key)) throw new StorageUnavailableException("The store is unreachable.");
    }
}
