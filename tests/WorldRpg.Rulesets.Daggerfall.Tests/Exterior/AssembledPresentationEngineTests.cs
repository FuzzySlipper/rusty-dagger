using System.Diagnostics;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using Xunit.Abstractions;

using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The assembled world over the real Engine's content, spatial, graphics and world origin services, one Engine
/// callback per update as the product runs: every update publishes its complete appearance snapshot through the
/// Engine's validation, and the player moves on the real collision. The Engine test host has no Product.Update
/// callback, so only a sprite playback advance is answered outside the Engine (<see cref="EngineGraphicsOutsideUpdate"/>).
/// </summary>
// These tests measure update cost and managed memory, so they run alone: no other class allocates
// in the process while they read it.
[Collection(RealEnginePerformance.Name)]
public sealed class AssembledPresentationEngineTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    /// <summary>A bound on the island window's objects: its terrain cells, nature batches and the locations in it.</summary>
    private const int IslandObjectBound = 10_000;

    /// <summary>
    /// The playtested journey: a new game leaves Privateer's Hold onto its island, whose terrain, nature in batches,
    /// entrance and resident neighbouring locations the Engine accepts in one snapshot, and the player stands on the
    /// island's ground at the entrance rather than inside it. Going back down into the hold retires the whole window
    /// in one transition, and the session then retires its presentation itself.
    /// </summary>
    [Fact]
    public void Leaving_the_hold_draws_the_island_window_and_going_back_down_retires_it()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey island = DaggerfallWorldProfileIds.Exterior(PrivateersHold);
        DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        long managedBefore = GC.GetTotalMemory(forceFullCollection: true);
        long processBefore = Environment.WorkingSet;
        Stopwatch admission = Stopwatch.StartNew();
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        admission.Stop();
        try
        {
            long managedAfter = GC.GetTotalMemory(forceFullCollection: true);
            Assert.Equal(island, run.Session.Sites.ActiveProfile);
            AssertAccepted(run);
            IReadOnlyList<ulong> ids = run.Graphics.LastSnapshotIds;
            int nature = ids.Count(id => id >= 1UL << 49 && id < 1UL << 50);
            int cells = run.Session.Exterior.ResidentExteriorCells.Count;
            output.WriteLine($"Island admission (new game, hold, leaving it): {admission.Elapsed.TotalSeconds:F1} s; snapshot {ids.Count} objects "
                + $"({cells} resident cells, {nature} nature batches); managed +{(managedAfter - managedBefore) / (1024 * 1024)} MiB, "
                + $"process working set +{(Environment.WorkingSet - processBefore) / (1024 * 1024)} MiB.");
            Assert.True(ids.Count > 1000, $"The island window published only {ids.Count} objects.");
            Assert.True(ids.Count < IslandObjectBound, $"The island window published {ids.Count} objects rather than batches.");
            Assert.Equal(DaggerfallExteriorCellResidency.StreamingDimension * DaggerfallExteriorCellResidency.StreamingDimension, cells);
            Assert.InRange(nature, cells, cells * 32);

            // Every resident neighbour's meshes are drawn, each under its own location slot.
            IReadOnlyCollection<DaggerfallWorldProfileKey> neighbours = run.Session.Exterior.ResidentExteriorProfiles;
            Assert.NotEmpty(neighbours);
            int neighbourMeshes = neighbours.Sum(key => world.Profiles.Require(key).Geometry.Meshes.Count);
            Assert.True(neighbourMeshes > 0);
            Assert.Equal(neighbourMeshes, ids.Count(IsNeighbourMesh));
            output.WriteLine($"{neighbours.Count} resident neighbours draw {neighbourMeshes} meshes.");

            WorldPoint landed = run.Session.State.PlayerControl.Position!.Value;
            // The entrance threshold stands on the ground: the standing capsule centre is about half its height above it.
            DaggerfallSiteAnchor landing = world.Profiles.Require(island).RequireAnchor(DaggerfallLocationAssembly.DungeonEntranceAnchor);
            float ground = landing.Position.Y + run.Session.Exterior.ExteriorProfileFrameTranslation(island).Y;
            Assert.InRange(landed.Y - ground, .7F, 1.1F);
            Steps(host, run, 10);
            AssertStanding(run, landed);
            AssertAccepted(run);

            Stopwatch descent = Stopwatch.StartNew();
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(hold)));
            descent.Stop();
            Assert.Equal(hold, run.Session.Sites.ActiveProfile);
            Assert.Empty(run.Session.Exterior.ResidentExteriorProfiles);
            Steps(host, run, 3);
            AssertAccepted(run);
            Assert.DoesNotContain(run.Graphics.LastSnapshotIds, id => id >= 1UL << 49 && id < 1UL << 50);
            output.WriteLine($"Going back down into the hold: {descent.Elapsed.TotalSeconds:F2} s; the hold snapshot holds {run.Graphics.LastSnapshotObjects} objects.");
        }
        finally
        {
            Stopwatch disposal = Stopwatch.StartNew();
            host.Call(_ => run.Dispose());
            output.WriteLine($"Session disposal: {disposal.Elapsed.TotalSeconds:F2} s.");
        }
    }

    /// <summary>
    /// A transition suspends and disposes the site it leaves with no update between, so what an actor retired in the last
    /// update is still queued when the Engine is asked to release that actor's sprite, its atlas and their texture.
    /// </summary>
    [Fact]
    public void Leaving_a_site_just_after_its_enemies_gave_chase_releases_it_through_the_engine()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey island = DaggerfallWorldProfileIds.Exterior(PrivateersHold);
        DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        try
        {
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(hold)));
            Steps(host, run, 3);
            DaggerfallSiteAppearance appearance = run.Session.Sites.Projection.Appearance;
            long[] resting = [.. world.Profiles.Require(hold).Project.Actors.Keys.Where(appearance.HasActor)];
            Assert.NotEmpty(resting);
            host.Call(_ =>
            {
                foreach (long actor in resting)
                    appearance.React(new EnemyBehaviorTransitionFact(actor, EnemyBehaviorState.Idle, EnemyBehaviorState.Chase, 1, 1));
            });

            Assert.True(host.Call(_ => run.Session.TryTransitionTo(island)));

            Steps(host, run, 3);
            AssertAccepted(run);
        }
        finally { host.Call(_ => run.Dispose()); }
    }

    /// <summary>
    /// The way out of Privateer's Hold's starting cave climbs a stair of steps about 0.4 m high from the brick-door
    /// room up to the floor above; an ordinary walk over the real Engine's character controller climbs it.
    /// </summary>
    [Fact]
    public void A_walk_climbs_the_stair_out_of_the_hold_s_starting_rooms()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = host.Call(engine => world.StartInHold(engine, files));
        try
        {
            Assert.Equal(hold, run.Session.Sites.ActiveProfile);
            Assert.True(host.Call(_ => run.Session.Sites.TryRelocatePlayer(hold,
                new DaggerfallSiteAnchor("stair-foot", new WorldPoint(27F, 0F, -16.3F), -MathF.PI / 2F, 0F))));
            Steps(host, run, 5);
            float foot = run.Session.State.PlayerControl.Position!.Value.Y;
            bool climbed = host.Call(_ => run.WalkTo(new Vector3(15F, 0F, -16.3F), .75F, 60 * 20));
            WorldPoint top = run.Session.State.PlayerControl.Position!.Value;
            output.WriteLine($"Stair walk from y {foot:F2} ended at {top}.");
            Assert.True(climbed && top.Y > foot + 5F, $"Walking up the stair from y {foot:F2} stopped at {top}.");
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// The brick-faced door out of the hold's starting corridor turns a quarter turn. Engine character obstacles take
    /// world-axis bounds offset from the pose, so the closed door blocks its doorway, not the wall beside it, and the
    /// same walk passes once it stands open.
    /// </summary>
    [Fact]
    public void A_quarter_turned_closed_door_blocks_its_doorway_until_it_opens()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = host.Call(engine => world.StartInHold(engine, files));
        try
        {
            DaggerfallDoorView door = run.Session.Sites.Projection.Doors.All.Single(view => view.Id.ToString().EndsWith(":47", StringComparison.Ordinal));
            DaggerfallSiteAnchor corridor = new("corridor", new WorldPoint(19.5F, 0F, -19.2F), MathF.PI / 2F, 0F);
            Vector3 room = new(25F, 0F, -19.2F);
            Assert.True(host.Call(_ => run.Session.Sites.TryRelocatePlayer(hold, corridor)));
            Steps(host, run, 5);
            Assert.False(host.Call(_ => run.WalkTo(room, .3F, 60 * 6)));
            Assert.True(run.Session.State.PlayerControl.Position!.Value.X < 22.4F, $"The closed door let the player through to {run.Session.State.PlayerControl.Position}.");

            host.Call(_ => run.Session.Sites.Projection.Doors.Open(door.Id, DaggerfallDoorOperationSource.Player));
            Steps(host, run, 120);
            Assert.True(host.Call(_ => run.Session.Sites.TryRelocatePlayer(hold, corridor)));
            Steps(host, run, 5);
            Assert.True(host.Call(_ => run.WalkTo(room, .3F, 60 * 6)), $"The open door stopped the player at {run.Session.State.PlayerControl.Position}.");
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// A save at Gaerhart Court, whose ground lies far above the world origin's starting height, is loaded into the
    /// running Engine: the location's collision and navigation are placed where its terrain is, so the townspeople stand
    /// at the height they were saved at and keep walking on the ground rather than climbing away from it.
    /// </summary>
    [Fact]
    public void Townspeople_loaded_from_a_save_stay_on_the_ground_they_walked_on()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord court = world.Definitions.Locations.Records.Single(record => record.Name == "Gaerhart Court");
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, court.Id);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        RulesetSavePayload save;
        Dictionary<long, float> saved;
        DaggerfallWorldProfileKey courtKey = DaggerfallWorldProfileIds.Exterior(court.Id);
        try
        {
            host.Call(_ => run.Travel(court));
            OnGround(host, run);
            host.Call(_ =>
            {
                run.Session.LocalWeather.State.Force(DaggerfallWeatherKind.Sunny);
                run.AdvanceToHour(12);
            });
            Steps(host, run, 60);
            Assert.NotEqual(Vector3.Zero, run.Session.Exterior.LocalCompensation);
            saved = host.Call(_ => run.Session.State.Actors.All
                .Where(actor => actor.Actor.TypeId.Value == DaggerfallActorKinds.Civilian
                    && run.Session.State.Npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc)
                    && npc.Profile == courtKey)
                .ToDictionary(actor => actor.DurableId, actor => actor.Position.Y));
            Assert.NotEmpty(saved);
            save = host.Call(_ => run.Session.CaptureSave());
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }

        AssembledWorldRun restored = OnGround(host, host.Call(engine => world.Restore(engine, files, save)));
        try
        {
            ActorState[] townspeople = [.. restored.Session.State.Actors.All.Where(actor =>
                actor.Actor.TypeId.Value == DaggerfallActorKinds.Civilian
                && restored.Session.State.Npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc)
                && npc.Profile == courtKey)];
            Assert.Equal(saved.Count, townspeople.Length);
            // The Engine's ground navigation leads a townsperson across the ground, not up off it.
            Vector3 at = townspeople[0].Position.ToVector();
            NavigationStepResult step = host.Call(_ => restored.Engine.Context.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
                restored.Session.Spatial.Session, at, at + new Vector3(2.5F, 0F, 0F), 5F, 4096)));
            Assert.Equal(NavigationPathOutcome.Reached, step.Outcome);
            Assert.True(MathF.Abs(step.NextWaypoint.Y - at.Y) < .5F, $"Navigation from {at} leads to {step.NextWaypoint}.");

            Steps(host, restored, 300);
            Assert.All(townspeople, actor => Assert.True(MathF.Abs(actor.Position.Y - saved[actor.DurableId]) < .5F,
                $"Townsperson {actor.DurableId} saved at height {saved[actor.DurableId]} is at {actor.Position} after the load."));
        }
        finally
        {
            host.Call(_ => restored.Dispose());
        }
    }

    /// <summary>
    /// From the island, a building of a resident neighbour (the island has none of its own) is entered and left
    /// again, each site publishing through the Engine and the island window drawn again on leaving.
    /// </summary>
    [Fact]
    public void A_building_of_the_island_window_is_entered_and_left()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey island = DaggerfallWorldProfileIds.Exterior(PrivateersHold);
        (DaggerfallSiteId site, DaggerfallSiteBuildingId building) = NeighbourBuilding(world);
        DaggerfallWorldProfileKey interior = DaggerfallWorldProfileIds.Interior(site, building);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, site, building);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        try
        {
            Assert.Equal(island, run.Session.Sites.ActiveProfile);
            AssertAccepted(run);

            int accepted = run.Graphics.AcceptedSnapshots;
            Stopwatch entering = Stopwatch.StartNew();
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(interior)));
            entering.Stop();
            Assert.Equal(interior, run.Session.Sites.ActiveProfile);
            Steps(host, run, 3);
            Assert.True(run.Graphics.AcceptedSnapshots > accepted);
            AssertAccepted(run);

            Stopwatch leaving = Stopwatch.StartNew();
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(island)));
            leaving.Stop();
            Assert.Equal(island, run.Session.Sites.ActiveProfile);
            Steps(host, run, 3);
            AssertAccepted(run);
            Assert.True(run.Graphics.LastSnapshotObjects < IslandObjectBound);
            Assert.Contains(run.Graphics.LastSnapshotIds, IsNeighbourMesh);
            output.WriteLine($"Entering {interior.LogicalId}: {entering.Elapsed.TotalSeconds:F2} s; leaving it onto the island: {leaving.Elapsed.TotalSeconds:F2} s.");
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// Interiors of the island window's neighbouring locations whose entrance markers lie on their floors: each is entered
    /// from the island as a building door enters it, and the arriving player stands on the floor, walks on the real collision
    /// without the Engine reporting the capsule inside it, and leaves again onto the island to walk there.
    /// </summary>
    [Fact]
    public void Entering_a_neighbouring_interior_stands_the_player_on_its_floor()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey island = DaggerfallWorldProfileIds.Exterior(PrivateersHold);
        DaggerfallSiteId hamlet = new(PrivateersHold.Region, 197);
        DaggerfallSiteId village = new(PrivateersHold.Region, 198);
        (DaggerfallSiteId Site, DaggerfallSiteBuildingId Building)[] buildings =
            [(hamlet, new(0, 0, 0)), (hamlet, new(0, 1, 0)), (hamlet, new(2, 0, 0)), (village, new(0, 0, 3))];
        Dictionary<string, ReadOnlyMemory<byte>> files = new(StringComparer.Ordinal);
        foreach ((DaggerfallSiteId site, DaggerfallSiteBuildingId building) in buildings)
            foreach ((string path, ReadOnlyMemory<byte> bytes) in AssembledWorldRun.EngineContent(world, site, building)) files[path] = bytes;
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        try
        {
            foreach ((DaggerfallSiteId site, DaggerfallSiteBuildingId building) in buildings)
            {
                DaggerfallWorldProfileKey interior = DaggerfallWorldProfileIds.Interior(site, building);
                WorldPoint marker = Assert.NotNull(world.Profiles.Require(interior).Project.PlayerPosition);
                WorldPoint entered = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
                Assert.True(host.Call(_ => run.Session.TryTransitionTo(interior)));
                Assert.Equal(interior, run.Session.Sites.ActiveProfile);
                WorldPoint landed = run.Session.State.PlayerControl.Position!.Value;
                output.WriteLine($"{interior.LogicalId}: marker {marker}, landed {landed}.");
                Assert.InRange(landed.Y - marker.Y, .7F, 1.1F);
                Steps(host, run, 3);
                AssertStanding(run, landed);
                host.Call(_ => run.Walk(30));
                WorldPoint walked = run.Session.State.PlayerControl.Position!.Value;
                output.WriteLine($"{interior.LogicalId}: walked to {walked}.");
                Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"Walking from {landed}, the player is at {walked} and not grounded.");
                Assert.InRange(walked.Y - marker.Y, .5F, 1.6F);
                AssertAccepted(run);

                Assert.True(host.Call(_ => run.Session.TryTransitionTo(island)));
                Assert.Equal(island, run.Session.Sites.ActiveProfile);
                // Leaving returns to the standing pose the player entered from, not raised again.
                WorldPoint outside = run.Session.State.PlayerControl.Position!.Value;
                WorldPoint returned = run.Session.Exterior.ExteriorSitePosition(outside);
                Assert.True(Vector3.Distance(entered.ToVector(), returned.ToVector()) < 1e-2F, $"Entered from {entered}, returned to {returned}.");
                Steps(host, run, 3);
                AssertStanding(run, outside);
                host.Call(_ => run.Walk(10));
                Assert.True(run.Session.State.PlayerControl.Motion.Grounded);
                AssertAccepted(run);
            }
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// The hold's start marker lies above its floor but lower than a standing capsule's centre. A new game stands on the
    /// floor there; no other location of the island window has a dungeon, so the island's own is then entered from the
    /// island with no entrance to return through (as after a recall, or a game that remembers none), and the player lands
    /// standing at the same start, walks without the Engine reporting the capsule inside the collision, and returns to
    /// the island at the standing pose they left rather than raised again.
    /// </summary>
    [Fact]
    public void A_dungeon_arrival_stands_on_its_floor_and_a_remembered_entrance_is_not_raised_again()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey island = DaggerfallWorldProfileIds.Exterior(PrivateersHold);
        DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = host.Call(engine => world.StartInHold(engine, files));
        try
        {
            WorldPoint start = Assert.NotNull(world.Profiles.Require(hold).Project.PlayerPosition);
            WorldPoint newGame = run.Session.State.PlayerControl.Position!.Value;
            output.WriteLine($"{hold.LogicalId}: start {start}, a new game stands at {newGame}.");
            Assert.Equal(start.X, newGame.X);
            Assert.Equal(start.Z, newGame.Z);
            Assert.True(newGame.Y > start.Y, $"A new game at {start} was not raised onto the hold's floor.");
            Steps(host, run, 3);
            AssertStanding(run, newGame);

            (DaggerfallSitePortal Portal, DurableIdentityReference _, EntityId Entity) exit = Assert.Single(run.Session.Sites.Projection.Portals.All);
            _ = host.Call(_ => run.Use(exit.Portal, exit.Entity));
            Assert.Equal(island, run.Session.Sites.ActiveProfile);
            Steps(host, run, 3);
            WorldPoint leftIsland = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            host.Call(_ => run.Session.Sites.ClearReturnDestination());
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(hold)));
            Assert.Equal(hold, run.Session.Sites.ActiveProfile);
            WorldPoint landed = run.Session.State.PlayerControl.Position!.Value;
            output.WriteLine($"{hold.LogicalId}: entered from the island at {landed}.");
            Assert.Equal(newGame, landed);
            Steps(host, run, 3);
            AssertStanding(run, landed);
            host.Call(_ => run.Walk(30));
            WorldPoint walked = run.Session.State.PlayerControl.Position!.Value;
            output.WriteLine($"{hold.LogicalId}: walked to {walked}.");
            Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"Walking from {landed}, the player is at {walked} and not grounded.");
            Assert.True(MathF.Abs(walked.Y - landed.Y) < .5F, $"Walking from {landed}, the player is at {walked}.");
            AssertAccepted(run);

            // Leaving returns through the remembered entrance: the pose left on the island is already a standing centre.
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(island)));
            Assert.Equal(island, run.Session.Sites.ActiveProfile);
            WorldPoint returned = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            output.WriteLine($"Left the island at {leftIsland}, returned to {returned}.");
            Assert.True(Vector3.Distance(leftIsland.ToVector(), returned.ToVector()) < 1e-2F, $"Left the island at {leftIsland}, returned to {returned}.");
            WorldPoint outside = run.Session.State.PlayerControl.Position!.Value;
            Steps(host, run, 3);
            AssertStanding(run, outside);
            AssertAccepted(run);
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// A new game's hold (actors, doors and moving action models) and an assembled building interior entered from it
    /// publish through the Engine, as does the hold again on returning.
    /// </summary>
    [Fact]
    public void The_hold_and_an_assembled_interior_publish_through_the_engine()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = world.Nearby(record => record.Kind == DaggerfallSiteKind.TownCity && record.Exterior is not null);
        DaggerfallWorldProfileKey exterior = DaggerfallWorldProfileIds.Exterior(city.Id);
        DaggerfallSiteBuildingId building = world.Profiles.Require(exterior).Doors
            .Select(door => door.ExteriorBuilding)
            .OfType<DaggerfallSiteBuildingId>()
            .First(candidate => world.Profiles.Contains(DaggerfallWorldProfileIds.Interior(city.Id, candidate)));
        DaggerfallWorldProfileKey interior = DaggerfallWorldProfileIds.Interior(city.Id, building);
        DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, city.Id, building);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = host.Call(engine => world.StartInHold(engine, files));
        try
        {
            Steps(host, run, 3);
            AssertAccepted(run);
            Assert.NotEmpty(run.Session.Sites.Projection.Motion.Visuals);

            int accepted = run.Graphics.AcceptedSnapshots;
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(interior)));
            Assert.Equal(interior, run.Session.Sites.ActiveProfile);
            Steps(host, run, 3);
            Assert.True(run.Graphics.AcceptedSnapshots > accepted);
            AssertAccepted(run);

            Assert.True(host.Call(_ => run.Session.TryTransitionTo(hold)));
            Assert.Equal(hold, run.Session.Sites.ActiveProfile);
            Steps(host, run, 3);
            AssertAccepted(run);
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// The playtested highland journey: The Crypts of Rlertim lie about 900 units up in the Dragontail Mountains. Its
    /// blocks stand on the flattened terrain tiles the donor lays them on, the traveller lands on the terrain at the
    /// location's edge (rather than at the location's height inside a hillside, falling for ever), the entrance is a
    /// short walk away, and the dungeon is entered and left again.
    /// </summary>
    [Fact]
    public void Travel_to_the_crypts_of_rlertim_lands_on_its_terrain_and_enters_and_leaves_its_dungeon()
    {
        AssembledWorld world = Shared.Value;
        HighlandJourney(world, world.Definitions.Locations.Records.Single(record => record.Name == "THe Crypts of Rlertim"));
    }

    /// <summary>The same journey to the highest other dungeon of the Dragontail Mountains whose entrance leads inside.</summary>
    [Fact]
    public void Travel_to_another_highland_dungeon_lands_on_its_terrain_and_enters_and_leaves_it()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord crypts = world.Definitions.Locations.Records.Single(record => record.Name == "THe Crypts of Rlertim");
        DaggerfallSiteRecord site = world.Definitions.Locations.Records
            .Where(record => record.Region == crypts.Region && record.Id != crypts.Id && record.Exterior is not null
                && world.Profiles.TryGet(DaggerfallWorldProfileIds.Exterior(record.Id), out DaggerfallSiteProfile exterior)
                && exterior.Portals.Any(portal => portal.DestinationLogicalProfile == DaggerfallWorldProfileIds.Dungeon(record.Id).LogicalId)
                && world.Profiles.Contains(DaggerfallWorldProfileIds.Dungeon(record.Id)))
            .OrderByDescending(record => world.Definitions.Terrain.GetHeight(record.MapPixelX, record.MapPixelY))
            .ThenBy(record => record.Id.Index)
            .First();
        HighlandJourney(world, site);
    }

    /// <summary>
    /// A player dropped beneath the terrain (the height field has nothing below it) is stood back on its surface above
    /// where they fell, rather than falling without end, and takes no fall damage for it.
    /// </summary>
    [Fact]
    public void A_player_beneath_the_terrain_is_stood_back_on_it()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord crypts = world.Definitions.Locations.Records.Single(record => record.Name == "THe Crypts of Rlertim");
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, crypts.Id);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        try
        {
            host.Call(_ => run.Travel(crypts));
            OnGround(host, run);
            Steps(host, run, 5);
            Assert.True(run.Session.State.PlayerControl.Motion.Grounded);
            WorldPoint stood = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            double health = run.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;

            WorldPoint local = run.Session.State.PlayerControl.Position!.Value;
            run.Session.State.PlayerControl.MoveTo(local.ToVector() - (Vector3.UnitY * 40F));
            Steps(host, run, 5);
            WorldPoint recovered = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            output.WriteLine($"Stood at {stood}; dropped 40 units beneath the terrain, recovered to {recovered}.");
            Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"Dropped beneath the terrain, the player is at {recovered} and not grounded.");
            Assert.True(MathF.Abs(recovered.Y - stood.Y) < .25F, $"Stood at {stood}, recovered to {recovered}.");
            Assert.True(Vector2.Distance(new(stood.X, stood.Z), new(recovered.X, recovered.Z)) < .25F, $"Stood at {stood}, recovered to {recovered}.");
            Assert.Equal(health, run.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);
            AssertAccepted(run);
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// Travels from the island to <paramref name="site"/>, checks the location and the arrival against its terrain, walks
    /// in at its dungeon entrance and comes back out.
    /// </summary>
    private void HighlandJourney(AssembledWorld world, DaggerfallSiteRecord site)
    {
        DaggerfallWorldProfileKey exterior = DaggerfallWorldProfileIds.Exterior(site.Id), dungeon = DaggerfallWorldProfileIds.Dungeon(site.Id);
        DaggerfallSiteExterior footprint = site.Exterior ?? throw new InvalidOperationException($"{site.Name} has no exterior.");
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, site.Id);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        try
        {
            host.Call(_ => run.Travel(site));
            OnGround(host, run);
            Assert.Equal(exterior, run.Session.Sites.ActiveProfile);

            // The location's frame lies over the tiles its blocks occupy in its map pixel, at the flattened terrain's height.
            DaggerfallTerrainSurface surface = DaggerfallTerrainSurfaceBuilder.Build(world.Definitions.Terrain, footprint.MapPixelX, footprint.MapPixelY,
                new DaggerfallTerrainLocationFlattening(footprint.MinX, footprint.MaxX, footprint.MinY, footprint.MaxY));
            Vector3 frame = run.Session.Exterior.ExteriorProfileFrameTranslation(exterior) - run.Session.Exterior.LocalCompensation;
            const float tile = DaggerfallTerrainSurfaceBuilder.SampleSpacing;
            Assert.Equal(footprint.TileOriginX * tile, frame.X, 1e-2F);
            Assert.Equal(-footprint.TileOriginY * tile, frame.Z, 1e-2F);
            float centreX = (footprint.TileOriginX + (footprint.Width * 8)) / 128F, centreZ = (footprint.TileOriginY + (footprint.Height * 8)) / 128F;
            float flattened = DaggerfallTerrainSurfaceBuilder.SampleWorldHeight(surface, centreX, centreZ);
            output.WriteLine($"{site.Name} ({site.Id}): frame {frame}, flattened terrain at the footprint's centre {flattened}.");
            Assert.True(frame.Y > 500F, $"{site.Name} is no highland location: its frame stands at {frame.Y}.");
            Assert.Equal(flattened, frame.Y, .05F);

            // The traveller stands on the terrain at the location's edge.
            WorldPoint local = run.Session.State.PlayerControl.Position!.Value;
            WorldPoint landed = run.Session.Exterior.ExteriorSitePosition(local);
            Vector3 cellLocal = local.ToVector() - run.Session.Exterior.LocalCompensation;
            float ground = DaggerfallTerrainSurfaceBuilder.SampleWorldHeight(surface, cellLocal.X / DaggerfallExteriorCellResidency.CellSize,
                -cellLocal.Z / DaggerfallExteriorCellResidency.CellSize);
            output.WriteLine($"Landed at {landed} in the location frame; the terrain there is {ground - frame.Y} above the frame.");
            Assert.InRange(cellLocal.Y - ground, .7F, 1.3F);
            Steps(host, run, 10);
            WorldPoint settled = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"Landed at {landed}, the player is at {settled} and not grounded.");
            Assert.True(MathF.Abs(settled.Y - landed.Y) < .25F, $"Landed at {landed}, the player settled at {settled}.");
            AssertAccepted(run);

            // The entrance is in the location the traveller landed at the edge of.
            DaggerfallSitePortal entrance = world.Profiles.Require(exterior).Portals
                .First(portal => portal.DestinationLogicalProfile == dungeon.LogicalId);
            float reach = MathF.Max(footprint.Width, footprint.Height) * 102.4F * 1.5F;
            float distance = Vector2.Distance(new(entrance.Position.X, entrance.Position.Z), new(settled.X, settled.Z));
            output.WriteLine($"The entrance at {entrance.Position} is {distance} units from the landing.");
            Assert.True(distance < reach, $"The entrance at {entrance.Position} is {distance} units from the landing at {settled}.");
            // And the traveller walks there over the ground, through the Engine's collision and around the walls in the way,
            // lining up a few metres out in front of the door, as a raised door is climbed to from the front, then to a metre in
            // front of it, and uses it from where they stopped: no step of the way is placed by the test.
            (DaggerfallSitePortal Portal, DurableIdentityReference _, EntityId Entity) door = run.Session.Sites.Projection.Portals.All
                .Single(value => value.Portal.Id == entrance.Id);
            Vector3 normal = Assert.NotNull(door.Portal.Normal), approach = door.Portal.Position.ToVector() + normal;
            bool reached = host.Call(_ => run.WalkAround(approach + (normal * 4F), 1F) && run.WalkAround(approach, .5F));
            Steps(host, run, 5);
            WorldPoint walked = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            float remaining = Vector2.Distance(new(door.Portal.Position.X, door.Portal.Position.Z),
                new(run.Session.State.PlayerControl.Position!.Value.X, run.Session.State.PlayerControl.Position!.Value.Z));
            output.WriteLine($"Walked from the landing at {settled} to {walked}, {remaining} units from the door.");
            Assert.True(reached, $"Walking from the landing at {settled}, the player stopped at {walked}, {remaining} units from the door.");
            Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"At the entrance, the player is at {walked} and not grounded.");
            AssertAccepted(run);

            WorldPoint outside = host.Call(_ => run.UseFromWhereStanding(door.Portal, door.Entity));
            Assert.Equal(dungeon, run.Session.Sites.ActiveProfile);
            WorldPoint inside = run.Session.State.PlayerControl.Position!.Value;
            Steps(host, run, 3);
            AssertStanding(run, inside);
            AssertAccepted(run);

            (DaggerfallSitePortal Portal, DurableIdentityReference _, EntityId Entity) exit = run.Session.Sites.Projection.Portals.All.First();
            _ = host.Call(_ => run.Use(exit.Portal, exit.Entity));
            Assert.Equal(exterior, run.Session.Sites.ActiveProfile);
            WorldPoint returned = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            // The pose left outside is where the player walked to and used the door from.
            Steps(host, run, 20);
            WorldPoint after = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
            output.WriteLine($"Left the location at {outside}, came back out at {returned} and stood at {after}.");
            Assert.True(Vector2.Distance(new(outside.X, outside.Z), new(returned.X, returned.Z)) < 1e-2F, $"Left at {outside}, returned to {returned}.");
            Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"Back outside at {returned}, the player is at {after} and not grounded.");
            Assert.InRange(returned.Y - after.Y, -.25F, 1.5F);
            AssertAccepted(run);
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// Daggerfall, a full eight-by-eight city, entered from the island: its blocks stand over their own map pixel's
    /// terrain, which the donor flattens and paints under the location, so the player stands on drawn ground at the
    /// terrain's height rather than over a neighbouring pixel's unflattened terrain. Standing still for hundreds of
    /// updates costs the same each update, creates no Engine resources and holds managed memory flat, and a player
    /// walking into a building's front and standing there stays grounded with no vertical motion.
    /// </summary>
    [Fact]
    public void Daggerfall_stands_on_its_own_ground_and_holds_its_update_cost_flat()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = world.Definitions.Locations.Records.Single(record => record.Name == "Daggerfall" && record.Kind == DaggerfallSiteKind.TownCity);
        DaggerfallSiteExterior exterior = city.Exterior!;
        Assert.Equal((8, 8), (exterior.Width, exterior.Height));
        DaggerfallWorldProfileKey key = DaggerfallWorldProfileIds.Exterior(city.Id);
        DaggerfallExteriorCellId cell = new(exterior.MapPixelX, exterior.MapPixelY);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, city.Id);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        try
        {
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(key)));
            run.Engine.RecordsPublishedHistory = false;
            Steps(host, run, 3);
            AssertAccepted(run);

            // The player and every one of the city's drawn meshes lie over the city's own terrain cell.
            WorldPoint player = run.Session.State.PlayerControl.Position!.Value;
            Assert.Equal(cell, run.Session.Exterior.CurrentExteriorCell());
            Vector3 corner = run.Session.Exterior.ActiveExteriorOrigin!.Value.LocalTranslation(cell);
            AppearanceFact[] meshes = [.. run.Graphics.LastSnapshot.Where(fact => fact.ObjectId >= DaggerfallPresentationObjectIds.WorldMesh(0, 0)
                && fact.ObjectId < DaggerfallPresentationObjectIds.WorldMesh(1, 0) && (fact.ObjectId & uint.MaxValue) < 1UL << 31)];
            Assert.Equal(world.Profiles.Require(key).Geometry.Meshes.Count, meshes.Length);
            Assert.All(meshes, mesh =>
            {
                Assert.InRange(mesh.Transform.Translation.X - corner.X, 0F, DaggerfallExteriorCellResidency.CellSize);
                Assert.InRange(corner.Z - mesh.Transform.Translation.Z, 0F, DaggerfallExteriorCellResidency.CellSize);
            });
            // The ground under the player is the flattened ground they stand on.
            DaggerfallTerrainSurface surface = DaggerfallTerrainSurfaceBuilder.ApplyLocationFlattening(
                DaggerfallTerrainSurfaceBuilder.Build(world.Definitions.Terrain, cell.X, cell.Y), DaggerfallLocationTerrainFrame.Flattening(exterior));
            float ground = corner.Y + DaggerfallTerrainSurfaceBuilder.SampleWorldHeight(surface,
                (player.X - corner.X) / DaggerfallExteriorCellResidency.CellSize, (corner.Z - player.Z) / DaggerfallExteriorCellResidency.CellSize);
            output.WriteLine($"Arrived at {player} over the city's cell at {corner}; ground {ground}.");
            Assert.InRange(player.Y - ground, .7F, 1.1F);

            // Each block's ground tiles lie under that block: the donor lays a block's tile (x, y) along the block's rows,
            // which run north (+Z in its left-handed frame) and which the right-handed content runs along -Z, so the terrain
            // tile under each tile's place in the content is the block's own source row.
            IReadOnlyList<DaggerfallExteriorTerrainTile> tiles = run.Session.Exterior.ExteriorTerrainTiles(cell);
            Assert.Equal(128 * 128, tiles.Count);
            Vector3 frame = run.Session.Exterior.ExteriorProfileFrameTranslation(key) - corner;
            const float tile = DaggerfallTerrainSurfaceBuilder.SampleSpacing;
            int laid = 0;
            foreach (DaggerfallSiteBlock block in exterior.Blocks)
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        int source = ((exterior.TileOriginY + (block.Y * 16) + y) * 128) + exterior.TileOriginX + (block.X * 16) + x;
                        if (!exterior.GroundTiles.Contains(source)) continue;
                        int column = (int)MathF.Floor((frame.X + (((block.X * 16) + x + .5F) * tile)) / tile);
                        int row = (int)MathF.Floor((-frame.Z + (((block.Y * 16) + y + .5F) * tile)) / tile);
                        byte bits = exterior.GroundTiles.At(source);
                        Assert.Equal(new DaggerfallExteriorTerrainTile(bits & 0x3F, (bits & 0x40) != 0, (bits & 0x80) != 0),
                            tiles[(row * 128) + column]);
                        laid++;
                    }
            output.WriteLine($"{laid} ground tiles of {exterior.Blocks.Count} blocks lie under their blocks.");
            Assert.True(laid > 64 * 128, $"Only {laid} ground tiles were laid under Daggerfall's blocks.");

            // Standing still in the city at night (no civilians walk): each update costs the same, once what an arrival
            // streams in has settled. The window's cells away from the player take their nature one a step
            // (DaggerfallExteriorEnvironment) and river water builds two map pixels an update (DaggerfallRiverWater), so
            // both are done within an update a window cell.
            int settling = 0;
            while (run.Session.Exterior.ExteriorEnvironment!.NatureWaiting || run.Session.RiverWaterBuilding)
            {
                Assert.True(++settling <= DaggerfallExteriorCellResidency.StreamingDimension * DaggerfallExteriorCellResidency.StreamingDimension,
                    $"Nature or river water about the arrival was still streaming in after {settling - 1} updates.");
                host.Call(_ => run.Step());
            }
            output.WriteLine($"Nature and river water about the arrival settled after {settling} updates.");
            int created = run.Graphics.CreatedResources;
            List<(double Milliseconds, long Managed)> buckets = [];
            for (int bucket = 0; bucket < 8; bucket++)
            {
                Stopwatch watch = Stopwatch.StartNew();
                Steps(host, run, 50);
                watch.Stop();
                buckets.Add((watch.Elapsed.TotalMilliseconds / 50, GC.GetTotalMemory(forceFullCollection: true)));
                output.WriteLine($"Updates {bucket * 50}-{bucket * 50 + 49}: {buckets[^1].Milliseconds:F1} ms each, managed {buckets[^1].Managed / (1024 * 1024)} MiB, "
                    + $"working set {Environment.WorkingSet / (1024 * 1024)} MiB, snapshot {run.Graphics.LastSnapshotObjects} objects.");
            }
            Assert.Equal(created, run.Graphics.CreatedResources);
            double early = (buckets[0].Milliseconds + buckets[1].Milliseconds) / 2, late = (buckets[^1].Milliseconds + buckets[^2].Milliseconds) / 2;
            Assert.True(late < (early * 2) + 2, $"Updates cost {early:F1} ms at first and {late:F1} ms after 400.");
            Assert.True(buckets[^1].Managed - buckets[0].Managed < 32L * 1024 * 1024,
                $"Managed memory grew from {buckets[0].Managed / (1024 * 1024)} to {buckets[^1].Managed / (1024 * 1024)} MiB standing still.");
            AssertStanding(run, player);

            // Pressed against building fronts and left standing, the player neither rises nor falls.
            foreach (DaggerfallSiteAnchor anchor in world.Profiles.Require(key).Anchors.Values
                .Where(anchor => anchor.Id.StartsWith("building/", StringComparison.Ordinal)).Take(6))
            {
                Assert.True(host.Call(_ => run.Session.Sites.TryRelocatePlayer(key, anchor with { YawRadians = anchor.YawRadians + MathF.PI })));
                host.Call(_ => run.Walk(40));
                Steps(host, run, 3);
                WorldPoint stood = run.Session.State.PlayerControl.Position!.Value;
                for (int step = 0; step < 60; step++)
                {
                    host.Call(_ => run.Step());
                    WorldPoint now = run.Session.State.PlayerControl.Position!.Value;
                    Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"Against {anchor.Id} the player left the ground at {now} after {step} still updates.");
                    Assert.True(MathF.Abs(now.Y - stood.Y) < 1e-3F, $"Against {anchor.Id} the player moved from {stood} to {now} after {step} still updates.");
                }
            }
            AssertAccepted(run);
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// The playtested complaint: a Daggerfall shop's door said "Locked." in the morning. Over the real Engine, the shop
    /// is shut before dawn and its door, named for the shop, admits the player once the shop's hours begin.
    /// </summary>
    [Fact]
    public void A_daggerfall_shop_is_shut_before_dawn_and_entered_by_day()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = world.Definitions.Locations.Records.Single(record => record.Name == "Daggerfall" && record.Kind == DaggerfallSiteKind.TownCity);
        DaggerfallWorldProfileKey key = DaggerfallWorldProfileIds.Exterior(city.Id);
        DaggerfallRdbDoorDefinition shop = world.Profiles.Require(key).Doors.First(door => door.ExteriorBuilding is { } building
            && city.Exterior!.Buildings[building].Source.BuildingType is 0 or 2 or 5 or 6 or 7 or 8 or 9 or 12 or 13
            && world.Profiles.Contains(DaggerfallWorldProfileIds.Interior(city.Id, building)));
        DaggerfallSiteBuildingId building = shop.ExteriorBuilding!.Value;
        DaggerfallWorldProfileKey interior = DaggerfallWorldProfileIds.Interior(city.Id, building);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, city.Id, building);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = OnGround(host, host.Call(engine => world.Start(engine, files)));
        try
        {
            Assert.True(host.Call(_ => run.Session.TryTransitionTo(key, DaggerfallLocationAssembly.StartAnchor)));
            OnGround(host, run);
            host.Call(_ => run.AdvanceToHour(4));
            Steps(host, run, 2);
            DaggerfallDoorView door = run.Session.Sites.Projection.Doors.Read(shop.Id);
            host.Call(_ => run.AimAt(door.Pose.Translation));
            OnGround(host, run);
            _ = host.Call(_ => run.UseFromHere(door.Entity));
            Assert.False(run.Session.ActivationPanel.View.Applied);
            Assert.StartsWith("Locked.", run.Session.ActivationPanel.View.Message);
            Assert.Equal(key, run.Session.Sites.ActiveProfile);

            host.Call(_ => run.AdvanceToHour(10));
            Steps(host, run, 2);
            door = run.Session.Sites.Projection.Doors.Read(shop.Id);
            host.Call(_ => run.AimAt(door.Pose.Translation));
            OnGround(host, run);
            _ = host.Call(_ => run.UseFromHere(door.Entity));
            Assert.True(run.Session.ActivationPanel.View.Applied, run.Session.ActivationPanel.View.Message);
            host.Call(_ => run.ContinueGreeting());
            Assert.Equal(interior, run.Session.Sites.ActiveProfile);
            Assert.Empty(run.Session.State.Crime.Incidents);
            Steps(host, run, 3);
            AssertAccepted(run);
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// The first building of the village beside the island, whose assembled interior is entered.
    /// </summary>
    private static (DaggerfallSiteId Site, DaggerfallSiteBuildingId Building) NeighbourBuilding(AssembledWorld world)
    {
        DaggerfallSiteId village = new(PrivateersHold.Region, 198);
        DaggerfallSiteBuildingId building = new(0, 0, 0);
        DaggerfallSiteRecord hold = world.Definitions.Locations.Records.Single(record => record.Id == PrivateersHold);
        DaggerfallSiteRecord record = world.Definitions.Locations.Records.Single(record => record.Id == village);
        Assert.InRange(Math.Abs(record.MapPixelX - hold.MapPixelX), 0, DaggerfallExteriorCellResidency.StreamingRadius);
        Assert.InRange(Math.Abs(record.MapPixelY - hold.MapPixelY), 0, DaggerfallExteriorCellResidency.StreamingRadius);
        Assert.Contains(world.Profiles.Require(DaggerfallWorldProfileIds.Exterior(village)).Doors, door => door.ExteriorBuilding == building);
        Assert.True(world.Profiles.Contains(DaggerfallWorldProfileIds.Interior(village, building)));
        return (village, building);
    }

    /// <summary>A static mesh of a location drawn under a resident neighbour's slot rather than the active location's.</summary>
    private static bool IsNeighbourMesh(ulong id) =>
        id >= DaggerfallPresentationObjectIds.WorldMesh(DaggerfallPresentationObjectIds.ActiveLocationSlot + 1, 0)
        && id < DaggerfallPresentationObjectIds.TransientVisualFloor
        && (id & uint.MaxValue) < 1UL << 31;

    /// <summary>Holds until the exterior ground stands, as the host's loading screen does: an Engine call at a time, tiles sampled on workers meanwhile.</summary>
    private static AssembledWorldRun OnGround(EngineTestHost host, AssembledWorldRun run)
    {
        System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
        while (!host.Call(_ => run.Session.AwaitArrivalGround().Done))
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(60), "The exterior ground never stood.");
            Thread.Sleep(5);
        }
        return run;
    }

    private static void Steps(EngineTestHost host, AssembledWorldRun run, int count)
    {
        OnGround(host, run);
        for (int step = 0; step < count; step++) host.Call(_ => run.Step());
    }

    /// <summary>The Engine accepted the update's complete snapshot, every object identity within its safe range.</summary>
    private static void AssertAccepted(AssembledWorldRun run)
    {
        Assert.True(run.Graphics.AcceptedSnapshots > 0);
        Assert.InRange(run.Graphics.LargestObjectId, 1UL, DaggerfallPresentationObjectIds.Maximum);
    }

    /// <summary>The player stands grounded on the real collision where they arrived, neither falling nor sunk into it.</summary>
    private static void AssertStanding(AssembledWorldRun run, WorldPoint landed)
    {
        WorldPoint now = run.Session.State.PlayerControl.Position!.Value;
        Assert.True(run.Session.State.PlayerControl.Motion.Grounded, $"Arrived at {landed}, the player is at {now} and not grounded.");
        Assert.True(MathF.Abs(now.Y - landed.Y) < .25F, $"Arrived at {landed}, the player settled at {now}.");
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealEnginePerformance
{
    public const string Name = "Real Engine performance";
}
