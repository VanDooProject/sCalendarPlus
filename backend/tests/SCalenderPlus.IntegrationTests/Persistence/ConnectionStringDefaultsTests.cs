using Npgsql;
using SCalenderPlus.Infrastructure.Persistence;

namespace SCalenderPlus.IntegrationTests.Persistence;

/// <summary>Connection string defaults applied before Npgsql sees the configured value. No Docker needed.</summary>
public sealed class ConnectionStringDefaultsTests
{
    [Fact]
    public void Disables_gss_encryption_by_default_and_keeps_everything_else()
    {
        var result = new NpgsqlConnectionStringBuilder(
            DbContextOptionsConfiguration.WithDefaults("Host=db;Database=scal;Username=scal;Password=s3cret;Maximum Pool Size=50"));

        Assert.Equal(GssEncryptionMode.Disable, result.GssEncryptionMode);
        Assert.Equal("db", result.Host);
        Assert.Equal("s3cret", result.Password);
        Assert.Equal(50, result.MaxPoolSize);
    }

    [Theory]
    [InlineData("Host=db;Gss Encryption Mode=Require")]
    [InlineData("Host=db;GssEncryptionMode=Prefer")]
    public void Keeps_an_explicit_gss_encryption_mode(string connectionString) =>
        Assert.Equal(connectionString, DbContextOptionsConfiguration.WithDefaults(connectionString));

    [Theory]
    [InlineData("")]
    [InlineData("this is not a connection string")]
    public void Leaves_empty_or_malformed_values_to_validation_and_npgsql(string connectionString) =>
        Assert.Equal(connectionString, DbContextOptionsConfiguration.WithDefaults(connectionString));

    [Theory]
    [InlineData("postgres://scal:p%40ss%3Bw%2Frd@db-uuid:5433/scal?sslmode=verify-full")]
    [InlineData(" postgresql://scal:p%40ss%3Bw%2Frd@db-uuid:5433/scal?sslmode=verify-full\n")]
    public void Converts_a_postgres_url(string url)
    {
        var result = new NpgsqlConnectionStringBuilder(DbContextOptionsConfiguration.WithDefaults(url));

        Assert.Equal("db-uuid", result.Host);
        Assert.Equal(5433, result.Port);
        Assert.Equal("scal", result.Database);
        Assert.Equal("scal", result.Username);
        Assert.Equal("p@ss;w/rd", result.Password);
        Assert.Equal(SslMode.VerifyFull, result.SslMode);
        Assert.Equal(GssEncryptionMode.Disable, result.GssEncryptionMode);
    }

    [Fact]
    public void Uses_npgsql_defaults_for_what_a_postgres_url_leaves_out()
    {
        var result = new NpgsqlConnectionStringBuilder(DbContextOptionsConfiguration.WithDefaults("postgres://scal@db?Maximum%20Pool%20Size=50"));

        Assert.Equal(5432, result.Port);
        Assert.Null(result.Password);
        Assert.Null(result.Database);
        Assert.Equal(50, result.MaxPoolSize);
    }

    [Theory]
    [InlineData("postgres://scal:a/b#c@db:5432/scal")]
    [InlineData("postgres://db/scal?no_such_option=1")]
    public void Leaves_a_malformed_postgres_url_to_npgsql(string url) =>
        Assert.Equal(url, DbContextOptionsConfiguration.WithDefaults(url));
}
