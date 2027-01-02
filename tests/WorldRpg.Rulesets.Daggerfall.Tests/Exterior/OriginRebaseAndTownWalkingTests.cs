using System.Numerics;
using Rusty.Engine;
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
    public void Hidden_indoor_npcs_are_excluded_from_walking_crowd()
    {
        DaggerfallSiteProfile charing = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, charing);
        foreach (NormalizedTerrainTexture tex in charing.TerrainTextures.Values) content.Add(tex.TexturePath, tex.TextureSha256);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        DaggerfallSessionComposition composition = new(TestPayload.Definitions, charing, DaggerfallTuning.Defaults)
        {
            Profiles = new([charing]),
        };

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        session.ApplyProductMode(ProductMode.Playing);
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // Register two live civilian actors: one active outdoors and one hidden indoors behind a house door.
        DaggerfallSiteRecord site = session.Site.ActiveSite!;
        long activeId = session.State.Npcs.RegisterCivilian(new(site.Id.Region, site.Name, string.Empty), new("breton", "Male", 0, 0, 0, 0), "civilian", ["talk"]);
        long hiddenId = session.State.Npcs.RegisterCivilian(new(site.Id.Region, site.Name, string.Empty), new("breton", "Female", 0, 0, 0, 0), "civilian", ["talk"]);
        WorldPoint origin = session.State.PlayerControl.Position!.Value;
        _ = session.Civilians.Materialize(activeId, new ActorPose(origin, 0f));
        _ = session.Civilians.Materialize(hiddenId, new ActorPose(origin with { X = origin.X + 0.2f }, 0f));

        // Hide the indoor NPC while its entity remains materialized in ActorsState (as dusk shelter retirement does).
        session.State.Npcs.SetPresence(hiddenId, DaggerfallNpcPresence.Hidden);
        Assert.True(session.State.Actors.TryGet(hiddenId, out _));
        Assert.False(session.State.Npcs.IsGameplayActive(hiddenId));
        Assert.True(session.State.Npcs.IsGameplayActive(activeId));

        // Verify the session's ActorCrowd excludes hidden indoor NPCs and retains active outdoor NPCs.
        ActorCrowd crowd = new(session.State.Actors.Live, _ => new RustyWorlds.Walking.BodySize(0.3f, 1.8f),
            actor => session.State.Npcs.IsGameplayActive(actor.DurableId));
        _ = crowd.Gather(1);
        Assert.Contains(crowd, w => w.Id == (ulong)activeId);
        Assert.DoesNotContain(crowd, w => w.Id == (ulong)hiddenId);

        // When the hidden NPC re-emerges outdoors (Active), the crowd includes them again without reallocating.
        session.State.Npcs.SetPresence(hiddenId, DaggerfallNpcPresence.Active);
        _ = crowd.Gather(2);
        Assert.Contains(crowd, w => w.Id == (ulong)hiddenId);
    }
}
