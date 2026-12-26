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
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The wild grid over the real Engine: derived about the player off the update, installed on a later Engine call beside
/// whatever grid a location composed, derived again once the player has gone far enough, and cleared indoors.
/// </summary>
public sealed class DaggerfallWildNavigationTests
{
    private static readonly DaggerfallDerivedNavigationTuning Tuning = new(8F, 1F, 4F, 60d, 8F);

    /// <summary>The location's own grid, which only the test that stands the player on it publishes.</summary>
    private const ulong Composition = 1;

    [Fact]
    public void Outdoors_the_grid_is_derived_about_the_player_off_the_update_and_follows_it_and_indoors_it_is_cleared()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Vector3[] floor = [new(-60, 0, -60), new(-60, 0, 60), new(60, 0, 60), new(60, 0, -60)];
                _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(movement.Session,
                    new[] { new StaticMeshAsset(1, 0, 4, 0, 2) }, floor, new Triangle[] { new(0, 1, 2), new(0, 2, 3) },
                    new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                    ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(new Doors()));
                // A location's composed grid stays first; until the wild grid installs it is the only one.
                wild.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, Composition);
                Assert.True(wild.Pending);
                Assert.Equal([1UL], wild.Grids(1));
            });
            Installed(host, () => wild!, new WorldPoint(0, 0, 0));
            host.Call(engine =>
            {
                Assert.Equal([1UL, DaggerfallWildNavigation.GridId], wild!.Grids(1));
                Assert.True(wild.Installed!.Value.WalkableCellCount > 200);
                NavigationGridInfo grid = Assert.Single(engine.Spatial.ReadNavigationGrids(new NavigationGridsRequest(movement!.Session)).ToArray(),
                    value => value.GridId == DaggerfallWildNavigation.GridId);
                Assert.InRange(grid.MaxX - grid.MinX, 14, 18);
                // A walker chases the player's centre, a standing body's half height above the floor: it stands on the grid.
                NavigationStepResult toCentre = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(movement.Session,
                    new Vector3(-3, 0, 0), new Vector3(3, .93F, 0), 1F, 4096, DaggerfallWildNavigation.GridId));
                Assert.Equal(NavigationPathOutcome.Reached, toCentre.Outcome);
                // Open ground is crossed on the diagonal: six cells across and six along take six steps, not twelve.
                NavigationStepResult diagonal = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(movement.Session,
                    new Vector3(-3, 0, -3), new Vector3(3, 0, 3), 1F, 4096, DaggerfallWildNavigation.GridId));
                Assert.InRange(diagonal.Path.Length, 6, 8);
                // Within the move distance nothing is derived again; past it, the grid follows the player.
                wild.Update(new WorldPoint(3, 0, 0), outdoors: true, 1d / 60, Composition);
                Assert.False(wild.Pending);
                wild.Update(new WorldPoint(10, 0, 0), outdoors: true, 1d / 60, Composition);
                Assert.True(wild.Pending);
                Assert.Equal(new Vector3(10, 0, 0), wild.Centre);
            });
            Installed(host, () => wild!, new WorldPoint(10, 0, 0));
            host.Call(engine =>
            {
                Assert.Equal(2, wild!.Derivations);
                // Indoors there is no wild grid.
                wild.Update(new WorldPoint(10, 0, 0), outdoors: false, 1d / 60, Composition);
                Assert.Equal([1UL], wild.Grids(1));
                Assert.DoesNotContain(engine.Spatial.ReadNavigationGrids(new NavigationGridsRequest(movement!.Session)).ToArray(),
                    value => value.GridId == DaggerfallWildNavigation.GridId);
            });
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }
    }

    [Fact]
    public void The_wild_grid_stands_beside_a_locations_composed_grid_and_leaves_it_as_it_was()
    {
        DaggerfallSiteProfile hold = TestSessions.Assembled("17/179/dungeon");
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = TestSessions.SpatialFiles(hold) });
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        NavigationGridInfo composed = default;
        try
        {
            host.Call(engine =>
            {
                movement = TestSessions.SpatialOf(engine, hold, DaggerfallTuning.Defaults.Spatial);
                composed = Assert.Single(engine.Spatial.ReadNavigationGrids(new NavigationGridsRequest(movement.Session)).ToArray());
                Assert.Equal(hold.Geometry.NavigationGridId, composed.GridId);
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(new Doors()));
                wild.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, composed.GridId);
                Assert.True(wild.Pending);
            });
            Installed(host, () => wild!, new WorldPoint(0, 0, 0), composed.GridId);
            host.Call(engine =>
            {
                NavigationGridInfo[] grids = engine.Spatial.ReadNavigationGrids(new NavigationGridsRequest(movement!.Session)).ToArray();
                NavigationGridInfo still = Assert.Single(grids, value => value.GridId == composed.GridId);
                Assert.Equal((composed.ProjectionHash, composed.WalkableCellCount), (still.ProjectionHash, still.WalkableCellCount));
                Assert.Contains(grids, value => value.GridId == DaggerfallWildNavigation.GridId);
                Assert.Equal([composed.GridId, DaggerfallWildNavigation.GridId], wild!.Grids(composed.GridId));
                // Clearing the wild grid leaves the composed one too.
                wild.Update(null, outdoors: false, 1d / 60, Composition);
                NavigationGridInfo after = Assert.Single(engine.Spatial.ReadNavigationGrids(new NavigationGridsRequest(movement.Session)).ToArray());
                Assert.Equal(composed.ProjectionHash, after.ProjectionHash);
            });
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }
    }

    [Fact]
    public void None_is_derived_while_the_player_stands_on_the_locations_grid_nor_again_where_it_stands_until_collision_changes()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Ground(engine, movement, 1);
                // The location's grid holds the ground within 10 m of the origin.
                _ = engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(movement.Session,
                    new Vector3(-10, -2, -10), new Vector3(10, 4, 10),
                    engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Composition, CellSize = 1, Character = movement.CurrentController }));
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(new Doors()));
                for (int update = 0; update < 3; update++) wild.Update(new WorldPoint(0, 0, 0), outdoors: true, 61, Composition);
                Assert.Equal(0, wild.Derivations);
                Assert.Equal([Composition], wild.Grids(Composition));
                // Off it, the wild grid is derived at once.
                wild.Update(new WorldPoint(20, 0, 0), outdoors: true, 1d / 60, Composition);
                Assert.True(wild.Pending);
            });
            Installed(host, () => wild!, new WorldPoint(20, 0, 0));
            host.Call(engine =>
            {
                // Standing where it was derived, a refresh finds collision as it was and derives nothing.
                wild!.Update(new WorldPoint(20, 0, 0), outdoors: true, 61, Composition);
                Assert.False(wild.Pending);
                Assert.Equal(1, wild.Derivations);
                // Once more ground has streamed in, the next refresh derives it again.
                Ground(engine, movement!, 3);
                wild.Update(new WorldPoint(20, 0, 0), outdoors: true, 1d / 60, Composition);
                Assert.False(wild.Pending);
                wild.Update(new WorldPoint(20, 0, 0), outdoors: true, 61, Composition);
                Assert.True(wild.Pending);
            });
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }
    }

    [Fact]
    public void A_walker_off_the_locations_grid_near_a_player_on_it_has_the_wild_grid_derived_and_paths_around_a_wall_to_the_player()
    {
        // The location's grid holds x and z from -10 to 10; the player stands on it at x 9, a walker outside it at x 15,
        // with a wall 6 m wide across the way at x 12. With no grid under it the walker would walk straight into the wall.
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Vector3[] vertices =
                [
                    new(-60, 0, -60), new(-60, 0, 60), new(60, 0, 60), new(60, 0, -60),
                    new(11.8F, 0, -3), new(11.8F, 0, 3), new(11.8F, 3, 3), new(11.8F, 3, -3),
                    new(12.2F, 0, -3), new(12.2F, 0, 3), new(12.2F, 3, 3), new(12.2F, 3, -3),
                ];
                Triangle[] triangles =
                [
                    new(0, 1, 2), new(0, 2, 3),
                    new(4, 6, 5), new(4, 7, 6), new(8, 9, 10), new(8, 10, 11),
                    new(4, 5, 9), new(4, 9, 8), new(7, 11, 10), new(7, 10, 6),
                    new(4, 8, 11), new(4, 11, 7), new(5, 6, 10), new(5, 10, 9),
                ];
                _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(movement.Session,
                    new[] { new StaticMeshAsset(1, 0, (uint)vertices.Length, 0, (uint)triangles.Length) }, vertices, triangles,
                    new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                    ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
                _ = engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(movement.Session,
                    new Vector3(-10, -2, -10), new Vector3(10, 4, 10),
                    engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Composition, CellSize = 1, Character = movement.CurrentController }));
            });
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), new StatsComponent(), "health");
            ActorState walker = actors.CreateActor(42, new EntityTypeId("test"), new StatsComponent(), new ActorPose(new WorldPoint(15, 0, 0), 0), "health");
            walker.Stats.AddTrack(TrackId.Parse("health"), new Track(new Stat(100), 100));
            WorldPoint player = new(9, 0, 0);
            DaggerfallWildNavigation wild = null!;
            ActorSteps steps = null!;
            host.Call(engine =>
            {
                wild = new(engine.Spatial, movement!, Tuning, new ShutDoors(new Doors()));
                steps = Steps(engine, movement!, actors, () => wild.Grids(Composition), wild.WalkerOffEveryGrid);
            });
            float widest = 0;
            for (int update = 0; update < 400 && Vector3.Distance(walker.Position.ToVector() with { Y = 0 }, player.ToVector()) > .6F; update++)
            {
                if (wild.Pending) Thread.Sleep(5);
                host.Call(engine =>
                {
                    wild.Update(player, outdoors: true, 1d / 60, Composition);
                    _ = steps.Step(walker, new ActorNavigationRequest(player, .25F, 4096), (ulong)update);
                });
                widest = MathF.Max(widest, MathF.Abs(walker.Position.Z));
            }
            Assert.True(Vector3.Distance(walker.Position.ToVector() with { Y = 0 }, player.ToVector()) <= .6F, $"The walker stopped at {walker.Position}.");
            Assert.True(widest > 3F, $"The walker went no wider than {widest} m, through the wall's 3 m half-width.");
            Assert.Equal(1, wild.Derivations);
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }
    }

    [Fact]
    public void A_wild_grid_derived_for_a_walker_while_the_player_stands_in_town_is_derived_again_once_more_ground_streams_in()
    {
        // The player stands on the location's grid (x and z -10..10) at x 9; the ground reaches only to x 12. A walker
        // there asks for the wild grid. Then ground streams in beyond x 12 with a wall at x 14 across z -3..3, and a
        // walker stands on it at x 15.5, inside the box of the grid derived before, which holds no cell there.
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        try
        {
            WorldPoint player = new(9, 0, 0);
            DaggerfallWildNavigation wild = null!;
            ActorSteps steps = null!;
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), new StatsComponent(), "health");
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Mesh(engine, movement, 1, [new(-60, 0, -60), new(-60, 0, 60), new(12, 0, 60), new(12, 0, -60)], [new(0, 1, 2), new(0, 2, 3)]);
                _ = engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(movement.Session,
                    new Vector3(-10, -2, -10), new Vector3(10, 4, 10),
                    engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Composition, CellSize = 1, Character = movement.CurrentController }));
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(new Doors()));
                steps = Steps(engine, movement, actors, () => wild.Grids(Composition), wild.WalkerOffEveryGrid);
                wild.Update(player, outdoors: true, 1d / 60, Composition);
                wild.WalkerOffEveryGrid(new Vector3(11, 0, 6));
                wild.Update(player, outdoors: true, 1d / 60, Composition);
                Assert.True(wild.Pending);
            });
            Installed(host, () => wild, player);
            host.Call(engine => Mesh(engine, movement!, 3,
            [
                new(12, 0, -60), new(12, 0, 60), new(60, 0, 60), new(60, 0, -60),
                new(13.8F, 0, -3), new(13.8F, 0, 3), new(13.8F, 3, 3), new(13.8F, 3, -3),
                new(14.2F, 0, -3), new(14.2F, 0, 3), new(14.2F, 3, 3), new(14.2F, 3, -3),
            ],
            [
                new(0, 1, 2), new(0, 2, 3),
                new(4, 6, 5), new(4, 7, 6), new(8, 9, 10), new(8, 10, 11),
                new(4, 5, 9), new(4, 9, 8), new(7, 11, 10), new(7, 10, 6),
                new(4, 8, 11), new(4, 11, 7), new(5, 6, 10), new(5, 10, 9),
            ]));
            ActorState walker = actors.CreateActor(42, new EntityTypeId("test"), new StatsComponent(), new ActorPose(new WorldPoint(15.5F, 0, 0), 0), "health");
            walker.Stats.AddTrack(TrackId.Parse("health"), new Track(new Stat(100), 100));
            float widest = 0;
            // Each update stands for a second, so the refresh comes round within the run.
            for (int update = 0; update < 400 && Vector3.Distance(walker.Position.ToVector() with { Y = 0 }, player.ToVector()) > .6F; update++)
            {
                if (wild.Pending) Thread.Sleep(5);
                host.Call(engine =>
                {
                    wild.Update(player, outdoors: true, 1, Composition);
                    _ = steps.Step(walker, new ActorNavigationRequest(player, .25F, 4096), (ulong)update);
                });
                widest = MathF.Max(widest, MathF.Abs(walker.Position.Z));
            }
            Assert.True(Vector3.Distance(walker.Position.ToVector() with { Y = 0 }, player.ToVector()) <= .6F, $"The walker stopped at {walker.Position}.");
            Assert.True(widest > 3F, $"The walker went no wider than {widest} m, through the wall's 3 m half-width.");
            Assert.Equal(2, wild.Derivations);
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }
    }

    [Fact]
    public void The_grid_stays_when_the_worlds_origin_moves_and_no_column_is_derived_again()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Ground(engine, movement, 1);
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(new Doors()));
                wild.Update(new WorldPoint(20, 0, 0), outdoors: true, 1d / 60, Composition);
            });
            Installed(host, () => wild!, new WorldPoint(20, 0, 0));
            host.Call(engine =>
            {
                Vector3 by;
                using (WorldOriginPrepared prepared = engine.WorldOrigin.Prepare(new(movement!.Session, 20, 0, -7, ReadOnlyMemory<WorldOriginEntityRow>.Empty)))
                    by = engine.WorldOrigin.Commit(new(prepared)).LocalDelta;
                Assert.Equal(new Vector3(-20, 0, 7), by);
                ulong cells = wild!.Installed!.Value.WalkableCellCount;
                wild.MoveOrigin(by);
                Assert.Equal((false, cells, 0UL), (wild.Pending, wild.Installed!.Value.WalkableCellCount, wild.Installed.Value.DerivedColumnCount));
                Assert.Equal(new Vector3(0, 0, 7), wild.Centre);
                // The player stands where the grid was derived, so it is not asked for again.
                wild.Update(new WorldPoint(0, 0, 7), outdoors: true, 1d / 60, Composition);
                Assert.Equal((false, 1), (wild.Pending, wild.Derivations));
                Assert.Equal(NavigationPathOutcome.Reached, engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(movement.Session,
                    new Vector3(-3, 0, 4), new Vector3(3, 0, 10), 1F, 4096, DaggerfallWildNavigation.GridId)).Outcome);
            });
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }
    }

    /// <summary>One more mesh among the session's static collision.</summary>
    private static void Mesh(IEngineContext engine, SpatialMovementSystem movement, ulong mesh, Vector3[] vertices, Triangle[] triangles) =>
        _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(movement.Session,
            new[] { new StaticMeshAsset(mesh, 0, (uint)vertices.Length, 0, (uint)triangles.Length) }, vertices, triangles,
            new[] { new StaticMeshInstance(mesh + 1, mesh, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
            ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));

    /// <summary>Ground 120 m square about the origin, as one more mesh among the session's static collision.</summary>
    private static void Ground(IEngineContext engine, SpatialMovementSystem movement, ulong mesh)
    {
        Vector3[] floor = [new(-60, 0, -60), new(-60, 0, 60), new(60, 0, 60), new(60, 0, -60)];
        _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(movement.Session,
            new[] { new StaticMeshAsset(mesh, 0, 4, 0, 2) }, floor, new Triangle[] { new(0, 1, 2), new(0, 2, 3) },
            new[] { new StaticMeshInstance(mesh + 1, mesh, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
            ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
    }

    [Fact]
    public void A_route_goes_round_a_house_door_while_it_is_shut_and_through_it_once_it_opens()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        Doors doors = new(new Door(5, new Vector3(-1.1F, 0, -.05F), new Vector3(1.1F, 2.2F, .05F), Shut: true));
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Ground(engine, movement, 1);
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(doors));
                wild.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, Composition);
            });
            Installed(host, () => wild!, new WorldPoint(0, 0, 0));
            Assert.InRange(Aside(), 1.1F + .3F, 3F);
            doors.Open();
            host.Call(_ => wild!.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, Composition));
            Assert.InRange(Aside(), 0F, 1.1F - .3F);
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }

        // How far from the middle of the door, 1.1 m to each side of it, the way across its line goes, in metres.
        float Aside() => host.Call(engine =>
        {
            NavigationStepResult route = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(movement!.Session,
                new Vector3(.5F, 0, 3.5F), new Vector3(.5F, 0, -3.5F), 1F, 4096, DaggerfallWildNavigation.GridId));
            Assert.Equal(NavigationPathOutcome.Reached, route.Outcome);
            return route.Path.ToArray().Max(cell => MathF.Abs((cell.X + .5F) * Tuning.CellSize));
        });
    }

    /// <summary>A walker that follows someone onto a low platform follows them down again; one higher than its step it neither climbs nor drops from.</summary>
    [Theory]
    [InlineData(.6F, true)]
    [InlineData(1F, false)]
    public void What_a_walker_steps_up_it_steps_down_again(float high, bool goes)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        Vector3 ground = new(.5F, 0, -4.5F), top = new(.5F, high, .5F);
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Ground(engine, movement, 1);
                Vector3[] corners = [new(-2, high, -2), new(2, high, -2), new(2, high, 2), new(-2, high, 2)];
                Mesh(engine, movement, 3, corners, [new(0, 2, 1), new(0, 3, 2)]);
                for (int side = 0; side < 4; side++)
                    Wall(engine, movement, 5 + 2 * (ulong)side, corners[side] with { Y = 0 }, corners[(side + 1) % 4] with { Y = 0 }, high);
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(new Doors()));
                wild.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, Composition);
            });
            Installed(host, () => wild!, new WorldPoint(0, 0, 0));
            Assert.Equal(goes, Leads(ground, top));
            Assert.Equal(goes, Leads(top, ground));
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }

        bool Leads(Vector3 from, Vector3 to) => host.Call(engine => engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(movement!.Session,
            from, to, 1F, 4096, DaggerfallWildNavigation.GridId)).Outcome == NavigationPathOutcome.Reached);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Someone_in_a_shut_house_gets_as_near_its_doorstep_as_its_door_and_has_a_way_once_it_opens(bool wing)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        Doors doors = new(new Door(5, new Vector3(-1.1F, 0, -.05F), new Vector3(1.1F, 2.2F, .05F), Shut: true));
        WorldPoint inside = new(2.5F, 0, 5.5F), doorstep = new(.5F, 0, -.75F), beside = new(1.5F, 0, -1.5F);
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Ground(engine, movement, 1);
                // A house 10 m wide and 7.6 m deep, its door in the middle of the wall toward the street.
                Wall(engine, movement, 3, new(-5, 0, 0), new(-1.1F, 0, 0));
                Wall(engine, movement, 5, new(1.1F, 0, 0), new(wing ? 3 : 5, 0, 0));
                Wall(engine, movement, 7, new(-5, 0, 0), new(-5, 0, 7.6F));
                Wall(engine, movement, 11, new(-5, 0, 7.6F), new(5, 0, 7.6F));
                if (wing)
                {
                    // Its other wing comes forward past the door, two metres off to the side, open to the rest of the house.
                    Wall(engine, movement, 9, new(3, 0, 0), new(3, 0, -6));
                    Wall(engine, movement, 13, new(3, 0, -6), new(5, 0, -6));
                    Wall(engine, movement, 15, new(5, 0, -6), new(5, 0, 7.6F));
                }
                else Wall(engine, movement, 9, new(5, 0, 0), new(5, 0, 7.6F));
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(doors));
                wild.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, Composition);
                // Nothing is known while the grid is being derived.
                Assert.True(wild.Pending);
                Assert.Equal(default, wild.WayTo(inside, doorstep));
            });
            Installed(host, () => wild!, new WorldPoint(0, 0, 0));
            WorldPoint? nearest = Way(inside).Nearest;
            Assert.NotNull(nearest);
            Assert.True(nearest.Value.Z > 0F);
            Assert.InRange(nearest.Value.HorizontalDistanceTo(new WorldPoint(0, 0, 0)), 0F, DaggerfallSourcePopulation.ShutInGroundMeters);
            Assert.True(Way(beside).Open);
            // One against the house's wall outdoors is counted on a cell within it: nothing is known of them.
            Assert.Equal(default, Way(new(0, 0, 7.9F)));
            doors.Open();
            host.Call(_ => wild!.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, Composition));
            Assert.True(Way(inside).Open);
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }

        WayOut Way(WorldPoint from) => host.Call(_ => DaggerfallSourcePopulation.WayToDoorstep((at, to) => wild!.WayTo(at, to), from, doorstep, -Vector3.UnitZ));
    }

    /// <summary>
    /// An open doorway with a low sill under an ordinary lintel, as a house in Gothway Garden has: the Engine's grid leads
    /// over the sill (rusty-engine #12770), so someone right behind it comes out by it. One told to go straight comes out too,
    /// and walks on by the grid from there.
    /// </summary>
    [Fact]
    public void Someone_behind_a_doorway_with_a_sill_comes_out_by_the_grid_or_straight_on_at_their_own_pace()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        SpatialMovementSystem? movement = null;
        DaggerfallWildNavigation? wild = null;
        using ActorsState actors = new();
        WorldPoint behind = new(.8F, 0, .85F), street = new(.8F, 0, -3.15F), further = new(4.5F, 0, -5.5F);
        try
        {
            host.Call(engine =>
            {
                movement = new(engine.Spatial, engine.Content, null, DaggerfallTuning.Defaults.Spatial);
                Ground(engine, movement, 1);
                Wall(engine, movement, 13, new(.2F, 0, 0), new(1.4F, 0, 0), .05F);
                Wall(engine, movement, 15, new(.2F, 2.2F, 0), new(1.4F, 2.2F, 0), .8F);
                Wall(engine, movement, 3, new(-5, 0, 0), new(.2F, 0, 0));
                Wall(engine, movement, 5, new(1.4F, 0, 0), new(5, 0, 0));
                Wall(engine, movement, 7, new(-5, 0, 0), new(-5, 0, 7.6F));
                Wall(engine, movement, 9, new(5, 0, 0), new(5, 0, 7.6F));
                Wall(engine, movement, 11, new(-5, 0, 7.6F), new(5, 0, 7.6F));
                wild = new(engine.Spatial, movement, Tuning, new ShutDoors(new Doors()));
                wild.Update(new WorldPoint(0, 0, 0), outdoors: true, 1d / 60, Composition);
            });
            Installed(host, () => wild!, new WorldPoint(0, 0, 0));
            host.Call(engine =>
            {
                Assert.True(wild!.WayTo(behind, street).Open);
                ActorSteps steps = Steps(engine, movement!, actors, () => [DaggerfallWildNavigation.GridId], _ => Assert.Fail("Nobody asks for a grid on the way straight out."));
                ActorWanderCoordinator wander = new(steps);
                ActorState person = actors.CreateActor(7, new EntityTypeId("civilian"), TestSessions.HealthyMechanics(), new ActorPose(behind, 0F), "health");
                WanderMemoryComponent memory = new();
                ulong step = 0;
                void Walk(float seconds)
                {
                    for (int left = (int)(seconds * 60F); left > 0; left--) wander.Update(person, memory, new WanderPolicy(1.3F, 2.5F, 2.5F, 4096, EaseSeconds: .4F), ++step, 1F / 60F);
                }
                memory.Stage([street]);
                Walk(6F);
                Assert.True(person.Position.HorizontalDistanceTo(street) < DaggerfallSourcePopulation.EmergeArrivalMeters, $"By the grid they came to {person.Position}.");

                person.ApplyPose(new ActorPose(behind, 0F));
                memory.Stage([street], straight: true);
                Walk(2F);
                // 1.3 m a second, easing off from a stand: nobody runs out of their house.
                Assert.InRange(behind.HorizontalDistanceTo(person.Position), 2F, 2.6F);
                Walk(2F);
                Assert.True(person.Position.HorizontalDistanceTo(street) < DaggerfallSourcePopulation.EmergeArrivalMeters, $"They stand at {person.Position}.");

                memory.Unstage();
                Assert.False(memory.Straight);
                memory.Stage([further]);
                Walk(6F);
                Assert.True(person.Position.HorizontalDistanceTo(further) < .5F, $"They stand at {person.Position}.");
            });
        }
        finally
        {
            host.Call(_ => movement?.Dispose());
        }
    }

    private static void Wall(IEngineContext engine, SpatialMovementSystem movement, ulong mesh, Vector3 from, Vector3 to, float high = 3F)
    {
        Vector3 up = new(0, high, 0);
        Mesh(engine, movement, mesh, [from, to, to + up, from + up], [new(0, 1, 2), new(0, 2, 3), new(2, 1, 0), new(3, 2, 0)]);
    }

    /// <summary>The doors outdoors, none unless some are given.</summary>
    private sealed class Doors(params Door[] all) : IDoors
    {
        public ulong Revision { get; private set; } = 1;
        public IReadOnlyList<Door> All { get; private set; } = all;

        internal void Open()
        {
            All = [.. All.Select(door => door with { Shut = false })];
            Revision++;
        }
    }

    /// <summary>Updates call by call until the derivation running off the update has installed.</summary>
    private static void Installed(EngineTestHost host, Func<DaggerfallWildNavigation> wild, WorldPoint player, ulong composition = Composition)
    {
        for (int call = 0; call < 400 && wild().Pending; call++)
        {
            Thread.Sleep(5);
            host.Call(_ => wild().Update(player, outdoors: true, 1d / 60, composition));
        }
        Assert.False(wild().Pending, "The wild grid never installed.");
    }

    /// <summary>What takes a lone walker's steps on the grids given.</summary>
    private static ActorSteps Steps(IEngineContext engine, SpatialMovementSystem movement, ActorsState actors, Func<IReadOnlyList<ulong>> grids, Action<Vector3>? offEveryGrid = null) => new(
        new Wayfinder(new WalkGround(new Barriers(engine.Spatial, movement.Session)), new WalkRules()), new ActorCrowd(actors.Live, _ => new BodySize(movement.CurrentController.Shape.Radius, 1.8F)),
        new ActorMotor(engine.Spatial, movement.Session, movement.CurrentController, _ => CharacterStepEnvironment.Empty), grids, offEveryGrid);
}
