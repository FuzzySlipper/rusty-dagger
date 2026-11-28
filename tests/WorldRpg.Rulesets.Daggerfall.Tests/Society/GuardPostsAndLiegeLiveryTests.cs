using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Politics;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Den #11167: Post-differentiated watch officers and liege-livery guards:
/// - Rank-and-file street patrols retain their region's local watch identity across political ownership changes.
/// - Special posts — palaces, keeps, local crown/governor offices, and one watch officer/knight at each gate
///   of proper walled cities (unwalled hamlets/villages keep purely local street watch) — wear the current
///   liege's livery (falling back to the region's own arms when independent).
/// - Board Sunday liege swaps update special posts live; conquest occupations layer liege-livery garrison
///   patrols on top of local watch.
/// - Exposed in both <c>actor.inspect</c> and <c>social.site</c>.
/// </summary>
public sealed class GuardPostsAndLiegeLiveryTests
{
    private const int BetonyRegion = 19;
    private const int DaggerfallRegion = 17;
    private const int WayrestRegion = 23;

    [Fact]
    public void Walled_cities_post_one_gate_officer_per_gate_while_unwalled_hamlets_keep_street_watch_only()
    {
        DaggerfallGuardTierTuning tiers = DaggerfallGuardTierTuning.Default;
        DaggerfallSiteRecord walledCity = TestPayload.Definitions.Locations.Records.First(site =>
            site.Exterior is { Blocks.Count: >= 25 }
            && TestPayload.Definitions.Factions.Factions.Values.Any(f => f.Type == 15 && f.Region == site.Id.Region && f.Sprites.Count > 0));
        DaggerfallSiteRecord unwalledHamlet = TestPayload.Definitions.Locations.Records.First(site =>
            site.Exterior is { Blocks.Count: > 0 and < 9 }
            && site.Kind != DaggerfallSiteKind.TownCity
            && !site.Exterior.BuildingTypes.Contains(16)
            && TestPayload.Definitions.Factions.Factions.Values.Any(f => f.Type == 15 && f.Region == site.Id.Region && f.Sprites.Count > 0));

        WorldPoint[] threeGates =
        [
            new(0f, 0f, 0f),
            new(320f, 0f, 0f),
            new(0f, 0f, -320f),
        ];

        IReadOnlyList<DaggerfallPopulationPlacement> walledPop = DaggerfallExteriorPopulation.Create(
            TestPayload.Definitions, walledCity, ClearCells(walledCity),
            gateAnchor: threeGates[0], guardTiers: tiers, gateAnchors: threeGates);
        DaggerfallPopulationPlacement[] walledGateOfficers = [.. walledPop.Where(p => p.CrackdownGuard == 0 && p.GuardPost == DaggerfallGuardPostKind.WalledCityGateOfficer)];
        DaggerfallPopulationPlacement[] walledStreetWatch = [.. walledPop.Where(p => p.CrackdownGuard == 0 && p.IsGuard && p.GuardPost == DaggerfallGuardPostKind.StreetWatch)];

        Assert.Equal(threeGates.Length, walledGateOfficers.Length);
        Assert.Equal(DaggerfallExteriorPopulation.WatchCaptainSlotId(walledCity), walledGateOfficers[0].Id);
        Assert.NotEmpty(walledStreetWatch);
        // Each gate officer is placed directly on the nearest clear outdoor cell to its assigned gate
        // and carries that gate anchor (R11167-2).
        for (int i = 0; i < threeGates.Length; i++)
        {
            DaggerfallPopulationPlacement officer = Assert.Single(walledGateOfficers, p => p.GatePostAnchor == threeGates[i]);
            float nearestPossibleDist = ClearCells(walledCity)
                .Select(c =>
                {
                    const float cellSize = (DaggerfallWorldGrid.HorizontalSize / 8f) / 64f;
                    int bx = c.X / 64;
                    int bz = c.Z / 64;
                    int sx = c.X - bx * 64;
                    int sy = 63 - (c.Z - bz * 64);
                    float x = bx * (DaggerfallWorldGrid.HorizontalSize / 8f) + (sx * 64 + 32) * (cellSize / 64f);
                    float z = bz * (DaggerfallWorldGrid.HorizontalSize / 8f) + (sy * 64 + 32) * (cellSize / 64f);
                    return new WorldPoint(x, 0f, -z).HorizontalDistanceTo(threeGates[i]);
                })
                .Min();
            Assert.True(
                officer.Position.HorizontalDistanceTo(threeGates[i]) <= nearestPossibleDist + 12f,
                $"Gate officer {i} was placed {officer.Position.HorizontalDistanceTo(threeGates[i]):F1}m from gate {threeGates[i]} (nearest clear cell {nearestPossibleDist:F1}m).");
        }

        // Unwalled hamlet (no gates) keeps purely local rank-and-file StreetWatch patrols (0 gate officers).
        IReadOnlyList<DaggerfallPopulationPlacement> hamletPop = DaggerfallExteriorPopulation.Create(
            TestPayload.Definitions, unwalledHamlet, ClearCells(unwalledHamlet), guardTiers: tiers, gateAnchors: null);
        Assert.DoesNotContain(hamletPop, p => p.GuardPost == DaggerfallGuardPostKind.WalledCityGateOfficer);
        Assert.Contains(hamletPop, p => p.CrackdownGuard == 0 && p.IsGuard && p.GuardPost == DaggerfallGuardPostKind.StreetWatch);
    }

    [Fact]
    public void Live_guard_appearances_and_sprite_tints_swap_on_liege_change_while_street_watch_stays_regional()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallSiteRecord betonySite = TestPayload.Definitions.Locations.Records.First(site =>
            site.Id.Region == BetonyRegion && site.Exterior is { Blocks.Count: > 0 });
        DaggerfallWorldProfileKey betonyExteriorKey = DaggerfallWorldProfileIds.Exterior(betonySite.Id);
        DaggerfallFactionDefinition betonyPeople = TestPayload.Definitions.Factions.Factions.Values
            .Where(f => f.Type == 15 && f.Region == BetonyRegion && f.Sprites.Count > 0)
            .OrderBy(f => f.Id)
            .First();

        WorldPoint gatePos = new(10f, 0f, -10f);
        WorldPoint streetPos = new(24f, 0f, -18f);
        DaggerfallPopulationPlacement gatePlacement = new("population/betony-test/dynamic/000", gatePos, 182, 0, betonyPeople.Id, 0, 11)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.WalledCityGateOfficer,
            GatePostAnchor = gatePos,
        };
        DaggerfallPopulationPlacement streetPlacement = new("population/betony-test/dynamic/001", streetPos, 182, 0, betonyPeople.Id, 0, 12)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.StreetWatch,
        };
        DaggerfallPopulationPlacement[] placements = [gatePlacement, streetPlacement];

        // ResolvePlacementIdentity consumes GuardPosts.ResolvePlacementAppearance:
        // Gate officer receives Daggerfall sovereign livery/faction, street watch keeps Betony local faction.
        DaggerfallGuardAppearanceOverride gateOverrideBefore = session.GuardPosts.ResolvePlacementAppearance(betonySite, gatePlacement);
        DaggerfallGuardAppearanceOverride streetOverrideBefore = session.GuardPosts.ResolvePlacementAppearance(betonySite, streetPlacement);
        Assert.True(gateOverrideBefore.UsesLiegeLivery);
        Assert.Equal("crown:daggerfall", gateOverrideBefore.LiveryKey);
        Assert.NotNull(gateOverrideBefore.Tint);
        Assert.False(streetOverrideBefore.UsesLiegeLivery);
        Assert.Null(streetOverrideBefore.Tint);
        Assert.Equal(betonyPeople.Id, streetOverrideBefore.FactionId);

        (DaggerfallNpcAppearance gateLookBefore, _, _) = DaggerfallSourcePopulation.ResolvePlacementIdentity(
            TestPayload.Definitions, gatePlacement, "breton", guardAppearance: gateOverrideBefore);
        (DaggerfallNpcAppearance streetLookBefore, _, _) = DaggerfallSourcePopulation.ResolvePlacementIdentity(
            TestPayload.Definitions, streetPlacement, "breton", guardAppearance: streetOverrideBefore);
        Assert.Equal(gateOverrideBefore.FactionId, gateLookBefore.FactionId);
        Assert.NotEqual(betonyPeople.Id, gateLookBefore.FactionId);
        Assert.Equal(betonyPeople.Id, streetLookBefore.FactionId);

        // Materialize both live guards with real ActorVisuals in ActiveAppearance and verify live livery sync!
        DaggerfallNpcSite npcSite = new(betonySite.Id.Region, betonySite.Name, string.Empty, betonyExteriorKey.LogicalId);
        long gateId = DaggerfallPeopleSlots.SeededSlotIdentity(betonySite.Id, $"{betonyExteriorKey.LogicalId}/{gatePlacement.Id}");
        long streetId = DaggerfallPeopleSlots.SeededSlotIdentity(betonySite.Id, $"{betonyExteriorKey.LogicalId}/{streetPlacement.Id}");
        session.State.Npcs.RegisterDeterministic(gateId, DaggerfallNpcKind.Civilian, gatePlacement.Id, npcSite, gateLookBefore, "guard", ["talk"], homeProfile: betonyExteriorKey);
        session.State.Npcs.RegisterDeterministic(streetId, DaggerfallNpcKind.Civilian, streetPlacement.Id, npcSite, streetLookBefore, "guard", ["talk"], homeProfile: betonyExteriorKey);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(gateId), ActorOrigin.Seeded(betonyExteriorKey, gatePlacement.Id), gatePos, new ActorPose(gatePos, 0f), Vector3.Zero);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(streetId), ActorOrigin.Seeded(betonyExteriorKey, streetPlacement.Id), streetPos, new ActorPose(streetPos, 0f), Vector3.Zero);

        NormalizedActorSprite sprite = session.Sites.Projection.Inputs.Project.Actors.Values
            .Select(p => session.Sites.Projection.Inputs.ActorSprites[p.EntityId])
            .First();
        session.ActiveAppearance.AdmitActor(gateId, sprite);
        session.ActiveAppearance.AdmitActor(streetId, sprite);

        // 1. Before board transfer: Betony -> Daggerfall.
        session.GuardPosts.ApplyLiveGuardAppearances(betonySite, session.Sites.Projection.Inputs, placements, session.State.Actors, session.State.Npcs, session.ActiveAppearance);
        ActorState gateActor = session.State.Actors.Get(gateId);
        ActorState streetActor = session.State.Actors.Get(streetId);
        Color daggerfallTint = gateOverrideBefore.Tint!.Value;
        Assert.Equal("crown:daggerfall", gateActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(daggerfallTint, gateActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(daggerfallTint, session.ActiveAppearance.ActiveTintFor(gateId));
        Assert.Equal(gateOverrideBefore.FactionId, session.State.Npcs.Require(gateId).Appearance.FactionId);

        Assert.Null(streetActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(new Color(1f, 1f, 1f, 1f), session.ActiveAppearance.ActiveTintFor(streetId));
        Assert.Equal(betonyPeople.Id, session.State.Npcs.Require(streetId).Appearance.FactionId);

        // 2. Political board transfers Betony to Wayrest -> gate officer swaps live appearance & tint; street watch stays Betony!
        Board board = session.PoliticalBoard!.Board;
        Region betonyBoardRegion = board.Region("betony");
        board.SetAllegiance(betonyBoardRegion, board.Seat("wayrest"));
        board.Consolidate(betonyBoardRegion, board.Turn + Card.ConsolidationWeeks);

        session.GuardPosts.ApplyLiveGuardAppearances(betonySite, session.Sites.Projection.Inputs, placements, session.State.Actors, session.State.Npcs, session.ActiveAppearance);
        DaggerfallGuardAppearanceOverride gateOverrideWayrest = session.GuardPosts.ResolvePlacementAppearance(betonySite, gatePlacement);
        Color wayrestTint = gateOverrideWayrest.Tint!.Value;
        Assert.NotEqual(daggerfallTint, wayrestTint);
        Assert.Equal("crown:wayrest", gateActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(wayrestTint, gateActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(wayrestTint, session.ActiveAppearance.ActiveTintFor(gateId));
        Assert.Equal(gateOverrideWayrest.FactionId, session.State.Npcs.Require(gateId).Appearance.FactionId);

        // Street watch MUST remain untouched local Betony look.
        Assert.Null(streetActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(new Color(1f, 1f, 1f, 1f), session.ActiveAppearance.ActiveTintFor(streetId));
        Assert.Equal(betonyPeople.Id, session.State.Npcs.Require(streetId).Appearance.FactionId);

        // 3. Independent fallback (Allegiance = null) -> gate officer swaps to Betony regional arms tint!
        board.SetAllegiance(betonyBoardRegion, null);
        board.Consolidate(betonyBoardRegion, board.Turn);
        session.GuardPosts.ApplyLiveGuardAppearances(betonySite, session.Sites.Projection.Inputs, placements, session.State.Actors, session.State.Npcs, session.ActiveAppearance);
        DaggerfallGuardAppearanceOverride gateOverrideIndep = session.GuardPosts.ResolvePlacementAppearance(betonySite, gatePlacement);
        Assert.Equal($"region:{BetonyRegion}", gateActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(gateOverrideIndep.Tint, gateActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.NotEqual(wayrestTint, gateActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(gateOverrideIndep.Tint!.Value, session.ActiveAppearance.ActiveTintFor(gateId));
    }

    [Fact]
    public void Refreshed_crowd_snapshot_changes_officer_appearance_on_liege_swap_while_street_watch_stays_unchanged()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallSiteRecord betonySite = TestPayload.Definitions.Locations.Records.First(site =>
            site.Id.Region == BetonyRegion && site.Exterior is { Blocks.Count: > 0 });
        DaggerfallWorldProfileKey betonyExteriorKey = DaggerfallWorldProfileIds.Exterior(betonySite.Id);
        DaggerfallFactionDefinition betonyPeople = TestPayload.Definitions.Factions.Factions.Values
            .Where(f => f.Type == 15 && f.Region == BetonyRegion && f.Sprites.Count > 0)
            .OrderBy(f => f.Id)
            .First();

        WorldPoint gatePos = new(10f, 0f, -10f);
        WorldPoint streetPos = new(24f, 0f, -18f);
        DaggerfallPopulationPlacement gatePlacement = new("population/betony-crowd/dynamic/000", gatePos, 182, 0, betonyPeople.Id, 0, 31)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.WalledCityGateOfficer,
            GatePostAnchor = gatePos,
        };
        DaggerfallPopulationPlacement streetPlacement = new("population/betony-crowd/dynamic/001", streetPos, 182, 0, betonyPeople.Id, 0, 32)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.StreetWatch,
        };
        DaggerfallPopulationPlacement[] placements = [gatePlacement, streetPlacement];

        DaggerfallNpcSite npcSite = new(betonySite.Id.Region, betonySite.Name, string.Empty, betonyExteriorKey.LogicalId);
        long gateId = DaggerfallPeopleSlots.SeededSlotIdentity(betonySite.Id, $"{betonyExteriorKey.LogicalId}/{gatePlacement.Id}");
        long streetId = DaggerfallPeopleSlots.SeededSlotIdentity(betonySite.Id, $"{betonyExteriorKey.LogicalId}/{streetPlacement.Id}");
        DaggerfallNpcAppearance initialLook = new("breton", "Male", 182, 0, 31, betonyPeople.Id);
        session.State.Npcs.RegisterDeterministic(gateId, DaggerfallNpcKind.Civilian, gatePlacement.Id, npcSite, initialLook, "guard", ["talk"], homeProfile: betonyExteriorKey);
        session.State.Npcs.RegisterDeterministic(streetId, DaggerfallNpcKind.Civilian, streetPlacement.Id, npcSite, initialLook, "guard", ["talk"], homeProfile: betonyExteriorKey);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(gateId), ActorOrigin.Seeded(betonyExteriorKey, gatePlacement.Id), gatePos, new ActorPose(gatePos, 0f), Vector3.Zero);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(streetId), ActorOrigin.Seeded(betonyExteriorKey, streetPlacement.Id), streetPos, new ActorPose(streetPos, 0f), Vector3.Zero);
        session.State.Npcs.Bind(gateId, session.Sites.ActiveProfile);
        session.State.Npcs.Bind(streetId, session.Sites.ActiveProfile);

        NormalizedActorSprite sprite = session.Sites.Projection.Inputs.Project.Actors.Values
            .Select(p => session.Sites.Projection.Inputs.ActorSprites[p.EntityId])
            .First();
        session.ActiveAppearance.AdmitActor(gateId, sprite);
        session.ActiveAppearance.AdmitActor(streetId, sprite);

        // Wire the real refreshed gsplat crowd (DaggerfallPeopleSwitch) onto ActiveAppearance and verify
        // the actual AppearanceFact submitted to Engine swaps on liege change while street watch stays unchanged!
        DaggerfallArtReplacements art = DaggerfallPeopleSwitchTests.Art();
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = DaggerfallPeopleSwitchTests.Clips(art.SplatPeople!);
        PartsRigsRecorder rigs = PartsRigsRecorder.Create();
        DaggerfallPeopleStage stage = new(session.State.Actors, _ => true, session.State.PlayerControl, (at, _) => WorldPoint.From(at));
        using DaggerfallPeopleSwitch people = new(
            art.PeopleRig,
            art.SplatPeople,
            DaggerfallPeopleSwitchTests.Shipped(),
            () => rigs.Service,
            () => animation.Service,
            () => new ContentFake([]),
            1.3f,
            DaggerfallSplatPeopleTuning.Default,
            session.State.Actors,
            stage,
            [385],
            _ => "npc-385",
            _ => 1,
            () => true,
            _ => { });
        session.ActiveAppearance.UsePeopleRigs(() => people);

        ulong gateObjId = DaggerfallPresentationObjectIds.Gameplay(gateId, "Actor");
        ulong streetObjId = DaggerfallPresentationObjectIds.Gameplay(streetId, "Actor");

        // 1. Before board transfer: Betony answers to Daggerfall.
        session.GuardPosts.ApplyLiveGuardAppearances(betonySite, session.Sites.Projection.Inputs, placements, session.State.Actors, session.State.Npcs, session.ActiveAppearance);
        session.ActiveAppearance.Publish(session.State.Actors);
        AppearanceFact[] snapBefore = fixture.Appearance.Snapshots[^1];
        Appearance gateAppBefore = Assert.Single(snapBefore, f => f.ObjectId == gateObjId).Appearance;
        Appearance streetAppBefore = Assert.Single(snapBefore, f => f.ObjectId == streetObjId).Appearance;
        SplatAppearanceRequest gateSplatBefore = animation.Splats.Last(s => ReferenceEquals(s.Appearance, gateAppBefore));
        SplatAppearanceRequest streetSplatBefore = animation.Splats.Last(s => ReferenceEquals(s.Appearance, streetAppBefore));
        Assert.NotEqual(Vector3.One, gateSplatBefore.Multiplier);
        Assert.Equal(Vector3.One, streetSplatBefore.Multiplier);

        // 2. Political board transfers Betony to Wayrest -> published crowd Appearance for gate officer changes to Wayrest tint!
        Board board = session.PoliticalBoard!.Board;
        Region betonyBoardRegion = board.Region("betony");
        board.SetAllegiance(betonyBoardRegion, board.Seat("wayrest"));
        board.Consolidate(betonyBoardRegion, board.Turn + Card.ConsolidationWeeks);
        session.GuardPosts.ApplyLiveGuardAppearances(betonySite, session.Sites.Projection.Inputs, placements, session.State.Actors, session.State.Npcs, session.ActiveAppearance);
        session.ActiveAppearance.Publish(session.State.Actors);
        AppearanceFact[] snapWayrest = fixture.Appearance.Snapshots[^1];
        Appearance gateAppWayrest = Assert.Single(snapWayrest, f => f.ObjectId == gateObjId).Appearance;
        Appearance streetAppWayrest = Assert.Single(snapWayrest, f => f.ObjectId == streetObjId).Appearance;
        Assert.NotSame(gateAppBefore, gateAppWayrest);
        Assert.Same(streetAppBefore, streetAppWayrest);
        SplatAppearanceRequest gateSplatWayrest = animation.Splats.Last(s => ReferenceEquals(s.Appearance, gateAppWayrest));
        Assert.NotEqual(gateSplatBefore.Multiplier, gateSplatWayrest.Multiplier);
        Assert.NotEqual(Vector3.One, gateSplatWayrest.Multiplier);

        // 3. Independent fallback -> published crowd Appearance for gate officer changes to Betony regional arms tint!
        board.SetAllegiance(betonyBoardRegion, null);
        board.Consolidate(betonyBoardRegion, board.Turn);
        session.GuardPosts.ApplyLiveGuardAppearances(betonySite, session.Sites.Projection.Inputs, placements, session.State.Actors, session.State.Npcs, session.ActiveAppearance);
        session.ActiveAppearance.Publish(session.State.Actors);
        AppearanceFact[] snapIndep = fixture.Appearance.Snapshots[^1];
        Appearance gateAppIndep = Assert.Single(snapIndep, f => f.ObjectId == gateObjId).Appearance;
        Appearance streetAppIndep = Assert.Single(snapIndep, f => f.ObjectId == streetObjId).Appearance;
        Assert.NotSame(gateAppWayrest, gateAppIndep);
        Assert.Same(streetAppBefore, streetAppIndep);
        SplatAppearanceRequest gateSplatIndep = animation.Splats.Last(s => ReferenceEquals(s.Appearance, gateAppIndep));
        Assert.NotEqual(gateSplatWayrest.Multiplier, gateSplatIndep.Multiplier);
    }

    [Fact]
    public void Sync_resolves_each_resident_guard_against_its_own_site_without_cross_site_corruption()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallSiteRecord daggerfallSite = TestPayload.Definitions.Locations.Records.First(site =>
            site.Id.Region == DaggerfallRegion && site.Exterior is { Blocks.Count: >= 16 });
        DaggerfallSiteRecord betonySite = TestPayload.Definitions.Locations.Records.First(site =>
            site.Id.Region == BetonyRegion && site.Exterior is { Blocks.Count: > 0 });
        DaggerfallWorldProfileKey daggerfallKey = DaggerfallWorldProfileIds.Exterior(daggerfallSite.Id);
        DaggerfallWorldProfileKey betonyKey = DaggerfallWorldProfileIds.Exterior(betonySite.Id);
        DaggerfallFactionDefinition daggerfallPeople = TestPayload.Definitions.Factions.Factions.Values
            .Where(f => f.Type == 15 && f.Region == DaggerfallRegion && f.Sprites.Count > 0).OrderBy(f => f.Id).First();
        DaggerfallFactionDefinition betonyPeople = TestPayload.Definitions.Factions.Factions.Values
            .Where(f => f.Type == 15 && f.Region == BetonyRegion && f.Sprites.Count > 0).OrderBy(f => f.Id).First();

        DaggerfallPopulationPlacement dfGate = new("population/df-resident-test/dynamic/000", new WorldPoint(10, 0, -10), 182, 0, daggerfallPeople.Id, 0, 41)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.WalledCityGateOfficer,
            GatePostAnchor = new WorldPoint(10, 0, -8),
        };
        DaggerfallPopulationPlacement betonyGate = new("population/betony-resident-test/dynamic/000", new WorldPoint(50, 0, -50), 182, 0, betonyPeople.Id, 0, 42)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.WalledCityGateOfficer,
            GatePostAnchor = new WorldPoint(50, 0, -48),
        };

        // Transfer Betony to Wayrest while Daggerfall remains Daggerfall.
        Board board = session.PoliticalBoard!.Board;
        board.SetAllegiance(board.Region("betony"), board.Seat("wayrest"));
        board.Consolidate(board.Region("betony"), board.Turn + Card.ConsolidationWeeks);

        long dfGateId = DaggerfallPeopleSlots.SeededSlotIdentity(daggerfallSite.Id, $"{daggerfallKey.LogicalId}/{dfGate.Id}");
        long betonyGateId = DaggerfallPeopleSlots.SeededSlotIdentity(betonySite.Id, $"{betonyKey.LogicalId}/{betonyGate.Id}");

        DaggerfallNpcAppearance dfLook = new("breton", "Male", 182, 0, 41, daggerfallPeople.Id);
        DaggerfallNpcAppearance betonyLook = new("breton", "Male", 182, 0, 42, betonyPeople.Id);
        session.State.Npcs.RegisterDeterministic(dfGateId, DaggerfallNpcKind.Civilian, dfGate.Id,
            new DaggerfallNpcSite(daggerfallSite.Id.Region, daggerfallSite.Name, string.Empty, daggerfallKey.LogicalId), dfLook, "guard", ["talk"], homeProfile: daggerfallKey);
        session.State.Npcs.RegisterDeterministic(betonyGateId, DaggerfallNpcKind.Civilian, betonyGate.Id,
            new DaggerfallNpcSite(betonySite.Id.Region, betonySite.Name, string.Empty, betonyKey.LogicalId), betonyLook, "guard", ["talk"], homeProfile: betonyKey);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(dfGateId), ActorOrigin.Seeded(daggerfallKey, dfGate.Id), dfGate.Position, new ActorPose(dfGate.Position, 0f), Vector3.Zero);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(betonyGateId), ActorOrigin.Seeded(betonyKey, betonyGate.Id), betonyGate.Position, new ActorPose(betonyGate.Position, 0f), Vector3.Zero);
        session.State.Npcs.Bind(dfGateId, daggerfallKey);
        session.State.Npcs.Bind(betonyGateId, betonyKey);

        DaggerfallSiteProfile baseProfile = session.Sites.Projection.Inputs;
        DaggerfallSiteProfile dfProfile = new(baseProfile.Project, baseProfile.Geometry, baseProfile.WorldAppearance, baseProfile.InitialLook,
            baseProfile.Materials, baseProfile.ActorSprites, baseProfile.MobileSprites, baseProfile.Audio, baseProfile.ClassicPresentation,
            site: daggerfallSite.Id, profileKind: DaggerfallWorldProfileKind.Exterior, logicalProfileId: daggerfallKey.LogicalId, population: [dfGate]);
        DaggerfallSiteProfile betonyProfile = new(baseProfile.Project, baseProfile.Geometry, baseProfile.WorldAppearance, baseProfile.InitialLook,
            baseProfile.Materials, baseProfile.ActorSprites, baseProfile.MobileSprites, baseProfile.Audio, baseProfile.ClassicPresentation,
            site: betonySite.Id, profileKind: DaggerfallWorldProfileKind.Exterior, logicalProfileId: betonyKey.LogicalId, population: [betonyGate]);

        // 1. Apply with Betony active first so Betony's gate officer gets Wayrest livery.
        session.GuardPosts.ApplyLiveGuardAppearances(betonySite, betonyProfile, [betonyGate], session.State.Actors, session.State.Npcs, null);
        ActorState dfActor = session.State.Actors.Get(dfGateId);
        ActorState betonyActor = session.State.Actors.Get(betonyGateId);
        Color wayrestTint = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.WalledCityGateOfficer).LiveryTint!.Value;
        Assert.Equal("crown:wayrest", betonyActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(wayrestTint, betonyActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        // Daggerfall's resident guard was NOT corrupted by Betony's active sync!
        Assert.Null(dfActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);

        // 2. Now switch active site to Daggerfall WITHOUT a resident resolver: Daggerfall gets crown:daggerfall,
        // and Betony's resident gate officer MUST keep its Wayrest livery untouched (never overwritten to Daggerfall or StreetWatch)!
        session.GuardPosts.ApplyLiveGuardAppearances(daggerfallSite, dfProfile, [dfGate], session.State.Actors, session.State.Npcs, null);
        Assert.Equal("crown:daggerfall", dfActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal("crown:wayrest", betonyActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(wayrestTint, betonyActor.Actor.Get<ActorRenderComponent>().Spec.Tint);

        // 3. Now transfer Betony to Sentinel and run with Daggerfall active + a resident profile resolver:
        // Daggerfall keeps crown:daggerfall while Betony's resident gate officer updates accurately to crown:sentinel!
        board.SetAllegiance(board.Region("betony"), board.Seat("sentinel"));
        session.GuardPosts.ApplyLiveGuardAppearances(
            daggerfallSite,
            dfProfile,
            [dfGate],
            session.State.Actors,
            session.State.Npcs,
            null,
            resolveProfileContext: key => key == betonyKey
                ? (betonySite, betonyProfile, [betonyGate], null)
                : null);
        Assert.Equal("crown:daggerfall", dfActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal("crown:sentinel", betonyActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
    }

    [Fact]
    public void Interior_guard_promotion_and_spawn_apply_and_preserve_liege_livery_with_unchanged_politics()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallSiteRecord site = session.Site.ActiveSite!;
        DaggerfallWorldProfileKey activeKey = session.Sites.ActiveProfile;
        WorldPoint origin = session.State.PlayerControl.Position ?? new WorldPoint(0, 0, 0);

        // Complete initial arrival sync so _lastGuardLiverySignature is cached with unchanged politics.
        session.SyncActiveGuardLivery();

        // Register & materialize a crown-office/palace guard (faction Type 1/7/14 classifies as CrownOfficeGuard
        // in any profile, matching palace/office guards) and sync its initial sovereign livery.
        DaggerfallFactionDefinition crownFaction = TestPayload.Definitions.Factions.Factions.Values
            .First(f => f.Type is 1 or 7 or 14);
        long officeGuardId = DaggerfallPeopleSlots.SeededSlotIdentity(site.Id, $"{activeKey.LogicalId}/t11167-r4/office-guard");
        DaggerfallNpcSite npcSite = new(site.Id.Region, site.Name, "1/1/0", activeKey.LogicalId);
        DaggerfallNpcAppearance look = new("breton", "Male", 182, 0, 88, crownFaction.Id);
        session.State.Npcs.RegisterDeterministic(
            officeGuardId, DaggerfallNpcKind.Civilian, "t11167-r4/office-guard", npcSite, look, "guard", ["talk"],
            displayName: "Captain Vane", homeProfile: activeKey);
        session.Roster.MaterializeDeterministicCivilian(
            session.State.Npcs.Require(officeGuardId),
            ActorOrigin.Seeded(activeKey, "t11167-r4/office-guard"),
            new WorldPoint(origin.X + 4f, origin.Y, origin.Z),
            new ActorPose(new WorldPoint(origin.X + 4f, origin.Y, origin.Z), 0f),
            Vector3.Zero);
        session.State.Npcs.Bind(officeGuardId, activeKey);

        NormalizedActorSprite sprite = session.Sites.Projection.Inputs.Project.Actors.Values
            .Select(p => session.Sites.Projection.Inputs.ActorSprites[p.EntityId])
            .First();
        session.ActiveAppearance.AdmitActor(officeGuardId, sprite);

        // Run normal reconciliation with UNCHANGED politics: newly admitted office guard receives sovereign livery!
        session.ReconcileGuardLiveryIfAllegianceChanged();
        DaggerfallGuardLiveryResolution expected = session.GuardPosts.ResolveLivery(site, site.Id.Region, DaggerfallGuardPostKind.CrownOfficeGuard);
        ActorState officeActor = session.State.Actors.Get(officeGuardId);
        Assert.Equal(expected.LiveryKey, officeActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(expected.LiveryTint, officeActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(expected.LiveryTint!.Value, session.ActiveAppearance.ActiveTintFor(officeGuardId));

        // Promote the guard to an active DirectionalMobile(146) city watch combatant (crime response) with UNCHANGED politics!
        // Promotion MUST preserve LiveryKey, Tint, and ActiveAppearance sprite tint instead of dropping them!
        DaggerfallGuardTierProfile capitalProfile = DaggerfallGuardTierTuning.Default.Capital;
        session.Roster.PromoteToCityWatch(officeGuardId, guardTier: capitalProfile);
        Assert.Equal(ActorVisualKind.DirectionalMobile, officeActor.Actor.Get<ActorRenderComponent>().Spec.Kind);
        Assert.Equal(expected.LiveryKey, officeActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(expected.LiveryTint, officeActor.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(expected.LiveryTint!.Value, session.ActiveAppearance.ActiveTintFor(officeGuardId));

        // Even after a subsequent normal update check with unchanged politics, livery remains intact.
        session.ReconcileGuardLiveryIfAllegianceChanged();
        Assert.Equal(expected.LiveryKey, officeActor.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(expected.LiveryTint!.Value, session.ActiveAppearance.ActiveTintFor(officeGuardId));

        // Also verify spawning a fresh crime-response watch guard in a Palace interior with unchanged politics receives PalaceGuard liege livery!
        DaggerfallSiteProfile baseProfile = session.Sites.Projection.Inputs;
        DaggerfallInteriorBuilding palaceInterior = new(0, 0, new DaggerfallRmbBuildingId("PALAAA00.RMB", 0), 16, 0);
        DaggerfallSiteProfile palaceProfile = new(baseProfile.Project, baseProfile.Geometry, baseProfile.WorldAppearance, baseProfile.InitialLook,
            baseProfile.Materials, baseProfile.ActorSprites, baseProfile.MobileSprites, baseProfile.Audio, baseProfile.ClassicPresentation,
            site: site.Id, profileKind: DaggerfallWorldProfileKind.Interior, logicalProfileId: $"{activeKey.LogicalId}/palace",
            interiorBuilding: palaceInterior);
        DaggerfallActorDefinition watchDef = TestPayload.Definitions.Actors.Values.First(a => a.MobileId == 146);
        long spawnedGuardId = session.Roster.Spawn(watchDef.Id.Value, new ActorPose(new WorldPoint(origin.X + 6f, origin.Y, origin.Z), 0f), guardTier: capitalProfile);
        session.GuardPosts.ApplyLiveGuardAppearances(site, palaceProfile, [], session.State.Actors, session.State.Npcs, session.ActiveAppearance);
        DaggerfallGuardLiveryResolution expectedPalace = session.GuardPosts.ResolveLivery(site, site.Id.Region, DaggerfallGuardPostKind.PalaceGuard);
        ActorState spawnedGuard = session.State.Actors.Get(spawnedGuardId);
        Assert.Equal(expectedPalace.LiveryKey, spawnedGuard.Actor.Get<ActorRenderComponent>().Spec.LiveryKey);
        Assert.Equal(expectedPalace.LiveryTint, spawnedGuard.Actor.Get<ActorRenderComponent>().Spec.Tint);
        Assert.Equal(expectedPalace.LiveryTint!.Value, session.ActiveAppearance.ActiveTintFor(spawnedGuardId));
    }

    [Fact]
    public void Walled_city_gate_officers_hold_their_assigned_gate_post_instead_of_wandering_away()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallSiteRecord walledCity = TestPayload.Definitions.Locations.Records.First(site =>
            site.Exterior is { Blocks.Count: >= 25 }
            && TestPayload.Definitions.Factions.Factions.Values.Any(f => f.Type == 15 && f.Region == site.Id.Region && f.Sprites.Count > 0));
        DaggerfallWorldProfileKey exteriorKey = DaggerfallWorldProfileIds.Exterior(walledCity.Id);
        DaggerfallFactionDefinition people = TestPayload.Definitions.Factions.Factions.Values
            .Where(f => f.Type == 15 && f.Region == walledCity.Id.Region && f.Sprites.Count > 0)
            .OrderBy(f => f.Id)
            .First();

        WorldPoint gatePos = new(16f, 0f, -16f);
        WorldPoint gateAnchor = new(16f, 0f, -12f);
        WorldPoint walkerPos = new(32f, 0f, -24f);
        DaggerfallPopulationPlacement gatePlacement = new("population/walled-gate-test/dynamic/000", gatePos, 182, 0, people.Id, 0, 21)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.WalledCityGateOfficer,
            GatePostAnchor = gateAnchor,
        };
        DaggerfallPopulationPlacement streetPlacement = new("population/walled-gate-test/dynamic/001", walkerPos, 182, 0, people.Id, 0, 22)
        {
            IsGuard = true,
            GuardPost = DaggerfallGuardPostKind.StreetWatch,
        };

        // Construct a minimal exterior profile carrying these two placements and drive DaggerfallSourcePopulation.Step directly!
        DaggerfallSiteProfile baseProfile = session.Sites.Projection.Inputs;
        DaggerfallSiteProfile exteriorProfile = new(
            baseProfile.Project,
            baseProfile.Geometry,
            baseProfile.WorldAppearance,
            baseProfile.InitialLook,
            baseProfile.Materials,
            baseProfile.ActorSprites,
            baseProfile.MobileSprites,
            baseProfile.Audio,
            baseProfile.ClassicPresentation,
            site: walledCity.Id,
            doors: baseProfile.Doors,
            profileKind: DaggerfallWorldProfileKind.Exterior,
            logicalProfileId: exteriorKey.LogicalId,
            billboardSprites: baseProfile.BillboardSprites,
            population: [gatePlacement, streetPlacement]);

        DaggerfallNpcSite npcSite = new(walledCity.Id.Region, walledCity.Name, string.Empty, exteriorKey.LogicalId);
        long gateId = DaggerfallPeopleSlots.SeededSlotIdentity(walledCity.Id, $"{exteriorKey.LogicalId}/{gatePlacement.Id}");
        long streetId = DaggerfallPeopleSlots.SeededSlotIdentity(walledCity.Id, $"{exteriorKey.LogicalId}/{streetPlacement.Id}");
        DaggerfallNpcAppearance look = new("breton", "Male", 182, 0, 21, people.Id);
        session.State.Npcs.RegisterDeterministic(gateId, DaggerfallNpcKind.Civilian, gatePlacement.Id, npcSite, look, "guard", ["talk"], homeProfile: exteriorKey);
        session.State.Npcs.RegisterDeterministic(streetId, DaggerfallNpcKind.Civilian, streetPlacement.Id, npcSite, look, "guard", ["talk"], homeProfile: exteriorKey);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(gateId), ActorOrigin.Seeded(exteriorKey, gatePlacement.Id), gatePos, new ActorPose(gatePos, 0f), Vector3.Zero);
        session.Roster.MaterializeDeterministicCivilian(session.State.Npcs.Require(streetId), ActorOrigin.Seeded(exteriorKey, streetPlacement.Id), walkerPos, new ActorPose(walkerPos, 0f), Vector3.Zero);
        session.State.Npcs.Bind(gateId, exteriorKey);
        session.State.Npcs.Bind(streetId, exteriorKey);

        List<(long ActorId, IReadOnlyList<WorldPoint>? Route, float WaypointDistance)> observedSteps = [];
        DaggerfallSourcePopulation pop = new(
            session.State.Npcs,
            session.State.Actors,
            session.State.PlayerControl,
            TestPayload.Definitions,
            DaggerfallTuning.Defaults.CivilianWander,
            session.Civilians,
            () => exteriorProfile,
            () => exteriorKey,
            () => session.ActiveAppearance,
            () => true,
            () => true,
            point => point,
            point => point,
            _ => walledCity,
            () => true,
            () => false,
            _ => false,
            (actor, policy, step, dt) =>
            {
                observedSteps.Add((actor.DurableId, actor.Wander.Route, policy.WaypointDistance));
                // Simulate movement toward staged route or random wander direction.
                if (actor.Wander.Route is [var post])
                {
                    Vector3 delta = post.ToVector() - actor.Position.ToVector();
                    if (delta.Length() > 0.2f)
                    {
                        Vector3 next = actor.Position.ToVector() + Vector3.Normalize(delta) * MathF.Min(delta.Length(), policy.MovementSpeedUnitsPerSecond * dt);
                        actor.ApplyPose(new ActorPose(WorldPoint.From(next), actor.HeadingYawRadians));
                    }
                }
                else
                {
                    actor.ApplyPose(new ActorPose(WorldPoint.From(actor.Position.ToVector() + new Vector3(policy.MovementSpeedUnitsPerSecond * dt, 0f, 0f)), 0f));
                }
            },
            _ => { },
            session.State.ActorLedger,
            resolveGuardAppearance: session.GuardPosts.ResolvePlacementAppearance);

        ActorState gateActor = session.State.Actors.Get(gateId);
        ActorState streetActor = session.State.Actors.Get(streetId);

        // Step 1..20 while standing at gate: gate officer stays staged at gatePos and never wanders away,
        // while the street watchman patrols freely without a fixed gate tether.
        for (ulong step = 1; step <= 20; step++)
            pop.Step(step, 0.5f);

        Assert.NotNull(gateActor.Wander.Route);
        Assert.Single(gateActor.Wander.Route);
        Assert.Equal(gatePos, gateActor.Wander.Route[0]);
        Assert.True(gateActor.Position.HorizontalDistanceTo(gatePos) <= 0.25f,
            $"Gate officer drifted {gateActor.Position.HorizontalDistanceTo(gatePos):F2}m from gate post.");
        Assert.Null(streetActor.Wander.Route);
        Assert.True(streetActor.Position.HorizontalDistanceTo(walkerPos) > 5f,
            "Street watchman should continue patrolling rather than holding a fixed post.");

        // Displace the gate officer away from the gate and step again: the officer routes back to their gate post!
        gateActor.ApplyPose(new ActorPose(new WorldPoint(gatePos.X + 8f, gatePos.Y, gatePos.Z), 0f));
        for (ulong step = 21; step <= 40; step++)
            pop.Step(step, 0.5f);
        Assert.True(gateActor.Position.HorizontalDistanceTo(gatePos) <= 0.25f,
            $"Displaced gate officer failed to return to gate post (distance {gateActor.Position.HorizontalDistanceTo(gatePos):F2}m).");
    }

    [Fact]
    public void Special_posts_swap_livery_on_liege_change_while_street_watch_stay_regional_and_occupation_adds_garrison()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallSiteRecord betonySite = TestPayload.Definitions.Locations.Records.First(site =>
            site.Id.Region == BetonyRegion && site.Exterior is { Blocks.Count: > 0 });

        // 1. Before board change: Betony answers to Daggerfall in the catalog.
        DaggerfallGuardLiveryResolution streetBefore = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.StreetWatch);
        DaggerfallGuardLiveryResolution gateBefore = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.WalledCityGateOfficer);
        DaggerfallGuardLiveryResolution palaceBefore = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.PalaceGuard);
        DaggerfallGuardLiveryResolution officeBefore = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.CrownOfficeGuard);

        Assert.False(streetBefore.UsesLiegeLivery);
        Assert.Equal("Betony", streetBefore.LiveryOwnerName);
        Assert.True(gateBefore.UsesLiegeLivery && gateBefore.IsOfficer);
        Assert.True(palaceBefore.UsesLiegeLivery && palaceBefore.IsOfficer);
        Assert.True(officeBefore.UsesLiegeLivery && officeBefore.IsOfficer);
        Assert.Equal("Daggerfall", gateBefore.LiveryOwnerName);
        Assert.Equal("Daggerfall", palaceBefore.LiveryOwnerName);
        Assert.Equal("Daggerfall", officeBefore.LiveryOwnerName);
        Assert.False(session.GuardPosts.IsRegionOccupied(BetonyRegion));
        Assert.Equal(0, session.GuardPosts.OccupationGarrisonCount(betonySite));

        // 2. Political board transfers Betony to Wayrest under active conquest consolidation (Turn < ContestableFrom)!
        Board board = session.PoliticalBoard!.Board;
        Region betonyBoardRegion = board.Region("betony");
        board.SetAllegiance(betonyBoardRegion, board.Seat("wayrest"));
        board.Consolidate(betonyBoardRegion, board.Turn + Card.ConsolidationWeeks);

        // Rank-and-file street watch STAY Betony; gate officers, palace guards, crown office guards & occupation garrison SWAP to Wayrest!
        DaggerfallGuardLiveryResolution streetAfter = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.StreetWatch);
        DaggerfallGuardLiveryResolution gateAfter = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.WalledCityGateOfficer);
        DaggerfallGuardLiveryResolution palaceAfter = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.PalaceGuard);
        DaggerfallGuardLiveryResolution garrisonAfter = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.OccupationGarrison);

        Assert.Equal("Betony", streetAfter.LiveryOwnerName);
        Assert.False(streetAfter.UsesLiegeLivery);
        Assert.Equal("Wayrest", gateAfter.LiveryOwnerName);
        Assert.Equal("wayrest", gateAfter.LiverySlug);
        Assert.Equal("Wayrest", palaceAfter.LiveryOwnerName);
        Assert.Equal("Wayrest", garrisonAfter.LiveryOwnerName);
        Assert.True(garrisonAfter.IsOccupyingGarrison);

        // Conquest occupation layers liege-livery garrison patrols on top of local watch with ZERO CrimeCrackdown tokens!
        Assert.True(session.GuardPosts.IsRegionOccupied(BetonyRegion));
        int garrisonCount = session.GuardPosts.OccupationGarrisonCount(betonySite);
        Assert.True(garrisonCount >= 1);

        DaggerfallPopulationPlacement garrisonSlot1 = new("occ-1", new WorldPoint(0, 0, 0), 182, 0, 518, 0, 1) { IsGuard = true, CrackdownGuard = 1 };
        Assert.Equal(DaggerfallGuardPostKind.OccupationGarrison, session.GuardPosts.ClassifyPlacement(betonySite, garrisonSlot1));
        DaggerfallScheduleDecision garrisonDecision = session.EvaluateExteriorPlacementSchedule(betonySite.Id, garrisonSlot1, 999_001L, 24);
        Assert.Equal(DaggerfallSchedulePlacement.ExteriorStreet, garrisonDecision.Placement);

        // 3. Independent region (Allegiance = null) falls back to the region's own arms for special posts!
        board.SetAllegiance(betonyBoardRegion, null);
        board.Consolidate(betonyBoardRegion, board.Turn);
        DaggerfallGuardLiveryResolution independentGate = session.GuardPosts.ResolveLivery(betonySite, BetonyRegion, DaggerfallGuardPostKind.WalledCityGateOfficer);
        Assert.Equal("Betony", independentGate.LiveryOwnerName);
        Assert.Equal("betony", independentGate.LiverySlug);
        Assert.False(session.GuardPosts.IsRegionOccupied(BetonyRegion));
        Assert.Equal(0, session.GuardPosts.OccupationGarrisonCount(betonySite));
    }

    [Fact]
    public void Actor_inspect_and_social_site_expose_guard_tier_post_kind_and_active_livery()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallSiteRecord site = session.Site.ActiveSite!;
        DaggerfallNpcSite npcSite = new(site.Id.Region, site.Name, "1/1/0", session.Sites.ActiveProfile.LogicalId);
        WorldPoint origin = session.State.PlayerControl.Position ?? new WorldPoint(0, 0, 0);

        // Register a live city guard NPC and inspect it via actor.inspect + social.site!
        long guardId = DaggerfallPeopleSlots.SeededSlotIdentity(site.Id, $"{session.Sites.ActiveProfile.LogicalId}/t11167/guard");
        DaggerfallNpcAppearance look = new("breton", "Male", 182, 0, 77, 0);
        session.State.Npcs.RegisterDeterministic(
            guardId, DaggerfallNpcKind.Civilian, "t11167/guard", npcSite, look, "guard", ["talk"],
            displayName: "Sergeant Aldric", homeProfile: session.Sites.ActiveProfile);
        session.Roster.MaterializeDeterministicCivilian(
            session.State.Npcs.Require(guardId),
            ActorOrigin.Seeded(session.Sites.ActiveProfile, "t11167/guard"),
            new WorldPoint(origin.X + 3f, origin.Y, origin.Z),
            new ActorPose(new WorldPoint(origin.X + 3f, origin.Y, origin.Z), 0f),
            Vector3.Zero);
        session.State.Npcs.Bind(guardId, session.Sites.ActiveProfile);

        IDeveloperActorCommands actorCmds = session.DebugCommands.OfType<IDeveloperActorCommands>().Single();
        DebugCommandResult inspectResult = actorCmds.Inspect(guardId.ToString());
        Assert.True(inspectResult.Succeeded, inspectResult.Message);
        using (JsonDocument doc = JsonDocument.Parse(inspectResult.Message))
        {
            JsonElement watch = doc.RootElement.GetProperty("watch");
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("tier").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("tierLabel").GetString()));
            Assert.Equal("StreetWatch", watch.GetProperty("postKind").GetString());
            Assert.Equal("Street Watch", watch.GetProperty("postLabel").GetString());
            Assert.False(watch.GetProperty("usesLiegeLivery").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("liveryOwner").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("liverySlug").GetString()));
            JsonElement heraldry = watch.GetProperty("heraldry");
            Assert.Matches(@"^(seat|region):", heraldry.GetProperty("armsId").GetString()!);
            Assert.False(string.IsNullOrWhiteSpace(heraldry.GetProperty("blazon").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(heraldry.GetProperty("charge").GetString()));
            Assert.Matches(@"^#[0-9A-F]{6}$", heraldry.GetProperty("primaryHex").GetString()!);
            Assert.Matches(@"^#[0-9A-F]{6}$", heraldry.GetProperty("secondaryHex").GetString()!);
            Assert.Matches(@"^#[0-9A-F]{6}$", heraldry.GetProperty("accentHex").GetString()!);
            Assert.Matches(@"^#[0-9A-F]{6}$", heraldry.GetProperty("liveryHex").GetString()!);
        }

        // Verify social.site exposes the site watch summary, local/liege heraldry palettes, and loaded guard post list!
        IDeveloperSocialCommands socialCmds = session.DebugCommands.OfType<IDeveloperSocialCommands>().Single();
        DebugCommandResult siteResult = socialCmds.Site();
        Assert.True(siteResult.Succeeded, siteResult.Message);
        using (JsonDocument doc = JsonDocument.Parse(siteResult.Message))
        {
            JsonElement watch = doc.RootElement.GetProperty("watch");
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("tier").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("localLiveryOwner").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("liegeLiveryOwner").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(watch.GetProperty("liegeLiverySlug").GetString()));
            Assert.Matches(@"^(seat|region):", watch.GetProperty("localHeraldry").GetProperty("armsId").GetString()!);
            Assert.Matches(@"^(seat|region):", watch.GetProperty("liegeHeraldry").GetProperty("armsId").GetString()!);
            JsonElement posts = watch.GetProperty("posts");
            JsonElement guardPost = Assert.Single(posts.EnumerateArray(), p => p.GetProperty("durableId").GetInt64() == guardId);
            Assert.Matches(@"^(seat|region):", guardPost.GetProperty("heraldry").GetProperty("armsId").GetString()!);
            Assert.Matches(@"^#[0-9A-F]{6}$", guardPost.GetProperty("heraldry").GetProperty("liveryHex").GetString()!);
        }
    }

    [Fact]
    public void Every_bay_region_and_crown_resolves_complete_heraldry_livery_palettes_and_officer_palette_follows_annexation()
    {
        using var fixture = new WatchPostsFixture();
        DaggerfallSession session = fixture.Session;
        DaggerfallDefinitions defs = TestPayload.Definitions;
        DaggerfallHeraldry heraldry = defs.Heraldry;

        // Four crowns + Empire all resolve complete livery palettes directly from heraldry.json.
        foreach (string seat in new[] { "daggerfall", "wayrest", "sentinel", "orsinium", "empire" })
        {
            DaggerfallArms? arms = session.RealmArms.OfSeat(seat);
            Assert.NotNull(arms);
            DaggerfallLiveryPalette palette = DaggerfallGuardPosts.BuildPalette(arms!, heraldry);
            Assert.Equal($"seat:{seat}", palette.ArmsId);
            Assert.False(string.IsNullOrWhiteSpace(palette.Blazon));
            Assert.False(string.IsNullOrWhiteSpace(palette.Charge));
            Assert.Matches(@"^#[0-9A-F]{6}$", palette.PrimaryHex);
            Assert.Matches(@"^#[0-9A-F]{6}$", palette.SecondaryHex);
            Assert.Matches(@"^#[0-9A-F]{6}$", palette.AccentHex);
            Assert.Matches(@"^#[0-9A-F]{6}$", palette.LiveryHex);
        }

        // Every one of the 44 Iliac Bay board regions resolves both local StreetWatch palette (own arms)
        // and liege-liveried PalaceGuard palette (liege's crown arms or own arms when independent).
        var boardRegions = defs.PoliticalCanon!.Setup.Regions;
        Assert.Equal(44, boardRegions.Count);
        foreach (var region in boardRegions)
        {
            DaggerfallGuardLiveryResolution local = session.GuardPosts.ResolveLivery(null, region.CatalogRegion, DaggerfallGuardPostKind.StreetWatch);
            DaggerfallGuardLiveryResolution officer = session.GuardPosts.ResolveLivery(null, region.CatalogRegion, DaggerfallGuardPostKind.PalaceGuard);
            Assert.NotNull(local.Palette);
            Assert.Null(local.LiveryTint);
            Assert.NotNull(officer.Palette);
            Assert.NotNull(officer.LiveryTint);
            Assert.Matches(@"^#[0-9A-F]{6}$", local.Palette!.PrimaryHex);
            Assert.Matches(@"^#[0-9A-F]{6}$", local.Palette.SecondaryHex);
            Assert.Matches(@"^#[0-9A-F]{6}$", local.Palette.AccentHex);
            Assert.Matches(@"^#[0-9A-F]{6}$", local.Palette.LiveryHex);
            Assert.Matches(@"^#[0-9A-F]{6}$", officer.Palette!.LiveryHex);
        }

        // Betony starts under Daggerfall: StreetWatch wears Betony's own arms, Gate Officer wears Daggerfall's arms.
        DaggerfallGuardLiveryResolution betonyWatchBefore = session.GuardPosts.ResolveLivery(null, BetonyRegion, DaggerfallGuardPostKind.StreetWatch);
        DaggerfallGuardLiveryResolution betonyOfficerBefore = session.GuardPosts.ResolveLivery(null, BetonyRegion, DaggerfallGuardPostKind.WalledCityGateOfficer);
        Assert.Equal("region:betony", betonyWatchBefore.Palette!.ArmsId);
        Assert.Equal("seat:daggerfall", betonyOfficerBefore.Palette!.ArmsId);
        Assert.Equal("dragon", betonyOfficerBefore.Palette.Charge);

        // Wayrest annexes Betony -> Gate Officer palette switches to Wayrest's arms; StreetWatch palette stays Betony's own!
        Board board = session.PoliticalBoard!.Board;
        board.SetAllegiance(board.Region("betony"), board.Seat("wayrest"));
        DaggerfallGuardLiveryResolution betonyWatchAfter = session.GuardPosts.ResolveLivery(null, BetonyRegion, DaggerfallGuardPostKind.StreetWatch);
        DaggerfallGuardLiveryResolution betonyOfficerAfter = session.GuardPosts.ResolveLivery(null, BetonyRegion, DaggerfallGuardPostKind.WalledCityGateOfficer);
        Assert.Equal("region:betony", betonyWatchAfter.Palette!.ArmsId);
        Assert.Equal("seat:wayrest", betonyOfficerAfter.Palette!.ArmsId);
        Assert.Equal("three-flowers", betonyOfficerAfter.Palette.Charge);
        Assert.NotEqual(betonyOfficerBefore.Palette.LiveryHex, betonyOfficerAfter.Palette.LiveryHex);
    }

    private static IEnumerable<(int X, int Z)> ClearCells(DaggerfallSiteRecord site)
    {
        foreach (DaggerfallSiteBlock block in site.Exterior!.Blocks)
        {
            for (int x = 0; x < 64; x += 8)
                for (int z = 0; z < 64; z += 8)
                    yield return (block.X * 64 + x, block.Y * 64 + z);
        }
    }

    private sealed class WatchPostsFixture : IDisposable
    {
        private readonly DaggerfallSiteProfile _profile;
        private readonly List<string> _releases = [];
        private readonly ContentFake _content;
        private readonly SpatialFake _spatial;

        internal AppearanceFake Appearance { get; }
        internal DaggerfallSession Session { get; }

        internal WatchPostsFixture()
        {
            _profile = ReadInputs(TestData.RepositoryRoot);
            _content = new ContentFake(_releases);
            PopulateContent(_content, _profile);
            _spatial = SpatialFake.Create(_profile.Geometry.Spatial[0].Sha256, _releases);
            Appearance = new AppearanceFake(_releases);
            EngineContextFake engine = EngineContextFake.Create(_content, _spatial.Service, Appearance, PerceptionFake.Create().Service);
            Session = DaggerfallSession.StartNew(engine.Context, new(TestPayload.Definitions, _profile, DaggerfallTuning.Defaults));
        }

        public void Dispose() => Session.Dispose();
    }
}
