using SCalenderPlus.Core.Organizations;

namespace SCalenderPlus.Core.Tests;

public class OrganizationPolicyTests
{
    private const OrganizationRole Member = OrganizationRole.Member;
    private const OrganizationRole Admin = OrganizationRole.Admin;
    private const OrganizationRole Owner = OrganizationRole.Owner;

    [Theory]
    [InlineData(Owner, false, null, Owner, true)]
    [InlineData(Owner, false, Owner, null, true)]
    [InlineData(Admin, false, null, Member, true)]
    [InlineData(Admin, false, Member, null, true)]
    [InlineData(Admin, false, null, Admin, false)]
    [InlineData(Admin, false, Member, Admin, false)]
    [InlineData(Admin, false, Admin, Member, false)]
    [InlineData(Admin, false, Owner, null, false)]
    [InlineData(Admin, true, Admin, Member, true)]
    [InlineData(Admin, true, Admin, Owner, false)]
    [InlineData(Member, true, Member, null, true)]
    [InlineData(Member, true, Member, Admin, false)]
    [InlineData(Member, false, null, Member, false)]
    [InlineData(Member, false, Member, null, false)]
    public void Memberships_are_changed_by_those_above_or_lowered_by_oneself(OrganizationRole actor, bool isSelf, OrganizationRole? current, OrganizationRole? next, bool allowed) =>
        Assert.Equal(allowed, OrganizationPolicy.CanSetRole(actor, isSelf, current, next));

    [Fact]
    public void Roles_have_stable_names()
    {
        foreach (var role in OrganizationRoles.All)
        {
            Assert.True(OrganizationRoles.TryParse(OrganizationRoles.Format(role), out var parsed));
            Assert.Equal(role, parsed);
        }

        Assert.False(OrganizationRoles.TryParse("Owner", out _));
    }
}
