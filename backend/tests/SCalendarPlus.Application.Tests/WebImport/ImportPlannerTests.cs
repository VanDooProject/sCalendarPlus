using NodaTime;
using SCalendarPlus.Application.WebImport;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.WebImport;

namespace SCalendarPlus.Application.Tests.WebImport;

/// <summary>Normalizing entries and comparing them with earlier imports.</summary>
public sealed class ImportPlannerTests
{
    private static readonly Instant _now = Instant.FromUtc(2027, 1, 4, 12, 0);
    private static readonly Uri _page = new("https://club.example/events");
    private static readonly WebImportSource _source = new() { Id = Guid.Parse("0197a000-0000-7000-8000-000000000001"), TimeZone = "Europe/Berlin" };

    [Theory]
    [InlineData("2027-02-01T19:30", "2027-02-01T19:30:00", "2027-02-01T21:30:00")]
    [InlineData("2027-02-01 19:30:15", "2027-02-01T19:30:15", "2027-02-01T21:30:15")]
    [InlineData("2027-02-01T18:30:00Z", "2027-02-01T19:30:00", "2027-02-01T21:30:00")]
    [InlineData("2027-02-01T18:30Z", "2027-02-01T19:30:00", "2027-02-01T21:30:00")]
    [InlineData("2027-02-01T19:30:00+01:00", "2027-02-01T19:30:00", "2027-02-01T21:30:00")]
    [InlineData("2027-02-01T19:30+01:00", "2027-02-01T19:30:00", "2027-02-01T21:30:00")]
    [InlineData("2027-02-01T19:30:00+0100", "2027-02-01T19:30:00", "2027-02-01T21:30:00")]
    public void Timed_entries_are_local_times_of_the_zone(string start, string expectedStart, string expectedEnd)
    {
        var entry = Assert.Single(Normalize(new ExtractedEvent("Cup", start)).Items);

        Assert.Equal((false, expectedStart, expectedEnd, "Europe/Berlin"), (entry.Event.AllDay, entry.Event.Start, entry.Event.End, entry.Event.TimeZone));
    }

    [Fact]
    public void All_day_ends_are_inclusive_on_the_page_and_exclusive_here()
    {
        var entry = Assert.Single(Normalize(new ExtractedEvent("Fair", "2027-02-01", "2027-02-03", AllDay: true)).Items);

        Assert.Equal((true, "2027-02-01", "2027-02-04"), (entry.Event.AllDay, entry.Event.Start, entry.Event.End));
    }

    [Fact]
    public void Unusable_past_far_and_repeated_entries_are_skipped()
    {
        var result = Normalize(
            new ExtractedEvent(" ", "2027-02-01"),
            new ExtractedEvent("No date", "soon"),
            new ExtractedEvent("Past", "2027-01-03"),
            new ExtractedEvent("Far", "2029-01-03"),
            new ExtractedEvent("Cup", "2027-02-01"),
            new ExtractedEvent("CUP!", "2027-02-01"));

        Assert.Equal("Cup", Assert.Single(result.Items).Event.Title);
        Assert.Equal(5, result.Skipped);
        Assert.False(result.Truncated);
    }

    [Fact]
    public void Links_of_other_schemes_are_replaced_by_the_page()
    {
        var entry = Assert.Single(Normalize(new ExtractedEvent("Cup", "2027-02-01", Url: "javascript:alert(1)")).Items);

        Assert.Equal(_page.AbsoluteUri, entry.Event.Url);
    }

    [Fact]
    public void An_own_link_identifies_an_entry_and_a_shared_one_does_not()
    {
        var own = Assert.Single(Normalize(new ExtractedEvent("Cup", "2027-02-01", Url: "/cup")).Items);
        var moved = Assert.Single(Normalize(new ExtractedEvent("Cup final", "2027-02-08", Url: "/cup")).Items);
        Assert.Equal(own.Key, moved.Key);

        var shared = Normalize(new ExtractedEvent("Cup", "2027-02-01", Url: "/shop"), new ExtractedEvent("Fair", "2027-02-02", Url: "/shop")).Items;
        Assert.Equal(2, shared.Select(e => e.Key).Distinct().Count());
    }

    [Fact]
    public void New_entries_need_approval_unless_the_source_publishes_sure_ones()
    {
        var entries = Normalize(new ExtractedEvent("Sure", "2027-02-01", Confidence: 0.95), new ExtractedEvent("Guess", "2027-02-02", Confidence: 0.6)).Items;

        Assert.All(Plan(entries), c => Assert.False(c.Publish));
        Assert.Equal([true, false], Plan(entries, autoPublish: true).Select(c => c.Publish));
        Assert.All(Plan(entries, autoPublish: true, unusual: true), c => Assert.False(c.Publish));
    }

    [Fact]
    public void A_likely_duplicate_always_needs_approval()
    {
        var twin = new NearbyEvent(Guid.NewGuid(), "Summer party 2027", new LocalDate(2027, 2, 1));
        var entries = Normalize(new ExtractedEvent("Summer Party 2027!", "2027-02-01T19:00", Confidence: 1)).Items;

        var change = Assert.Single(Plan(entries, autoPublish: true, nearby: [twin, twin with { Id = Guid.NewGuid(), Date = new LocalDate(2027, 2, 2) }]));

        Assert.Equal((twin.Id, false), (change.DuplicateOfEventId, change.Publish));
    }

    [Fact]
    public void Rejected_entries_come_back_only_when_they_change()
    {
        var entry = Assert.Single(Normalize(new ExtractedEvent("Cup", "2027-02-01", Url: "/cup")).Items);
        var changed = Assert.Single(Normalize(new ExtractedEvent("Cup", "2027-02-02", Url: "/cup")).Items);
        var rejected = new Dictionary<string, ImportedEvent> { [entry.Key] = entry.Event };

        Assert.Empty(Plan([entry], rejected: rejected));
        Assert.Single(Plan([changed], rejected: rejected));
    }

    [Fact]
    public void Updates_leave_fields_alone_that_were_edited_here()
    {
        var before = Entry("Cup", "2027-02-01T18:00", "Hall");
        var after = Entry("Cup final", "2027-02-01T19:00", "Arena");
        var known = Known(before, before.Event with { Title = "Our cup" });

        var change = Assert.Single(Plan([after], [known], autoPublish: true));

        Assert.Equal(ImportAction.Update, change.Action);
        Assert.Equal(ImportFields.Times | ImportFields.Location, change.Fields);
        Assert.Equal(("Our cup", "2027-02-01T19:00:00", "Arena"), (change.Proposed.Title, change.Proposed.Start, change.Proposed.Location));
        Assert.False(change.Publish); // page and local edit disagree about the title
    }

    [Fact]
    public void Deleted_events_do_not_come_back()
    {
        var entry = Entry("Cup", "2027-02-01T18:00", "Hall");

        Assert.Empty(Plan([Entry("Cup", "2027-02-01T20:00", "Hall")], [Known(entry, null)]));
    }

    [Fact]
    public void Missing_entries_are_proposed_for_cancellation_after_two_complete_runs()
    {
        var entry = Entry("Cup", "2027-02-01T18:00", "Hall");
        var known = Known(entry, entry.Event);

        Assert.Empty(Plan([], [known], complete: false));
        Assert.Equal(0, known.Item.MissedRuns);
        Assert.Empty(Plan([], [known]));
        var change = Assert.Single(Plan([], [known], autoPublish: true));

        Assert.Equal((ImportAction.Cancel, EventStatus.Cancelled, false), (change.Action, change.Proposed.Status, change.Publish));
        Assert.Empty(Plan([entry], [known]));
        Assert.Equal(0, known.Item.MissedRuns);
    }

    [Fact]
    public void An_entry_with_a_new_link_keeps_its_event()
    {
        var before = Entry("Cup", "2027-02-01T18:00", "Hall");
        var known = Known(before, before.Event);
        var after = Assert.Single(Normalize(new ExtractedEvent("Cup", "2027-02-01T18:00", Location: "Hall", Url: "/cup-2")).Items);

        var change = Assert.Single(Plan([after], [known]));

        Assert.Equal((ImportAction.Update, ImportFields.Url, after.Key), (change.Action, change.Fields, known.Item.Key));
    }

    private static NormalizedEntries Normalize(params ExtractedEvent[] entries) => ImportNormalizer.Normalize(entries, _source, _page, _now, 100);

    private static NormalizedEntry Entry(string title, string start, string location) =>
        Assert.Single(Normalize(new ExtractedEvent(title, start, Location: location, Url: "/cup")).Items);

    private static KnownItem Known(NormalizedEntry entry, ImportedEvent? current) =>
        new(new ImportItem { Key = entry.Key, EventId = Guid.NewGuid(), Applied = entry.Event }, current, entry.Times.StartUtc, false);

    private static IReadOnlyList<PlannedChange> Plan(
        IReadOnlyList<NormalizedEntry> entries,
        IReadOnlyList<KnownItem>? items = null,
        IReadOnlyDictionary<string, ImportedEvent>? rejected = null,
        IReadOnlyList<NearbyEvent>? nearby = null,
        bool complete = true,
        bool unusual = false,
        bool autoPublish = false) =>
        ImportPlanner.Plan(new PlannerInput(entries, items ?? [], rejected ?? new Dictionary<string, ImportedEvent>(), nearby ?? [], complete, unusual, autoPublish, _now));
}
