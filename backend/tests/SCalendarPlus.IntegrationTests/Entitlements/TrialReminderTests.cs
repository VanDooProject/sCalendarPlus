using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Infrastructure;

namespace SCalendarPlus.IntegrationTests.Entitlements;

/// <summary>The trial-end reminder (plans.md "Reverse trial"): one email per account, a week before the end.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class TrialReminderTests(PostgresFixture postgres) : IAsyncDisposable
{
    private ApiTestHost? _host;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ApiTestHost Host => _host ?? throw new InvalidOperationException("Start the host first.");

    public ValueTask DisposeAsync() => _host?.DisposeAsync() ?? ValueTask.CompletedTask;

    [Fact]
    public async Task Sends_exactly_one_email_at_day_83_of_a_90_day_trial()
    {
        await StartAsync();
        var early = await AccountAsync(82);
        var due = await AccountAsync(83);
        var lastDay = await AccountAsync(89);
        var over = await AccountAsync(90);

        await RunAsync();
        await RunAsync();

        Assert.Empty(await Host.EmailsToAsync(early));
        Assert.Empty(await Host.EmailsToAsync(over));
        Assert.Single(await Host.EmailsToAsync(lastDay));
        var email = Assert.Single(await Host.EmailsToAsync(due));
        Assert.Equal("Your Pro trial ends soon", email.Subject);
        Assert.Contains("Nothing is deleted", email.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leaves_out_unconfirmed_deleted_suspended_and_paying_accounts()
    {
        await StartAsync();
        var unconfirmed = await AccountAsync(85, confirmed: false);
        var deleted = await AccountAsync(85);
        await Host.QueryAsync(db => db.Users.Where(u => u.Email == deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, SystemClock.Instance.GetCurrentInstant()), Ct));
        var suspended = await AccountAsync(85);
        await Host.QueryAsync(db => db.Users.Where(u => u.Email == suspended)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SuspendedAt, SystemClock.Instance.GetCurrentInstant()), Ct));
        var given = await AccountAsync(85);
        await GivePlanAsync((await Host.FindUserAsync(given)).Id);
        var paying = await AccountAsync(85);
        await SubscribeAsync((await Host.FindUserAsync(paying)).Id);

        await RunAsync();

        Assert.Empty(await Host.EmailsToAsync(unconfirmed));
        Assert.Empty(await Host.EmailsToAsync(deleted));
        Assert.Empty(await Host.EmailsToAsync(suspended));
        Assert.Empty(await Host.EmailsToAsync(given));
        Assert.Empty(await Host.EmailsToAsync(paying));
    }

    [Theory]
    [InlineData("Billing:Provider", "none")]
    [InlineData("Plans:TrialDays", "0")]
    [InlineData("Email:Enabled", "false")]
    public async Task Does_nothing_without_billing_trial_or_email(string key, string value)
    {
        await StartAsync(key, value);
        var account = await AccountAsync(85);

        await RunAsync();

        Assert.Empty(await Host.EmailsToAsync(account));
        Assert.Null((await Host.FindUserAsync(account)).TrialReminderSentAt); // reminded once a trial applies
    }

    private async Task StartAsync(string? key = null, string? value = null) =>
        _host = await ApiTestHost.StartAsync(postgres, configure: s =>
        {
            s["Billing:Provider"] = "stripe";
            s["Plans:TrialDays"] = "90";
            if (key is not null)
            {
                s[key] = value;
            }
        });

    private async Task<string> AccountAsync(int ageInDays, bool confirmed = true)
    {
        var email = ApiTestHost.UniqueEmail();
        await Host.CreateUserAsync(email, confirmed);
        await Host.QueryAsync(db => db.Users.Where(u => u.Email == email)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, u => u.CreatedAt - Duration.FromDays(ageInDays)), Ct));
        return email;
    }

    private async Task RunAsync()
    {
        await using var scope = Host.Api.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<TrialReminderJobHandler>(scope.ServiceProvider);
        await job.HandleAsync(new JobContext(Guid.NewGuid(), TrialReminderJobHandler.JobType, 1, 1, "{}"), Ct);
    }

    private Task<int> GivePlanAsync(Guid userId) =>
        Host.QueryAsync(db =>
        {
            db.PlanGrants.Add(new PlanGrant
            {
                Id = Guid.CreateVersion7(),
                SubjectType = BillingSubjectType.User,
                SubjectId = userId,
                Plan = Plan.Pro,
                CreatedBy = userId,
                CreatedAt = SystemClock.Instance.GetCurrentInstant(),
            });
            return db.SaveChangesAsync(Ct);
        });

    private Task<int> SubscribeAsync(Guid userId) =>
        Host.QueryAsync(db =>
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                SubjectType = BillingSubjectType.User,
                SubjectId = userId,
                ProviderSubscriptionId = $"sub_{userId:N}",
                Plan = Plan.Pro,
                Seats = 1,
                Status = SubscriptionStatus.Active,
            });
            return db.SaveChangesAsync(Ct);
        });
}
