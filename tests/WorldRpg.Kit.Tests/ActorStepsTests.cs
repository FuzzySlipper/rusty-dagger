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
        ActorCrowd crowd = new(actors.Live, _ => new BodySize(.4f, 1.8f));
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

    /// <summary>One who has gone indoors still stands behind the door, where nobody has to walk round them.</summary>
    [Fact]
    public void Those_out_of_the_world_are_not_in_the_crowd()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
        Actor(actors, 42, Vector3.Zero);
        ActorState indoors = Actor(actors, 43, Vector3.UnitX);
        bool hidden = false;
        ActorCrowd crowd = new(actors.Live, _ => new BodySize(.4f, 1.8f), actor => !hidden || actor != indoors);
        crowd.Gather(1);
        Assert.Equal([42UL, 43UL], crowd.Select(walker => walker.Id).Order());
        hidden = true;
        Assert.Equal([43UL], crowd.Gather(2));
        Assert.Equal([42UL], crowd.Select(walker => walker.Id));
        hidden = false;
        Assert.Empty(crowd.Gather(3));
        Assert.Equal([42UL, 43UL], crowd.Select(walker => walker.Id).Order());
    }

    /// <summary>Spread out they walk 10 m and back in rows; in a crowd they all make for one spot and hold each other up.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hundred_that_walk_alone_allocate_nothing_a_step(bool crowded)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, new SpatialTuning(.5d, 8, 8, 1, new CharacterControllerTuning()));
            Vector3[] vertices = [new(-30, 0, -30), new(-30, 0, 30), new(30, 0, 30), new(30, 0, -30)];
            _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(system.Session, new[] { new StaticMeshAsset(1, 0, 4, 0, 2) }, vertices,
                new Triangle[] { new(0, 1, 2), new(0, 2, 3) }, new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
            WalkGrid grid = new(engine.Spatial, system.Session,
                engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Grid, CellSize = .5f, Character = system.CurrentController, MaximumDrop = system.CurrentController.Surface.MaximumStepHeight });
            grid.Derive(new Vector3(-24, -2, -24), new Vector3(24, 4, 24), deferred: false);
            grid.Update();
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
            Vector3[] from = [.. Enumerable.Range(0, 100).Select(at => new Vector3((at % 10 - 4.5f) * 3f, 0f, (at / 10 - 4.5f) * 3f))];
            ActorState[] walkers = [.. from.Select((at, index) => Actor(actors, 10 + index, at))];
            ActorCrowd crowd = new(actors.Live, _ => new BodySize(.4f, 1.8f));
            ulong[] grids = [Grid];
            ActorSteps steps = new(new Wayfinder(new WalkGround(new Barriers(engine.Spatial, system.Session)), new WalkRules { KeepApart = new BodiesApart(crowd, new()) }), crowd,
                new ActorMotor(engine.Spatial, system.Session, system.CurrentController, _ => CharacterStepEnvironment.Empty), () => grids);
            ulong now = 0;
            void Step()
            {
                now++;
                for (int index = 0; index < walkers.Length; index++)
                {
                    Vector3 goal = crowded ? Vector3.Zero : from[index] + new Vector3(0f, 0f, now / 200 % 2 == 0 ? -8f : 0f);
                    steps.Step(walkers[index], new(WorldPoint.From(goal), .03f, 4096), now);
                }
            }
            // Until every list has grown to its size, and every method is compiled for good.
            for (int warm = 0; warm < 420; warm++) Step();
            long most = 0, before = GC.GetAllocatedBytesForCurrentThread();
            long measuring = GC.GetAllocatedBytesForCurrentThread() - before;
            for (int step = 0; step < 100; step++)
            {
                before = GC.GetAllocatedBytesForCurrentThread();
                Step();
                most = Math.Max(most, GC.GetAllocatedBytesForCurrentThread() - before - measuring);
            }
            Assert.Equal(0, most);
            Assert.Contains(walkers, walker => Vector3.Distance(walker.Position.ToVector(), from[walker.DurableId - 10]) > 1f);
        });
    }

    /// <summary>What looks every step gets the same actors as what looks once, without those that have left or are switched off.</summary>
    [Fact]
    public void The_live_actors_are_those_alive_and_active_but_the_player()
    {
        using ActorsState actors = new();
        ActorState early = Actor(actors, 41, Vector3.Zero);
        actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
        ActorState second = Actor(actors, 42, Vector3.Zero);
        Actor(actors, 43, Vector3.Zero);
        void Same(params long[] expected)
        {
            Assert.Equal(expected, actors.Live().Select(actor => actor.DurableId));
            Assert.Equal(expected, actors.All.Select(actor => actor.DurableId).Order());
        }
        Same(41, 42, 43);
        actors.Store.SetLifecycle(second.Actor.Entity, EntityLifecycle.Disabled);
        Same(41, 43);
        actors.Entities.Destroy(ActorsState.Identity(41));
        Same(43);
        actors.Store.SetLifecycle(second.Actor.Entity, EntityLifecycle.Active);
        Same(42, 43);
        // One that comes back under the same number is another actor.
        Actor(actors, 41, Vector3.UnitX);
        Assert.Equal([42, 43, 41], actors.Live().Select(actor => actor.DurableId));
        Assert.NotEqual(early.Actor.Entity, actors.Get(41).Actor.Entity);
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

    [Fact]
    public void Only_one_that_goes_to_someone_gets_ground_beside_a_goal_nobody_can_stand_on()
    {
        Run((steps, actor, _) =>
        {
            // The goal lies on a table, .95 m over the floor.
            ActorNavigationRequest table = new(new WorldPoint(2f, .95f, 0f), .1f, 4096);
            ActorStep step = steps.Step(actor, table, 1);
            Assert.Equal((NavigationPathOutcome.GoalNotWalkable, Vector3.Zero), (step.Outcome, actor.Position.ToVector()));

            for (ulong at = 2; at < 40; at++) step = steps.Step(actor, table with { ToSomeone = true }, at);
            Assert.Equal(NavigationPathOutcome.Reached, step.Outcome);
            Assert.InRange(actor.Position.X, 1.5f, 2.5f);
            Assert.InRange(actor.Position.Y, -.01f, .01f);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_that_its_own_way_takes_off_the_grid_goes_on_down_a_steep_ramp_or_up_it(bool down)
    {
        Run((steps, actor, off) =>
        {
            Vector3 high = new(-6f, 3.6f, .1f), low = new(6f, -3.6f, .1f), goal = down ? low : high;
            actor.ApplyPose(new ActorPose(WorldPoint.From(down ? high : low), 0f));
            for (ulong at = 1; at < 400 && Vector3.Distance(actor.Position.ToVector(), goal) > .3f; at++) steps.Step(actor, new(WorldPoint.From(goal), .1f, 4096), at);
            Assert.True(Vector3.Distance(actor.Position.ToVector(), goal) <= .3f, $"It stands at {actor.Position}.");
            if (down) Assert.NotEmpty(off);
        }, fall: .6f, starts: true);
    }

    [Fact]
    public void One_put_down_off_the_grid_walks_to_the_nearest_ground_first()
    {
        Run((steps, actor, _) =>
        {
            ActorNavigationRequest away = new(new WorldPoint(14f, 0f, 0f), .1f, 4096);
            steps.Step(actor, away, 1);
            actor.ApplyPose(new ActorPose(new WorldPoint(9.5f, 0f, 0f), 0f));
            for (ulong at = 2; at < 16; at++) steps.Step(actor, away, at);
            Assert.InRange(actor.Position.X, 7.5f, 9f);
        }, starts: true);
    }

    [Fact]
    public void Ground_is_looked_for_beside_one_that_has_long_been_off_the_grid_or_was_moved_there()
    {
        ActorFooting footing = new(new Ahead());
        FootingAsk Ask(float x) => new(Grid, new Walker(5, new(x, 0f, 0f), 0f, new BodySize(.4f, 1.8f), false), new(x, 0f, 0f), Vector3.UnitX * 9f, FootingFor.Start);
        Assert.NotNull(footing.StandIn(Ask(0f)));
        footing.Ended(5, new(1f, 0f, 0f), onGrid: true);
        Assert.Null(footing.StandIn(Ask(1f)));
        footing.MoveOrigin(Vector3.UnitX);
        Assert.Null(footing.StandIn(Ask(2f)));

        // Thrown a metre on, it looks for ground until a grid has held it again.
        Assert.NotNull(footing.StandIn(Ask(3f)));
        footing.Ended(5, new(3.1f, 0f, 0f), onGrid: false);
        Assert.NotNull(footing.StandIn(Ask(3.1f)));

        footing.Ended(5, new(0f, 0f, 0f), onGrid: true);
        int steps = 0;
        for (; footing.StandIn(Ask(steps * .1f)) is null; steps++) footing.Ended(5, new((steps + 1) * .1f, 0f, 0f), onGrid: false);
        Assert.InRange(steps, 60, 240);
    }

    private sealed class Ahead : IFooting
    {
        public Vector3? StandIn(in FootingAsk ask) => ask.Near + Vector3.UnitX;
        public bool SetDown(in Walker walker, Vector3 floor, Vector3 at, ulong step) => false;
        public void Forget(ulong walker) { }
    }

    [Fact]
    public void One_that_wanders_turns_elsewhere_from_a_waypoint_nobody_can_stand_on()
    {
        Run((steps, actor, _) =>
        {
            actor.ApplyPose(new ActorPose(new WorldPoint(6.5f, 0f, 0f), 0f));
            ActorWanderCoordinator wander = new(steps);
            WanderMemoryComponent memory = new();
            WanderPolicy policy = new(2f, 2.5f, .1f, 4096);
            HashSet<WanderState> states = [];
            for (ulong at = 1; at < 1200; at++) states.Add(wander.Update(actor, memory, policy, at, 1f / 60f).Current);
            Assert.Contains(WanderState.Blocked, states);
            Assert.True(memory.WaypointIndex >= 3, $"It reached {memory.WaypointIndex} waypoints and stands at {actor.Position}, {memory.State}.");
        }, floor: 8f);
    }

    /// <summary>With no way to its waypoint one still goes as near as it can. It turned there in a single step (#12845).</summary>
    [Fact]
    public void One_that_wanders_nearer_with_no_way_turns_no_faster_than_it_may()
    {
        Run((steps, actor, _) =>
        {
            actor.ApplyPose(new ActorPose(actor.Position, 0f));
            ActorWanderCoordinator wander = new(steps);
            WanderMemoryComponent memory = new();
            memory.Stage([new WorldPoint(6f, 0f, -1f)]);
            WanderPolicy policy = new(2f, 2.5f, .1f, 4096, MaximumFailures: 1000, TurnRadiansPerSecond: MathF.PI);
            int nearer = 0;
            for (ulong at = 1; at < 300; at++)
            {
                ActorPose before = actor.Pose;
                WanderEvidence came = wander.Update(actor, memory, policy, at, 1f / 60f);
                if (came.Navigation is { Outcome: not NavigationPathOutcome.Reached } && actor.Position != before.Position) nearer++;
                Assert.InRange(MathF.Abs(ActorHeading.Between(before.HeadingYawRadians, actor.HeadingYawRadians)), 0f, MathF.PI / 60f * 1.001f);
            }
            Assert.True(nearer > 30, $"It took {nearer} steps with no way: this proves nothing.");
        }, closed: true);
    }

    [Fact]
    public void One_that_eases_off_in_steps_too_short_to_show_keeps_its_waypoint()
    {
        Run((steps, actor, _) =>
        {
            ActorWanderCoordinator wander = new(steps);
            WanderMemoryComponent memory = new();
            WanderPolicy policy = new(1f, 2.5f, .1f, 4096, EaseSeconds: 2f);
            for (ulong at = 1; at < 60; at++) Assert.NotEqual(WanderState.Blocked, wander.Update(actor, memory, policy, at, 1f / 60f).Current);
            Assert.True(actor.Position.ToVector().Length() > .1f, $"It stands at {actor.Position}.");
        });
    }

    /// <summary>
    /// A walker in the middle of an open floor whose grid ends at x = 8, or with the cells about the walker closed. The floor
    /// goes on past the grid unless it is said to end sooner, and falls so many metres for each metre toward +x.
    /// </summary>
    private static void Run(Action<ActorSteps, ActorState, List<Vector3>> test, bool closed = false, float floor = 20f, float fall = 0f, bool starts = false)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, new SpatialTuning(.5d, 8, 8, 1, new CharacterControllerTuning()));
            Vector3[] vertices = [new(-20, 20 * fall, -20), new(-20, 20 * fall, 20), new(floor, -floor * fall, 20), new(floor, -floor * fall, -20)];
            _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(system.Session, new[] { new StaticMeshAsset(1, 0, 4, 0, 2) }, vertices,
                new Triangle[] { new(0, 1, 2), new(0, 2, 3) }, new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
            WalkGrid grid = new(engine.Spatial, system.Session,
                engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Grid, CellSize = .5f, Character = system.CurrentController, MaximumDrop = system.CurrentController.Surface.MaximumStepHeight }, closed ? [new ClosedMiddle()] : []);
            grid.Derive(new Vector3(-8, -2 - 8 * fall, -8), new Vector3(8, 4 + 8 * fall, 8), deferred: false);
            grid.Update();
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
            ActorState actor = Actor(actors, 42, Vector3.Zero);
            ActorCrowd crowd = new(actors.Live, _ => new BodySize(.4f, 1.8f));
            WalkGround ground = new(new Barriers(engine.Spatial, system.Session));
            Footing nearest = new(ground, [grid], new(Rings: 6, Level: 1f), within: 0f, againAfter: 0, accepts: static (on, _, place) => on.Covers(place));
            // Unless ground is wanted for a walker too, one off the grid goes straight, and only a goal gets ground beside it.
            ActorFooting footing = new(starts ? nearest : new GoalsOnly(nearest));
            List<Vector3> off = [];
            test(new ActorSteps(new Wayfinder(ground, new WalkRules { KeepApart = new BodiesApart(crowd, new()), Footing = footing }), crowd,
                new ActorMotor(engine.Spatial, system.Session, system.CurrentController, _ => CharacterStepEnvironment.Empty), () => [Grid], off.Add, footing), actor, off);
        });
    }

    private sealed class GoalsOnly(IFooting footing) : IFooting
    {
        public Vector3? StandIn(in FootingAsk ask) => ask.For == FootingFor.Goal ? footing.StandIn(ask) : null;
        public bool SetDown(in Walker walker, Vector3 floor, Vector3 at, ulong step) => footing.SetDown(walker, floor, at, step);
        public void Forget(ulong walker) => footing.Forget(walker);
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
