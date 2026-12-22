using System.Collections.Concurrent;
using SCalenderPlus.Application.Storage;

namespace SCalenderPlus.IntegrationTests.Infrastructure;

/// <summary>File storage for tests that are about something else (<see cref="S3Fixture"/> is the real one).</summary>
internal sealed class MemoryStorage : IFileStorage
{
    private readonly ConcurrentDictionary<string, byte[]> _objects = new(StringComparer.Ordinal);

    public bool Enabled => true;

    public Task PutAsync(string key, byte[] content, CancellationToken cancellationToken = default)
    {
        _objects[key] = content;
        return Task.CompletedTask;
    }

    public Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(_objects.GetValueOrDefault(key));

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        _objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
