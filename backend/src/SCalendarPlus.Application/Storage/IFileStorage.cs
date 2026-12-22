namespace SCalendarPlus.Application.Storage;

/// <summary>
/// Object storage for files (<c>Storage__S3__*</c>, optional). Callers encrypt first (<see cref="IFileCipher"/>):
/// the provider never gets readable content. Every operation throws <see cref="FileStorageException"/> when the
/// storage does not do it.
/// </summary>
public interface IFileStorage
{
    /// <summary>False without configuration: features that need files are not offered.</summary>
    bool Enabled { get; }

    Task PutAsync(string key, byte[] content, CancellationToken cancellationToken = default);

    /// <summary>Null when there is no such object.</summary>
    Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Also succeeds when there is no such object.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

public sealed class FileStorageException : Exception
{
    public FileStorageException()
    {
    }

    public FileStorageException(string message)
        : base(message)
    {
    }

    public FileStorageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Encrypts files with a key of their own; without the (protected) key in our database the object is worthless.</summary>
public interface IFileCipher
{
    (byte[] Encrypted, string ProtectedKey) Encrypt(byte[] content);

    /// <summary>Null when key or content were changed or the key ring no longer has the key.</summary>
    byte[]? Decrypt(byte[] encrypted, string protectedKey);
}
