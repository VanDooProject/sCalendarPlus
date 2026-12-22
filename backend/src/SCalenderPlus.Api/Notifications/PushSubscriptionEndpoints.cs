using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Application.Push;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Api.Notifications;

/// <summary><c>/api/v1/me/push-subscriptions</c>: the browsers that receive the caller's notifications.</summary>
internal static class PushSubscriptionEndpoints
{
    public static void MapPushSubscriptionEndpoints(this RouteGroupBuilder me)
    {
        me.MapPut("/push-subscriptions", SaveAsync).WithName("SavePushSubscription")
            .WithSummary("Send my notifications to this browser (idempotent)")
            .WithDescription("Takes the members of the browser's PushSubscription, created with push.publicKey of GET /me/notifications. A browser that belonged to another account moves to mine. No VAPID keys on the instance: 409 conflict.");
        me.MapDelete("/push-subscriptions/{id:guid}", DeleteAsync).WithName("DeletePushSubscription")
            .WithSummary("Stop sending notifications to a browser (idempotent)");
    }

    private static async Task<Ok<PushSubscriptionResponse>> SaveAsync(SavePushSubscriptionRequest request, ClaimsPrincipal principal, PushSubscriptionService push, CancellationToken cancellationToken) =>
        TypedResults.Ok(new PushSubscriptionResponse(await push.SaveAsync(principal.UserId(), request.Endpoint, request.P256dh, request.Auth, cancellationToken).ConfigureAwait(false)));

    private static async Task<NoContent> DeleteAsync(Guid id, ClaimsPrincipal principal, PushSubscriptionService push, CancellationToken cancellationToken)
    {
        await push.DeleteAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}

public sealed record PushSubscriptionResponse(Guid Id);

public sealed class SavePushSubscriptionRequest
{
    [Required]
    [MaxLength(PushSubscription.EndpointMaxLength)]
    public required string Endpoint { get; init; }

    /// <summary>The browser's public key (<c>getKey('p256dh')</c>), base64url.</summary>
    [Required]
    public required string P256dh { get; init; }

    /// <summary>The browser's secret (<c>getKey('auth')</c>), base64url.</summary>
    [Required]
    public required string Auth { get; init; }
}
