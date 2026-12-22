using NodaTime;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Application.Tests.Import;
using SCalenderPlus.Core.Events;

namespace SCalenderPlus.Application.Tests.Subscriptions;

/// <summary>What a sync changes (ical-caldav.md §2), without a database.</summary>
public sealed class IcsSyncPlannerTests
{
    private static readonly IReadOnlySet<string> _none = new HashSet<string>();

    [Fact]
    public void The_same_content_changes_nothing()
    {
        var file = IcsImportFixtures.Read("google-export.ics");

        var plan = Plan(file, Imported(file));

        Assert.Empty(plan.Create);
        Assert.Empty(plan.Update);
        Assert.Empty(plan.Cancel);
        Assert.Empty(plan.Missing);
    }

    [Fact]
    public void New_events_are_created_unless_the_calendar_has_their_uid()
    {
        var plan = Plan(Calendar(Event("a", "A"), Event("b", "B")), [], new HashSet<string> { "b" });

        Assert.Equal("a", Assert.Single(plan.Create).Uid);
    }

    [Theory]
    [InlineData("SUMMARY:Old", "SUMMARY:New")]
    [InlineData("DTSTART;TZID=Europe/Berlin:20261201T180000", "DTSTART;TZID=Europe/Berlin:20261201T183000")]
    [InlineData("STATUS:CONFIRMED", "STATUS:TENTATIVE")]
    [InlineData("CATEGORIES:Sport", "CATEGORIES:Music")]
    [InlineData("RRULE:FREQ=WEEKLY;COUNT=5", "RRULE:FREQ=WEEKLY;COUNT=6")]
    [InlineData("EXDATE;TZID=Europe/Berlin:20261208T180000", "EXDATE;TZID=Europe/Berlin:20261215T180000")]
    public void Changed_values_are_updates(string before, string after)
    {
        string[] lines =
        [
            "SUMMARY:Old", "DTSTART;TZID=Europe/Berlin:20261201T180000", "DTEND;TZID=Europe/Berlin:20261201T190000", "STATUS:CONFIRMED",
            "CATEGORIES:Sport", "RRULE:FREQ=WEEKLY;COUNT=5", "EXDATE;TZID=Europe/Berlin:20261208T180000",
        ];
        Assert.Contains(before, lines);
        string[] changed = [.. lines.Select(l => l == before ? after : l)];

        var plan = Plan(Calendar(Raw("a", changed)), Imported(Calendar(Raw("a", lines))));

        Assert.Equal("a", Assert.Single(plan.Update).Existing.Uid);
    }

    [Fact]
    public void A_changed_occurrence_is_an_update()
    {
        string[] series = Raw("a", "SUMMARY:A", "DTSTART;VALUE=DATE:20261201", "RRULE:FREQ=WEEKLY;COUNT=5");
        var before = Calendar(series, Raw("a", "SUMMARY:Special", "DTSTART;VALUE=DATE:20261208", "RECURRENCE-ID;VALUE=DATE:20261208"));
        var after = Calendar(series, Raw("a", "SUMMARY:Other", "DTSTART;VALUE=DATE:20261208", "RECURRENCE-ID;VALUE=DATE:20261208"));

        Assert.Single(Plan(after, Imported(before)).Update);
        Assert.Empty(Plan(before, Imported(before)).Update);
    }

    [Fact]
    public void Events_changed_or_deleted_here_are_left_alone()
    {
        var imported = Imported(Calendar(Event("edited", "A"), Event("deleted", "B"), Event("gone", "C")));
        imported.Single(e => e.Uid == "edited").LocallyModifiedAt = IcsImportFixtures.Now;
        imported.Single(e => e.Uid == "gone").LocallyModifiedAt = IcsImportFixtures.Now;
        imported.Single(e => e.Uid == "deleted").DeletedAt = IcsImportFixtures.Now;

        var plan = Plan(Calendar(Event("edited", "New"), Event("deleted", "New")), imported);

        Assert.Empty(plan.Create);
        Assert.Empty(plan.Update);
        Assert.Empty(plan.Missing);
    }

    [Fact]
    public void Missing_events_are_reported_unless_they_ended()
    {
        var imported = Imported(Calendar(
            Event("future", "A"),
            Raw("past", "SUMMARY:B", "DTSTART;VALUE=DATE:20260101"),
            Raw("endless", "SUMMARY:C", "DTSTART;VALUE=DATE:20200101", "RRULE:FREQ=YEARLY")));

        var plan = Plan(Calendar(), imported);

        Assert.Equal(["endless", "future"], plan.Missing.Select(e => e.Uid).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Cancelled_events_are_cancelled_once_and_can_come_back()
    {
        var imported = Imported(Calendar(Event("a", "A")));
        var cancelled = Calendar(Raw("a", "SUMMARY:A", "DTSTART;VALUE=DATE:20261201", "STATUS:CANCELLED"));

        Assert.Single(Plan(cancelled, imported).Cancel);
        imported[0].Status = EventStatus.Cancelled;
        Assert.Empty(Plan(cancelled, imported).Cancel);
        Assert.Single(Plan(Calendar(Event("a", "A")), imported).Update);
    }

    [Fact]
    public void Events_that_cannot_be_read_any_more_are_not_missing()
    {
        var plan = Plan(Calendar(Raw("a", "SUMMARY:A")), Imported(Calendar(Event("a", "A"))));

        Assert.Empty(plan.Missing);
        Assert.Empty(plan.Update);
    }

    private static IcsSyncPlan Plan(string file, IReadOnlyCollection<Event> imported, IReadOnlySet<string>? taken = null) =>
        IcsSyncPlanner.Plan(IcsImportFixtures.Plan(file), imported, taken ?? _none, IcsImportFixtures.Now);

    private static List<Event> Imported(string file) => [.. IcsImportFixtures.Plan(file).Items.Where(i => i.Event is not null).Select(i => i.Event!)];

    private static string Calendar(params string[][] events) => IcsImportFixtures.Calendar([.. events.SelectMany(e => e)]);

    private static string[] Event(string uid, string title) => Raw(uid, "SUMMARY:" + title, "DTSTART;VALUE=DATE:20261201");

    private static string[] Raw(string uid, params string[] lines) => ["BEGIN:VEVENT", "UID:" + uid, .. lines, "END:VEVENT"];
}
