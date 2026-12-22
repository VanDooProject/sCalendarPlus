using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Application.CalDav;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Core.CalDav;

namespace SCalendarPlus.Api.CalDav;

/// <summary>An app password (never its secret: that is only in <see cref="IssuedAppPasswordResponse"/>).</summary>
/// <param name="Name">My label, e.g. "iPhone".</param>
/// <param name="LastUsedAt">Last sign-in of a calendar app with it (updated at most every 15 minutes); null = never used.</param>
public sealed record AppPasswordResponse(Guid Id, string Name, DateTimeOffset? LastUsedAt, DateTimeOffset CreatedAt)
{
    public static AppPasswordResponse From(AppPassword password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return new(password.Id, password.Name, password.LastUsedAt?.ToDateTimeOffset(), password.CreatedAt.ToDateTimeOffset());
    }
}

/// <param name="ServerUrl">The address to enter in the calendar app; the user name is the account's email address.</param>
public sealed record AppPasswordListResponse(IReadOnlyList<AppPasswordResponse> Items, Uri ServerUrl);

/// <param name="Password">The secret, shown only now.</param>
public sealed record IssuedAppPasswordResponse(AppPasswordResponse AppPassword, string Password);

public sealed class CreateAppPasswordRequest
{
    /// <summary>The device or app, 1 to 100 characters.</summary>
    [Required]
    public string Name { get; init; } = string.Empty;
}

/// <summary><c>/api/v1/app-passwords</c>: credentials of calendar apps that connect over CalDAV (<see cref="AppPasswordService"/>).</summary>
internal static class AppPasswordEndpoints
{
    public static RouteGroupBuilder MapAppPasswordEndpoints(this RouteGroupBuilder v1)
    {
        var passwords = v1.MapGroup("/app-passwords").WithTags("CalDAV");
        passwords.MapGet(string.Empty, ListAsync).WithName("ListAppPasswords")
            .WithSummary("My app passwords for calendar apps (without secrets), and the CalDAV server address");
        passwords.MapPost(string.Empty, CreateAsync).WithName("CreateAppPassword")
            .WithSummary("Create an app password for a calendar app (shown once)")
            .WithDescription("For CalDAV only: sign in to the app with the account's email address and this password. It does not work for the web app or this api. At most 25 active ones (409 conflict). A password reset revokes all of them.");
        passwords.MapDelete("/{id:guid}", RevokeAsync).WithName("RevokeAppPassword")
            .WithSummary("Revoke an app password")
            .WithDescription("The app using it can no longer sign in; what it already synced stays on the device.");
        return passwords;
    }

    private static async Task<Ok<AppPasswordListResponse>> ListAsync(ClaimsPrincipal principal, AppPasswordService passwords, IOptions<AppOptions> app, CancellationToken cancellationToken)
    {
        var items = await passwords.ListAsync(principal.UserId(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AppPasswordListResponse([.. items.Select(AppPasswordResponse.From)], new Uri(app.Value.PublicBaseUrl.TrimEnd('/') + CalDavPaths.Root)));
    }

    private static async Task<Created<IssuedAppPasswordResponse>> CreateAsync(CreateAppPasswordRequest request, ClaimsPrincipal principal, AppPasswordService passwords, HttpResponse response, CancellationToken cancellationToken)
    {
        var issued = await passwords.CreateAsync(principal.UserId(), request.Name, cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Created($"{ApiV1.BasePath}/app-passwords/{issued.Password.Id}", new IssuedAppPasswordResponse(AppPasswordResponse.From(issued.Password), issued.Secret));
    }

    private static async Task<NoContent> RevokeAsync(Guid id, ClaimsPrincipal principal, AppPasswordService passwords, CancellationToken cancellationToken)
    {
        await passwords.RevokeAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
