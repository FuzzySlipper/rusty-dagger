using System.Numerics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>A creature whose template authors a body larger than its pose sees from its front and is seen at its flank (#11354).</summary>
public sealed class DaggerfallActorSightBodyTests
{
    private const long Player = DaggerfallActorIdentity.PlayerEntityId;
    private const long Bear = 2;
    // A bear's body: 0.6 m either side, 2.4 m long either way from its feet.
    private static readonly DaggerfallActorBody BearBody = new(.6F, 2.4F, 2.7F);

    private static DaggerfallActorSight Sight(Func<long, DaggerfallActorBody?>? bodies) =>
        new(new Dictionary<long, DaggerfallActorDefinition>(), TestPayload.Definitions, () => null!, 1.6F, .9F, bodies: bodies);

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

    [Theory]
    [InlineData("harpy")]
    [InlineData("imp")]
    [InlineData("giant-bat")]
    public void A_winged_flyer_watches_from_the_front_of_its_length_not_its_wingtips(string template)
    {
        // Wings spread across it come no nearer whom it faces, so it closes to strike within the reach of their blows (#11375).
        DaggerfallActorBody body = Assert.NotNull(TestPayload.Definitions.ActorCatalog.Templates[template].Capabilities.Body);
        Assert.True(body.HalfWidth > body.HalfDepth);
        DaggerfallActorSight sight = Sight(actor => actor == Bear ? body : null);
        (Vector3 from, _) = sight.Line(Bear, new WorldPoint(0, 0, 0), Player, new WorldPoint(5, 0, 0));
        Assert.Equal(body.HalfDepth, from.X, 4);
        Assert.Equal(2.4F, BearBody.Front);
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

    [Fact]
    public void A_creature_fights_at_its_templates_body_however_it_is_drawn()
    {
        // The fixture's session draws no splat characters, so whatever spacing it keeps comes from content, not art.
        using ConditionSessionFixture fixture = new();
        DaggerfallSession session = fixture.Session;
        long bear = session.SpawnActor("grizzly-bear", new ActorPose(new WorldPoint(10, 0, 10), 0f));
        DaggerfallActorBody body = Assert.NotNull(TestPayload.Definitions.ActorCatalog.Templates["grizzly-bear"].Capabilities.Body);
        Assert.Equal(body.Front, Assert.NotNull(session.StrikeAim.StrikePose(bear)).Front);
        long rogue = session.SpawnActor("encounter-warrior", new ActorPose(new WorldPoint(14, 0, 10), 0f), level: 4);
        Assert.Equal(TestPayload.Definitions.ActorCatalog.Templates["warrior"].Capabilities.Body!.Value.Front,
            Assert.NotNull(session.StrikeAim.StrikePose(rogue)).Front);
    }

    private sealed class FloatTolerance : IEqualityComparer<(float, float)>
    {
        public bool Equals((float, float) a, (float, float) b) => MathF.Abs(a.Item1 - b.Item1) < 1e-4F && MathF.Abs(a.Item2 - b.Item2) < 1e-4F;
        public int GetHashCode((float, float) value) => 0;
    }
}
