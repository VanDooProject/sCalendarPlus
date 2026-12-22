using Amazon.Runtime;
using Amazon.S3;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

[assembly: AssemblyFixture(typeof(SCalendarPlus.IntegrationTests.Infrastructure.S3Fixture))]

namespace SCalendarPlus.IntegrationTests.Infrastructure;

/// <summary>An S3-compatible server that checks signatures (Versity Gateway) as a Testcontainer, started on first use like <see cref="PostgresFixture"/>.</summary>
public sealed class S3Fixture : IAsyncDisposable
{
    public const string Image = "versity/versitygw:v1.12.0";
    private const int Port = 7070;
    private const string AccessKey = "test-access";
    private const string SecretKey = "test-secret";

    private readonly SemaphoreSlim _startLock = new(1, 1);
    private IContainer? _container;
    private AmazonS3Client? _client;

    public AmazonS3Client Client => _client!;

    /// <summary>Settings with a new, empty bucket.</summary>
    public async Task<string> ConfigureAsync(IDictionary<string, string?> settings)
    {
        var endpoint = await StartAsync();
        var bucket = $"test-{Guid.NewGuid():N}";
        await Client.PutBucketAsync(bucket);
        settings["Storage:S3:Endpoint"] = endpoint;
        settings["Storage:S3:Bucket"] = bucket;
        settings["Storage:S3:AccessKey"] = AccessKey;
        settings["Storage:S3:SecretKey"] = SecretKey;
        return bucket;
    }

    /// <summary>Names of all objects.</summary>
    public async Task<IReadOnlyList<string>> ObjectsAsync(string bucket) =>
        [.. ((await Client.ListObjectsV2Async(new() { BucketName = bucket })).S3Objects ?? []).Select(o => o.Key)];

    private async Task<string> StartAsync()
    {
        Assert.SkipWhen(PostgresFixture.SkipRequested, $"Docker-based test skipped ({PostgresFixture.SkipEnvironmentVariable} is set).");

        await _startLock.WaitAsync();
        try
        {
            if (_container is null)
            {
                var container = new ContainerBuilder(Image)
                    .WithEnvironment("ROOT_ACCESS_KEY", AccessKey)
                    .WithEnvironment("ROOT_SECRET_KEY", SecretKey)
                    .WithTmpfsMount("/data")
                    .WithPortBinding(Port, assignRandomHostPort: true)
                    .WithCommand("--health", "/health", "posix", "--nometa", "/data")
                    .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(Port).ForPath("/health")))
                    .Build();
                await container.StartAsync();
                _client = new AmazonS3Client(new BasicAWSCredentials(AccessKey, SecretKey), new AmazonS3Config { ServiceURL = Endpoint(container), ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
                _container = container;
            }

            return Endpoint(_container);
        }
        finally
        {
            _startLock.Release();
        }
    }

    private static string Endpoint(IContainer container) => $"http://{container.Hostname}:{container.GetMappedPublicPort(Port)}";

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        _startLock.Dispose();
    }
}
