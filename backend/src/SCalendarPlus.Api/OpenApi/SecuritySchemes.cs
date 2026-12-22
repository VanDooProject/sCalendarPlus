using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SCalendarPlus.Api.Auth;

namespace SCalendarPlus.Api.OpenApi;

/// <summary>
/// Publishes how to authenticate (docs/architecture/api.md §3): the <c>session</c> cookie scheme in the
/// components, and a security requirement on every operation that needs a signed-in user (endpoints with
/// authorization metadata that do not allow anonymous access). Operations open to API tokens also list the
/// <c>apiToken</c> bearer scheme with the scope they need.
/// </summary>
internal static class SecuritySchemes
{
    public const string Session = "session";
    public const string ApiToken = "apiToken";

    public static Task AddSchemesAsync(OpenApiDocument document)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>(StringComparer.Ordinal);
        document.Components.SecuritySchemes[Session] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = AuthenticationSetup.SessionCookieName,
            Description = "Session cookie set by POST /api/v1/auth/login (web app, same origin). Unsafe methods also need the header `X-Requested-With: scal`.",
        };
        document.Components.SecuritySchemes[ApiToken] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "Personal access token (`scal_pat_…`) created in the settings. Operations list the scope the token needs; operations without this scheme need a session.",
        };
        return Task.CompletedTask;
    }

    public static Task AddRequirementAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Session, context.Document)] = [] }];
            if (ApiTokenScopes.ScopeOf(metadata) is { } scope)
            {
                operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(ApiToken, context.Document)] = [scope] });
            }
        }

        return Task.CompletedTask;
    }
}
