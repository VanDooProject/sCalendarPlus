using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Administration;

namespace SCalenderPlus.Application.Administration;

/// <summary>The features an admin can switch off while the instance runs, e.g. to stop a wave of abuse. All are on by default.</summary>
public static class Features
{
    /// <summary>New accounts (<c>POST /auth/register</c>).</summary>
    public const string SignUp = "sign_up";

    /// <summary>New anonymous share links; existing ones keep working.</summary>
    public const string ShareLinks = "share_links";

    /// <summary>Uploads of <c>.ics</c> files.</summary>
    public const string IcsImport = "ics_import";

    public static IReadOnlyList<string> All { get; } = [SignUp, ShareLinks, IcsImport];
}

/// <param name="Locked">Set by the deployment (<c>Features__{key}</c>), which wins over the switch.</param>
public sealed record FeatureState(string Key, bool Enabled, bool Locked, Instant? UpdatedAt);

/// <summary>
/// Reads and sets feature flags (overview.md §5): the environment variable <c>Features__{key}</c> wins, then the
/// row in <c>feature_flags</c>, then on. Read from the database on every use, so a switch applies at once on every
/// replica; the features are rare enough for that.
/// </summary>
public sealed class FeatureFlagService(IAppDbContext db, IConfiguration configuration, IAuditLog audit, IClock clock)
{
    public const string SectionName = "Features";
    private const string AuditResource = "feature_flag";

    /// <exception cref="AppException"><c>feature_disabled</c>.</exception>
    public async Task RequireAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!await IsEnabledAsync(key, cancellationToken).ConfigureAwait(false))
        {
            throw new AppException(ErrorCodes.FeatureDisabled, "This feature is switched off at the moment.");
        }
    }

    public async Task<bool> IsEnabledAsync(string key, CancellationToken cancellationToken = default) =>
        Configured(key) ?? await db.FeatureFlags.AsNoTracking().Where(f => f.Key == key).Select(f => (bool?)f.Enabled)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? true;

    public async Task<IReadOnlyList<FeatureState>> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.FeatureFlags.AsNoTracking().ToDictionaryAsync(f => f.Key, cancellationToken).ConfigureAwait(false);
        return [.. Features.All.Select(key =>
        {
            var row = rows.GetValueOrDefault(key);
            var configured = Configured(key);
            return new FeatureState(key, configured ?? row?.Enabled ?? true, configured is not null, row?.UpdatedAt);
        })];
    }

    public async Task<FeatureState> SetAsync(Guid adminId, string key, bool enabled, CancellationToken cancellationToken = default)
    {
        if (!Features.All.Contains(key, StringComparer.Ordinal))
        {
            throw new AppException(ErrorCodes.NotFound, "Unknown feature.");
        }

        if (Configured(key) is not null)
        {
            throw new AppException(ErrorCodes.Conflict, $"The deployment sets this feature ({SectionName}__{key}).");
        }

        return await db.InTransactionAsync(async ct =>
        {
            var row = await db.FeatureFlags.SingleOrDefaultAsync(f => f.Key == key, ct).ConfigureAwait(false);
            var before = row?.Enabled ?? true;
            if (row is null)
            {
                row = new FeatureFlag { Key = key };
                db.FeatureFlags.Add(row);
            }

            row.Enabled = enabled;
            row.UpdatedBy = adminId;
            row.UpdatedAt = clock.Now();
            audit.Record("feature_flag.changed", AuditResource, key, new { Enabled = before }, new { Enabled = enabled });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new FeatureState(key, enabled, false, row.UpdatedAt);
        }, cancellationToken).ConfigureAwait(false);
    }

    private bool? Configured(string key) =>
        bool.TryParse(configuration[$"{SectionName}:{key}"], out var value) ? value : null;
}
