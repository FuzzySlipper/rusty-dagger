using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Den #12896 (consolidating #12896, #13116, #12773):
/// 1. Gate guard post goal rebases vertically and horizontally after exterior origin rebases and re-stages if stale in Y,
///    while a blocked-wander guard still responds to witnessed crime.
/// 2. <c>world.teleport-force</c> (and same-profile relocation) stays in the active site's coordinate frame after walking
///    into a neighbouring place whose map cell differs from the residency origin.
/// 3. Hidden indoor NPCs (<see cref="DaggerfallNpcPresence.Hidden"/>) are excluded from the session's walking crowd so
///    outdoor walkers pass straight past them without detouring.
/// </summary>
public sealed class OriginRebaseAndTownWalkingTests
{
    [Fact]
    public void Gate_guard_goal_rebases_vertically_and_horizontally_and_blocked_guard_still_responds_to_crime()
    {
        DaggerfallSiteProfile charing = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallPopulationPlacement gateOfficer = charing.Population.First(p => p.IsGuard && p.GuardPost != DaggerfallGuardPostKind.StreetWatch);

        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, charing);
        foreach (NormalizedTerrainTexture tex in charing.TerrainTextures.Values) content.Add(tex.TexturePath, tex.TextureSha256);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        var perception = PerceptionFake.Create();
        perception.Responder = request => Receipt(request.Observers.ToArray().SelectMany(observer => request.Targets.ToArray()
            .Select(target => new PerceptionPair(observer.Entity, target.Entity, 1, 1, PerceptionPairKind.Visible, 1))).ToArray());
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service);
        DaggerfallSessionComposition composition = new(TestPayload.Definitions, charing, DaggerfallTuning.Defaults)
        {
            Profiles = new([charing]),
        };

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        session.ApplyProductMode(ProductMode.Playing);
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        long guardId = DaggerfallPeopleSlots.SeededSlotIdentity(Charing, $"{charing.ProfileKey.LogicalId}/{gateOfficer.Id}");
        ActorState guard = session.State.Actors.Get(guardId);
        WorldPoint initialGoal = Assert.Single(guard.Wander.Route!);

        // (a) Pure vertical origin rebase (like Charing dropping from Y=712.74 to Y=-0.26) must shift the guard's goal.
        Vector3 verticalDelta = new(0f, -713f, 0f);
        session.Population.RebaseTransient(verticalDelta);
        WorldPoint afterVertical = Assert.Single(guard.Wander.Route!);
        Assert.Equal(initialGoal.X, afterVertical.X, 3);
        Assert.Equal(initialGoal.Y - 713f, afterVertical.Y, 3);
        Assert.Equal(initialGoal.Z, afterVertical.Z, 3);

        // (b) Horizontal + vertical rebase shifts every component together.
        Vector3 fullDelta = new(DaggerfallExteriorCellResidency.CellSize, 42.5f, -DaggerfallExteriorCellResidency.CellSize);
        session.Population.RebaseTransient(fullDelta);
        WorldPoint afterFull = Assert.Single(guard.Wander.Route!);
        Assert.Equal(afterVertical.X + fullDelta.X, afterFull.X, 3);
        Assert.Equal(afterVertical.Y + fullDelta.Y, afterFull.Y, 3);
        Assert.Equal(afterVertical.Z + fullDelta.Z, afterFull.Z, 3);

        // (c) Even if a guard's route had a stale Y with matching XZ, EnsureGatePostRoute re-stages it to exact postLocal.
        WorldPoint postLocal = session.Exterior.SiteToLocal(gateOfficer.Position);
        guard.Wander.Stage([postLocal with { Y = postLocal.Y + 713f }]);
        session.Population.Reconcile(immediate: true);
        WorldPoint reconciled = Assert.Single(guard.Wander.Route!);
        Assert.Equal(postLocal.X, reconciled.X, 3);
        Assert.Equal(postLocal.Y, reconciled.Y, 3);
        Assert.Equal(postLocal.Z, reconciled.Z, 3);

        // (d) Stepping on his post reaches Idle (not stuck Blocked).
        guard.ApplyPose(new ActorPose(postLocal, guard.HeadingYawRadians));
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        Assert.Equal(WanderState.Idle, guard.Wander.State);

        // (e) A guard whose wander was previously Blocked still answers a witnessed crime.
        guard.Wander.Stage([postLocal with { Y = postLocal.Y + 713f }]);
        guard.Actor.Get<DaggerfallEnemyPerceptionMemory>().SetForcedHostile(false);
        session.State.PlayerControl.MoveTo(postLocal.ToVector() + new Vector3(1.5f, 0.9f, 0f));
        session.State.Crime.RecordIncident(new("gate-guard-crime", DaggerfallCrimeKind.Theft, DaggerfallCrimeStage.Completed, 1, HoldActor(1),
            Charing.Region, 0, DaggerfallCrimeTargetKind.Other,
            new(DaggerfallCrimeWitnessQuery.CompletedWithWitnesses, [guardId]), DaggerfallCrimeGuildCredit.None));
        session.Update(new ProductUpdate(OuterUpdate(3), []));
        Assert.NotNull(session.Law.View);
        Assert.Equal("arrest", session.Law.View!.Phase);
    }

    [Fact]
    public void Teleport_force_after_walking_into_neighbouring_place_lands_at_exact_scene_local_target()
    {
        DaggerfallSiteRecord ruinsRecord = TestPayload.Definitions.Locations.Records.Single(record =>
            record.Region == Charing.Region && string.Equals(record.Name, "Ruins of Gaerhart Manor", StringComparison.OrdinalIgnoreCase));
        DaggerfallSiteProfile ruins = Assembled(DaggerfallWorldProfileIds.Exterior(ruinsRecord.Id));
        DaggerfallSiteProfile charing = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));

        List<string> releases = [];
        ContentFake content = new(releases);
        foreach (DaggerfallSiteProfile profile in new[] { ruins, charing })
        {
            PopulateContent(content, profile);
            foreach (NormalizedTerrainTexture tex in profile.TerrainTextures.Values) content.Add(tex.TexturePath, tex.TextureSha256);
        }
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        DaggerfallSessionComposition composition = new(TestPayload.Definitions, ruins, DaggerfallTuning.Defaults)
        {
            Profiles = new([ruins, charing]),
        };

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        session.ApplyProductMode(ProductMode.Playing);

        // Walk/cross into Charing while keeping Ruins of Gaerhart Manor as the residency origin (several cells away).
        Vector3 charingOffset = session.Exterior.ExteriorProfileFrameTranslation(charing.ProfileKey);
        WorldPoint charingFootprintLocal = DaggerfallSceneOrigin.Shift(charing.RequireAnchor(DaggerfallLocationAssembly.StartAnchor).Position, charingOffset);
        session.State.PlayerControl.MoveTo(charingFootprintLocal.ToVector());
        _ = session.Exterior.UpdateExteriorResidency();
        Assert.True(session.Sites.ActivateLocationAtPlayer());
        Assert.Equal(charing.ProfileKey, session.Sites.ActiveProfile);

        // Issue world.teleport-force to a target 12m east of the player in current scene-local coordinates.
        DaggerfallDeveloperPlacement placement = session.DebugCommands.OfType<DaggerfallDeveloperPlacement>().Single();
        WorldPoint before = session.State.PlayerControl.Position!.Value;
        Vector3 targetFeet = new(before.X + 12f, before.Y - 0.9f, before.Z + 5f);
        // Capture the target's canonical site-frame coordinate BEFORE teleport-force rebases the Engine origin.
        Vector3 expectedSite = session.Exterior.ProfilePosition(WorldPoint.From(targetFeet));
        var result = placement.Teleport(targetFeet.X, targetFeet.Y, targetFeet.Z, force: true);
        Assert.True(result.Succeeded, result.Message);

        // Player must land beside the requested scene-local point — NOT shifted by 3 * 819.2 m!
        WorldPoint after = session.State.PlayerControl.Position!.Value;
        Vector3 afterSite = session.Exterior.ProfilePosition(after);
        float horizontalError = Vector2.Distance(new(afterSite.X, afterSite.Z), new(expectedSite.X, expectedSite.Z));
        Assert.True(horizontalError < 1.0f,
            $"Expected teleport-force after walking into Charing to stay within 1m of target, got {horizontalError:F2}m error (before={before}, target={targetFeet}, after={after}).");
        Assert.Equal(charing.ProfileKey, session.Sites.ActiveProfile);
    }

    [Fact]
    public void Hidden_indoor_npcs_are_excluded_from_production_walking_crowd_while_active_npcs_deflect_walkers()
    {
        // Exercise the production DaggerfallSession walking composition (session.Steps -> WalkCrowd -> ActorCrowd)
        // over the real Engine crowd and spatial services on a flat walkable floor:
        // 1. Clear path baseline (no blocker).
        // 2. Active NPC standing directly in the path (control: production crowd must deflect/yield around them).
        // 3. Same live materialized NPC marked Hidden (indoors behind a door): walker passes straight through,
        //    matching the clear-path trajectory.
        DaggerfallSiteProfile template = ReadInputs(TestData.RepositoryRoot);
        DaggerfallSiteProfile room = new(
            new ProjectFacts(new WorldPoint(0f, 1f, -12f), new Dictionary<long, AuthoredActor>()),
            template.Geometry, template.WorldAppearance, template.InitialLook, template.Materials,
            new Dictionary<long, NormalizedActorSprite>(), template.MobileSprites, template.Audio,
            template.ClassicPresentation, template.Site!.Value,
            profileKind: DaggerfallWorldProfileKind.Interior,
            logicalProfileId: "crowd-hidden-test-room");
        ContentFake contentFake = new([]);
        PopulateContent(contentFake, room);
        string root = Path.Combine(TestData.RepositoryRoot, "content");
        Dictionary<string, ReadOnlyMemory<byte>> files = new(StringComparer.Ordinal);
        foreach (string path in contentFake.Paths.Order(StringComparer.Ordinal))
            files[path] = contentFake.Body(path) ?? TestContentFiles.ReadCopy(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));

        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        DaggerfallSession session = host.Call(real =>
        {
            var perception = PerceptionFake.Create();
            EngineContextFake engine = EngineContextFake.Create(real.Content, real.Spatial, new AppearanceFake([]),
                perception.Service, random: LodgingRandom.Create(), worldOrigin: real.WorldOrigin, crowd: real.Crowd);
            engine.UseAuthoredContent(real.AuthoredContent);
            DaggerfallSessionComposition composition = new(TestPayload.Definitions, room, DaggerfallTuning.Defaults)
            {
                Profiles = new([room]),
            };
            DaggerfallSession created = DaggerfallSession.StartNew(engine.Context, composition);
            created.ApplyProductMode(ProductMode.Playing);

            // Admit a clean flat 40m x 40m walkable floor into the real Engine spatial session and build indoor navigation.
            Vector3[] floorVerts = [new(-20, 0, -20), new(-20, 0, 20), new(20, 0, 20), new(20, 0, -20)];
            _ = real.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(
                created.Spatial.Session,
                new[] { new StaticMeshAsset(9001, 0, 4, 0, 2) },
                floorVerts,
                new[] { new Triangle(0, 1, 2), new Triangle(0, 2, 3) },
                new[] { new StaticMeshInstance(9002, 9001, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                ReadOnlyMemory<ulong>.Empty,
                ReadOnlyMemory<ulong>.Empty));
            created.State.PlayerControl.MoveTo(new Vector3(0f, 1f, -6f));
            return created;
        });
        try
        {
            for (int tick = 1; tick <= 600 && host.Call(_ =>
            {
                session.Update(new ProductUpdate(OuterUpdate((ulong)tick), []));
                return session.IndoorNavigation.Installed is null;
            }); tick++)
            {
                Thread.Sleep(5);
            }

            host.Call(ctx =>
            {
                _ = ctx;
                Assert.NotNull(session.IndoorNavigation.Installed);

                DaggerfallSiteRecord site = session.Site.ActiveSite!;
                long walkerId = session.State.Npcs.RegisterCivilian(new(site.Id.Region, site.Name, string.Empty), new("breton", "Male", 0, 0, 0, 0), "civilian", ["talk"]);
                long blockerId = session.State.Npcs.RegisterCivilian(new(site.Id.Region, site.Name, string.Empty), new("breton", "Female", 0, 0, 0, 0), "civilian", ["talk"]);

                WorldPoint start = new(0f, 0f, 0f);
                WorldPoint goal = new(6f, 0f, 0f);
                WorldPoint blockerPos = new(1.8f, 0f, 0f);
                _ = session.Civilians.Materialize(walkerId, new ActorPose(start, 0f));
                _ = session.Civilians.Materialize(blockerId, new ActorPose(blockerPos, 0f));
                ActorState walker = session.State.Actors.Get(walkerId);
                ActorState blocker = session.State.Actors.Get(blockerId);

                ulong simStep = 700;
                (WorldPoint End, float MaxLateral) WalkStraight(int ticks)
                {
                    walker.ApplyPose(new ActorPose(start, 0f));
                    blocker.ApplyPose(new ActorPose(blockerPos, 0f));
                    session.Steps.ForgetPlaces();
                    float maxLat = 0f;
                    for (int i = 0; i < ticks; i++)
                    {
                        simStep++;
                        ActorNavigationRequest req = new(goal, 3.0f * 0.1f, 256, ActorNavigationMode.Ground, StepSeconds: 0.1f);
                        _ = session.Steps.Step(walker, req, simStep);
                        session.Steps.WalkOn(simStep, 0.1f, _ => false);
                        maxLat = MathF.Max(maxLat, MathF.Abs(walker.Position.Z));
                    }
                    return (walker.Position, maxLat);
                }

                // (1) Control: Active blocker standing at (1.8, 0, 0) must deflect or impede the walker via production WalkCrowd.
                session.State.Npcs.SetPresence(blockerId, DaggerfallNpcPresence.Active);
                (WorldPoint activeEnd, float activeLateral) = WalkStraight(20);

                // (2) Hidden indoor NPC: still materialized in ActorsState at (1.8, 0, 0), but marked Hidden.
                session.State.Npcs.SetPresence(blockerId, DaggerfallNpcPresence.Hidden);
                Assert.True(session.State.Actors.TryGet(blockerId, out _));
                (WorldPoint hiddenEnd, float hiddenLateral) = WalkStraight(20);

                // (3) Clear baseline: move the blocker completely out of the way (far off to the side) as Active.
                session.State.Npcs.SetPresence(blockerId, DaggerfallNpcPresence.Active);
                blockerPos = new(1.8f, 0f, 15f);
                (WorldPoint clearEnd, float clearLateral) = WalkStraight(20);

                // Control assertion: active blocker actually affected the walker (either lateral detour or reduced forward progress).
                bool activeAffected = activeLateral > 0.08f || (clearEnd.X - activeEnd.X) > 0.25f;
                Assert.True(activeAffected,
                    $"Active blocker control failed: activeEnd={activeEnd} (lat={activeLateral:F3}) vs clearEnd={clearEnd} (lat={clearLateral:F3}).");

                // Hidden indoor NPC assertion: walker passes straight past, matching the clear-path trajectory.
                Assert.True(hiddenLateral < 0.05f, $"Expected straight path past hidden indoor NPC, got lateral deviation {hiddenLateral:F3}m.");
                Assert.True(MathF.Abs(hiddenEnd.X - clearEnd.X) < 0.15f,
                    $"Expected hidden indoor NPC path ({hiddenEnd}) to match clear path ({clearEnd}).");
            });
        }
        finally
        {
            host.Call(_ => session.Dispose());
        }
    }
}
