using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Auth;

/// <summary>Explicit consent at sign-up (<c>SignUp:ConsentVersion</c>, docs/product/editions.md §7.1).</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class SignUpConsentTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ApiTestHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _host = await ApiTestHost.StartAsync(postgres, settings => settings["SignUp:ConsentVersion"] = " 2026-12 ");

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-11")]
    public async Task Sign_up_without_the_current_consent_is_422_and_creates_nothing(string? version)
    {
        var email = ApiTestHost.UniqueEmail("mia");
        using var response = await RegisterAsync(email, version);

        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, ErrorCodes.ConsentRequired);
        Assert.False(await _host.QueryAsync(db => db.Users.AnyAsync(u => u.Email == email, Ct)));
    }

    [Fact]
    public async Task Consent_is_stored_with_its_version_and_time()
    {
        var email = ApiTestHost.UniqueEmail("mia");
        using var response = await RegisterAsync(email, "2026-12");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var user = await _host.FindUserAsync(email);
        Assert.Equal("2026-12", user.ConsentVersion);
        Assert.NotNull(user.ConsentedAt);
    }

    private async Task<HttpResponseMessage> RegisterAsync(string email, string? consentVersion)
    {
        using var client = _host.CreateClient();
        return await client.PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email, password = ApiTestHost.Password, displayName = "Mia", consentVersion },
            Ct);
    }
}
