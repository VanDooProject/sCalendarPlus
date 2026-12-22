using System.ComponentModel.DataAnnotations;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Storage;

namespace SCalenderPlus.Infrastructure.Storage;

/// <summary>An S3-compatible bucket (<c>Storage__S3__*</c>); leave <see cref="Bucket"/> empty for no file storage.</summary>
internal sealed class S3Options : IValidatableObject
{
    public const string SectionName = "Storage:S3";

    /// <summary>E.g. <c>https://fsn1.your-objectstorage.com</c>.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Region of the signature; most compatible providers accept any.</summary>
    public string Region { get; set; } = "us-east-1";

    public string? Bucket { get; set; }

    public string? AccessKey { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>Start of every object name, for buckets with other content.</summary>
    public string Prefix { get; set; } = "scalenderplus/";

    public bool Enabled => !string.IsNullOrWhiteSpace(Bucket);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enabled)
        {
            yield break;
        }

        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            yield return new ValidationResult("Storage:S3:Endpoint must be a URL like https://fsn1.your-objectstorage.com.");
        }

        if (string.IsNullOrWhiteSpace(AccessKey) || string.IsNullOrWhiteSpace(SecretKey) || string.IsNullOrWhiteSpace(Region))
        {
            yield return new ValidationResult("Storage:S3 needs AccessKey, SecretKey and Region with a Bucket.");
        }
    }
}

internal sealed class S3Storage : IFileStorage, IDisposable
{
    private readonly S3Options _options;
    private readonly AmazonS3Client? _client;

    public S3Storage(IOptions<S3Options> options)
    {
        _options = options.Value;
        if (_options.Enabled)
        {
            _client = new AmazonS3Client(new BasicAWSCredentials(_options.AccessKey, _options.SecretKey), new AmazonS3Config
            {
                ServiceURL = _options.Endpoint,
                AuthenticationRegion = _options.Region,
                ForcePathStyle = true,
                Timeout = TimeSpan.FromSeconds(20),
                MaxErrorRetry = 2,

                // Newer checksums are an AWS feature many compatible servers refuse; GCM detects changed content.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });
        }
    }

    public bool Enabled => _client is not null;

    public Task PutAsync(string key, byte[] content, CancellationToken cancellationToken = default) =>
        RunAsync(async client =>
        {
            using var stream = new MemoryStream(content, writable: false);
            await client.PutObjectAsync(
                new PutObjectRequest { BucketName = _options.Bucket, Key = _options.Prefix + key, InputStream = stream, ContentType = "application/octet-stream", UseChunkEncoding = false },
                cancellationToken).ConfigureAwait(false);
            return true;
        });

    public Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        RunAsync(async client =>
        {
            try
            {
                using var response = await client.GetObjectAsync(_options.Bucket, _options.Prefix + key, cancellationToken).ConfigureAwait(false);
                using var content = new MemoryStream();
                await response.ResponseStream.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
                return content.ToArray();
            }
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound && e.ErrorCode != "NoSuchBucket")
            {
                return (byte[]?)null;
            }
        });

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
        RunAsync(async client =>
        {
            try
            {
                await client.DeleteObjectAsync(_options.Bucket, _options.Prefix + key, cancellationToken).ConfigureAwait(false);
            }
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound && e.ErrorCode != "NoSuchBucket")
            {
                // Already gone.
            }

            return true;
        });

    public void Dispose() => _client?.Dispose();

    private async Task<T> RunAsync<T>(Func<AmazonS3Client, Task<T>> action)
    {
        try
        {
            return await action(_client ?? throw new FileStorageException("No file storage is configured.")).ConfigureAwait(false);
        }
        catch (Exception e) when (e is AmazonClientException or AmazonServiceException or HttpRequestException or IOException or TimeoutException)
        {
            throw new FileStorageException("The file storage did not complete the request.", e);
        }
    }
}
