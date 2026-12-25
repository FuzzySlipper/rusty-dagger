using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using RustyWorlds.Between;
using RustyWorlds.Walking;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>
/// A walker on ground no navigation covers, as in the wilds past a location's navigation: the real Engine has no grid
/// to start it from, so it walks straight for its target under the character controller, over the floor and under
/// gravity, rather than standing still.
/// </summary>
public sealed class OffGridWalkingTests
{
    private Barriers? _barriers;

    private static readonly CharacterObstacle Floor = new(1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One),
        new(-20, -1, -20), new(20, 0, 20), true, Vector3.Zero, Vector3.Zero);

    [Fact]
    public void A_walker_off_every_grid_walks_toward_its_target_on_the_floor()
    {
        Run((navigation, actor) =>
        {
            for (int step = 0; step < 30; step++)
                Assert.Equal(NavigationPathOutcome.Reached, navigation.Evaluate(actor, new ActorNavigationRequest(new WorldPoint(0, 0, -10), .1f, 64)).Outcome);
            Vector3 feet = actor.Position.ToVector();
            Assert.True(feet.Z < -.5f, $"The walker stayed at {feet}.");
            Assert.InRange(feet.Y, -.05f, .05f);
            Assert.InRange(MathF.Abs(feet.X), 0f, .01f);
        }, new WorldPoint(0, 0, 0));
    }

    [Fact]
    public void A_walker_standing_above_the_floor_comes_down_onto_it_as_it_walks()
    {
        Run((navigation, actor) =>
        {
            for (int step = 0; step < 90; step++)
                navigation.Evaluate(actor, new ActorNavigationRequest(new WorldPoint(0, 0, -10), .1f, 64));
            Assert.InRange(actor.Position.Y, -.05f, .05f);
            Assert.True(actor.Position.Z < -.5f);
        }, new WorldPoint(0, .7f, 0));
    }

    /// <summary>
    /// It turns on the spot until its way lies before it, at two degrees a step, and then sets off as fast as it faces that
    /// way: half a degree past the side its first step is a tenth of a millimetre. That is a step, and it turns on.
    /// </summary>
    [Fact]
    public void A_flyer_that_has_only_just_turned_toward_its_way_sets_off_however_short_its_first_step()
    {
        Run((navigation, actor) =>
        {
            actor.Stats.AddTrack(TrackId.Parse("health"), new Track(new Stat(100), 100));
            (float sin, float cos) = MathF.SinCos(109.5f * MathF.PI / 180f);
            Vector3 way = new(4f * sin, 0f, -4f * cos), from = actor.Position.ToVector();
            WanderMemoryComponent memory = new();
            memory.Stage([WorldPoint.From(from + way)]);
            ActorWanderCoordinator wander = new(new ActorSteps(new Wayfinder(new WalkGround(_barriers!), new WalkRules()),
                new ActorCrowd(() => [actor], _ => new BodySize(.3f, 1.8f)), navigation.Motor, () => []));
            WanderPolicy policy = new(.8f, 2.5f, 4f, 64, 6, ActorNavigationMode.Flying, TurnRadiansPerSecond: 120f * MathF.PI / 180f, EaseSeconds: .25f);
            for (ulong step = 1; step <= 120; step++) wander.Update(actor, memory, policy, step, 1f / 60f);
            Assert.True(Vector3.Distance(actor.Position.ToVector(), from) > .5f, $"The flyer stayed at {actor.Position}, {memory.State}, facing {actor.HeadingYawRadians}.");
        }, new WorldPoint(0, .5f, 0));
    }

    private void Run(Action<ActorNavigationCoordinator, ActorState> test, WorldPoint start)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, new SpatialTuning(.5d, 8, 8, 1, new CharacterControllerTuning()));
            _barriers = new Barriers(engine.Spatial, system.Session);
            CharacterStepEnvironment environment = new(default, new[] { Floor });
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), new StatsComponent(), "health");
            ActorState actor = actors.CreateActor(42, new EntityTypeId("test"), new StatsComponent(), new ActorPose(start, 0), "health");
            test(new ActorNavigationCoordinator(engine.Spatial, system.Session, actors.Store, system.CurrentController, _ => environment), actor);
        });
    }
}
