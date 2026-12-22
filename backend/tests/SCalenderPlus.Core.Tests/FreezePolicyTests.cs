using NodaTime;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Core.Tests;

public class FreezePolicyTests
{
    private static readonly Guid[] _ids = [.. Enumerable.Range(1, 5).Select(i => new Guid(i, 0, 0, new byte[8]))];

    [Fact]
    public void The_newest_are_frozen()
    {
        Assert.Equal(Ids(0, 1, 2), FreezePolicy.Active(Candidates(limit: 3)));
    }

    [Fact]
    public void Without_a_limit_everything_is_active()
    {
        Assert.Equal(_ids.ToHashSet(), FreezePolicy.Active(Candidates(limit: null, frozen: [1, 2])));
    }

    [Fact]
    public void A_limit_of_zero_freezes_everything()
    {
        Assert.Empty(FreezePolicy.Active(Candidates(limit: 0)));
    }

    [Fact]
    public void An_earlier_choice_survives_the_next_run()
    {
        var chosen = FreezePolicy.Active(Candidates(limit: 2), [_ids[3], _ids[4]]);
        Assert.Equal(Ids(3, 4), chosen);
        Assert.Equal(Ids(3, 4), FreezePolicy.Active(Candidates(limit: 2, frozen: [0, 1, 2])));
    }

    [Fact]
    public void Room_goes_to_the_oldest_frozen_one()
    {
        Assert.Equal(Ids(1, 3, 4), FreezePolicy.Active(Candidates(limit: 3, frozen: [1, 2, 0]).Skip(1)));
    }

    [Fact]
    public void A_choice_below_the_limit_is_filled_up()
    {
        Assert.Equal(Ids(0, 1, 4), FreezePolicy.Active(Candidates(limit: 3), [_ids[4]]));
    }

    [Fact]
    public void Each_candidate_is_measured_by_its_own_limit()
    {
        var candidates = Candidates(limit: 4).Select((c, i) => i == 2 ? c with { Limit = 2 } : c);
        Assert.Equal(Ids(0, 1, 3, 4), FreezePolicy.Active(candidates));
    }

    private static HashSet<Guid> Ids(params int[] indexes) => [.. indexes.Select(i => _ids[i])];

    private static IEnumerable<FreezeCandidate> Candidates(int? limit, params int[] frozen) =>
        _ids.Select((id, i) => new FreezeCandidate(id, Instant.FromUnixTimeSeconds(i), frozen.Contains(i), limit));
}
