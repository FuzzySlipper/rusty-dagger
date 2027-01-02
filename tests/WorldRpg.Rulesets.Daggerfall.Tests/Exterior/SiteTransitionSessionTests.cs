using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Site transitions: admission, portals, relocation, return sites and their save/restore.</summary>
public sealed class SiteTransitionSessionTests
{
    [Fact]
    public void Player_cast_paralysis_restores_hostile_response_through_site_return_and_current_save()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source); PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        DaggerfallSessionComposition composition = new(definitions, source, DaggerfallTuning.Defaults) { Profiles = new DaggerfallSiteProfiles([source, destination]) };
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        long target = HoldActor(1);
        DaggerfallParalysisEffectsTests.Start(session, "hostile-paralysis", 1, target, 100);
        uint? remaining = Assert.Single(session.State.Effects.Active).RemainingRounds;
        Assert.True(session.State.Actors.Get(target).Actor.Get<DaggerfallEnemyPerceptionMemory>().ForcedHostile);
        Assert.True(session.TryTransitionTo(destination.ProfileKey));
        Assert.True(session.TryTransitionTo(source.ProfileKey));
        var memory = session.State.Actors.Get(target).Actor.Get<DaggerfallEnemyPerceptionMemory>();
        Assert.True(memory.ForcedHostile); Assert.True(memory.HasEncounteredPlayer); Assert.False(memory.Pacified);
        Assert.True(session.State.Effects.ControlsFor(target).Movement);
        Assert.Equal(remaining, Assert.Single(session.State.Effects.Active).RemainingRounds);
        using DaggerfallSession restored = DaggerfallSession.Restore(engine.Context, composition, session.CaptureSave());
        Assert.True(restored.State.Actors.Get(target).Actor.Get<DaggerfallEnemyPerceptionMemory>().ForcedHostile);
        Assert.True(restored.State.Effects.ControlsFor(target).PhysicalAttacks);
        Assert.Equal(remaining, Assert.Single(restored.State.Effects.Active).RemainingRounds);
    }

    [Fact]
    public void Site_transition_replaces_the_admitted_world_and_restores_the_source_pose_on_return()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults));
        session.AdmitSiteProfiles(new DaggerfallSiteProfiles([source, destination]));
        WorldPoint sourcePosition = new(17f, 3f, -11f);
        session.State.PlayerControl.MoveTo(sourcePosition.ToVector());
        session.State.PlayerControl.YawRadians = .7f;
        session.State.PlayerControl.PitchRadians = -.2f;
        long sourceActorId = HoldActor(1);
        ActorState sourceActor = session.State.Actors.Get(sourceActorId);
        WorldPoint actorPosition = new(21f, 4f, -13f);
        sourceActor.ApplyPose(new ActorPose(actorPosition, .4f));
        sourceActor.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60; // classic damage floors at zero; stage a swing this fixture can rely on
        session.Strike(new ExplicitMeleeRequest(1, sourceActorId, 1, 1, .125));
        Assert.True(session.Corpses.ContainsKey(sourceActorId));
        CorpseContainer sourceCorpse = session.Corpses[sourceActorId];
        int sourceCorpseStacks = session.State.Containers.Read(sourceCorpse.Owner).Stacks.Count;
        DaggerfallRdbDoorId sourceDoor = source.Doors.First().Id;
        DaggerfallDungeonDiscovery sourceDiscovery = session.State.DungeonDiscoveries[source.ProfileKey];
        Assert.True(sourceDiscovery.ObserveDoor(sourceDoor));
        Vector3 observedSurface = source.DungeonMap!.GeometryPlacements.First().SamplePoints[0];
        Assert.True(sourceDiscovery.ObserveSurface(observedSurface));
        int partialCellCount = sourceDiscovery.Capture().DiscoveredSurfaceCells.Length;
        Assert.Equal(1, partialCellCount);
        Assert.Equal(DaggerfallDoorOperationResult.Started, session.Sites.Projection.Doors.Open(sourceDoor, DaggerfallDoorOperationSource.DungeonAction));
        DaggerfallDoorMotion sourceDoorMotion = session.Sites.Projection.Doors.Read(sourceDoor).Motion;
        long sourceArcher = Assert.Single(source.Project.Actors.Values, placement => placement.ActorId == new DaggerfallActorId("archer")).EntityId;
        DurableIdentityReference archerIdentity = new(DurableIdentityKind.Actor, checked((ulong)sourceArcher));
        Assert.Equal(DurableEntityResolution.Materialized,
            session.State.Actors.Entities.Classify(archerIdentity, session.State.Npcs.Identities!));
        MechanicsInventoryCoordinator archerInventory = Assert.IsType<MechanicsInventoryCoordinator>(session.State.ActorInventories.InventoryFor(sourceArcher));
        InventoryStackId arrows = archerInventory.Read().Stacks.Single(stack => stack.Definition.Value == "arrow").Id;
        archerInventory.Consume(new InventoryConsume(arrows, 1));

        Assert.True(session.TryTransitionTo(destination.ProfileKey));
        Assert.Equal(destination.Site, session.Site.Active);
        Assert.Equal(DurableEntityResolution.Unloaded,
            session.State.Actors.Entities.Classify(archerIdentity, session.State.Npcs.Identities!));
        Assert.Equal(DurableEntityResolution.NeverIssued,
            session.State.Actors.Entities.Classify(new(DurableIdentityKind.Actor, ulong.MaxValue), session.State.Npcs.Identities!));
        Assert.Equal(2, spatial.ReplaceCalls);
        // The behavior module was composed before this transition.  A destination actor must
        // carry its own pursuit component so the next real admitted update can inspect it.
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.True(session.TryTransitionTo(source.ProfileKey));
        Assert.Equal(DurableEntityResolution.Materialized,
            session.State.Actors.Entities.Classify(archerIdentity, session.State.Npcs.Identities!));
        Assert.Equal(source.Site, session.Site.Active);
        Assert.Equal(sourcePosition, session.State.PlayerControl.Position);
        // The player comes back out where they went in, turned away from the doorway they faced.
        Assert.Equal(MathF.IEEERemainder(.7f + MathF.PI, MathF.Tau), session.State.PlayerControl.YawRadians);
        Assert.Equal(-.2f, session.State.PlayerControl.PitchRadians);
        Assert.Equal(3, spatial.ReplaceCalls);
        Assert.Equal(sourceDoorMotion, session.Sites.Projection.Doors.Read(sourceDoor).Motion);
        Assert.True(sourceDiscovery.IsDoorDiscovered(sourceDoor));
        Assert.Equal(partialCellCount, sourceDiscovery.Capture().DiscoveredSurfaceCells.Length);
        Assert.Equal(sourceDoorMotion, Assert.Single(DaggerfallSavePayload.Read(session.CaptureSave()).Doors, door => door.Id == sourceDoor).Motion);
        Assert.True(session.Corpses.ContainsKey(sourceActorId));
        Assert.Equal(sourceCorpseStacks, session.State.Containers.Read(session.Corpses[sourceActorId].Owner).Stacks.Count);
        Assert.Equal(actorPosition, session.State.Actors.Get(sourceActorId).Position);
        Assert.Equal(11UL, Assert.IsType<MechanicsInventoryCoordinator>(session.State.ActorInventories.InventoryFor(sourceArcher))
            .Read().Stacks.Single(stack => stack.Definition.Value == "arrow").Quantity);
    }

    [Fact]
    public void Inactive_site_releases_inventory_owners_and_restores_equipment_and_corpse_values_once()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        DaggerfallSiteProfiles profiles = new([source, destination]);
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        DaggerfallSessionComposition composition = new(definitions, source, DaggerfallTuning.Defaults, identity) { Profiles = profiles };
        using DaggerfallSession session = DaggerfallSession.StartNew(EngineFor().Context, composition);
        long equippedActor = session.SpawnActor("encounter-warrior", new ActorPose(new WorldPoint(10, 0, 10), 0), level: 4);
        long defeatedActor = session.SpawnActor("encounter-warrior", new ActorPose(new WorldPoint(20, 0, 20), 0), level: 4);
        session.State.Actors.Get(defeatedActor).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60;
        session.Strike(new ExplicitMeleeRequest(1, defeatedActor, 1, 1, .125));
        CorpseContainer corpse = session.Corpses[defeatedActor];
        EntityId actorOwner = session.State.Actors.Get(equippedActor).Actor.Entity;
        EntityId playerOwner = session.State.Actors.Player.Actor.Entity;
        EntityId[] itemEntities = [.. session.State.ActorInventories.InventoryFor(equippedActor)!.Read().UniqueItems.Select(item => item.Entity),
            .. session.State.Containers.Read(corpse.Owner).UniqueItems.Select(item => item.Entity)];
        Assert.NotEmpty(itemEntities);
        DurableIdentityReference[] itemIdentities = [.. itemEntities.Select(session.State.Actors.Entities.IdentityOf)];
        DaggerfallSavePayload before = DaggerfallSavePayload.Read(session.CaptureSave());
        DaggerfallActorInventorySave inventoryBefore = Assert.Single(before.ActorInventories, inventory => inventory.EntityId == equippedActor);
        Assert.NotEmpty(inventoryBefore.Inventory.Equipment);
        DaggerfallCorpseSave corpseBefore = Assert.Single(before.Corpses, value => value.ActorId == defeatedActor);
        int inventoryOwnerCount = session.State.InventoryStore.InventoryOwners.Count;
        int equipmentOwnerCount = session.State.InventoryStore.EquipmentOwners.Count;
        int itemCount = session.State.InventoryStore.ItemEntities.Count;

        Assert.True(session.TryTransitionTo(destination.ProfileKey));
        Assert.DoesNotContain(actorOwner, session.State.InventoryStore.InventoryOwners);
        Assert.DoesNotContain(actorOwner, session.State.InventoryStore.EquipmentOwners);
        Assert.DoesNotContain(corpse.Owner, session.State.InventoryStore.InventoryOwners);
        Assert.Contains(playerOwner, session.State.InventoryStore.InventoryOwners);
        foreach (EntityId item in itemEntities) Assert.DoesNotContain(item, session.State.InventoryStore.ItemEntities);
        foreach (DurableIdentityReference item in itemIdentities)
            Assert.Equal(DurableEntityResolution.Unloaded, session.State.Actors.Entities.Classify(item, session.State.Npcs.Identities!));
        RulesetSavePayload inactiveSave = session.CaptureSave();

        Assert.True(session.TryTransitionTo(source.ProfileKey));
        Assert.NotEqual(actorOwner, session.State.Actors.Get(equippedActor).Actor.Entity);
        AssertReturnedValues(session);
        Assert.True(session.TryTransitionTo(destination.ProfileKey));
        Assert.True(session.TryTransitionTo(source.ProfileKey));
        AssertReturnedValues(session);

        using DaggerfallSession restored = DaggerfallSession.Restore(EngineFor().Context, composition, inactiveSave);
        foreach (DurableIdentityReference item in itemIdentities)
            Assert.Equal(DurableEntityResolution.Unloaded, restored.State.Actors.Entities.Classify(item, restored.State.Npcs.Identities!));
        Assert.True(restored.TryTransitionTo(source.ProfileKey));
        AssertReturnedValues(restored);

        void AssertReturnedValues(DaggerfallSession current)
        {
            DaggerfallSavePayload saved = DaggerfallSavePayload.Read(current.CaptureSave());
            Assert.Equal(JsonSerializer.Serialize(inventoryBefore), JsonSerializer.Serialize(Assert.Single(saved.ActorInventories, inventory => inventory.EntityId == equippedActor)));
            // The body comes back resting as a body container, holding the same items (#11351).
            Assert.Equal(JsonSerializer.Serialize(corpseBefore with { Rested = true }), JsonSerializer.Serialize(Assert.Single(saved.Corpses, value => value.ActorId == defeatedActor)));
            Assert.Equal(inventoryOwnerCount, current.State.InventoryStore.InventoryOwners.Count);
            Assert.Equal(equipmentOwnerCount, current.State.InventoryStore.EquipmentOwners.Count);
            Assert.Equal(itemCount, current.State.InventoryStore.ItemEntities.Count);
            foreach (DurableIdentityReference item in itemIdentities)
                Assert.Equal(DurableEntityResolution.Materialized, current.State.Actors.Entities.Classify(item, current.State.Npcs.Identities!));
        }

        EngineContextFake EngineFor()
        {
            List<string> releases = [];
            ContentFake content = new(releases);
            PopulateContent(content, source); PopulateContent(content, destination);
            return EngineContextFake.Create(content, SpatialFake.Create(releases).Service, new AppearanceFake(releases));
        }
    }

    [Fact]
    public void Site_light_resources_retire_on_transition_and_rebuild_on_save_restore()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        DaggerfallSiteProfiles profiles = new([source, destination]);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, SpatialFake.Create(releases).Service, appearance);
        RulesetSavePayload save;

        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults)))
        {
            session.AdmitSiteProfiles(profiles);
            Assert.Equal(source.Lights.Count + 1, appearance.LightRequests.Count);
            Assert.True(session.TryTransitionTo(destination.ProfileKey));
            Assert.Equal(source.Lights.Count + destination.Lights.Count + 2, appearance.LightRequests.Count);
            Assert.Equal(source.Lights.Count + 1, appearance.DisposedLights);
            Assert.Equal(2, engine.BackgroundColors.Count);
            save = session.CaptureSave();
        }
        Assert.Equal(source.Lights.Count + destination.Lights.Count + 2, appearance.DisposedLights);

        List<string> restoredReleases = [];
        ContentFake restoredContent = new(restoredReleases);
        PopulateContent(restoredContent, source);
        PopulateContent(restoredContent, destination);
        AppearanceFake restoredAppearance = new(restoredReleases);
        EngineContextFake restoredEngine = EngineContextFake.Create(restoredContent, SpatialFake.Create(restoredReleases).Service, restoredAppearance);
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using (DaggerfallSession restored = DaggerfallSession.Restore(restoredEngine.Context, new(definitions, source, DaggerfallTuning.Defaults, identity) { Profiles = profiles }, save))
        {
            Assert.Equal(destination.Lights.Count + 1, restoredAppearance.LightRequests.Count);
            Assert.True(restored.TryTransitionTo(source.ProfileKey));
            Assert.Equal(destination.Lights.Count + source.Lights.Count + 2, restoredAppearance.LightRequests.Count);
            Assert.Equal(destination.Lights.Count + 1, restoredAppearance.DisposedLights);
        }
        Assert.Equal(destination.Lights.Count + source.Lights.Count + 2, restoredAppearance.DisposedLights);
    }

    [Fact]
    public void A_Charing_house_is_entered_by_its_door_and_left_by_its_exit_between_profiles_that_share_a_geographic_site()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteProfile interior = Assembled(DaggerfallWorldProfileIds.Interior(Charing, new(1, 1, 0)));
        Assert.Equal(exterior.Site, interior.Site);
        Assert.NotEqual(exterior.ProfileKey, interior.ProfileKey);
        DaggerfallSiteProfiles profiles = new([exterior, interior]);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        PopulateContent(content, interior);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service);
        RulesetSavePayload save;
        long spawnedActor;
        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults)))
        {
            session.AdmitSiteProfiles(profiles);
            spawnedActor = session.SpawnActor("rat", new ActorPose(new WorldPoint(9f, 0f, 9f), 0f));
            DurableIdentityReference spawnedIdentity = new(DurableIdentityKind.Actor, checked((ulong)spawnedActor));
            Assert.Contains(spawnedActor, session.DynamicActors.Keys);
            Assert.Equal(DurableEntityResolution.Materialized,
                session.State.Actors.Entities.Classify(spawnedIdentity, session.State.Npcs.Identities!));
            // The house is entered through its own door, which is locked at night and opens freely from six in the
            // morning. Initial exterior admission and the following movement step may rebase the live projection.
            // Keep the admitted Engine entity as the visibility key; its position is sampled again by the ordinary
            // interaction query after that frame boundary.
            session.AdvanceElapsedTime(6 * 60 * 60);
            DaggerfallRdbDoorId entrance = exterior.Doors.First(door => door.ExteriorBuilding == new DaggerfallSiteBuildingId(1, 1, 0)).Id;
            DaggerfallDoorView door = session.Sites.Projection.Doors.Read(entrance);
            AimActivationAt(session, WorldPoint.From(door.Pose.Translation));
            perception.Responder = request => PortalReceipt(request, door.Entity);
            session.Update(new ProductUpdate(OuterUpdate(1), [Ui("{\"action\":\"loot\"}")]));
            Assert.True(session.ActivationPanel.View.Applied, session.ActivationPanel.View.Message);
            // The house greets the player first; reading the greeting on lets the entry go ahead.
            var greeting = session.DungeonText.Projection!;
            session.Update(new ProductUpdate(OuterUpdate(2), [Ui(JsonSerializer.Serialize(new
                { action = "dungeon-text-close", item = greeting.ActionId, revision = greeting.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) }))]));

            Assert.Equal(interior.ProfileKey, session.Sites.ActiveProfile);
            Assert.Equal(interior.Site, session.Site.Active);
            Assert.False(session.DynamicActors.ContainsKey(spawnedActor));
            Assert.Equal(DurableEntityResolution.Unloaded,
                session.State.Actors.Entities.Classify(spawnedIdentity, session.State.Npcs.Identities!));
            Assert.Equal(2, spatial.ReplaceCalls);
            Assert.Equal(interior.ProfileKey, DaggerfallSavePayload.Read(session.CaptureSave()).Site.ActiveProfile!.Require());
            save = session.CaptureSave();
        }

        DaggerfallSavePayload captured = DaggerfallSavePayload.Read(save);
        Assert.Equal(interior.ProfileKey, captured.Site.ActiveProfile!.Require());
        Assert.Equal(exterior.ProfileKey, captured.Site.ReturnProfile!.Require());
        Assert.Equal(exterior.ProfileKey, Assert.Single(captured.SiteDeltas).Profile.Require());
        // The rat stays outside with the street's own spawns of the morning.
        Assert.Contains(captured.ActorLedger, entry => entry.DurableId == spawnedActor
            && entry.Location is { Kind: ActorLocationKind.AtSite, Detached: true, Profile: { } p } && p.Require() == exterior.ProfileKey);

        List<string> resumedReleases = [];
        ContentFake resumedContent = new(resumedReleases);
        PopulateContent(resumedContent, exterior);
        PopulateContent(resumedContent, interior);
        SpatialFake resumedSpatial = SpatialFake.Create(resumedReleases);
        PerceptionFake resumedPerception = PerceptionFake.Create();
        EngineContextFake resumedEngine = EngineContextFake.Create(resumedContent, resumedSpatial.Service, new AppearanceFake(resumedReleases), resumedPerception.Service);
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using DaggerfallSession restored = DaggerfallSession.Restore(resumedEngine.Context, new(definitions, exterior, DaggerfallTuning.Defaults, identity) { Profiles = profiles }, save);

        Assert.Equal(interior.Site, restored.Site.Active);
        var interiorPortal = Assert.Single(restored.Sites.Projection.Portals.All);
        resumedSpatial.KeepPosition = true;
        Vector3 inward = interiorPortal.Portal.Normal ?? Vector3.UnitZ;
        restored.State.PlayerControl.MoveTo(interiorPortal.Portal.Position.ToVector() + inward);
        restored.State.PlayerControl.YawRadians = ActorHeading.Yaw(-inward);
        restored.State.PlayerControl.PitchRadians = 0f;
        resumedPerception.Responder = request => PortalReceipt(request, interiorPortal.Entity);
        restored.Update(new ProductUpdate(OuterUpdate(2), [Ui("{\"action\":\"loot\"}")]));

        Assert.Equal(exterior.ProfileKey, restored.Sites.ActiveProfile);
        Assert.Equal(exterior.Site, restored.Site.Active);
        Assert.True(restored.State.Actors.TryGet(spawnedActor, out ActorState? returnedActor));
        // A walker brought back is settled on the open ground it was left on (#11212); this world fakes no floor there.
        Assert.True(restored.Exterior.TryExteriorTerrainHeight(new WorldPoint(9f, 0f, 9f), out float ground));
        Assert.Equal(new WorldPoint(9f, ground, 9f), returnedActor.Position);
        Assert.Equal(new DaggerfallActorId("rat"), restored.DynamicActors[spawnedActor]);
        Assert.Equal(2, resumedSpatial.ReplaceCalls);
        Assert.Equal("You pass through the entrance.", restored.ActivationPanel.View.Message);
    }

    [Fact]
    public void Dynamic_actor_target_effect_suspends_with_an_inactive_site_and_resumes_after_save_return()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        DaggerfallSiteProfiles profiles = new([source, destination]);
        DaggerfallEffectCatalog catalog = EffectCatalog();
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        long dynamicActor;
        RulesetSavePayload save;

        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults) { Effects = catalog }))
        {
            session.AdmitSiteProfiles(profiles);
            dynamicActor = session.SpawnActor("rat", new ActorPose(new WorldPoint(9f, 0f, 9f), 0f));
            using JsonDocument state = JsonDocument.Parse("{\"site\":true}");
            _ = session.State.Effects.Start(new DaggerfallEffectRequest("inactive-target-effect", "inactive-site-effect", "site-spell",
                DaggerfallActorIdentity.PlayerEntityId, dynamicActor, "classic", "magic", null, 1, 5, state.RootElement.Clone()));
            _ = session.State.Effects.Start(new DaggerfallEffectRequest("inactive-caster-effect", "inactive-site-effect", "site-spell",
                dynamicActor, DaggerfallActorIdentity.PlayerEntityId, "classic", "magic", null, 1, 5, state.RootElement.Clone()));
            Assert.Equal(2, session.State.Effects.Active.Count);
            Assert.True(session.TryTransitionTo(destination.ProfileKey));
            DaggerfallActiveEffect retained = Assert.Single(session.State.Effects.Active);
            Assert.Equal("inactive-caster-effect", retained.Instance.Value);
            Assert.Equal(dynamicActor, retained.CasterId!.Value);
            Assert.False(session.State.Actors.TryGet(dynamicActor, out _));
            save = session.CaptureSave();
        }

        DaggerfallSavePayload captured = DaggerfallSavePayload.Read(save);
        _ = Assert.Single(captured.SiteDeltas);
        ActorLedgerEntry detachedEntry = Assert.Single(captured.ActorLedger, entry => entry.DurableId == dynamicActor);
        Assert.Equal(dynamicActor, Assert.Single(detachedEntry.Combat!.DetachedEffects!).TargetId);
        DaggerfallActiveEffectSave retainedSave = Assert.Single(captured.ActiveEffects);
        Assert.Equal("inactive-caster-effect", retainedSave.Instance);
        Assert.Equal<long?>(dynamicActor, retainedSave.CasterId);
        Assert.Equal(DaggerfallActorIdentity.PlayerEntityId, retainedSave.TargetId);

        List<string> resumedReleases = [];
        ContentFake resumedContent = new(resumedReleases);
        PopulateContent(resumedContent, source);
        PopulateContent(resumedContent, destination);
        SpatialFake resumedSpatial = SpatialFake.Create(resumedReleases);
        EngineContextFake resumedEngine = EngineContextFake.Create(resumedContent, resumedSpatial.Service, new AppearanceFake(resumedReleases));
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using DaggerfallSession restored = DaggerfallSession.Restore(resumedEngine.Context, new(definitions, source, DaggerfallTuning.Defaults, identity) { Effects = catalog, Profiles = profiles }, save);

        DaggerfallActiveEffect restoredRetained = Assert.Single(restored.State.Effects.Active);
        Assert.Equal(dynamicActor, restoredRetained.CasterId!.Value);
        Assert.True(restored.TryTransitionTo(source.ProfileKey));
        Assert.Equal(2, restored.State.Effects.Active.Count);
        DaggerfallActiveEffect effect = Assert.Single(restored.State.Effects.Active, value => value.Instance.Value == "inactive-target-effect");
        Assert.Equal(dynamicActor, effect.TargetId);
        Assert.Equal(DaggerfallActorIdentity.PlayerEntityId, effect.CasterId!.Value);
        ActorState actor = restored.State.Actors.Get(dynamicActor);
        Assert.Contains(actor.Stats.GetStat(StatId.Parse("health-maximum")).Sources,
            source => source.Identity is EffectSourceIdentity effectSource && effectSource.Effect.Value == "inactive-target-effect");

        static DaggerfallEffectCatalog EffectCatalog() => new(
        [new DaggerfallEffectDefinition("inactive-site-effect", "inactive-site-effect", SecondDose.Beside,
            effect =>
            {
                Stat maximum = effect.Target.Get<StatsComponent>().GetStat(StatId.Parse("health-maximum"));
                EffectSourceIdentity identity = new(effect.Target.Entity, effect.Instance, 1,
                    SourceDefinitionId.Parse("daggerfall.inactive-site-effect.health"));
                maximum.SetSources(StatId.Parse("health-maximum"), maximum.Sources.Append(new StatSource(identity,
                    SourceDefinitionId.Parse("daggerfall.inactive-site-effect.health"), 0,
                    [new StatContributionDefinition(StatId.Parse("health-maximum"), StackingGroupId.Parse("daggerfall.inactive-site-effect.health"),
                        MechanicsStackingPolicy.Sum, new StatContribution.Add(5))])));
                return [() => maximum.RemoveSource(identity)];
            },
            Resume: effect =>
            {
                Stat maximum = effect.Target.Get<StatsComponent>().GetStat(StatId.Parse("health-maximum"));
                EffectSourceIdentity identity = new(effect.Target.Entity, effect.Instance, 1,
                    SourceDefinitionId.Parse("daggerfall.inactive-site-effect.health"));
                return [() => maximum.RemoveSource(identity)];
            })]);
    }


    [Fact]
    public void Rejected_site_admission_keeps_the_source_world_and_actors_live()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults));
        session.AdmitSiteProfiles(new DaggerfallSiteProfiles([source, destination]));
        long sourceActor = source.Project.Actors.Keys.First();
        spatial.RejectContentReplacement = true;

        Assert.Throws<InvalidOperationException>(() => session.TryTransitionTo(destination.ProfileKey));
        Assert.Equal(source.Site, session.Site.Active);
        Assert.True(session.State.Actors.TryGet(sourceActor, out _));
        Assert.Equal(2, spatial.ReplaceCalls);
    }

    [Fact]
    public void A_post_relocation_camera_rejection_restores_source_context_pose_and_save_state()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults));
        session.AdmitSiteProfiles(new DaggerfallSiteProfiles([source, destination]));
        long sourceActor = source.Project.Actors.Keys.First();
        WorldPoint sourcePosition = new(8f, 2f, -4f);
        session.State.PlayerControl.MoveTo(sourcePosition.ToVector());
        session.State.PlayerControl.YawRadians = .3f;
        session.State.PlayerControl.PitchRadians = -.1f;
        engine.FailNextCameraUpdate();

        Assert.Throws<InvalidOperationException>(() => session.Sites.TryRelocate(new DaggerfallRelocationDestination(destination.ProfileKey, "start")));

        Assert.Equal(source.Site, session.Site.Active);
        Assert.Equal(sourcePosition, session.State.PlayerControl.Position);
        Assert.Equal(.3f, session.State.PlayerControl.YawRadians);
        Assert.Equal(-.1f, session.State.PlayerControl.PitchRadians);
        Assert.True(session.State.Actors.TryGet(sourceActor, out _));
        Assert.Equal(3, spatial.ReplaceCalls);
        DaggerfallSiteSave savedSite = DaggerfallSavePayload.Read(session.CaptureSave()).Site;
        Assert.Equal(source.ProfileKey, savedSite.ActiveProfile!.Require());
        Assert.Null(savedSite.ReturnProfile);
        Assert.Empty(DaggerfallSavePayload.Read(session.CaptureSave()).SiteDeltas);
    }

    [Fact]
    public void Named_relocation_resets_control_state_preserves_player_and_round_trips_through_save()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        DaggerfallSiteProfiles profiles = new([source, destination]);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        RulesetSavePayload save;
        long relocatedActor;

        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults)))
        {
            session.AdmitSiteProfiles(profiles);
            long authoredActor = source.Project.Actors.Keys.First();
            Assert.True(session.Sites.TryRelocate(new DaggerfallRelocationDestination(source.ProfileKey, "start", authoredActor)));
            Assert.Equal(source.Project.PlayerPosition, session.State.Actors.Get(authoredActor).Position);
            relocatedActor = session.SpawnActor("rat", new ActorPose(new WorldPoint(3f, 0f, 3f), 0f));
            Assert.True(session.Sites.TryRelocate(new DaggerfallRelocationDestination(source.ProfileKey, "start", relocatedActor)));
            Assert.Equal(source.Project.PlayerPosition, session.State.Actors.Get(relocatedActor).Position);
            EntityId player = session.State.Actors.Player.Actor.Entity;
            session.Update(new ProductUpdate(OuterUpdate(1), [Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.KeyW)]));

            Assert.True(session.Sites.TryRelocate(new DaggerfallRelocationDestination(source.ProfileKey, "start")));
            Assert.Equal(source.Project.PlayerPosition, session.State.PlayerControl.Position);
            Assert.Equal(source.InitialLook.YawRadians, session.State.PlayerControl.YawRadians);
            Assert.Equal(source.InitialLook.PitchRadians, session.State.PlayerControl.PitchRadians);
            // A relocation resets the control state; its fall starts at the new height, so it never deals fall damage.
            float relocatedY = session.State.PlayerControl.Position!.Value.Y;
            Assert.Equal(default(CharacterMotion) with { FallOriginY = relocatedY, PeakY = relocatedY }, session.State.PlayerControl.Motion);
            Assert.Equal(default, session.State.PlayerControl.Ground);
            session.Update(new ProductUpdate(OuterUpdate(2), []));
            Assert.Equal(Vector2.Zero, spatial.StepRequests.Last().Command.PlanarIntent);
            WorldPoint sourceReturnPosition = session.State.PlayerControl.Position!.Value;

            // An actor cannot be sent into a site the player is not in; the refusal changes nothing.
            Assert.Throws<InvalidOperationException>(() => session.Sites.TryRelocate(new DaggerfallRelocationDestination(destination.ProfileKey, "start", relocatedActor)));
            Assert.Equal(source.Site, session.Site.Active);
            Assert.Equal(sourceReturnPosition, session.State.PlayerControl.Position);
            Assert.Equal(source.Project.PlayerPosition, session.State.Actors.Get(relocatedActor).Position);
            Assert.True(session.Sites.TryRelocate(new DaggerfallRelocationDestination(destination.ProfileKey, "start")));
            Assert.Equal(destination.Site, session.Site.Active);
            Assert.False(session.State.Actors.TryGet(relocatedActor, out _));
            Assert.Equal(destination.Project.PlayerPosition, session.State.PlayerControl.Position);
            Assert.Equal(destination.InitialLook.YawRadians, session.State.PlayerControl.YawRadians);
            Assert.Equal(destination.InitialLook.PitchRadians, session.State.PlayerControl.PitchRadians);
            Assert.Equal(player, session.State.Actors.Player.Actor.Entity);
            Assert.Equal(2, spatial.ReplaceCalls);

            WorldPoint? positionBeforeInvalid = session.State.PlayerControl.Position;
            Assert.Throws<InvalidOperationException>(() => session.Sites.TryRelocate(new DaggerfallRelocationDestination(destination.ProfileKey, "missing")));
            Assert.Equal(positionBeforeInvalid, session.State.PlayerControl.Position);
            Assert.Equal(player, session.State.Actors.Player.Actor.Entity);
            Assert.Equal(2, spatial.ReplaceCalls);
            DaggerfallSiteReturnPoseSave savedReturnPose = DaggerfallSavePayload.Read(session.CaptureSave()).Site.ReturnPose!;
            Assert.Equal(sourceReturnPosition, new WorldPoint(savedReturnPose.X, savedReturnPose.Y, savedReturnPose.Z));
            save = session.CaptureSave();
        }

        List<string> resumedReleases = [];
        ContentFake resumedContent = new(resumedReleases);
        PopulateContent(resumedContent, source);
        PopulateContent(resumedContent, destination);
        SpatialFake resumedSpatial = SpatialFake.Create(resumedReleases);
        EngineContextFake resumedEngine = EngineContextFake.Create(resumedContent, resumedSpatial.Service, new AppearanceFake(resumedReleases));
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using DaggerfallSession restored = DaggerfallSession.Restore(resumedEngine.Context, new(definitions, source, DaggerfallTuning.Defaults, identity) { Profiles = profiles }, save);

        Assert.Equal(destination.Site, restored.Site.Active);
        Assert.Equal(destination.Project.PlayerPosition, restored.State.PlayerControl.Position);
        Assert.True(restored.TryTransitionTo(source.ProfileKey));
        Assert.Equal(source.Site, restored.Site.Active);
        // The spawned actor stayed in the source site's delta through the save and comes back with it.
        Assert.Equal(source.Project.PlayerPosition, restored.State.Actors.Get(relocatedActor).Position);
        DaggerfallSiteReturnPoseSave restoredReturnPose = DaggerfallSavePayload.Read(save).Site.ReturnPose!;
        Assert.Equal(new WorldPoint(restoredReturnPose.X, restoredReturnPose.Y, restoredReturnPose.Z), restored.State.PlayerControl.Position);
        Assert.Equal(2, resumedSpatial.ReplaceCalls);
    }

    [Fact]
    public void Save_restore_of_an_active_destination_retains_the_unloaded_return_site()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        ProductContent admitted = FullContent(root);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        DaggerfallSiteProfiles profiles = new([source, destination]);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        RulesetSavePayload save;
        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults)))
        {
            session.AdmitSiteProfiles(profiles);
            session.State.PlayerControl.MoveTo(new Vector3(8f, 2f, -4f));
            session.State.PlayerControl.YawRadians = .3f;
            session.State.PlayerControl.PitchRadians = -.1f;
            Assert.True(session.TryTransitionTo(destination.ProfileKey));
            save = session.CaptureSave();
        }

        List<string> resumedReleases = [];
        ContentFake resumedContent = new(resumedReleases);
        PopulateContent(resumedContent, source);
        PopulateContent(resumedContent, destination);
        SpatialFake resumedSpatial = SpatialFake.Create(resumedReleases);
        EngineContextFake resumedEngine = EngineContextFake.Create(resumedContent, resumedSpatial.Service, new AppearanceFake(resumedReleases));
        ResolvedCompositionIdentity identity = TestSessions.Resolve(admitted, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using DaggerfallSession restored = DaggerfallSession.Restore(resumedEngine.Context, new(definitions, source, DaggerfallTuning.Defaults, identity) { Profiles = profiles }, save);

        Assert.Equal(destination.Site, restored.Site.Active);
        Assert.True(restored.TryTransitionTo(source.ProfileKey));
        Assert.Equal(source.Site, restored.Site.Active);
        Assert.Equal(new WorldPoint(8f, 2f, -4f), restored.State.PlayerControl.Position);
        Assert.Equal(MathF.IEEERemainder(.3f + MathF.PI, MathF.Tau), restored.State.PlayerControl.YawRadians);
        Assert.Equal(-.1f, restored.State.PlayerControl.PitchRadians);
    }

    [Fact]
    public void Early_site_transition_failure_after_boarding_companions_restores_staged_party()
    {
        DaggerfallSiteProfile source = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        // Build an exterior profile whose site ID has no normalized map-pixel entry, so TryTransitionTo
        // throws inside early preparation (after BeforeSiteTransition boarded staged companions, before
        // candidate projection creation).
        DaggerfallSiteId missingCellSite = new(999, 999);
        DaggerfallSiteProfile brokenExterior = new(
            new ProjectFacts(source.Project.PlayerPosition, new Dictionary<long, AuthoredActor>()),
            source.Geometry, source.WorldAppearance, source.InitialLook, source.Materials,
            new Dictionary<long, NormalizedActorSprite>(), source.MobileSprites, source.Audio,
            source.ClassicPresentation, missingCellSite,
            profileKind: DaggerfallWorldProfileKind.Exterior,
            logicalProfileId: DaggerfallWorldProfileIds.Exterior(missingCellSite).LogicalId);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        foreach (var tex in source.TerrainTextures.Values) content.Add(tex.TexturePath, tex.TextureSha256);
        PopulateContent(content, brokenExterior);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        DaggerfallSessionComposition composition = new(TestPayload.Definitions, source, DaggerfallTuning.Defaults)
            { Profiles = new([source, brokenExterior]) };

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        session.State.Currency.ReceiveGold(500UL);
        var site = session.Site.ActiveSite!;
        long companionId = session.State.Npcs.RegisterCivilian(
            new DaggerfallNpcSite(site.Id.Region, site.Name, string.Empty),
            new DaggerfallNpcAppearance("breton", "Male", 0, 0, 0, 0),
            "civilian",
            ["talk"]);
        WorldPoint playerPos = session.State.PlayerControl.Position!.Value;
        WorldPoint companionPos = new(playerPos.X + 1.5f, playerPos.Y, playerPos.Z);
        session.State.Npcs.Place(companionId, session.Sites.ActiveProfile,
            WorldPoint.From(session.Exterior.LocalToProfile(companionPos.ToVector())));
        _ = session.Civilians.Materialize(companionId, new ActorPose(companionPos, 0f));
        var target = session.Dialogue.NpcTargets().Single(t => t.Identity.Value == (ulong)companionId);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);
        string rev = session.ActivationPanel.View.Dialogue!.Revision;
        session.Update(new ProductUpdate(OuterUpdate(1), [Ui(JsonSerializer.Serialize(new { action = "dialogue-topic", revision = rev, topic = "hire-companion" }))]));
        Assert.Contains(companionId, session.OverlandParties.StagedPartyMemberIds);
        Assert.True(session.State.Actors.TryGet(companionId, out _));

        // Transition fails early after BeforeSiteTransition boarded the companion; rollback must re-stage them.
        Assert.Throws<InvalidOperationException>(() => session.TryTransitionTo(brokenExterior.ProfileKey));
        Assert.Equal(source.ProfileKey, session.Sites.ActiveProfile);
        Assert.Contains(companionId, session.OverlandParties.StagedPartyMemberIds);
        Assert.True(session.State.Actors.TryGet(companionId, out _));
    }

    [Fact]
    public void Failure_inside_before_site_transition_after_boarding_restores_staged_party()
    {
        DaggerfallSiteProfile source = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        foreach (var tex in source.TerrainTextures.Values) content.Add(tex.TexturePath, tex.TextureSha256);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        DaggerfallSessionComposition composition = new(TestPayload.Definitions, source, DaggerfallTuning.Defaults)
            { Profiles = new([source, destination]) };

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        session.State.Currency.ReceiveGold(500UL);
        var site = session.Site.ActiveSite!;
        long companionId = session.State.Npcs.RegisterCivilian(
            new DaggerfallNpcSite(site.Id.Region, site.Name, string.Empty),
            new DaggerfallNpcAppearance("breton", "Male", 0, 0, 0, 0),
            "civilian",
            ["talk"]);
        WorldPoint playerPos = session.State.PlayerControl.Position!.Value;
        WorldPoint companionPos = new(playerPos.X + 1.5f, playerPos.Y, playerPos.Z);
        session.State.Npcs.Place(companionId, session.Sites.ActiveProfile,
            WorldPoint.From(session.Exterior.LocalToProfile(companionPos.ToVector())));
        _ = session.Civilians.Materialize(companionId, new ActorPose(companionPos, 0f));
        var target = session.Dialogue.NpcTargets().Single(t => t.Identity.Value == (ulong)companionId);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);
        string rev = session.ActivationPanel.View.Dialogue!.Revision;
        session.Update(new ProductUpdate(OuterUpdate(1), [Ui(JsonSerializer.Serialize(new { action = "dialogue-topic", revision = rev, topic = "hire-companion" }))]));
        Assert.Contains(companionId, session.OverlandParties.StagedPartyMemberIds);
        Assert.True(session.State.Actors.TryGet(companionId, out _));

        // Seed a malformed traffic-visitor ledger entry at the departing profile so ReleaseDepartingTrafficVisitors
        // throws AFTER BoardStagedPartyMembers has unloaded the staged hire and BEFORE BeforeSiteTransition returns.
        session.State.ActorLedger.Upsert(new ActorLedgerEntry(
            DurableId: 999_888_777L,
            Origin: new ActorOrigin(
                ActorOriginKind.SeededSlot,
                SiteProfile: new DaggerfallWorldProfileKeySave(new DaggerfallSiteIdSave(-1, -1), (int)DaggerfallWorldProfileKind.Exterior, string.Empty),
                SlotKey: "broken-traffic-visitor"),
            Location: ActorLocationOverride.AtSite(source.ProfileKey, detached: false, trafficVisitor: true)));

        // Transition fails inside BeforeSiteTransition after boarding; host rollback must re-stage the hire.
        Assert.ThrowsAny<Exception>(() => session.TryTransitionTo(destination.ProfileKey));
        Assert.Equal(source.ProfileKey, session.Sites.ActiveProfile);
        Assert.Contains(companionId, session.OverlandParties.StagedPartyMemberIds);
        Assert.True(session.State.Actors.TryGet(companionId, out _));
    }

    private static PerceptionReadoutResult PortalReceipt(PerceptionQueryRequest request, EntityId portalEntity) =>
        Receipt([.. request.Targets.Span.ToArray().Select(target => new PerceptionPair(
            1,
            target.Entity,
            1d,
            1d,
            target.Entity == portalEntity.Value ? PerceptionPairKind.Visible : PerceptionPairKind.Occluded,
            1d))]);
}
