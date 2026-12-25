using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using RustyWorlds.Between;
using RustyWorlds.Walking;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>What the Kit adds to Rusty Worlds' walking: who is about, and how each kind of step moves a body.</summary>
public sealed class ActorStepsTests
{
    private const ulong Grid = 7;

    [Fact]
    public void The_crowd_is_gathered_once_a_step_and_read_where_everyone_stands()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
        ActorState first = Actor(actors, 42, Vector3.Zero), second = Actor(actors, 43, Vector3.UnitX);
        ActorCrowd crowd = new(() => actors.All, _ => new BodySize(.4f, 1.8f));
        Assert.Empty(crowd.Gather(1));
        Assert.Equal([42UL, 43UL], crowd.Select(walker => walker.Id).Order());

        // One that has moved this step counts where it is now, one that has left counts no more, and one that has come counts from the next.
        first.ApplyPose(new ActorPose(new WorldPoint(3f, 0f, 0f), 1f));
        actors.Entities.Destroy(ActorsState.Identity(43));
        Actor(actors, 44, Vector3.UnitZ);
        Assert.Empty(crowd.Gather(1));
        Assert.Equal((new Vector3(3f, 0f, 0f), 1f), crowd.Where(walker => walker.Id == 42).Select(walker => (walker.Feet, walker.Yaw)).Single());
        Assert.Single(crowd, walker => walker.Down);
        Assert.Equal([43UL], crowd.Gather(2));
        Assert.Equal([42UL, 44UL], crowd.Select(walker => walker.Id).Order());
        Assert.Empty(crowd.Gather(3));

        // The dead are out of the way.
        first.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0, clamp: true);
        Assert.True(crowd.Of(first).Down);
    }

    [Fact]
    public void A_walker_goes_by_its_grid_and_straight_where_no_grid_has_its_feet()
    {
        Run((steps, actor, off) =>
        {
            ActorNavigationRequest east = new(new WorldPoint(4f, 0f, 0f), .1f, 4096);
            ActorStep step = steps.Step(actor, east, 1);
            Assert.Equal((NavigationPathOutcome.Reached, Grid), (step.Outcome, step.Grid));
            Assert.Equal(new Vector3(4f, 0f, 0f), step.Goal);
            Assert.Equal(step.NextWaypoint, actor.Position.ToVector());
            Assert.Empty(off);

            // Past the edge of the grid it walks on over the floor as a body.
            actor.ApplyPose(new ActorPose(new WorldPoint(12f, 0f, 0f), 0f));
            for (ulong at = 2; at < 40; at++) step = steps.Step(actor, new(new WorldPoint(19f, 0f, 0f), .1f, 4096), at);
            Assert.Equal((NavigationPathOutcome.Reached, (ulong?)null), (step.Outcome, step.Grid));
            Assert.InRange(actor.Position.X, 14f, 16f);
            Assert.InRange(actor.Position.Y, -.05f, .05f);
            Assert.Equal(38, off.Count);
        });
    }

    [Fact]
    public void A_walker_a_cell_has_closed_around_comes_out_over_the_floor()
    {
        Run((steps, actor, _) =>
        {
            // Its goal lies above the floor between, as at the head of a stair.
            ActorNavigationRequest up = new(new WorldPoint(4f, 1f, 0f), .1f, 4096);
            ActorStep step = default;
            for (ulong at = 1; at < 12; at++) step = steps.Step(actor, up, at);
            Assert.True(actor.Position.X > .5f, $"It stands at {actor.Position}, {step}.");
            Assert.InRange(actor.Position.Y, -.01f, .01f);
        }, closed: true);
    }

    /// <summary>A walker in the middle of an open floor whose grid ends at x = 8, or with the cells about the walker closed.</summary>
    private static void Run(Action<ActorSteps, ActorState, List<Vector3>> test, bool closed = false)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, new SpatialTuning(.5d, 8, 8, 1, new CharacterControllerTuning()));
            Vector3[] vertices = [new(-20, 0, -20), new(-20, 0, 20), new(20, 0, 20), new(20, 0, -20)];
            _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(system.Session, new[] { new StaticMeshAsset(1, 0, 4, 0, 2) }, vertices,
                new Triangle[] { new(0, 1, 2), new(0, 2, 3) }, new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
            WalkGrid grid = new(engine.Spatial, system.Session,
                engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Grid, CellSize = .5f, Character = system.CurrentController }, closed ? [new ClosedMiddle()] : []);
            grid.Derive(new Vector3(-8, -2, -8), new Vector3(8, 4, 8), deferred: false);
            grid.Update();
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
            ActorState actor = Actor(actors, 42, Vector3.Zero);
            ActorCrowd crowd = new(() => actors.All, _ => new BodySize(.4f, 1.8f));
            WalkGround ground = new(new Barriers(engine.Spatial, system.Session));
            List<Vector3> off = [];
            test(new ActorSteps(new Wayfinder(ground, new WalkRules { KeepApart = new BodiesApart(crowd, new()) }), crowd,
                new ActorMotor(engine.Spatial, system.Session, system.CurrentController, _ => CharacterStepEnvironment.Empty), () => [Grid], off.Add), actor, off);
        });
    }

    /// <summary>Closes every cell within half a metre of the middle.</summary>
    private sealed class ClosedMiddle : IGridCells
    {
        public ulong Revision => 1;

        public void AddTo(GridCells cells)
        {
            (long x0, long z0) = cells.ColumnAt(new Vector3(-.5f, 0f, -.5f));
            (long x1, long z1) = cells.ColumnAt(new Vector3(.5f, 0f, .5f));
            for (long x = x0; x <= x1; x++)
                for (long z = z0; z <= z1; z++)
                    foreach (GridSupport support in cells.Column(x, z)) cells.Block(support.Cell);
        }
    }

    private static ActorState Actor(ActorsState actors, long id, Vector3 at) =>
        actors.CreateActor(id, new EntityTypeId("test"), Living(), new ActorPose(WorldPoint.From(at), 0f), "health");

    private static StatsComponent Living()
    {
        Stat maximum = new(10);
        StatsComponent stats = new();
        stats.AddStat(StatId.Parse("health-maximum"), maximum);
        stats.AddTrack(TrackId.Parse("health"), new Track(maximum, 10d, 0d));
        return stats;
    }
}
