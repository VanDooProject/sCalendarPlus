using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace SCalendarPlus.IntegrationTests.Infrastructure;

/// <summary>
/// Google or Microsoft without the network: signs ID tokens with its own key and answers the api's code exchange. The
/// api's own handler, cookies and token validation run as in production.
/// </summary>
internal sealed class FakeIdentityProvider : HttpMessageHandler
{
    public const string GoogleIssuer = "https://accounts.google.com";
    public const string MicrosoftTenant = "7f1a4c1e-5f0b-4c39-9d58-0d6a5f5d7c11";
    public const string ClientId = "test-client";
    private const string TokenEndpoint = "https://idp.example.test/token";

    private readonly string _scheme;
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _key;
    private readonly Dictionary<string, (Dictionary<string, object> Claims, string Challenge)> _codes = [];

    public FakeIdentityProvider(string scheme)
    {
        _scheme = scheme;
        _key = new RsaSecurityKey(_rsa) { KeyId = scheme + "-key" };
    }

    public static string MicrosoftIssuer(string tenant = MicrosoftTenant) => $"https://login.microsoftonline.com/{tenant}/v2.0";

    /// <summary>The tenant that Microsoft's key set names for the signing key.</summary>
    public string KeyIssuer { get; init; } = MicrosoftIssuer("{tenantid}");

    public static void Configure(Dictionary<string, string?> settings)
    {
        foreach (var provider in new[] { "Google", "Microsoft" })
        {
            settings[$"Auth:External:{provider}:ClientId"] = ClientId;
            settings[$"Auth:External:{provider}:ClientSecret"] = "test-secret";
        }
    }

    public void Register(IServiceCollection services) => services.PostConfigure<OpenIdConnectOptions>(_scheme, options =>
    {
        var publicKey = _rsa.ExportParameters(includePrivateParameters: false);
        var jwk = new JsonWebKey
        {
            Kty = "RSA",
            Kid = _key.KeyId,
            N = Base64UrlEncoder.Encode(publicKey.Modulus),
            E = Base64UrlEncoder.Encode(publicKey.Exponent),
        };
        jwk.AdditionalData["issuer"] = KeyIssuer;
        var configuration = new OpenIdConnectConfiguration
        {
            Issuer = _scheme == "google" ? GoogleIssuer : MicrosoftIssuer("{tenantid}"),
            AuthorizationEndpoint = "https://idp.example.test/authorize",
            TokenEndpoint = TokenEndpoint,
            JsonWebKeySet = new JsonWebKeySet(),
        };
        configuration.JsonWebKeySet.Keys.Add(jwk);
        configuration.SigningKeys.Add(jwk);
        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        options.Backchannel = new HttpClient(this, disposeHandler: false);
    });

    /// <summary>Starts the login and answers it as this account; returns where the api sends the browser afterwards.</summary>
    public async Task<string> SignInAsync(HttpClient browser, Dictionary<string, object> claims, string query = "")
    {
        var state = await StartAsync(browser, claims, query);
        return await ReturnAsync(browser, $"code={state.Code}&state={Uri.EscapeDataString(state.State)}");
    }

    public async Task<(string Code, string State)> StartAsync(HttpClient browser, Dictionary<string, object> claims, string query = "")
    {
        using var challenge = await browser.GetAsync(new Uri($"/api/v1/auth/external/{_scheme}{query}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var request = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        Assert.Equal("S256", request["code_challenge_method"]);
        var code = Guid.NewGuid().ToString("N");
        _codes[code] = (new Dictionary<string, object>(claims) { ["nonce"] = request["nonce"].ToString() }, request["code_challenge"].ToString());
        return (code, request["state"].ToString());
    }

    public async Task<string> ReturnAsync(HttpClient browser, string query)
    {
        using var response = await browser.GetAsync(new Uri($"/api/v1/auth/external/{_scheme}/callback?{query}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.ToString();
    }

    public static Dictionary<string, object> GoogleAccount(string email, string? subject = null, bool verified = true, string? hostedDomain = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = GoogleIssuer,
            ["sub"] = subject ?? Guid.NewGuid().ToString("N"),
            ["email"] = email,
            ["email_verified"] = verified,
            ["name"] = "Mia Google",
        };
        if (hostedDomain is not null)
        {
            claims["hd"] = hostedDomain;
        }

        return claims;
    }

    public static Dictionary<string, object> MicrosoftAccount(string email, bool domainVerified = false) => new()
    {
        ["iss"] = MicrosoftIssuer(),
        ["tid"] = MicrosoftTenant,
        ["sub"] = Guid.NewGuid().ToString("N"),
        ["email"] = email,
        ["xms_edov"] = domainVerified,
        ["name"] = "Mia Microsoft",
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal(TokenEndpoint, request.RequestUri!.ToString());
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
        Assert.Equal($"https://app.example.test/api/v1/auth/external/{_scheme}/callback", form["redirect_uri"].ToString());
        Assert.True(_codes.Remove(form["code"].ToString(), out var issued));
        Assert.Equal(issued.Challenge, Base64UrlEncoder.Encode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))));

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var claims = new Dictionary<string, object>(issued.Claims) { ["aud"] = ClientId, ["iat"] = now, ["nbf"] = now, ["exp"] = now + 3600 };
        var idToken = new JsonWebTokenHandler().CreateToken(
            JsonSerializer.Serialize(claims), new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { access_token = "unused", token_type = "Bearer", expires_in = 3600, id_token = idToken }),
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _rsa.Dispose();
        }

        base.Dispose(disposing);
    }
}
