using System.Numerics;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>A creature drawn as a splat character larger than its pose sees from its front and is seen at its flank (#11354).</summary>
public sealed class DaggerfallActorSightBodyTests
{
    private const long Player = DaggerfallActorIdentity.PlayerEntityId;
    private const long Bear = 2;
    // A bear drawn twice its bake: 0.6 m either side, 2.4 m long either way from its feet.
    private static readonly SplatBodySize BearBody = new(.6F, 2.4F, 2.7F);

    private static DaggerfallActorSight Sight(Func<long, SplatBodySize?>? bodies) =>
        new(new Dictionary<long, DaggerfallActorDefinition>(), TestPayload.Definitions, () => null!, 1.6F, .9F, drawnBody: bodies);

    [Fact]
    public void A_big_creature_watches_from_its_front_and_is_watched_at_its_flank()
    {
        DaggerfallActorSight sight = Sight(actor => actor == Bear ? BearBody : null);
        (Vector3 from, Vector3 to) = sight.Line(Bear, new WorldPoint(0, 0, 0), Player, new WorldPoint(5, 0, 0));
        Assert.Equal((2.4F, 5F), (from.X, to.X));
        (from, to) = sight.Line(Player, new WorldPoint(5, 0, 0), Bear, new WorldPoint(0, 0, 0));
        Assert.Equal((5F, .6F), (from.X, to.X), new FloatTolerance());
        Assert.Equal(from.Y, to.Y);
    }

    [Fact]
    public void A_giant_standing_arms_out_spans_its_arms_ahead()
    {
        Assert.Equal(1.5F, new SplatBodySize(1.5F, .7F, 3.1F).Span);
        Assert.Equal(2.4F, BearBody.Span);
    }

    [Fact]
    public void Bodies_closer_than_their_reach_keep_a_hand_apart_and_a_sprite_keeps_its_pose()
    {
        DaggerfallActorSight sight = Sight(actor => actor == Bear ? BearBody : null);
        (Vector3 from, Vector3 to) = sight.Line(Bear, new WorldPoint(0, 0, 0), Player, new WorldPoint(1, 0, 0));
        Assert.Equal(.1F, to.X - from.X, 4);
        (from, to) = Sight(null).Line(Bear, new WorldPoint(0, 0, 0), Player, new WorldPoint(5, 0, 0));
        Assert.Equal((0F, 5F), (from.X, to.X));
        // An actor's own line (its eye) never moves.
        (from, _) = sight.Line(Bear, new WorldPoint(0, 0, 0), Bear, new WorldPoint(0, 0, 0));
        Assert.Equal(0F, from.X);
    }

    private sealed class FloatTolerance : IEqualityComparer<(float, float)>
    {
        public bool Equals((float, float) a, (float, float) b) => MathF.Abs(a.Item1 - b.Item1) < 1e-4F && MathF.Abs(a.Item2 - b.Item2) < 1e-4F;
        public int GetHashCode((float, float) value) => 0;
    }
}
