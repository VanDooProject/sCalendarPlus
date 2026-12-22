using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Core.Tests;

/// <summary>Who counts as an editor or a reader, and the seats that follow (docs/product/plans.md "Seat definition").</summary>
public sealed class AudienceTests
{
    private static readonly Guid _club = Guid.CreateVersion7();
    private static readonly Guid _guests = Guid.CreateVersion7();
    private static readonly Guid _calendar = Guid.CreateVersion7();
    private static readonly Guid _owner = Guid.CreateVersion7();
    private static readonly Guid _member = Guid.CreateVersion7();
    private static readonly Guid _viewer = Guid.CreateVersion7();
    private static readonly Guid _guest = Guid.CreateVersion7();

    [Theory]
    [InlineData(0, 0, 3)] // at least three
    [InlineData(3, 30, 3)]
    [InlineData(3, 31, 4)]
    [InlineData(3, 40, 4)]
    [InlineData(3, 41, 5)]
    [InlineData(8, 200, 20)] // 80 readers free, 120 beyond
    [InlineData(8, 80, 8)]
    [InlineData(20, 192, 20)]
    public void Seats_are_editors_plus_a_tenth_of_the_readers_beyond_the_free_ones(int editors, int readers, int seats) =>
        Assert.Equal(seats, new Audience(editors, readers).Seats);

    [Fact]
    public void Roles_count_by_what_they_may_do_in_the_calendars()
    {
        Assert.Equal(new Audience(2, 1), Rules().Count());
        Assert.Equal(new Audience(1, 2), Rules(defaults: new(CalendarLevel.Manage, CalendarLevel.Read, CalendarLevel.FreeBusy)).Count());
        Assert.Equal(new Audience(1, 0), Rules(defaults: new(CalendarLevel.Manage, CalendarLevel.None, CalendarLevel.None)).Count());
    }

    [Fact]
    public void A_group_without_a_calendar_counts_nobody() =>
        Assert.Equal(new Audience(0, 0), (Rules() with { Calendars = [] }).Count());

    [Fact]
    public void Grants_count_for_users_and_for_other_groups_from_their_role_on()
    {
        Assert.Equal(new Audience(3, 0), Rules(grants: new CalendarGrant(Principal.User(_viewer), CalendarLevel.Contribute)).Count());
        Assert.Equal(new Audience(3, 1), Rules(grants: new CalendarGrant(Principal.Group(_guests), CalendarLevel.Edit)).Count());
        Assert.Equal(new Audience(2, 1), Rules(grants: new CalendarGrant(Principal.Group(_guests, GroupRole.Admin), CalendarLevel.Edit)).Count());
    }

    [Fact]
    public void A_viewer_with_edit_on_one_event_counts_as_an_editor()
    {
        Assert.Equal(new Audience(3, 0), Rules().WithEvent(Event(new EventOverride(Principal.User(_viewer), EventLevel.Edit))).Count());
        Assert.Equal(new Audience(3, 1), Rules().WithEvent(Event(new EventOverride(Principal.User(_guest), EventLevel.Edit))).Count());
        Assert.Equal(new Audience(2, 2), Rules().WithEvent(Event(new EventOverride(Principal.Group(_guests), EventLevel.Read))).Count());
    }

    [Fact]
    public void Overrides_that_only_restrict_change_nothing() =>
        Assert.Equal(new Audience(2, 1), Rules().WithEvent(Event(
            new EventOverride(Principal.Everyone, EventLevel.None),
            new EventOverride(Principal.User(_member), EventLevel.Read))).Count());

    [Fact]
    public void People_in_several_calendars_and_groups_count_once()
    {
        var second = new CalendarAcl(Guid.CreateVersion7(), Principal.User(_owner), [new(Principal.User(_member), CalendarLevel.Read), new(Principal.User(_viewer), CalendarLevel.Edit)]);
        Assert.Equal(new Audience(3, 0), Rules().WithCalendar(second).Count());
    }

    [Fact]
    public void Changes_are_tried_on_a_copy()
    {
        var rules = Rules();

        Assert.Equal(new Audience(3, 1), rules.WithMember(_club, _guest, GroupRole.Member).Count());
        Assert.Equal(new Audience(3, 0), rules.WithMember(_club, _viewer, GroupRole.Admin).Count());
        Assert.Equal(new Audience(2, 1), rules.WithMember(Guid.CreateVersion7(), _guest, GroupRole.Owner).Count());
        Assert.Equal(new Audience(1, 0), rules.WithCalendar(new(_calendar, Principal.User(_owner))).Count()); // replaced, not added
        Assert.Equal(new Audience(2, 1), rules.Count());
    }

    [Fact]
    public void Events_of_other_calendars_are_ignored() =>
        Assert.Equal(new Audience(2, 1), Rules().WithEvent(new(Guid.CreateVersion7(), Guid.CreateVersion7(), null, [new(Principal.User(_guest), EventLevel.Edit)])).Count());

    private static AudienceRules Rules(GroupRoleDefaults? defaults = null, params CalendarGrant[] grants) =>
        new(
            [new(_calendar, Principal.Group(_club), grants, defaults)],
            [],
            new Dictionary<Guid, IReadOnlyDictionary<Guid, GroupRole>>
            {
                [_club] = new Dictionary<Guid, GroupRole> { [_owner] = GroupRole.Owner, [_member] = GroupRole.Member, [_viewer] = GroupRole.Viewer },
                [_guests] = new Dictionary<Guid, GroupRole> { [_guest] = GroupRole.Member },
            });

    private static EventAcl Event(params EventOverride[] overrides) => new(Guid.CreateVersion7(), _calendar, null, overrides);
}
