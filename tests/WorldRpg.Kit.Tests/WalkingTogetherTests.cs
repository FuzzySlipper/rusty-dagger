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

/// <summary>What the Kit adds to Rusty Worlds' crowd: who makes way without going anywhere, and who holds their ground.</summary>
public sealed class WalkingTogetherTests
{
    private const ulong Grid = 7;
    private const float Seconds = 1f / 60f;

    /// <summary>A guard stands in the middle of a gate too narrow for two.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_guard_in_a_gate_lets_someone_through_only_if_he_makes_way(bool makesWay)
    {
        Run((steps, actors) =>
        {
            ActorState guard = Actor(actors, 42, Vector3.Zero), comer = Actor(actors, 43, new(-4f, 0f, 0f));
            float heading = guard.HeadingYawRadians, most = 0f;
            List<bool> told = [];
            steps.StepsAside += (actor, goes, _) =>
            {
                Assert.Equal(guard, actor);
                told.Add(goes);
            };
            for (ulong step = 1; step < 1200; step++)
            {
                if (comer.Position.X < 3.9) steps.Step(comer, new ActorNavigationRequest(new WorldPoint(4f, 0f, 0f), 2f * Seconds, 4096, ActorNavigationMode.Ground, Seconds), step);
                steps.WalkOn(step, Seconds, actor => makesWay && actor == guard);
                most = MathF.Max(most, guard.Position.ToVector().Length());
            }
            Assert.Equal(makesWay, comer.Position.X > 3.5);
            Assert.Equal(heading, guard.HeadingYawRadians);
            if (makesWay) Assert.InRange(guard.Position.ToVector().Length(), 0f, .5f);   // Back on his post, or within a step of it.
            else Assert.Equal(0f, most);
            // Drawn walking while he steps aside and back, and standing in the end.
            Assert.Equal(makesWay, told.Count > 0);
            Assert.All(told.Index(), one => Assert.Equal(one.Index % 2 == 0, one.Item));
            Assert.True(told.Count % 2 == 0);
        });
    }

    /// <summary>The crowd puts whoever joins it on its grid, and someone behind a counter or up on a wall has none under them.</summary>
    [Fact]
    public void One_that_no_grid_holds_stays_where_it_stands()
    {
        Run((steps, actors) =>
        {
            ActorState off = Actor(actors, 42, new(0f, 0f, 3f)), comer = Actor(actors, 43, new(-4f, 0f, 0f));
            for (ulong step = 1; step < 400; step++)
            {
                steps.Step(comer, new ActorNavigationRequest(new WorldPoint(4f, 0f, 0f), 2f * Seconds, 4096, ActorNavigationMode.Ground, Seconds), step);
                steps.WalkOn(step, Seconds, _ => true);
            }
            Assert.True(comer.Position.X > 3.5);
            Assert.Equal(new WorldPoint(0f, 0f, 3f), off.Position);
        });
    }

    /// <summary>Its step names no grid either, but one that only stands went nowhere straight, as one off every grid does.</summary>
    [Fact]
    public void One_that_rests_did_not_go_straight()
    {
        Run((steps, actors) =>
        {
            ActorState rests = Actor(actors, 42, Vector3.Zero);
            ActorNavigationRequest wanted = new(new WorldPoint(4f, 0f, 0f), 2f * Seconds, 4096, ActorNavigationMode.Ground, Seconds);
            for (ulong step = 1; step < 5; step++)
            {
                ActorStep rested = steps.Take(rests, wanted, steps.Ways.Rest(steps.About(rests, step), rests.Position.ToVector(), Seconds));
                steps.WalkOn(step, Seconds, _ => false);
                Assert.Equal((null, false), (rested.Grid, rested.Straight));
            }
        });
    }

    /// <summary>In a crowd one sets off a step after it first asks, which is no way that has ended.</summary>
    [Fact]
    public void A_stroller_sets_off_and_arrives()
    {
        Run((steps, actors) =>
        {
            ActorState stroller = Actor(actors, 42, new(-4f, 0f, 0f));
            ActorWanderCoordinator wander = new(steps);
            WanderMemoryComponent memory = new();
            memory.Stage([new WorldPoint(4f, 0f, 0f)]);
            for (ulong step = 1; step < 900; step++)
            {
                Assert.NotEqual(WanderState.Blocked, wander.Update(stroller, memory, new WanderPolicy(1f, 1.4f, .1f, 4096, EaseSeconds: .5f), step, Seconds).Current);
                steps.WalkOn(step, Seconds, _ => true);
            }
            Assert.InRange(stroller.Position.X, 3.5, 4.5);
        });
    }

    /// <summary>A wall across an open floor with a gate a metre wide in its middle.</summary>
    private static void Run(Action<ActorSteps, ActorsState> test)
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
                engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Grid, CellSize = .25f, Character = system.CurrentController }, [new Wall()]);
            grid.Derive(new Vector3(-8, -2, -8), new Vector3(8, 4, 8), deferred: false);
            grid.Update();
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
            ActorCrowd crowd = new(actors.Live, _ => new BodySize(.4f, 1.8f));
            using WalkCrowd together = new(engine.Crowd, system.Session, new CrowdWithPlayer(crowd, () => new Walker(1, new(0f, 0f, 7f), 0f, new(.35f, 1.8f))), new(Narrows: .9f, Restless: .5f));
            WalkGround ground = new(new Barriers(engine.Spatial, system.Session));
            test(new ActorSteps(new Wayfinder(ground, new WalkRules { Crowd = together }), crowd,
                new ActorMotor(engine.Spatial, system.Session, system.CurrentController, _ => CharacterStepEnvironment.Empty), (_, _) => [Grid]), actors);
        });
    }

    private sealed class Wall : IGridCells
    {
        public ulong Revision => 1;

        public void AddTo(GridCells cells)
        {
            (long x0, long z0) = cells.ColumnAt(new Vector3(-.4f, 0f, -7.9f));
            (long x1, long z1) = cells.ColumnAt(new Vector3(.4f, 0f, 7.9f));
            (_, long from) = cells.ColumnAt(new Vector3(0f, 0f, -.45f));
            (_, long to) = cells.ColumnAt(new Vector3(0f, 0f, .45f));
            for (long x = x0; x <= x1; x++)
                for (long z = z0; z <= z1; z++)
                    if (z < from || z > to)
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
