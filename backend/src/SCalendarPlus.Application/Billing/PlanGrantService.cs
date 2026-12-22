using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Billing;

/// <param name="Enabled">False on an instance without billing: nothing is limited there, and nothing can be given.</param>
/// <param name="Subscribed">A paid subscription is active; no plan can be given meanwhile.</param>
/// <param name="BrandingSubscribed">The same for own branding.</param>
public sealed record PlanGrantOverview(bool Enabled, bool Subscribed, bool BrandingSubscribed, IReadOnlyList<PlanGrant> Grants);

internal static class PlanGrantQueries
{
    /// <summary>
    /// The grants of the subject that give their plan at <paramref name="now"/> (<see cref="PlanGrant.IsActive"/>), or
    /// with <paramref name="addOn"/> those that give this add-on.
    /// </summary>
    public static IQueryable<PlanGrant> ActiveOf(this IQueryable<PlanGrant> grants, Guid subjectId, Instant now, AddOn? addOn = null) =>
        grants.Where(g => g.SubjectId == subjectId && g.AddOn == addOn && g.RevokedAt == null && (g.EndsAt == null || g.EndsAt > now));

    /// <summary>Whether the subject pays for a plan or was given one: what add-ons need.</summary>
    public static async Task<bool> HasPaidPlanAsync(this IAppDbContext db, Guid subjectId, Instant now, CancellationToken cancellationToken) =>
        await db.Subscriptions.EntitledOf(subjectId).AnyAsync(cancellationToken).ConfigureAwait(false)
        || await db.PlanGrants.ActiveOf(subjectId, now).AnyAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Removes all grants of a deleted user or organization with the next save; the audit trail keeps that they existed.</summary>
    public static async Task RemoveGrantsOfAsync(this IAppDbContext db, Guid subjectId, CancellationToken cancellationToken) =>
        db.PlanGrants.RemoveRange(await db.PlanGrants.Where(g => g.SubjectId == subjectId).ToListAsync(cancellationToken).ConfigureAwait(false));
}

/// <summary>
/// Paid plans given by hand, for customers who pay outside the payment provider: Pro for a user, Team for an
/// organization, and add-ons for both (docs/product/plans.md "Plans given by an admin"). Callers check that the actor is an instance admin.
/// When a grant ends, the same downgrade follows as after a subscription.
/// </summary>
public sealed class PlanGrantService(
    IAppDbContext db,
    IUserDirectory users,
    PlanEnforcementService enforcement,
    IAuditLog audit,
    IOptions<BillingOptions> billing,
    IClock clock)
{
    public const string AuditResourceType = "plan_grant";
    public const string AuditCreated = "plan_grant.created";
    public const string AuditRevoked = "plan_grant.revoked";

    /// <summary>Whether a plan can be given to the subject now, and all its grants, the newest first.</summary>
    /// <exception cref="AppException"><c>not_found</c>.</exception>
    public async Task<PlanGrantOverview> GetAsync(BillingSubjectType type, Guid subjectId, CancellationToken cancellationToken = default)
    {
        await EnsureExistsAsync(type, subjectId, cancellationToken).ConfigureAwait(false);
        return new(
            billing.Value.Provider != BillingProvider.None,
            await db.Subscriptions.EntitledOf(subjectId).AnyAsync(cancellationToken).ConfigureAwait(false),
            await db.Subscriptions.EntitledOf(subjectId, AddOn.Branding).AnyAsync(cancellationToken).ConfigureAwait(false),
            await ListAsync(type, subjectId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>All grants of a user or organization, the newest first.</summary>
    public async Task<IReadOnlyList<PlanGrant>> ListAsync(BillingSubjectType type, Guid subjectId, CancellationToken cancellationToken = default) =>
        await db.PlanGrants.AsNoTracking().Where(g => g.SubjectType == type && g.SubjectId == subjectId)
            .OrderByDescending(g => g.CreatedAt).ThenByDescending(g => g.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Gives the subject its paid plan, or an add-on, from now on, in place of an active grant of the same.</summary>
    /// <param name="endsAt">When it ends; null: until revoked.</param>
    /// <param name="addOn">Give this add-on instead of the plan; it works while the subject has a paid plan.</param>
    /// <param name="size">A custom size of <see cref="AddOn.Branding"/>, for resellers; null members: as the plan's.</param>
    /// <exception cref="AppException">
    /// <c>conflict</c> on an instance without billing (nothing is limited there), <c>not_found</c>, <c>validation_failed</c>,
    /// <c>subscription_exists</c>: the subject would go on paying for what it is given.
    /// </exception>
    public Task<PlanGrant> GrantAsync(Guid actorId, BillingSubjectType type, Guid subjectId, Instant? endsAt, string? note, AddOn? addOn = null, BrandingLimits? size = null, CancellationToken cancellationToken = default)
    {
        if (billing.Value.Provider == BillingProvider.None)
        {
            throw new AppException(ErrorCodes.Conflict, "Billing is not enabled on this instance: nothing is limited.");
        }

        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > PlanGrant.MaxNoteLength)
        {
            throw Validation.Failed("note", $"At most {PlanGrant.MaxNoteLength} characters.");
        }

        if (size?.Brands is { } brands && (addOn != AddOn.Branding || brands < 1))
        {
            throw Validation.Failed("maxBrands", "Only for own branding, at least 1.");
        }

        if (size?.PagesPerBrand is { } pages && (addOn != AddOn.Branding || pages < 1))
        {
            throw Validation.Failed("maxPagesPerBrand", "Only for own branding, at least 1.");
        }

        if (endsAt <= clock.GetCurrentInstant())
        {
            throw Validation.Failed("endsAt", "Must be in the future.");
        }

        return db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(subjectId, ct).ConfigureAwait(false); // the same lock as syncing a subscription
            await EnsureExistsAsync(type, subjectId, ct).ConfigureAwait(false);
            if (await db.Subscriptions.EntitledOf(subjectId, addOn).AnyAsync(ct).ConfigureAwait(false))
            {
                throw new AppException(ErrorCodes.SubscriptionExists, "There is a paid subscription. End it at the payment provider first.");
            }

            var now = clock.Now();
            foreach (var current in await db.PlanGrants.ActiveOf(subjectId, now, addOn).ToListAsync(ct).ConfigureAwait(false))
            {
                Revoke(current, now);
            }

            var grant = new PlanGrant
            {
                Id = Guid.CreateVersion7(),
                SubjectType = type,
                SubjectId = subjectId,
                Plan = addOn is null ? BillingAccount.PlanOf(type) : Plan.Free,
                AddOn = addOn,
                MaxBrands = size?.Brands,
                MaxPagesPerBrand = size?.PagesPerBrand,
                EndsAt = endsAt,
                Note = note,
                CreatedBy = actorId,
                CreatedAt = now,
            };
            db.PlanGrants.Add(grant);
            audit.Record(AuditCreated, AuditResourceType, grant.Id.ToString(), null, State(grant), subjectId);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await enforcement.EnforceAsync(subjectId, ct).ConfigureAwait(false);
            return grant;
        }, cancellationToken);
    }

    /// <summary>Takes a grant back now. One that has ended stays as it is.</summary>
    /// <returns>Whether it was active until now.</returns>
    /// <exception cref="AppException"><c>not_found</c>.</exception>
    public Task<bool> RevokeAsync(Guid grantId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            var subjectId = await db.PlanGrants.Where(g => g.Id == grantId).Select(g => (Guid?)g.SubjectId).SingleOrDefaultAsync(ct).ConfigureAwait(false)
                ?? throw new AppException(ErrorCodes.NotFound, "There is no such grant.");
            await db.LockAsync(subjectId, ct).ConfigureAwait(false);
            var grant = await db.PlanGrants.SingleAsync(g => g.Id == grantId, ct).ConfigureAwait(false);
            var now = clock.Now();
            if (!grant.IsActive(now))
            {
                return false;
            }

            Revoke(grant, now);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await enforcement.EnforceAsync(subjectId, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private void Revoke(PlanGrant grant, Instant now)
    {
        grant.RevokedAt = now;
        audit.Record(AuditRevoked, AuditResourceType, grant.Id.ToString(), State(grant), null, grant.SubjectId);
    }

    private async Task EnsureExistsAsync(BillingSubjectType type, Guid subjectId, CancellationToken cancellationToken)
    {
        var exists = type == BillingSubjectType.User
            ? (await users.GetAsync([subjectId], cancellationToken).ConfigureAwait(false)).ContainsKey(subjectId)
            : await db.Organizations.AnyAsync(o => o.Id == subjectId, cancellationToken).ConfigureAwait(false);
        if (!exists)
        {
            throw new AppException(ErrorCodes.NotFound, type == BillingSubjectType.User ? "There is no such user." : "There is no such organization.");
        }
    }

    // Without the note: it is free text about a customer, and stays where admins can read it.
    private static object State(PlanGrant g) => new { Plan = EntitlementErrors.PlanName(g.Plan), AddOn = g.AddOn?.ToString().ToLowerInvariant(), EndsAt = g.EndsAt?.ToDateTimeOffset() };
}
