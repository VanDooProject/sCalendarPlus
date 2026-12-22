using NodaTime;
using SCalenderPlus.Application.CalDav;

namespace SCalenderPlus.Application.Tests.CalDav;

/// <summary>Merging a local change into the remote text (ical-caldav.md §4.3): what we do not store stays as it was.</summary>
public sealed class IcsMergeTests
{
    private static readonly Instant _now = Instant.FromUtc(2026, 12, 1, 8, 0);

    private const string Remote = """
        BEGIN:VCALENDAR
        VERSION:2.0
        PRODID:-//Zoho//EN
        X-WR-CALNAME:Work
        BEGIN:VEVENT
        UID:a@zoho
        SUMMARY;LANGUAGE=en:Meeting
        DTSTART:20261103T100000Z
        DTEND:20261103T110000Z
        RRULE:FREQ=WEEKLY;COUNT=3
        SEQUENCE:4
        ORGANIZER;CN="Doe: Jane":mailto:jane@example.com
        ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED;X-LONG=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
         bbbb:mailto:bob@example.com
        X-ALT-DESC;FMTTYPE=text/html:<b>Old</b>
        X-ZOHO-ID:42
        BEGIN:VALARM
        ACTION:DISPLAY
        TRIGGER:-PT5M
        END:VALARM
        END:VEVENT
        BEGIN:VEVENT
        UID:a@zoho
        RECURRENCE-ID:20261110T100000Z
        SUMMARY:Meeting later
        DTSTART:20261110T120000Z
        DTEND:20261110T130000Z
        X-ZOHO-ID:43
        END:VEVENT
        END:VCALENDAR
        """;

    private static string Ours(string title, string start = "20261103T100000Z", string? extra = null, bool exception = true) => $"""
        BEGIN:VCALENDAR
        BEGIN:VEVENT
        UID:a@zoho
        SUMMARY:{title}
        DTSTART:{start}
        DTEND:20261103T110000Z
        RRULE:FREQ=WEEKLY;COUNT=3
        {extra ?? "STATUS:CONFIRMED"}
        END:VEVENT
        {(exception ? "BEGIN:VEVENT\nUID:a@zoho\nRECURRENCE-ID:20261110T100000Z\nSUMMARY:Meeting later\nDTSTART:20261110T120000Z\nDTEND:20261110T130000Z\nEND:VEVENT" : "X-NONE:1")}
        END:VCALENDAR
        """;

    [Fact]
    public void Only_the_changed_property_is_replaced()
    {
        var merged = Unfold(IcsMerge.Apply(Remote, Ours("Meeting"), Ours("Renamed"), _now)!);

        Assert.Contains("SUMMARY:Renamed\n", merged, StringComparison.Ordinal);
        Assert.DoesNotContain("LANGUAGE=en", merged, StringComparison.Ordinal);
        foreach (var kept in new[]
        {
            "ORGANIZER;CN=\"Doe: Jane\":mailto:jane@example.com\n", "ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED;X-LONG=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaabbbb:mailto:bob@example.com\n",
            "X-ALT-DESC;FMTTYPE=text/html:<b>Old</b>\n", "X-ZOHO-ID:42\n", "X-ZOHO-ID:43\n", "TRIGGER:-PT5M\n", "X-WR-CALNAME:Work\n", "SUMMARY:Meeting later\n", "SEQUENCE:5\n",
        })
        {
            Assert.Contains(kept, merged, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_new_description_drops_the_outdated_html_copy()
    {
        var merged = Unfold(IcsMerge.Apply(Remote, Ours("Meeting"), Ours("Meeting", extra: "DESCRIPTION:New"), _now)!);
        Assert.Contains("DESCRIPTION:New\n", merged, StringComparison.Ordinal);
        Assert.DoesNotContain("X-ALT-DESC", merged, StringComparison.Ordinal);
    }

    [Fact]
    public void Changed_times_keep_the_foreign_properties_of_occurrences_that_remain()
    {
        var merged = Unfold(IcsMerge.Apply(Remote, Ours("Meeting"), Ours("Meeting", start: "20261103T090000Z"), _now)!);
        Assert.Contains("DTSTART:20261103T090000Z\n", merged, StringComparison.Ordinal);
        Assert.DoesNotContain("DTSTART:20261103T100000Z\n", merged, StringComparison.Ordinal);
        Assert.Contains("X-ZOHO-ID:43\n", merged, StringComparison.Ordinal);
    }

    [Fact]
    public void A_removed_occurrence_change_disappears()
    {
        var merged = Unfold(IcsMerge.Apply(Remote, Ours("Meeting"), Ours("Meeting", exception: false), _now)!);
        Assert.DoesNotContain("RECURRENCE-ID", merged, StringComparison.Ordinal);
        Assert.Contains("X-ZOHO-ID:42\n", merged, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Sign in</html>")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nEND:VCALENDAR")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VTODO\nUID:x\nEND:VTODO\nEND:VCALENDAR")]
    public void Anything_else_is_refused(string remote) => Assert.Null(IcsMerge.Apply(remote, Ours("A"), Ours("B"), _now));

    [Fact]
    public void The_fingerprint_ignores_order_and_unmanaged_properties()
    {
        Assert.Equal(IcsMerge.Fingerprint(Ours("A")), IcsMerge.Fingerprint(Ours("A").Replace("UID:a@zoho\nSUMMARY:A\n", "SUMMARY:A\nX-FOO:1\nUID:a@zoho\n", StringComparison.Ordinal)));
        Assert.NotEqual(IcsMerge.Fingerprint(Ours("A")), IcsMerge.Fingerprint(Ours("B")));
        Assert.NotEqual(IcsMerge.Fingerprint(Ours("A")), IcsMerge.Fingerprint(Ours("A", exception: false)));
    }

    private static string Unfold(string text) => text.Replace("\r\n ", string.Empty, StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal);
}
