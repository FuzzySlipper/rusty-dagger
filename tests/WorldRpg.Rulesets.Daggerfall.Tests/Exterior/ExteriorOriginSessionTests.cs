using System.Numerics;
using System.Text.Json;
using System.Reflection;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Heightfields;
using Rusty.Engine.Testing;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class ExteriorOriginSessionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Native_collision_retains_its_relative_hit_after_the_session_origin_changes()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        // The town start's pose, authored on Charing's ground.
        DaggerfallSiteAnchor start = DaggerfallBaseContent.ReadNewGameStart(TestContentFiles.ReadCopy(TestData.PackPayload("daggerfall.town-start")),
            definitions.NewGame, "daggerfall.town-start").Start.Pose!;
        Dictionary<string, ReadOnlyMemory<byte>> files = PublishedUiArt(root)
            .ToDictionary(entry => entry.Path, entry => (ReadOnlyMemory<byte>)entry.Bytes);
        foreach ((string path, ReadOnlyMemory<byte> bytes) in PresentedFiles(root, exterior)) files[path] = bytes;
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        ISpatialService spatial = DispatchProxy.Create<ISpatialService, RecordingSpatial>();
        RecordingSpatial recorded = (RecordingSpatial)(object)spatial;
        DaggerfallSession session = null!;
        host.Call(engine =>
        {
            recorded.Inner = engine.Spatial;
            List<string> releases = [];
            EngineContextFake context = EngineContextFake.Create(engine.Content, spatial, new AppearanceFake(releases),
                worldOrigin: engine.WorldOrigin);
            session = DaggerfallSession.StartNew(context.Context, new(definitions, exterior, DaggerfallTuning.Defaults) { StartPose = start });
        });
        try
        {
        OnGround(host, session);
        // An arrival waits for the ground about it; the rest of the collider's reach streams in over the updates after.
        bool Reached(Vector3 offset)
        {
            Vector3 at = session.State.PlayerControl.Position!.Value.ToVector() + offset + Vector3.UnitY * 200F;
            return spatial.CastRay(new(recorded.Session!, at, -Vector3.UnitY, 400F, default, ReadOnlyMemory<SpatialEntityCollider>.Empty,
                ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<SpatialEntityCollider>.Empty)).Present;
        }
        System.Diagnostics.Stopwatch streaming = System.Diagnostics.Stopwatch.StartNew();
        while (!host.Call(_ => { session.AwaitArrivalGround(); return new[] { -50F, 0F, 50F }.All(along => Reached(new(412F, 0F, along)) && Reached(new(-412F, 0F, along)) && Reached(new(along, 0F, 412F)) && Reached(new(along, 0F, -412F))); }))
        {
            Assert.True(streaming.Elapsed < TimeSpan.FromSeconds(60), "The ground never reached its full extent.");
            Thread.Sleep(5);
        }
        host.Call(engine =>
        {
            Vector3 exteriorFrame = session.Exterior.ExteriorProfileFrameTranslation(exterior.ProfileKey);
            // Charing's sampled terrain height is deliberately not representable by the old
            // quarter-level placement field.  The location artifact and every source-owned pose
            // must therefore agree on this exact continuous frame.
            float quarterQuantized = MathF.Round(exteriorFrame.Y / .25F) * .25F;
            Assert.True(MathF.Abs(exteriorFrame.Y - quarterQuantized) > .001F,
                $"Charing's sampled location frame was quantized to {quarterQuantized} instead of retaining {exteriorFrame.Y}.");
            WorldPoint sourcePlayer = start.Position;
            WorldPoint livePlayer = session.State.PlayerControl.Position
                ?? throw new InvalidOperationException("Native Charing session has no live player position.");
            Assert.Equal(sourcePlayer.X + exteriorFrame.X, livePlayer.X, 3);
            // The town start names the ground, and a new game stands the player's capsule centre on it.
            Assert.InRange(livePlayer.Y - (sourcePlayer.Y + exteriorFrame.Y), .85F, 1F);
            Assert.Equal(sourcePlayer.Z + exteriorFrame.Z, livePlayer.Z, 3);

            Assert.NotEmpty(exterior.Doors);
            DaggerfallRdbDoorDefinition sourceDoor = exterior.Doors[0];
            DaggerfallDoorView liveDoor = session.Sites.Projection.Doors.Read(sourceDoor.Id);
            Assert.Equal(sourceDoor.Position.X + exteriorFrame.X, liveDoor.Pose.Translation.X, 3);
            Assert.Equal(sourceDoor.Position.Y + exteriorFrame.Y, liveDoor.Pose.Translation.Y, 3);
            Assert.Equal(sourceDoor.Position.Z + exteriorFrame.Z, liveDoor.Pose.Translation.Z, 3);

            // Probe the neighbouring map pixel the ground reaches into, clear of the location's own collision.
            // Every hit is the collider's, and it stands where the drawn surface does.
            DaggerfallExteriorCellResidencySave admitted = session.Exterior.CaptureExteriorResidency()
                ?? throw new InvalidOperationException("Native Charing session did not admit an exterior terrain window.");
            HashSet<DaggerfallExteriorCellId> locationCells = definitions.Locations.Records
                .Where(record => record.Exterior is not null)
                .Select(record => new DaggerfallExteriorCellId(record.Exterior!.MapPixelX, record.Exterior.MapPixelY))
                .ToHashSet();
            (int X, int Y) side = new (int X, int Y)[] { (1, 0), (-1, 0), (0, 1), (0, -1) }
                .First(step => !locationCells.Contains(new(admitted.Center.X + step.X, admitted.Center.Y + step.Y)));
            float size = DaggerfallExteriorCellResidency.CellSize, past = 6F;
            float edgeX = side.X > 0 ? size + past : side.X < 0 ? -past : livePlayer.X;
            float edgeZ = side.Y > 0 ? past : side.Y < 0 ? -size - past : livePlayer.Z;
            Vector3 cellCorner = admitted.WorldOrigin.LocalTranslation(admitted.Center);
            // On the cells' corners, a hair inside: there both the drawn ring and the collider are the ground function itself.
            float Corner(float at) => MathF.Round(at / (float)DaggerfallHorizonGround.FinestNearCellMetres) * (float)DaggerfallHorizonGround.FinestNearCellMetres;
            Vector3[] probes = [.. Enumerable.Range(-10, 21).Select(step => new Vector3(
                Corner(side.X != 0 ? cellCorner.X + edgeX : livePlayer.X + (step * 4.7F)), 0F,
                Corner(side.Y != 0 ? cellCorner.Z + edgeZ : livePlayer.Z + (step * 4.7F))))];
            DaggerfallHorizonGround function = new(definitions.Terrain, (x, y) => definitions.Grids.ClimateAtWorldPixel(x, y).Value,
                DaggerfallTuning.Defaults.Horizon, DaggerfallTuning.Defaults.Ground, session.Exterior.Locations);
            float Drawn(Vector3 corner)
            {
                HeightfieldTileSamples samples = (HeightfieldTileSamples)Activator.CreateInstance(typeof(HeightfieldTileSamples),
                    BindingFlags.NonPublic | BindingFlags.Instance, null, [new HeightfieldTileRequest(1, 0, 0, 0, 0, corner.X, corner.Z, DaggerfallHorizonGround.FinestNearCellMetres)], null)!;
                function.SampleHeights(samples.Tile, samples, admitted.Origin.X * (double)size, admitted.Origin.Y * (double)size);
                return samples.Height(0, 0);
            }
            float worst = 0F;
            foreach (Vector3 probe in probes)
            {
                float drawn = Drawn(probe);
                SpatialHit ground = Hit(new(probe.X + .005F, drawn + 20F, probe.Z + .005F), 50F);
                Assert.True(ground.Present, $"No ground at {probe}, drawn at {drawn}.");
                worst = MathF.Max(worst, MathF.Abs(ground.Point.Y - drawn));
            }
            output.WriteLine($"Collision against the drawn ground: {worst} m at worst.");
            Assert.InRange(worst, 0F, .02F);

            Vector3 ray = exterior.Doors[0].Position + exteriorFrame + Vector3.UnitY * 20f;
            SpatialHit Hit(Vector3 point, float distance = 100F) => spatial.CastRay(new(recorded.Session!, point, -Vector3.UnitY, distance,
                default, ReadOnlyMemory<SpatialEntityCollider>.Empty, ReadOnlyMemory<ulong>.Empty,
                ReadOnlyMemory<SpatialEntityCollider>.Empty));
            SpatialHit before = Hit(ray);
            Assert.True(before.Present);
            DaggerfallSiteSpatialPart part = exterior.Geometry.Spatial[0];
            var artifact = EngineBinaryContent.ReadSpatial(files[part.Path].Span);
            var cell = artifact.Cells.First(cell => cell.Walkable);
            Vector3 routePoint = exteriorFrame + new Vector3((float)((cell.Column + part.ColumnOffset + .5) * artifact.Config[0]),
                (float)cell.SupportHeight, (float)((cell.Row + part.RowOffset + .5) * artifact.Config[0]));
            NavigationStepResult beforeRoute = spatial.EvaluateNavigationStep(new(recorded.Session!,
                routePoint, routePoint, 1f, 1000));
            Assert.Equal(NavigationPathOutcome.Reached, beforeRoute.Outcome);
            SpatialHit cityFloor = Hit(routePoint + Vector3.UnitY * .5F, 1F);
            Assert.True(cityFloor.Present);
            Assert.Equal(routePoint.X, cityFloor.Point.X, 2);
            Assert.Equal(routePoint.Y, cityFloor.Point.Y, 2);
            Assert.Equal(routePoint.Z, cityFloor.Point.Z, 2);

            // Advance only the calendar: this admits the real Charing source population without
            // running a movement step, so its first actor pose remains an exact source-frame fact.
            session.AdvanceElapsedTime(8 * 60 * 60);
            DaggerfallNpc[] civilians = [.. session.State.Npcs.All.Where(npc =>
                npc.StableKey.StartsWith("population/", StringComparison.Ordinal))];
            Assert.NotEmpty(civilians);
            DaggerfallNpc civilian = civilians[0];
            DaggerfallPopulationPlacement sourcePopulation = Assert.Single(exterior.Population,
                placement => placement.Id == civilian.StableKey);
            Assert.True(session.State.Actors.TryGet(civilian.DurableId, out ActorState? civilianActor));
            Assert.Equal(sourcePopulation.Position.X + exteriorFrame.X, civilianActor!.Position.X, 3);
            Assert.Equal(sourcePopulation.Position.Y + exteriorFrame.Y, civilianActor.Position.Y, 3);
            Assert.Equal(sourcePopulation.Position.Z + exteriorFrame.Z, civilianActor.Position.Z, 3);

            session.State.PlayerControl.MoveTo(new Vector3(1000f, 1f, 5f));
            long actor = session.SpawnActor("rat", new ActorPose(new WorldPoint(1002f, 1f, 5f), 0f));
            // The rat stands on the open ground over where it was placed; the rebase keeps it where it stands beside the player.
            Vector3 apart = session.State.Actors.Get(actor).Position.ToVector() - session.State.PlayerControl.Position!.Value.ToVector();
            session.Exterior.RebaseExteriorIfNeeded();
            Vector3 delta = session.Exterior.LocalCompensation;
            Assert.NotEqual(Vector3.Zero, delta);
            SpatialHit after = Hit(ray + delta);
            Assert.True(after.Present);
            Assert.Equal(before.Distance, after.Distance, 3);
            Assert.Equal(before.Point.X + delta.X, after.Point.X, 3);
            Assert.Equal(before.Point.Z + delta.Z, after.Point.Z, 3);
            NavigationStepResult afterRoute = spatial.EvaluateNavigationStep(new(recorded.Session!,
                routePoint + delta, routePoint + delta, 1f, 1000));
            Assert.Equal(beforeRoute.Outcome, afterRoute.Outcome);
            Vector3 stillApart = session.State.Actors.Get(actor).Position.ToVector() - session.State.PlayerControl.Position!.Value.ToVector();
            Assert.Equal(2f, apart.X, 3);
            Assert.Equal(apart.X, stillApart.X, 3);
            Assert.Equal(apart.Y, stillApart.Y, 2);
            Assert.Equal(apart.Z, stillApart.Z, 3);
            // The collider moved with the rest of the session's collision.
            float drawnHere = Drawn(probes[10]);
            SpatialHit rebasedGround = Hit(new(probes[10].X + delta.X + .005F, drawnHere + delta.Y + 20F, probes[10].Z + delta.Z + .005F), 50F);
            Assert.True(rebasedGround.Present);
            Assert.InRange(MathF.Abs(rebasedGround.Point.Y - delta.Y - drawnHere), 0F, .02F);
            WorldOriginReadout native = engine.WorldOrigin.Read(new(recorded.Session!));
            Assert.Equal(-delta.X, native.CellX);
            Assert.Equal(-delta.Z, native.CellZ);
        });
        }
        finally
        {
            host.Call(_ => session.Dispose());
        }
    }

    /// <summary>Holds until the exterior ground stands, as the host's loading screen does: an Engine call at a time, tiles sampled on workers meanwhile.</summary>
    private static void OnGround(EngineTestHost host, DaggerfallSession session)
    {
        System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
        while (!host.Call(_ => session.AwaitArrivalGround().Done))
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(60), "The exterior ground never stood.");
            Thread.Sleep(5);
        }
    }

    private class RecordingSpatial : DispatchProxy
    {
        internal ISpatialService Inner { get; set; } = null!;
        internal SpatialSession? Session { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            object? result = method!.Invoke(Inner, arguments);
            if (method.Name == nameof(ISpatialService.CreateSession)) Session = (SpatialSession)result!;
            return result;
        }
    }

    [Fact]
    public void Admitted_movement_rebases_actors_doors_ground_and_presentation_and_restores_once()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteProfile interior = Assembled(DaggerfallWorldProfileIds.Interior(Charing, new(1, 1, 0)));
        DaggerfallSiteProfiles profiles = new([exterior, interior]);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        PopulateContent(content, interior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        spatial.KeepPosition = true;
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance);
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted,
            new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        RulesetSavePayload save;
        long actorId;
        long npcId;
        WorldPoint npcPosition = new(1003, 1, 5);
        WorldPoint actorPosition = new(1002, 1, 5);
        WorldPoint playerPosition = new(1000, 1, 5);
        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context,
            new(definitions, exterior, DaggerfallTuning.Defaults, identity) { Profiles = profiles }))
        {
            session.Update(new ProductUpdate(OuterUpdate(1), []));
            actorId = session.SpawnActor("rat", new ActorPose(actorPosition, .3f));
            var address = exterior.BillboardSprites.Keys.First(value => value != (216, 0));
            npcId = session.State.Npcs.RegisterStable(DaggerfallNpcKind.Questor, "origin-npc",
                new(exterior.Site!.Value.Region, definitions.Locations.Records.Single(site => site.Id == exterior.Site).Name, "origin"),
                new("Breton", "Female", address.Archive, address.Record, 1, 0), "quest person", ["talk"]);
            session.State.Npcs.Place(npcId, exterior.ProfileKey, npcPosition);
            session.ReconcileNpcProjection();
            WorldPoint npcBeforeRebase = session.State.Actors.Get(npcId).Position;
            session.State.Actors.Store.Set(session.State.Actors.Get(actorId).Actor.Entity, EngineComponentTypes.CharacterMotion,
                session.State.Actors.Store.Get(session.State.Actors.Get(actorId).Actor.Entity, EngineComponentTypes.CharacterMotion)
                    with { SupportPreviousTranslation = actorPosition.ToVector() });
            session.State.PlayerControl.MoveTo(playerPosition.ToVector());
            session.State.PlayerControl.Motion = session.State.PlayerControl.Motion with
            {
                SupportPreviousTranslation = new(1000, 0, 5), TetherAnchorPoint = new(1001, 3, 6),
            };
            DaggerfallInventoryPresentation inventory = new(new(session.State.Inventory, session.State.Equipment, definitions),
                definitions, new Dictionary<string, string>());
            InventoryPresentation rows = inventory.Read();
            InventoryItemPresentation gold = rows.Items.First(row => row.Definition == "gold-piece");
            session.PublishInitial();
            AppearanceFact worldBeforeHorizontalRebaseFact = Assert.Single(appearance.Snapshots.Last(),
                fact => fact.ObjectId == DaggerfallPresentationObjectIds.WorldMesh(DaggerfallPresentationObjectIds.ActiveLocationSlot, 0));
            Vector3 worldBeforeHorizontalRebase = new(
                worldBeforeHorizontalRebaseFact.Transform.Translation.X,
                worldBeforeHorizontalRebaseFact.Transform.Translation.Y,
                worldBeforeHorizontalRebaseFact.Transform.Translation.Z);
            session.Update(new ProductUpdate(OuterUpdate(2), [Ui(JsonSerializer.Serialize(new
            {
                action = "inventory-drop", revision = engine.PublishedNested("inventory", "revision"), item = gold.Key, amount = 1,
            }))]));
            Assert.Single(DaggerfallSavePayload.Read(session.CaptureSave()).GroundContainers);
            session.Update(new ProductUpdate(OuterUpdate(3), []));
            // The admitted Charing frame itself crosses the vertical origin threshold during the
            // first update; the explicit move above then contributes the horizontal commit.
            Assert.Equal(2, engine.OriginCommits.Count);
            WorldOriginCommitReceipt commit = engine.OriginCommits[^1];
            Vector3 delta = commit.LocalDelta;
            Assert.NotEqual(Vector3.Zero, delta);
            Assert.Equal(playerPosition.ToVector() + delta, session.State.PlayerControl.Position!.Value.ToVector());
            Assert.Equal(actorPosition.ToVector() + delta, session.State.Actors.Get(actorId).Position.ToVector());
            // The Engine EntityOriginRebaser moved the questor ActorState's Transform and the
            // actor's stored character motion in the same commit; no global position outlives it.
            Assert.Equal(npcBeforeRebase.ToVector() + delta,
                session.State.Actors.Get(npcId).Position.ToVector());
            Assert.Equal(actorPosition.ToVector() + delta, session.State.Actors.Store.Get(
                session.State.Actors.Get(actorId).Actor.Entity, EngineComponentTypes.CharacterMotion).SupportPreviousTranslation);
            Assert.Empty(session.State.Actors.Store.Query(DaggerfallExteriorWorld.GlobalPositions));
            Vector3 activeDoorProfile = session.Exterior.LocalToProfile(
                session.Sites.Projection.Doors.Read(exterior.Doors[0].Id).Pose.Translation);
            Assert.Equal(exterior.Doors[0].Position.X, activeDoorProfile.X, 3);
            Assert.Equal(exterior.Doors[0].Position.Y, activeDoorProfile.Y, 3);
            Assert.Equal(exterior.Doors[0].Position.Z, activeDoorProfile.Z, 3);
            Vector3 worldAfterHorizontalRebase = Assert.Single(appearance.Snapshots.Last(),
                fact => fact.ObjectId == DaggerfallPresentationObjectIds.WorldMesh(DaggerfallPresentationObjectIds.ActiveLocationSlot, 0)).Transform.Translation;
            Assert.Equal(worldBeforeHorizontalRebase.X + delta.X, worldAfterHorizontalRebase.X, 3);
            Assert.Equal(worldBeforeHorizontalRebase.Y + delta.Y, worldAfterHorizontalRebase.Y, 3);
            Assert.Equal(worldBeforeHorizontalRebase.Z + delta.Z, worldAfterHorizontalRebase.Z, 3);
            Assert.Equal(new Vector3(1001, 3, 6) + delta, session.State.PlayerControl.Motion.TetherAnchorPoint);
            save = session.CaptureSave();
            DaggerfallSavePayload captured = DaggerfallSavePayload.Read(save);
            // The save carries the Engine origin cell read back from WorldOrigin, not a product copy.
            Assert.Equal(-(long)delta.X, captured.ExteriorResidency!.Value.EngineOriginCellX);
            Assert.Equal(engine.OriginCommits[^1].OriginAfterCellX, captured.ExteriorResidency!.Value.EngineOriginCellX);
            Assert.Equal(playerPosition.ToVector() + delta,
                new Vector3(captured.Player.X, captured.Player.Y, captured.Player.Z));
            DaggerfallDynamicActorSave capturedActor = Assert.Single(captured.ActiveDynamicActors(exterior.ProfileKey),
                actor => actor.EntityId == actorId);
            Assert.Equal(actorPosition.ToVector() + delta,
                new Vector3(capturedActor.X, capturedActor.Y, capturedActor.Z));
            Assert.Equal(playerPosition.X + delta.X, captured.GroundContainers[0].X);
        }
        List<string> restoredReleases = [];
        ContentFake restoredContent = new(restoredReleases);
        PopulateContent(restoredContent, exterior);
        PopulateContent(restoredContent, interior);
        SpatialFake restoredSpatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, restoredReleases);
        EngineContextFake restoredEngine = EngineContextFake.Create(restoredContent, restoredSpatial.Service,
            new AppearanceFake(restoredReleases));
        using DaggerfallSession restored = DaggerfallSession.Restore(restoredEngine.Context,
            new(definitions, exterior, DaggerfallTuning.Defaults, identity) { Profiles = profiles }, save);
        DaggerfallSavePayload savedPayload = DaggerfallSavePayload.Read(save);
        Assert.Equal(new Vector3(savedPayload.Player.X, savedPayload.Player.Y, savedPayload.Player.Z),
            restored.State.PlayerControl.Position!.Value.ToVector());
        DaggerfallDynamicActorSave savedActor = Assert.Single(savedPayload.ActiveDynamicActors(exterior.ProfileKey),
            actor => actor.EntityId == actorId);
        Assert.Equal(new Vector3(savedActor.X, savedActor.Y, savedActor.Z),
            restored.State.Actors.Get(actorId).Position.ToVector());
        // Placed questors are canonical ActorStates; their restored local coordinates match
        // Charing's admitted continuous terrain frame and saved origin compensation.
        WorldPoint expectedNpcLocal = restored.Exterior.ProfileToLocal(npcPosition);
        Vector3 restoredNpcLocal = restored.State.Actors.Get(npcId).Position.ToVector();
        Assert.Equal(expectedNpcLocal.ToVector(), restoredNpcLocal);
        Assert.Equal(restoredNpcLocal,
            restored.Dialogue.NpcTargets().Single(target => target.Identity.Value == (ulong)npcId).Position.ToVector());
        Vector3 restoredNpcProfile = restored.Exterior.LocalToProfile(restoredNpcLocal);
        Assert.Equal(npcPosition.X, restoredNpcProfile.X, 3);
        Assert.Equal(npcPosition.Y, restoredNpcProfile.Y, 3);
        Assert.Equal(npcPosition.Z, restoredNpcProfile.Z, 3);
        Vector3 restoredDoorProfile = restored.Exterior.LocalToProfile(
            restored.Sites.Projection.Doors.Read(exterior.Doors[0].Id).Pose.Translation);
        Assert.Equal(exterior.Doors[0].Position.X, restoredDoorProfile.X, 3);
        Assert.Equal(exterior.Doors[0].Position.Y, restoredDoorProfile.Y, 3);
        Assert.Equal(exterior.Doors[0].Position.Z, restoredDoorProfile.Z, 3);
        // The explicit test poses are local after exterior admission.  Leaving the exterior
        // normalizes the Engine origin before the source return pose and detached actor delta are
        // captured. Both remove the admitted terrain frame and store the canonical profile pose, so a
        // return belongs to the departed profile whichever town anchored the window.
        Vector3 restoredPlayerLocal = restored.State.PlayerControl.Position!.Value.ToVector();
        Vector3 expectedPlayerProfile = restored.Exterior.LocalToProfile(restoredPlayerLocal);
        Vector3 expectedReturnPlayer = expectedPlayerProfile;
        // A dropped pile keeps the origin-normalized local frame rather than the profile frame. It was let go the tuning's
        // drop height above where the player stands and is kept where its body rests, which these fake dynamics never move.
        Vector3 expectedGround = restoredPlayerLocal - restored.Exterior.LocalCompensation
            + (Vector3.UnitY * DaggerfallTuning.Defaults.LooseItems.DropHeight);
        Vector3 expectedActorProfile = restored.Exterior.LocalToProfile(
            restored.State.Actors.Get(actorId).Position.ToVector());
        Assert.True(restored.TryTransitionTo(interior.ProfileKey));
        DaggerfallSavePayload inside = DaggerfallSavePayload.Read(restored.CaptureSave());
        DaggerfallSiteReturnPoseSave returnPose = inside.Site.ReturnPose!;
        Assert.Equal(expectedReturnPlayer.X, returnPose.X, 3);
        Assert.Equal(expectedReturnPlayer.Y, returnPose.Y, 3);
        Assert.Equal(expectedReturnPlayer.Z, returnPose.Z, 3);
        ActorLedgerEntry insideActor = Assert.Single(inside.ActorLedger,
            entry => entry.DurableId == actorId && entry.Location is { Kind: ActorLocationKind.AtSite, Detached: true });
        Assert.Equal(expectedActorProfile.X, insideActor.Pose!.X, 3);
        Assert.Equal(expectedActorProfile.Y, insideActor.Pose.Y, 3);
        Assert.Equal(expectedActorProfile.Z, insideActor.Pose.Z, 3);
        // The interior also admits its own property storage; the dropped pile is the exterior one.
        DaggerfallGroundContainerSave insideGround = Assert.Single(inside.GroundContainers,
            ground => ground.Profile.Require() == exterior.ProfileKey);
        Assert.Equal(expectedGround.X, insideGround.X, 3);
        Assert.Equal(expectedGround.Y, insideGround.Y, 3);
        Assert.Equal(expectedGround.Z, insideGround.Z, 3);
        DurableIdentityReference actorIdentity = new(DurableIdentityKind.Actor, checked((ulong)actorId));
        Assert.Equal(DurableEntityResolution.Unloaded,
            restored.State.Actors.Entities.Classify(actorIdentity, restored.State.Npcs.Identities!));

        // Saving inside the destination must retain the boundary site's issued identity without
        // a native entity. A fresh session distinguishes it from an ID the session never issued.
        List<string> insideReleases = [];
        ContentFake insideContent = new(insideReleases);
        PopulateContent(insideContent, exterior);
        PopulateContent(insideContent, interior);
        SpatialFake insideSpatial = SpatialFake.Create(interior.Geometry.Spatial[0].Sha256, insideReleases);
        EngineContextFake insideEngine = EngineContextFake.Create(insideContent, insideSpatial.Service,
            new AppearanceFake(insideReleases));
        using DaggerfallSession fromInside = DaggerfallSession.Restore(insideEngine.Context,
            new(definitions, exterior, DaggerfallTuning.Defaults, identity) { Profiles = profiles }, restored.CaptureSave());
        Assert.Equal(DurableEntityResolution.Unloaded,
            fromInside.State.Actors.Entities.Classify(actorIdentity, fromInside.State.Npcs.Identities!));
        Assert.Equal(DurableEntityResolution.NeverIssued,
            fromInside.State.Actors.Entities.Classify(new(DurableIdentityKind.Actor, ulong.MaxValue), fromInside.State.Npcs.Identities!));
        Assert.True(fromInside.TryTransitionTo(exterior.ProfileKey));
        Assert.Equal(DurableEntityResolution.Materialized,
            fromInside.State.Actors.Entities.Classify(actorIdentity, fromInside.State.Npcs.Identities!));
        WorldPoint savedActorProfile = new(insideActor.Pose!.X, insideActor.Pose.Y, insideActor.Pose.Z);
        WorldPoint fromInsideActorPosition = fromInside.Exterior.ProfileToLocal(savedActorProfile);
        Assert.Equal(fromInsideActorPosition.X, fromInside.State.Actors.Get(actorId).Position.X, 3);
        Assert.Equal(fromInsideActorPosition.Y, fromInside.State.Actors.Get(actorId).Position.Y, 3);
        Assert.Equal(fromInsideActorPosition.Z, fromInside.State.Actors.Get(actorId).Position.Z, 3);
        Assert.Single(fromInside.DynamicActors, actor => actor.Key == actorId);
        Vector3 fromInsidePlayerProfile = fromInside.Exterior.LocalToProfile(fromInside.State.PlayerControl.Position!.Value.ToVector());
        Assert.Equal(returnPose.X, fromInsidePlayerProfile.X, 3);
        Assert.Equal(returnPose.Y, fromInsidePlayerProfile.Y, 3);
        Assert.Equal(returnPose.Z, fromInsidePlayerProfile.Z, 3);
        Assert.True(restored.TryTransitionTo(exterior.ProfileKey));
        WorldPoint restoredActorPosition = restored.Exterior.ProfileToLocal(savedActorProfile);
        Assert.Equal(restoredActorPosition.X, restored.State.Actors.Get(actorId).Position.X, 3);
        Assert.Equal(restoredActorPosition.Y, restored.State.Actors.Get(actorId).Position.Y, 3);
        Vector3 restoredPlayerProfile = restored.Exterior.LocalToProfile(
            restored.State.PlayerControl.Position!.Value.ToVector());
        Assert.Equal(returnPose.X, restoredPlayerProfile.X, 3);
        Assert.Equal(returnPose.Y, restoredPlayerProfile.Y, 3);
        Assert.Equal(returnPose.Z, restoredPlayerProfile.Z, 3);
        Assert.Equal(expectedPlayerProfile.X, restoredPlayerProfile.X, 3);
        Assert.Equal(expectedPlayerProfile.Y, restoredPlayerProfile.Y, 3);
        Assert.Equal(expectedPlayerProfile.Z, restoredPlayerProfile.Z, 3);
        Assert.Equal(Vector3.Zero, restored.Exterior.LocalCompensation);
    }

    [Fact]
    public void Session_rebase_keeps_pending_encounter_local_through_save_restore()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        var composition = new DaggerfallSessionComposition(definitions, exterior, DaggerfallTuning.Defaults);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        session.State.PlayerControl.MoveTo(new Vector3(1000, 1, 5));
        session.State.PlayerControl.YawRadians = .3f;
        var encounter = session.WorldEncounters.Queue(new(DaggerfallEncounterContext.WildernessDay, 1, Climate: 224));
        Assert.NotNull(encounter.ActorDefinition);
        session.Exterior.RebaseExteriorIfNeeded();
        Vector3 delta = session.Exterior.LocalCompensation;
        RulesetSavePayload saved = session.CaptureSave();
        var payload = DaggerfallSavePayload.Read(saved);
        Assert.Equal(encounter.Pose.Position.ToVector() + delta, Assert.Single(payload.Encounters.Pending).Pose.Position.ToVector());
        Assert.Equal(.3f, Assert.Single(payload.Encounters.Pending).Pose.HeadingYawRadians);
        Assert.Null(Assert.Single(payload.Encounters.Pending).SpawnedActorId);
        List<string> restoredReleases = [];
        ContentFake restoredContent = new(restoredReleases);
        PopulateContent(restoredContent, exterior);
        SpatialFake restoredSpatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, restoredReleases);
        restoredSpatial.KeepPosition = true;
        EngineContextFake restoredEngine = EngineContextFake.Create(restoredContent, restoredSpatial.Service,
            new AppearanceFake(restoredReleases));
        using DaggerfallSession restored = DaggerfallSession.Restore(restoredEngine.Context, composition, saved);
        float floorY = restored.State.PlayerControl.Position!.Value.Y;
        restoredSpatial.FloorHit = request => request.Direction.Y < -.99f
            ? new SpatialHit { Present = true, Kind = SpatialHitKind.StaticMesh, Normal = Vector3.UnitY, Point = request.Origin with { Y = floorY } }
            : default;
        restored.Update(new ProductUpdate(OuterUpdate(1), []));
        DaggerfallSavePayload afterMaterialize = DaggerfallSavePayload.Read(restored.CaptureSave());
        Assert.Empty(afterMaterialize.Encounters.Pending);
        long spawnedActorId = Assert.Single(afterMaterialize.ActiveDynamicActors(exterior.ProfileKey),
            actor => actor.Definition == encounter.ActorDefinition).EntityId;
        // The foe is placed around the restored player in the same local frame, at the donor's distances,
        // rather than in a frame the rebase left behind.
        WorldPoint live = restored.State.Actors.Get(spawnedActorId).Position;
        WorldPoint player = restored.State.PlayerControl.Position!.Value;
        float horizontal = Vector2.Distance(new(live.X, live.Z), new(player.X, player.Z));
        Assert.InRange(horizontal, DaggerfallEncounterPolicy.MinimumSpawnDistance(DaggerfallEncounterContext.WildernessDay) - .01f,
            DaggerfallEncounterPolicy.MaximumSpawnDistance);
    }

    [Fact]
    public void A_rebasing_step_leaves_the_water_trigger_rows_in_the_new_frame_for_actor_navigation()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context,
            new DaggerfallSessionComposition(definitions, exterior, DaggerfallTuning.Defaults));
        session.State.PlayerControl.MoveTo(new Vector3(1000, 1, 5));

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // The step moved the origin under the player, so every water volume now sits in a new frame.
        Assert.NotEqual(Vector3.Zero, session.Exterior.LocalCompensation);
        CharacterWaterVolume[] water = session.Exterior.CharacterEnvironment(session.State.PlayerControl.Motion).WaterVolumes.ToArray();
        Assert.NotEmpty(water);
        // Actor navigation asks the Engine's trigger rows whether an actor is in water; those rows are
        // the volumes as they now stand, not as they stood before the origin moved.
        foreach (CharacterWaterVolume volume in water)
        {
            SpatialEntityCollider row = spatial.TriggerRows[volume.Trigger];
            Assert.Equal(volume.Minimum, row.Min);
            Assert.Equal(volume.Maximum, row.Max);
        }
    }

    [Theory]
    [InlineData(1, 0, 999, null)]
    [InlineData(-1, 0, 0, null)]
    [InlineData(0, 1, null, 499)]
    [InlineData(0, -1, null, 0)]
    public void A_teleport_past_a_map_edge_stops_at_the_world_edge_and_the_session_runs_on(
        int east, int south, int? edgeX, int? edgeY)
    {
        (DaggerfallSession session, SpatialFake _) = EdgeSession();
        using (session)
        {
            float cell = DaggerfallExteriorCellResidency.CellSize;
            WorldPoint start = session.State.PlayerControl.Position!.Value;
            Assert.True(session.Commands<IDeveloperPlacementCommands>().Teleport(start.X + (east * 1100 * cell), start.Y, start.Z + (south * 600 * cell), force: true).Succeeded);

            for (ulong step = 1; step <= 3; step++) session.Update(new ProductUpdate(OuterUpdate(step), []));

            DaggerfallExteriorCellId reached = session.Exterior.CurrentExteriorCell();
            if (edgeX is { } x) Assert.Equal(x, reached.X);
            if (edgeY is { } y) Assert.Equal(y, reached.Y);
        }
    }

    [Fact]
    public void A_player_walking_into_the_world_edge_stops_there_and_slides_along_it()
    {
        (DaggerfallSession session, SpatialFake spatial) = EdgeSession();
        using (session)
        {
            float cell = DaggerfallExteriorCellResidency.CellSize;
            WorldPoint start = session.State.PlayerControl.Position!.Value;
            Assert.True(session.Commands<IDeveloperPlacementCommands>().Teleport(start.X + (1100 * cell), start.Y, start.Z, force: true).Succeeded);
            spatial.StepResult = (request, result) => result with
            {
                Transform = result.Transform with { Translation = request.Position + new Vector3(3F, 0F, 2F) },
            };
            session.Update(new ProductUpdate(OuterUpdate(1), []));
            Vector3 before = Global(session);

            for (ulong step = 2; step <= 6; step++) session.Update(new ProductUpdate(OuterUpdate(step), []));

            Vector3 after = Global(session);
            Assert.Equal(before.X, after.X, 2);
            Assert.Equal(before.Z + 10F, after.Z, 2);
            Assert.Equal(999, session.Exterior.CurrentExteriorCell().X);
        }

        static Vector3 Global(DaggerfallSession session) =>
            session.State.PlayerControl.Position!.Value.ToVector() - session.Exterior.LocalCompensation;
    }

    [Fact]
    public void The_native_character_keeps_stepping_when_the_world_edge_holds_it_back()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        Dictionary<string, ReadOnlyMemory<byte>> files = PublishedUiArt(root)
            .ToDictionary(entry => entry.Path, entry => (ReadOnlyMemory<byte>)entry.Bytes);
        foreach ((string path, ReadOnlyMemory<byte> bytes) in PresentedFiles(root, exterior)) files[path] = bytes;
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        DaggerfallSession session = null!;
        host.Call(engine =>
        {
            List<string> releases = [];
            EngineContextFake context = EngineContextFake.Create(engine.Content, engine.Spatial, new AppearanceFake(releases),
                worldOrigin: engine.WorldOrigin);
            session = DaggerfallSession.StartNew(context.Context, new(definitions, exterior, DaggerfallTuning.Defaults));
        });
        try
        {
            OnGround(host, session);
            float cell = DaggerfallExteriorCellResidency.CellSize;
            host.Call(_ =>
            {
                WorldPoint start = session.State.PlayerControl.Position!.Value;
                Assert.True(session.Commands<IDeveloperPlacementCommands>().Teleport(start.X + (1100 * cell), start.Y, start.Z, force: true).Succeeded);
            });
            OnGround(host, session);
            host.Call(_ => session.Update(new ProductUpdate(OuterUpdate(1), [])));
            OnGround(host, session);
            host.Call(_ => session.Update(new ProductUpdate(OuterUpdate(2), [])));
            Assert.Equal(999, session.Exterior.CurrentExteriorCell().X);
            WorldPoint held = session.State.PlayerControl.Position!.Value;

            // Each step begins past the boundary, as one that has just walked over it does, clear of ground that may rise there.
            for (ulong step = 3; step <= 9; step++)
            {
                host.Call(_ =>
                {
                    WorldPoint at = session.State.PlayerControl.Position!.Value;
                    session.State.PlayerControl.MoveTo(at.ToVector() + new Vector3(5F, 8F, 0F));
                    session.Update(new ProductUpdate(OuterUpdate(step), []));
                });
                Assert.Equal(held.X, session.State.PlayerControl.Position!.Value.X, 2);
            }
            Assert.Equal(999, session.Exterior.CurrentExteriorCell().X);
        }
        finally
        {
            host.Call(_ => session.Dispose());
        }
    }

    private static (DaggerfallSession Session, SpatialFake Spatial) EdgeSession()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        return (DaggerfallSession.StartNew(engine.Context, new DaggerfallSessionComposition(definitions, exterior, DaggerfallTuning.Defaults)), spatial);
    }

    [Fact]
    public void An_ordinary_step_keeps_the_water_trigger_rows_beside_the_action_triggers_for_actor_navigation()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context,
            new DaggerfallSessionComposition(definitions, exterior, DaggerfallTuning.Defaults));
        Assert.True(session.State.DungeonActions.ContainsKey(exterior.ProfileKey));
        Assert.True(session.AwaitArrivalGround().Done);
        session.State.PlayerControl.MoveTo(new Vector3(5, 1, 5));
        int reconcilesBefore = spatial.TriggerReconcileCalls;

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // A step that moves the player and leaves the origin alone still reconciles after movement, with
        // the action graph admitted. Engine keeps only the rows of the last reconcile, so the water
        // volumes must be in it: actor navigation asks those rows whether an actor stands in water.
        Assert.Equal(Vector3.Zero, session.Exterior.LocalCompensation);
        Assert.True(spatial.TriggerReconcileCalls - reconcilesBefore >= 2);
        CharacterWaterVolume[] water = session.Exterior.CharacterEnvironment(session.State.PlayerControl.Motion).WaterVolumes.ToArray();
        Assert.NotEmpty(water);
        foreach (CharacterWaterVolume volume in water)
        {
            SpatialEntityCollider row = spatial.TriggerRows[volume.Trigger];
            Assert.Equal(volume.Minimum, row.Min);
            Assert.Equal(volume.Maximum, row.Max);
            Assert.Contains(volume.Trigger, spatial.TriggersAt((volume.Minimum + volume.Maximum) / 2f));
        }
    }

    [Fact]
    public void A_transition_after_walking_past_the_local_envelope_resets_the_origin_and_keeps_a_far_actor_through_save()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteProfile interior = Assembled(DaggerfallWorldProfileIds.Interior(Charing, new(1, 1, 0)));
        DaggerfallSiteProfiles profiles = new([exterior, interior]);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        PopulateContent(content, interior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        RulesetSavePayload save;
        long far;
        Vector3 farProfile;
        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults)))
        {
            session.AdmitSiteProfiles(profiles);
            // Walk 20 km east; the window follows the player and lets Charing and its walkers go, as the update does
            // before the in-play rebase, which keeps the player and a nearby rat close to the origin.
            session.State.PlayerControl.MoveTo(new Vector3(20000f, 1f, 5f));
            session.Exterior.FollowPlayerOnTheRoad();
            far = session.SpawnActor("rat", new ActorPose(new WorldPoint(20002f, 1f, 5f), 0f));
            Assert.True(session.Exterior.RebaseExteriorIfNeeded());
            farProfile = session.Exterior.LocalToProfile(session.State.Actors.Get(far).Position.ToVector());

            // Returning the origin to cell zero leaves the rat beyond the local envelope. The reset
            // excludes it from the Engine batch instead of refusing, and still carries it into the
            // profile frame its site capture reads.
            Assert.True(session.TryTransitionTo(interior.ProfileKey));
            Assert.Equal(interior.ProfileKey, session.Sites.ActiveProfile);
            WorldOriginCommitReceipt reset = engine.OriginCommits[^1];
            Assert.Equal((0L, 0L, 0L), (reset.OriginAfterCellX, reset.OriginAfterCellY, reset.OriginAfterCellZ));
            Assert.True(reset.ExcludedEntityCount >= 1);
            save = session.CaptureSave();
        }

        DaggerfallSavePayload captured = DaggerfallSavePayload.Read(save);
        _ = Assert.Single(captured.SiteDeltas, value => value.Profile.Require() == exterior.ProfileKey);
        ActorLedgerEntry rat = Assert.Single(captured.ActorLedger, entry => entry.DurableId == far
            && entry.Location is { Kind: ActorLocationKind.AtSite, Detached: true, Profile: { } p } && p.Require() == exterior.ProfileKey);
        Assert.Equal(farProfile.X, rat.Pose!.X, 2);
        Assert.Equal(farProfile.Z, rat.Pose.Z, 2);

        List<string> resumedReleases = [];
        ContentFake resumedContent = new(resumedReleases);
        PopulateContent(resumedContent, exterior);
        PopulateContent(resumedContent, interior);
        SpatialFake resumedSpatial = SpatialFake.Create(interior.Geometry.Spatial[0].Sha256, resumedReleases);
        EngineContextFake resumedEngine = EngineContextFake.Create(resumedContent, resumedSpatial.Service, new AppearanceFake(resumedReleases));
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using DaggerfallSession restored = DaggerfallSession.Restore(resumedEngine.Context,
            new(definitions, exterior, DaggerfallTuning.Defaults, identity) { Profiles = profiles }, save);
        Assert.True(restored.TryTransitionTo(exterior.ProfileKey));
        DaggerfallSavePayload returned = DaggerfallSavePayload.Read(restored.CaptureSave());
        // Twenty kilometres from Charing its location closure stays unloaded, so the rat waits detached in
        // the site delta, at the profile position the reset carried it to, until the player comes back.
        Assert.False(restored.State.Actors.TryGet(far, out _));
        ActorLedgerEntry retained = Assert.Single(returned.ActorLedger, entry => entry.DurableId == far
            && entry.Location is { Kind: ActorLocationKind.AtSite, Detached: true });
        Assert.Equal(farProfile.X, retained.Pose!.X, 2);
        Assert.Equal(farProfile.Z, retained.Pose.Z, 2);
    }

    [Fact]
    public void Same_profile_relocation_updates_the_exterior_window_and_rebases_before_returning()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases); PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults));
        var before = session.Exterior.CaptureExteriorResidency()!.Value;
        WorldPoint destination = new(4 * DaggerfallExteriorCellResidency.CellSize, -50, -1);
        Assert.True(session.AwaitArrivalGround().Done);
        // The ground at the destination is not there yet: nobody stands until it is.
        spatial.HeightfieldColliderReady = false;
        Assert.True(session.Sites.TryRelocatePlayer(exterior.ProfileKey, new("recall", destination, .7f, .1f)));
        Assert.True(session.Exterior.CollisionPending);
        Assert.False(session.AwaitArrivalGround().Done);
        spatial.HeightfieldColliderReady = true;
        Assert.True(session.AwaitArrivalGround().Done);
        Assert.Single(engine.OriginCommits);
        var after = session.Exterior.CaptureExteriorResidency()!.Value;
        Assert.Equal(new DaggerfallExteriorCellId(before.Origin.X + 4, before.Origin.Y), after.Center);
        Assert.Equal(after.Center, session.Exterior.CurrentExteriorCell());
        // The recalled point lies below the terrain four cells east, so the arrival stands on the terrain above it.
        Vector3 arrived = session.Exterior.LocalToProfile(session.State.PlayerControl.Position!.Value.ToVector());
        Assert.Equal(destination.X, arrived.X, 3);
        Assert.Equal(destination.Z, arrived.Z, 3);
        Assert.True(arrived.Y > destination.Y, $"Recalled to {destination}, the player stands at {arrived}.");
        var saved = DaggerfallSavePayload.Read(session.CaptureSave());
        _ = saved.ResolveRestore(definitions, exterior);
        var malformed = saved with { ExteriorResidency = after with { Center = before.Center } };
        Assert.Throws<ArgumentException>(() => malformed.ResolveRestore(definitions, exterior));
    }

    [Fact]
    public void The_cells_bordering_the_window_are_built_before_a_crossing_needs_them()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases); PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults));
        DaggerfallExteriorCellId center = session.Exterior.CaptureExteriorResidency()!.Value.Center;

        Assert.True(session.Exterior.HoldsExteriorSurface(new(center.X + 4, center.Y)));
        Assert.True(session.Exterior.HoldsExteriorSurface(new(center.X - 4, center.Y + 4)));
        Assert.False(session.Exterior.HoldsExteriorSurface(new(center.X + 5, center.Y)));
    }

    [Fact]
    public void A_site_past_the_window_keeps_its_height_without_rebuilding_its_cell()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases); PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults));
        DaggerfallExteriorCellId site = session.Exterior.CaptureExteriorResidency()!.Value.Center;
        Vector3 here = session.Exterior.LocalToProfile(Vector3.Zero);

        WorldPoint away = new(5 * DaggerfallExteriorCellResidency.CellSize, -50, -1);
        Assert.True(session.Sites.TryRelocatePlayer(exterior.ProfileKey, new("recall", away, .7f, .1f)));
        Assert.DoesNotContain(site, session.Exterior.ResidentExteriorCells);
        Assert.False(session.Exterior.HoldsExteriorSurface(site));

        // Every update asks where the site stands: that must not build its whole cell again.
        Vector3 there = session.Exterior.LocalToProfile(Vector3.Zero);
        Assert.False(session.Exterior.HoldsExteriorSurface(site));
        Assert.NotEqual(here, there);
    }

    [Theory]
    [InlineData(501f)]
    [InlineData(-501f)]
    public void Vertical_origin_commit_preserves_world_height_and_does_not_move_the_horizontal_cell(float height)
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases); PopulateContent(content, exterior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults));
        var before = session.Exterior.CaptureExteriorResidency()!.Value;
        WorldPoint start = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The exterior player has no position.");
        // Rebase thresholds are evaluated in the current local frame. The authored profile is
        // elevated by Charing's sampled terrain frame, so offset the probe back into that frame
        // while keeping the asserted durable profile pose explicit.
        float frameHeight = session.Exterior.ExteriorProfileFrameTranslation(exterior.ProfileKey).Y;
        Vector3 startProfile = session.Exterior.LocalToProfile(start.ToVector());
        WorldPoint desiredProfilePosition = new(startProfile.X, height - frameHeight, startProfile.Z);
        WorldPoint desiredLocalPosition = session.Exterior.ProfileToLocal(desiredProfilePosition);
        session.State.PlayerControl.MoveTo(desiredLocalPosition.ToVector());
        session.Exterior.RebaseExteriorIfNeeded();
        Assert.Single(engine.OriginCommits);
        Assert.Equal(before.Center, session.Exterior.CurrentExteriorCell());
        Vector3 actualProfilePosition = session.Exterior.LocalToProfile(session.State.PlayerControl.Position!.Value.ToVector());
        Assert.Equal(desiredProfilePosition.X, actualProfilePosition.X, 3);
        Assert.Equal(desiredProfilePosition.Y, actualProfilePosition.Y, 3);
        Assert.Equal(desiredProfilePosition.Z, actualProfilePosition.Z, 3);
        // Engine origin cells are integral; the sampled location frame is fractional, so the
        // rebase retains the local height residual while preserving the requested profile height.
        Assert.Equal(desiredLocalPosition.Y - MathF.Floor(desiredLocalPosition.Y),
            session.State.PlayerControl.Position.Value.Y, 3);
        Assert.Equal(-MathF.Floor(desiredLocalPosition.Y), session.Exterior.LocalCompensation.Y);
    }

    [Fact]
    public void Teleport_recall_does_not_convert_a_committed_origin_failure_into_a_recoverable_refusal()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteProfile interior = Assembled(DaggerfallWorldProfileIds.Interior(Charing, new(1, 1, 0)));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        PopulateContent(content, interior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context,
            new(definitions, exterior, DaggerfallTuning.Defaults) { Profiles = new([exterior, interior]) });

        long nextSequence = 1;
        void RequestTeleport()
        {
            DaggerfallSpellEffectDefinition setting = new("teleport", 43, -1, 10, 0, 1, 0, 0, 1, 0, 0, 0, 0, 1);
            DaggerfallSpellDefinition spell = new("test.teleport", 1, false, "Mysticism", 4, 0, 0, 0, [setting]);
            var magicka = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("magicka"));
            magicka.Maximum.BaseValue = 10000; magicka.SetCurrent(10000);
            DaggerfallCasting casting = new(definitions.Magic with { Spells = new Dictionary<string, DaggerfallSpellDefinition> { [spell.Key] = spell } },
                session.State.Effects, _ => session.State.Actors.Player.Actor, session.SpellTargets.MagicProfile,
                _ => true, _ => { }, _ => { }, RandomMaximum.Create(), 1,
                nextSequence: nextSequence, playerKnowsSpell: _ => true, casterLevel: _ => 1);
            Assert.Equal(DaggerfallCastOutcome.Ready, casting.Ready(1, spell.Key).Outcome);
            casting.Deliver(casting.Release(1, true).Bundle!, [1]);
            nextSequence = casting.NextSequence;
        }

        Assert.True(session.TryTransitionTo(interior.ProfileKey));
        RequestTeleport();
        session.TeleportChoice.Choose(session.TeleportChoice.View!.Revision, "anchor");
        Assert.True(session.TryTransitionTo(exterior.ProfileKey));
        session.State.PlayerControl.MoveTo(new Vector3(1000, 1, 5));
        session.Exterior.RebaseExteriorIfNeeded();
        RequestTeleport();
        engine.FailNextCameraUpdate();
        DaggerfallOriginCommitException failure = Assert.Throws<DaggerfallOriginCommitException>(
            () => session.TeleportChoice.Choose(session.TeleportChoice.View!.Revision, "recall"));
        Assert.Contains("inconsistent world coordinates", failure.Message);
        Assert.Equal(exterior.ProfileKey, session.Sites.ActiveProfile);
        Assert.Equal(2, engine.OriginCommits.Count);
    }

    [Fact]
    public void Post_commit_camera_failure_is_explicit_and_cannot_be_reported_as_a_recoverable_transition()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteProfile interior = Assembled(DaggerfallWorldProfileIds.Interior(Charing, new(1, 1, 0)));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        PopulateContent(content, interior);
        SpatialFake spatial = SpatialFake.Create(exterior.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context,
            new(definitions, exterior, DaggerfallTuning.Defaults) { Profiles = new([exterior, interior]) });
        session.State.PlayerControl.MoveTo(new Vector3(1000, 1, 5));
        session.Exterior.RebaseExteriorIfNeeded();
        Assert.Single(engine.OriginCommits);
        engine.FailNextCameraUpdate();
        DaggerfallOriginCommitException failure = Assert.Throws<DaggerfallOriginCommitException>(() => session.TryTransitionTo(interior.ProfileKey));
        Assert.Contains("origin was committed", failure.Message);
        Assert.Contains("inconsistent world coordinates", failure.Message);
        Assert.IsType<InvalidOperationException>(failure.InnerException);
        Assert.Equal(2, engine.OriginCommits.Count);
        Assert.Equal(Vector3.Zero, session.Exterior.LocalCompensation);
        Assert.Equal(exterior.ProfileKey, session.Sites.ActiveProfile);
        Assert.Equal(new WorldPoint(1000, 1, 5), session.State.PlayerControl.Position);
    }
}
