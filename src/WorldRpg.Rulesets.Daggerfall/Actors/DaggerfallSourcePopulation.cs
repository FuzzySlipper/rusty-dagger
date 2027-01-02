using System.Numerics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Admits source-backed civilian placements for the active exterior and walks them. The importer owns the placement,
/// billboard, faction and climate facts; this owner only selects the current time slice, binds one durable NPC identity,
/// and routes it through the civilians' materialization.
/// </summary>
/// <param name="profile">The active site's profile.</param>
/// <param name="activeProfile">The active site profile's key.</param>
/// <param name="appearance">The active site's appearance.</param>
/// <param name="locationLoaded">Whether the exterior's active location (its town) is loaded.</param>
/// <param name="residencyInitialized">Whether the exterior's cell window has been admitted, so the town lies somewhere.</param>
/// <param name="profileToLocal">A point in the active profile's frame in the scene's local frame.</param>
/// <param name="localToProfile">A scene-local point in the active profile's frame.</param>
/// <param name="requireSite">A site's record by identity.</param>
/// <param name="isDay">Whether it is day now.</param>
/// <param name="suppressSpawns">Whether the player's form keeps new people from coming out (a beast form).</param>
/// <param name="held">Whether a reaction holds an actor in place.</param>
/// <param name="wander">Steps one admitted civilian's wander (the enemy behaviour module's).</param>
/// <param name="report">Says, once a site, that its townsfolk stay away because its climate gives them no race.</param>
/// <param name="wayTo">Whether someone has a way to a place, and how near they get without one.</param>
/// <param name="ownShare">A share of a time, from 0 to 1, that is a person's own and the same whenever it is asked for.</param>
/// <param name="residentDoorway">How the door stands that someone goes through.</param>
/// <param name="today">The number of the day it is.</param>
/// <param name="floorAt">Whether there is a floor at a place, no more than a step above or below it.</param>
internal sealed class DaggerfallSourcePopulation(DaggerfallNpcRegistry npcs, ActorsState actors, PlayerControlState player,
    DaggerfallDefinitions definitions, DaggerfallCivilianWanderTuning tuning, DaggerfallCivilians civilians,
    Func<DaggerfallSiteProfile> profile, Func<DaggerfallWorldProfileKey> activeProfile, Func<DaggerfallSiteAppearance> appearance,
    Func<bool> locationLoaded, Func<bool> residencyInitialized, Func<WorldPoint, WorldPoint> profileToLocal, Func<Vector3, Vector3> localToProfile,
    Func<DaggerfallSiteId, DaggerfallSiteRecord> requireSite, Func<bool> isDay, Func<bool> suppressSpawns, Func<long, bool> held,
    Action<ActorState, WanderPolicy, ulong, float> wander, Action<string> report,
    DaggerfallActorLedger? actorLedger = null, Func<long, bool>? isWithParty = null,
    Func<DaggerfallSiteId, DaggerfallPopulationPlacement, long, int, bool>? isPlacementScheduledOutdoors = null,
    Func<DaggerfallSiteId, DaggerfallPopulationPlacement, int, bool>? isUnderworldNightSlot = null,
    Func<DaggerfallSiteId, long, DaggerfallSiteBuildingId?>? resolveShelterBuilding = null,
    Func<DaggerfallSiteId, string?, string, DaggerfallSiteBuildingId?>? resolveHomeBuilding = null,
    Func<WorldPoint, DaggerfallSiteBuildingId?, bool>? openResidentDoor = null,
    Func<DaggerfallSiteRecord, DaggerfallPopulationPlacement, DaggerfallGuardAppearanceOverride?>? resolveGuardAppearance = null,
    Func<WorldPoint, WorldPoint, WayOut>? wayTo = null, Func<long, float>? ownShare = null,
    Func<WorldPoint, DaggerfallSiteBuildingId?, DaggerfallResidentDoorway>? residentDoorway = null, Func<long>? today = null,
    Func<WorldPoint, bool>? floorAt = null)
{
    private readonly DaggerfallActorLedger _actorLedger = actorLedger ?? new DaggerfallActorLedger();
    private readonly Func<long, bool> _isWithParty = isWithParty ?? (_ => false);
    private readonly Func<DaggerfallSiteId, DaggerfallPopulationPlacement, long, int, bool>? _isPlacementScheduledOutdoors = isPlacementScheduledOutdoors;
    private readonly Func<DaggerfallSiteId, DaggerfallPopulationPlacement, int, bool>? _isUnderworldNightSlot = isUnderworldNightSlot;
    private readonly Func<DaggerfallSiteId, long, DaggerfallSiteBuildingId?>? _resolveShelterBuilding = resolveShelterBuilding;
    private readonly Func<DaggerfallSiteId, string?, string, DaggerfallSiteBuildingId?>? _resolveHomeBuilding = resolveHomeBuilding;
    private readonly Func<WorldPoint, DaggerfallSiteBuildingId?, bool>? _openResidentDoor = openResidentDoor;
    private readonly Func<WorldPoint, DaggerfallSiteBuildingId?, DaggerfallResidentDoorway>? _residentDoorway = residentDoorway;
    private readonly Func<DaggerfallSiteRecord, DaggerfallPopulationPlacement, DaggerfallGuardAppearanceOverride?>? _resolveGuardAppearance = resolveGuardAppearance;
    private const float GateOfficerPostToleranceMeters = 0.05F;
    private const float GateOfficerFacingRadiusMeters = 0.35F;
    private const byte FemalePopulationFlag = 0x20;
    // PopulationManager's source pool scales by the number of exterior blocks, then clamps
    // the admitted pool to the donor's 24..96 people window.  The source list remains the
    // authority: this only bounds how many of its real placements can be admitted at once.
    private const int PopulationBlocksPerBand = 16;
    private const int PopulationBandSize = 24;
    private const int MinimumPopulationBands = 1;
    private const int MaximumPopulationBands = 4;
    // PopulationManager's source admission facts. The grid radius is converted through the
    // donor MeshReader scale once; it is a placement filter, not a second navigation system.
    internal const float NavGridSpawnRadiusMeters = 96F * 64F * (float)DaggerfallPerceptionQueryDefaults.ClassicGlobalScale;
    internal const float MaximumOutsideRangeMeters = 2500F * (float)DaggerfallPerceptionQueryDefaults.ClassicGlobalScale;
    internal const float VisiblePopulationRangeMeters = 120F;
    internal const float VisibleFrustumGraceRangeMeters = 25F;
    internal const float VisibleTransitionRangeMeters = 45F;
    internal const float VisibleFrustumCosThreshold = 0.25F;
    internal const float RetireDoorSearchRangeMeters = 60F;
    internal const float RetireDoorApproachMeters = 0.55F;
    internal const float RetireDoorArrivalMeters = 2.5F;
    internal const float DoorCrossingInsideDepthMeters = 0.85F;
    internal const float DoorCrossingThresholdMeters = 0.15F;
    internal const float DoorCrossingLateralMaxMeters = 1.1F;
    internal const float DoorCrossingArrivalMeters = 0.5F;
    /// <summary>How near the middle of its opening someone goes in at a door with no floor behind it: a little more than a wanderer stops short of its goal.</summary>
    internal const float FloorlessArrivalMeters = 0.25F;
    /// <summary>How much nearer the street they go in where the opening itself is no ground to the walkers' grid, in metres.</summary>
    internal const float FloorlessNearerMeters = 0.25F;
    internal const float DoorCrossingRetrySeconds = 2.0F;
    internal const int MaxDoorCrossingRetries = 2;
    internal const float EmergeStepOutMeters = 2.4F;
    internal const float EmergeArrivalMeters = 1.2F;
    internal const float EmergeTimeoutSeconds = 6F;
    internal const float RetireFallbackAwayMeters = 30F;
    internal const float RetireTimeoutSeconds = 45F;
    /// <summary>How long a retiring walker may stay blocked by a far or unreachable door before switching to the nearest reachable doorway (#13102).</summary>
    internal const float BlockedReplanSeconds = 1.5F;
    /// <summary>
    /// How often a person looks whether they are shut in a house, in seconds of play. Each first looks at a time of their own
    /// within it, so a town filled in one go doesn't open its doors together.
    /// </summary>
    internal const float ShutInLookSeconds = 120F;
    /// <summary>How far off a house's door is looked for by someone who may be shut in behind it, in metres.</summary>
    internal const float ShutInDoorRangeMeters = 30F;
    /// <summary>How many of the nearest doors are asked about.</summary>
    internal const int ShutInDoors = 3;
    /// <summary>How far from a shut door the nearest ground behind it may lie, in metres.</summary>
    internal const float ShutInGroundMeters = 2.5F;
    /// <summary>How far past the doorstep the street is asked for next where the doorstep tells nothing, in metres.</summary>
    internal const float ShutInAskedMeters = .75F;
    /// <summary>How far behind a shut door the grid may tell nothing of someone, for the door closes the cells about it, in metres.</summary>
    internal const float ShutInLeafMeters = 1.5F;
    /// <summary>How near the player stops someone who crosses their own doorway toward them, in metres: two bodies and a hand's breadth.</summary>
    internal const float DoorwayRoomMeters = .6F;
    /// <summary>How many of the nearest doors are asked about for one that someone can walk to.</summary>
    internal const int WalkableDoors = 8;
    /// <summary>How much higher or lower someone stands who is on another floor, in metres.</summary>
    internal const float DoorwayHeightMeters = 1.8F;

    private readonly record struct RetireDoorPlan(
        WorldPoint ApproachLocal,
        WorldPoint DoorPlaneLocal,
        WorldPoint InsideDoorLocal,
        Vector3 OutwardNormal,
        DaggerfallSiteBuildingId? TargetBuilding,
        bool HasDoorTarget);

    /// <summary>A door of the town as someone in the street comes to it.</summary>
    private readonly record struct StreetDoor(WorldPoint ApproachLocal, WorldPoint DoorPlaneLocal, Vector3 OutwardNormal, DaggerfallSiteBuildingId? Building);

    private sealed class RetiringWalkerState(RetireDoorPlan plan)
    {
        internal WorldPoint GoalLocal { get; set; } = plan.ApproachLocal;
        internal WorldPoint DoorPlaneLocal { get; set; } = plan.DoorPlaneLocal;
        internal WorldPoint InsideDoorLocal { get; set; } = plan.InsideDoorLocal;
        /// <summary>Whether the door has no floor behind it, so they go in at its opening.</summary>
        internal bool Floorless { get; set; }
        internal Vector3 OutwardNormal { get; set; } = plan.OutwardNormal;
        internal DaggerfallSiteBuildingId? TargetBuilding { get; set; } = plan.TargetBuilding;
        internal bool HasDoorTarget { get; set; } = plan.HasDoorTarget;
        internal bool CrossingDoor { get; set; }
        internal float DoorCrossingSeconds { get; set; }
        internal int CrossingRetryCount { get; set; }
        internal float ElapsedSeconds { get; set; }
        internal float BlockedSeconds { get; set; }

        internal void ApplyPlan(RetireDoorPlan plan)
        {
            GoalLocal = plan.ApproachLocal;
            DoorPlaneLocal = plan.DoorPlaneLocal;
            InsideDoorLocal = plan.InsideDoorLocal;
            Floorless = false;
            OutwardNormal = plan.OutwardNormal;
            TargetBuilding = plan.TargetBuilding;
            HasDoorTarget = plan.HasDoorTarget;
            CrossingDoor = false;
            DoorCrossingSeconds = 0f;
            CrossingRetryCount = 0;
            ElapsedSeconds = 0f;
            BlockedSeconds = 0f;
        }
    }

    /// <param name="behindLocal">Where they go back to if they don't get through the door; none for one who appears before it.</param>
    private sealed class EmergingWalkerState(WorldPoint doorLocal, WorldPoint stepOutLocal, DaggerfallSiteBuildingId? sourceBuilding, WorldPoint? behindLocal)
    {
        internal WorldPoint DoorLocal { get; private set; } = doorLocal;
        internal WorldPoint StepOutLocal { get; private set; } = stepOutLocal;
        internal WorldPoint? BehindLocal { get; private set; } = behindLocal;
        internal DaggerfallSiteBuildingId? SourceBuilding { get; } = sourceBuilding;
        internal EmergingLeg Leg { get; private set; } = behindLocal is null ? EmergingLeg.Street : EmergingLeg.Doorway;
        internal float ElapsedSeconds { get; set; }

        /// <summary>Where they are going now.</summary>
        internal WorldPoint GoalLocal => Leg switch
        {
            EmergingLeg.Doorway => DoorLocal,
            EmergingLeg.Back => BehindLocal!.Value,
            _ => StepOutLocal,
        };

        internal void Go(EmergingLeg leg) => (Leg, ElapsedSeconds) = (leg, 0F);

        internal void Shift(Vector3 delta)
        {
            DoorLocal = WorldPoint.From(DoorLocal.ToVector() + delta);
            StepOutLocal = WorldPoint.From(StepOutLocal.ToVector() + delta);
            if (BehindLocal is { } behind) BehindLocal = WorldPoint.From(behind.ToVector() + delta);
        }
    }

    /// <summary>Where someone who comes out is: in the doorway, on the way to the street, or on the way back in.</summary>
    private enum EmergingLeg { Doorway, Street, Back }

    private readonly Dictionary<long, RetiringWalkerState> _retiringWalkers = [];
    private readonly Dictionary<long, EmergingWalkerState> _emergingWalkers = [];
    private readonly Dictionary<long, DaggerfallSiteBuildingId> _lastShelterBuildingByActor = [];
    /// <summary>
    /// Where the street is before the door each one went in by, in the profile's frame. Whoever is out again with nobody
    /// watching stands there, not in the doorway where they were last seen.
    /// </summary>
    private readonly Dictionary<long, Vector3> _wentInFrom = [];
    /// <summary>The seconds until each walker looks again whether they are shut in.</summary>
    private readonly Dictionary<long, float> _shutInLooks = [];
    /// <summary>Those who didn't get out by their own door, and the day it was: they don't open it again on that day of this visit.</summary>
    private readonly Dictionary<long, long> _stayingIn = [];
    /// <summary>The town they are in.</summary>
    private DaggerfallWorldProfileKey? _stayingInTown;

    /// <summary>Whether an active outdoor walker is currently walking toward or crossing a doorway to retire indoors.</summary>
    internal bool IsRetiring(long actorId) => _retiringWalkers.ContainsKey(actorId);

    /// <summary>Whether a retiring outdoor walker has opened the doorway and is actively stepping through the door plane.</summary>
    internal bool IsCrossingDoor(long actorId) =>
        _retiringWalkers.TryGetValue(actorId, out RetiringWalkerState? state) && state.CrossingDoor;

    /// <summary>Reads the active doorway plane and outward normal targeted by a retiring walker.</summary>
    internal bool TryGetRetiringDoorGeometry(long actorId, out WorldPoint doorPlaneLocal, out Vector3 outwardNormal)
    {
        if (_retiringWalkers.TryGetValue(actorId, out RetiringWalkerState? state) && state.HasDoorTarget)
        {
            doorPlaneLocal = state.DoorPlaneLocal;
            outwardNormal = state.OutwardNormal;
            return true;
        }
        doorPlaneLocal = default;
        outwardNormal = Vector3.Zero;
        return false;
    }

    /// <summary>Whether an active outdoor walker is currently stepping out of a building doorway onto the street.</summary>
    internal bool IsEmerging(long actorId) => _emergingWalkers.ContainsKey(actorId);

    /// <summary>Shifts transient staged retirement, emergence, and actor wander goals when the exterior local origin rebases.</summary>
    internal void RebaseTransient(Vector3 delta)
    {
        if (delta == Vector3.Zero)
            return;
        HashSet<long> rebased = [];
        foreach ((long actorId, RetiringWalkerState state) in _retiringWalkers)
        {
            state.GoalLocal = WorldPoint.From(state.GoalLocal.ToVector() + delta);
            state.DoorPlaneLocal = WorldPoint.From(state.DoorPlaneLocal.ToVector() + delta);
            state.InsideDoorLocal = WorldPoint.From(state.InsideDoorLocal.ToVector() + delta);
            if (actors.TryGet(actorId, out ActorState? actor) && actor.Actor.Has<WanderMemoryComponent>())
            {
                actor.Wander.Stage([state.GoalLocal]);
                rebased.Add(actorId);
            }
        }
        foreach ((long actorId, EmergingWalkerState state) in _emergingWalkers)
        {
            state.Shift(delta);
            if (actors.TryGet(actorId, out ActorState? actor) && actor.Actor.Has<WanderMemoryComponent>())
            {
                actor.Wander.Stage([state.GoalLocal]);
                rebased.Add(actorId);
            }
        }
        foreach (ActorState actor in actors.All)
        {
            if (rebased.Contains(actor.DurableId) || !actor.Actor.Has<WanderMemoryComponent>())
                continue;
            if (actor.Wander.Route is { Count: > 0 } route)
            {
                WorldPoint[] shifted = new WorldPoint[route.Count];
                for (int i = 0; i < route.Count; i++)
                    shifted[i] = WorldPoint.From(route[i].ToVector() + delta);
                actor.Wander.Stage(shifted);
            }
        }
    }

    private WanderPolicy WanderPolicy => new(
        tuning.MovementSpeedUnitsPerSecond,
        tuning.WaypointDistance,
        tuning.IdleDurationSeconds,
        tuning.NavigationMaximumVisited,
        MaximumFailures: 2,
        NavigationMode: ActorNavigationMode.Ground,
        TurnRadiansPerSecond: float.DegreesToRadians(tuning.TurnDegreesPerSecond),
        EaseSeconds: tuning.EaseSeconds);

    private WanderPolicy GateOfficerWanderPolicy => WanderPolicy with
    {
        WaypointDistance = MathF.Min(tuning.WaypointDistance, 3.0F),
        IdleDurationSeconds = MathF.Max(tuning.IdleDurationSeconds, 6.0F),
    };
    /// <summary>The sites already said to have no race, so each is said once.</summary>
    private readonly HashSet<DaggerfallSiteId> raceless = [];

    /// <summary>Reconciles immediately without off-frustum live grace (scene load, arrival, rest, or fast-forward).</summary>
    internal void ReconcileImmediate() => Reconcile(immediate: true);

    /// <summary>
    /// Reconciles the active exterior's source population. Re-entry finds the same source key and
    /// therefore the same actor identity; it never creates a demo or test-only person to fill a gap.
    /// On live outdoor ticks (<paramref name="immediate"/> = <see langword="false"/>), already-visible
    /// walkers whose schedule flips indoors receive off-frustum / door-proximity live grace instead of popping out.
    /// </summary>
    internal void Reconcile(bool immediate = false)
    {
        DaggerfallSiteProfile active = profile();
        if (active.ProfileKind != DaggerfallWorldProfileKind.Exterior || active.Site is not { } siteId)
        {
            ClearTransientTransitions();
            return;
        }
        // An unloaded location keeps its population, hidden or not, in the site delta that holds
        // its actors; presence is reconciled again when the location is admitted.
        if (!locationLoaded())
        {
            ClearTransientTransitions();
            return;
        }
        // Where the location (and the player in it) lies in the world is known only once its terrain window is
        // admitted: an exterior arrival reconciles its population after that (DaggerfallSiteCrossing.TryTransitionTo).
        if (!residencyInitialized()) return;

        DaggerfallSiteRecord site = requireSite(siteId);
        DaggerfallNpcSite npcSite = new(site.Id.Region, site.Name, string.Empty);
        DaggerfallNpc[] sourceNpcs = [.. npcs.All.Where(npc => DaggerfallCivilians.IsSourcePopulation(npc) && npc.Site == npcSite)];
        if (_isPlacementScheduledOutdoors is null && !isDay())
        {
            if (immediate)
            {
                ClearTransientTransitions();
                foreach (DaggerfallNpc npc in sourceNpcs)
                    Hide(npc);
            }
            else
            {
                foreach (DaggerfallNpc npc in sourceNpcs)
                    RetireOrHide(active, siteId, npc);
            }
            return;
        }

        string? race = Race(site);
        if (race is null)
        {
            ClearTransientTransitions();
            foreach (DaggerfallNpc npc in sourceNpcs) Hide(npc);
            return;
        }

        WorldPoint playerProfile = PlayerProfilePosition(active);
        if (!IsWithinSourceRange(active.Population, playerProfile))
        {
            ClearTransientTransitions();
            foreach (DaggerfallNpc npc in sourceNpcs)
                Hide(npc);
            return;
        }

        Dictionary<string, DaggerfallNpc> existingByKey = sourceNpcs.ToDictionary(npc => npc.StableKey, StringComparer.Ordinal);
        // The town's own walkers count towards its size and capacity; the guards a crackdown calls out walk on top.
        int totalPopulationCount = OrdinaryCount(active.Population);
        IReadOnlyList<DaggerfallPopulationPlacement> candidates = Admitted(site, active.Population,
            placement => IsEligiblePlacement(active, definitions, placement)
                && IsScheduledOutdoors(siteId, active.ProfileKey.LogicalId, placement, totalPopulationCount)
                && IsPlacementAdmitted(placement, existingByKey.GetValueOrDefault(placement.Id), playerProfile),
            // Preserve already active source identities through normal wandering. Stable source
            // order remains the tie-breaker for newly admitted people.
            walkers => walkers
                .OrderByDescending(placement => existingByKey.TryGetValue(placement.Id, out DaggerfallNpc? npc)
                    && npc.Presence == DaggerfallNpcPresence.Active)
                .ThenBy(placement => placement.Id, StringComparer.Ordinal));
        HashSet<string> admittedKeys = candidates.Select(placement => placement.Id).ToHashSet(StringComparer.Ordinal);
        if (immediate)
        {
            ClearTransientTransitions();
            foreach (DaggerfallNpc npc in sourceNpcs.Where(npc => !admittedKeys.Contains(npc.StableKey)))
                Hide(npc);
        }
        else
        {
            foreach (DaggerfallNpc npc in sourceNpcs)
            {
                if (admittedKeys.Contains(npc.StableKey))
                    CancelRetirement(npc.DurableId);
                else
                    RetireOrHide(active, siteId, npc);
            }
        }

        foreach (DaggerfallPopulationPlacement placement in candidates)
        {
            string slotKey = $"{active.ProfileKey.LogicalId}/{placement.Id}";
            long deterministicId = DaggerfallPeopleSlots.SeededSlotIdentity(siteId, slotKey);
            if (_actorLedger.IsHomeSlotSuppressed(deterministicId, active.ProfileKey) || _isWithParty(deterministicId))
                continue;

            bool underworldNight = !placement.IsGuard
                && _isUnderworldNightSlot?.Invoke(siteId, placement, totalPopulationCount) == true;
            DaggerfallGuardAppearanceOverride? guardAppearance = placement.IsGuard
                ? _resolveGuardAppearance?.Invoke(site, placement)
                : null;
            (DaggerfallNpcAppearance look, string role, IReadOnlyList<string> services) =
                ResolvePlacementIdentity(definitions, placement, race, underworldNight, guardAppearance);

            DaggerfallNpc? existing = sourceNpcs.FirstOrDefault(npc =>
                npc.DurableId == deterministicId || StringComparer.Ordinal.Equals(npc.StableKey, placement.Id));
            if (existing is not null && (_actorLedger.IsHomeSlotSuppressed(existing.DurableId, active.ProfileKey) || _isWithParty(existing.DurableId)))
                continue;
            bool wasActiveOutdoors = existing?.Presence == DaggerfallNpcPresence.Active;
            if (suppressSpawns() && !wasActiveOutdoors) continue;
            long npcId = existing?.DurableId ?? deterministicId;
            if (existing is null)
            {
                npcs.RegisterDeterministic(deterministicId, DaggerfallNpcKind.Civilian, placement.Id, npcSite, look, role, services,
                    homeProfile: active.ProfileKey, familyId: placement.FamilyId);
            }
            else
            {
                npcs.RefreshPopulationFacts(npcId, look, role, services);
            }
            DaggerfallNpc npc = npcs.Require(npcId);
            if (npc.Presence == DaggerfallNpcPresence.Removed)
                continue;

            bool emergedFromDoor = false;
            WorldPoint emergeDoorLocal = default;
            WorldPoint emergeStepOutLocal = default;
            DaggerfallSiteBuildingId? emergeBuilding = null;
            if (!immediate
                && !wasActiveOutdoors
                && !placement.IsGuard
                && TryResolveEmergeDoorLocal(active, siteId, npcId, placement, out emergeDoorLocal, out emergeStepOutLocal, out emergeBuilding)
                && IsWithinVisibleTransitionRange(emergeDoorLocal))
            {
                emergedFromDoor = true;
            }

            // A live (or site-retained, already restored) actor owns the wandering pose. The authored
            // source position is only the initial placement of a person with no actor, and is never
            // reapplied to a live one (except when emerging through a doorway on a live morning/clear transition).
            if (actors.TryGet(npcId, out ActorState? existingActor))
            {
                if (npc.Profile != active.ProfileKey) npcs.Bind(npcId, active.ProfileKey);
                else npcs.SetPresence(npcId, DaggerfallNpcPresence.Active);
                if (_wentInFrom.Remove(npcId, out Vector3 street) && !emergedFromDoor && !wasActiveOutdoors)
                {
                    WorldPoint outside = profileToLocal(WorldPoint.From(street));
                    existingActor.ApplyPose(new ActorPose(outside, YawToward(existingActor.Position, outside)));
                }
                if (emergedFromDoor)
                    existingActor.ApplyPose(new ActorPose(emergeDoorLocal, YawToward(emergeDoorLocal, emergeStepOutLocal)));
            }
            else if (emergedFromDoor)
            {
                npcs.Place(npcId, active.ProfileKey, WorldPoint.From(localToProfile(emergeDoorLocal.ToVector())));
            }
            else if (npc.Profile != active.ProfileKey || npc.X is null || npc.Y is null || npc.Z is null)
                npcs.Place(npcId, active.ProfileKey, placement.Position);
            else
                npcs.SetPresence(npcId, DaggerfallNpcPresence.Active);

            DaggerfallNpc current = npcs.Require(npcId);
            WorldPoint position = emergedFromDoor
                ? emergeDoorLocal
                : current.X is float x && current.Y is float y && current.Z is float z
                    ? profileToLocal(new WorldPoint(x, y, z))
                    : profileToLocal(placement.Position);
            float initialHeading = emergedFromDoor ? YawToward(emergeDoorLocal, emergeStepOutLocal) : 0F;
            if (DaggerfallPeopleSlots.IsDeterministicId(npcId))
                civilians.MaterializeDeterministic(npcId, ActorOrigin.Seeded(active.ProfileKey, placement.Id), placement.Position,
                    new ActorPose(position, initialHeading), profileToLocal(default).ToVector(), placement.FamilyId);
            else
                civilians.Materialize(npcId, new ActorPose(position, initialHeading));

            if (actors.TryGet(npcId, out ActorState? materializedActor))
            {
                if (placement.IsGuard)
                    ApplyGuardPlacementAppearance(materializedActor, look, guardAppearance);
                // One on the way out of a house goes to their post once they are through its door.
                if (!emergedFromDoor && !_emergingWalkers.ContainsKey(npcId) && placement.GuardPost == DaggerfallGuardPostKind.WalledCityGateOfficer)
                    EnsureGatePostRoute(materializedActor, placement);
            }

            if (emergedFromDoor && actors.TryGet(npcId, out ActorState? emergingActor) && emergingActor.Actor.Has<WanderMemoryComponent>())
            {
                Emerge(emergingActor, emergeDoorLocal, emergeStepOutLocal, emergeBuilding);
            }
        }

        // A source civilian may have been hidden by night before a retained site delta was saved.
        // The actor is restored by the lifecycle first; this call restores only its visual admission.
        civilians.MaterializeAll(active.Project.PlayerPosition ?? new WorldPoint(0F, 0F, 0F));
        appearance().SyncRestoredDefeat(actors);
    }

    /// <summary>Whether <paramref name="actorId"/> is one of the active site's source civilians, which this population walks.</summary>
    internal bool Walks(long actorId) => npcs.TryGet(actorId, out DaggerfallNpc? npc) && DaggerfallCivilians.IsSourcePopulation(npc)
        && npcs.IsGameplayActive(actorId) && npc.Profile == activeProfile()
        && !IsPromotedCombatant(actorId);

    private bool IsPromotedCombatant(long actorId) =>
        actors.TryGet(actorId, out ActorState? actor)
        && actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm)
        && harm.IsCombatant;

    /// <summary>Walker <paramref name="actorId"/>'s stable name seed, saved with it; 0 for an actor that is no townsperson.</summary>
    internal int Seed(long actorId) => npcs.TryGet(actorId, out DaggerfallNpc? npc) ? npc.Appearance.NameSeed : 0;

    /// <summary>
    /// Advances only admitted source civilians. Enemy pursuit never owns this actor family; the
    /// wander coordinator records explicit idle, seeking, moving, blocked, unloaded, and dead
    /// states while Engine remains the movement authority.
    /// </summary>
    internal void Step(ulong simulationStep, float deltaSeconds)
    {
        bool exteriorActive = profile().ProfileKind == DaggerfallWorldProfileKind.Exterior && locationLoaded();
        if (!exteriorActive)
            ClearTransientTransitions();
        bool admitted = profile().ProfileKind == DaggerfallWorldProfileKind.Exterior
            && (_isPlacementScheduledOutdoors is not null || isDay() || _retiringWalkers.Count > 0 || _emergingWalkers.Count > 0);
        DaggerfallSiteProfile activeSiteProfile = profile();
        // A house or shop entered from the street is still the same visit to the town.
        if (activeSiteProfile.ProfileKind == DaggerfallWorldProfileKind.Exterior && (!exteriorActive || _stayingInTown != activeSiteProfile.ProfileKey))
        {
            _stayingIn.Clear();
            _stayingInTown = exteriorActive ? activeSiteProfile.ProfileKey : null;
        }
        Dictionary<string, DaggerfallPopulationPlacement>? gatePlacementsByKey = null;
        foreach (DaggerfallPopulationPlacement candidatePlacement in activeSiteProfile.Population)
        {
            if (candidatePlacement.GuardPost == DaggerfallGuardPostKind.WalledCityGateOfficer)
                (gatePlacementsByKey ??= new(StringComparer.Ordinal))[candidatePlacement.Id] = candidatePlacement;
        }
        Func<WorldPoint, bool>? inAGatehouse = activeSiteProfile.CityGates.Count == 0 ? null
            : place => localToProfile(place.ToVector()) is var spot && activeSiteProfile.CityGates.Any(gate => gate.Covers(spot, 0F));
        foreach (ActorState actor in actors.All.Where(actor => actor.Actor.Has<WanderMemoryComponent>()))
        {
            if (actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && harm.IsCombatant)
            {
                CancelRetirement(actor.DurableId);
                CancelEmergence(actor.DurableId);
                actor.Wander.MarkUnloaded();
                continue;
            }
            bool recycled = false;
            DaggerfallNpc? populationNpc = npcs.TryGet(actor.DurableId, out DaggerfallNpc? person)
                && DaggerfallCivilians.IsSourcePopulation(person) ? person : null;
            if (populationNpc is not null
                && admitted
                && locationLoaded()
                && profile().Project.PlayerPosition is not null
                && player.Position is WorldPoint standing
                && actor.Position.HorizontalDistanceTo(standing) > tuning.RecycleDistanceMeters)
            {
                // Retire only the admitted appearance. The canonical actor, inventory, corpse,
                // and durable pose remain owned by the existing lifetime/save path for re-entry.
                CancelRetirement(actor.DurableId);
                CancelEmergence(actor.DurableId);
                Hide(populationNpc);
                recycled = true;
            }

            if (!admitted || recycled || populationNpc is null
                || !npcs.IsGameplayActive(actor.DurableId) || populationNpc.Profile != activeProfile())
            {
                CancelRetirement(actor.DurableId);
                CancelEmergence(actor.DurableId);
                _shutInLooks.Remove(actor.DurableId);
                actor.Wander.MarkUnloaded();
                continue;
            }

            actor.Wander.MarkLoaded();
            if (held(actor.DurableId)) continue;
            if (!_retiringWalkers.ContainsKey(actor.DurableId) && !_emergingWalkers.ContainsKey(actor.DurableId) && !StaysIn(actor.DurableId)
                && LooksWhetherShutIn(actor.DurableId, deltaSeconds) && ShutInBehind(activeSiteProfile, actor.Position) is var (ownDoor, ground))
            {
                // Nobody sees into a house from the street, so they are right behind the middle of its door at once.
                WorldPoint stepOut = ComputeStepOut(ownDoor.ApproachLocal, ownDoor.OutwardNormal, ownDoor.ApproachLocal),
                    behind = new(ownDoor.InsideDoorLocal.X, ground.Y, ownDoor.InsideDoorLocal.Z);
                actor.ApplyPose(new ActorPose(behind, YawToward(behind, stepOut)));
                Emerge(actor, ownDoor.ApproachLocal, stepOut, ownDoor.TargetBuilding, ground);
            }
            // An open gate leads anyone out who has somewhere to go; a stroll ends at it.
            WanderPolicy stepPolicy = WanderPolicy with { TurnsBackFrom = inAGatehouse };
            if (populationNpc is not null
                && gatePlacementsByKey is not null
                && gatePlacementsByKey.TryGetValue(populationNpc.StableKey, out DaggerfallPopulationPlacement? gatePlacement)
                && !_retiringWalkers.ContainsKey(actor.DurableId)
                && !_emergingWalkers.ContainsKey(actor.DurableId))
            {
                EnsureGatePostRoute(actor, gatePlacement);
                stepPolicy = GateOfficerWanderPolicy with { TurnsBackFrom = inAGatehouse };
            }
            if (!PlayerInDoorway(actor)) wander(actor, stepPolicy, simulationStep, deltaSeconds);
            if (actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? originComp)
                && !originComp.IsRelocated)
            {
                originComp.RecordIdleWanderPose(WorldPoint.From(localToProfile(actor.Position.ToVector())), actor.HeadingYawRadians);
            }

            if (populationNpc is not null && _retiringWalkers.TryGetValue(actor.DurableId, out RetiringWalkerState? retireState))
            {
                retireState.ElapsedSeconds += Math.Max(0f, deltaSeconds);
                bool outOfRange = !IsWithinVisibleTransitionRange(actor.Position);
                if (retireState.CrossingDoor)
                {
                    retireState.DoorCrossingSeconds += Math.Max(0f, deltaSeconds);
                    Vector3 offsetFromDoor = new(actor.Position.X - retireState.DoorPlaneLocal.X, 0f, actor.Position.Z - retireState.DoorPlaneLocal.Z);
                    float signedOutward = Vector3.Dot(offsetFromDoor, retireState.OutwardNormal);
                    Vector3 lateral = offsetFromDoor - (retireState.OutwardNormal * signedOutward);
                    bool crossedPlane = retireState.OutwardNormal.LengthSquared() > 1e-4f
                        && signedOutward <= -DoorCrossingThresholdMeters
                        && lateral.Length() <= DoorCrossingLateralMaxMeters;
                    bool reachedInside = actor.Position.HorizontalDistanceTo(retireState.InsideDoorLocal) <= (retireState.Floorless ? FloorlessArrivalMeters : DoorCrossingArrivalMeters);
                    if (crossedPlane || reachedInside || outOfRange)
                    {
                        _wentInFrom[actor.DurableId] = localToProfile(retireState.DoorPlaneLocal.ToVector() + (retireState.OutwardNormal * EmergeStepOutMeters));
                        _retiringWalkers.Remove(actor.DurableId);
                        actor.Wander.Unstage();
                        Hide(populationNpc);
                        actor.Wander.MarkUnloaded();
                    }
                    else if (retireState.DoorCrossingSeconds >= DoorCrossingRetrySeconds)
                    {
                        // Visible walker is blocked from crossing this doorway: keep them active instead of popping out,
                        // re-open/re-stage the inside point, or replan to an alternate reachable doorway after retries.
                        retireState.DoorCrossingSeconds = 0f;
                        retireState.CrossingRetryCount++;
                        if (retireState.CrossingRetryCount >= MaxDoorCrossingRetries
                            && TrySelectAlternateRetireDoorPlan(profile(), actor.Position, retireState.DoorPlaneLocal, retireState.TargetBuilding) is { } alternate)
                        {
                            retireState.ApplyPlan(alternate);
                            if (alternate.TargetBuilding is { } alternateBuilding)
                                _lastShelterBuildingByActor[actor.DurableId] = alternateBuilding;
                            actor.Wander.Stage([alternate.ApproachLocal]);
                        }
                        else
                        {
                            if (retireState.Floorless && retireState.CrossingRetryCount == 1)
                                retireState.InsideDoorLocal = WorldPoint.From(retireState.InsideDoorLocal.ToVector() + (retireState.OutwardNormal * FloorlessNearerMeters));
                            GoIn(actor, retireState);
                        }
                    }
                    continue;
                }

                bool reachedApproach = actor.Position.HorizontalDistanceTo(retireState.GoalLocal) <= RetireDoorApproachMeters;
                if (retireState.HasDoorTarget && reachedApproach)
                {
                    retireState.CrossingDoor = true;
                    retireState.DoorCrossingSeconds = 0f;
                    if (floorAt is not null && floorAt(actor.Position) && !floorAt(retireState.InsideDoorLocal))
                    {
                        // Some houses are hollow right behind the door, and nobody finds a way onto nothing (#12842).
                        retireState.InsideDoorLocal = retireState.DoorPlaneLocal;
                        retireState.Floorless = true;
                    }
                    retireState.GoalLocal = retireState.InsideDoorLocal;
                    GoIn(actor, retireState);
                    continue;
                }
                if (actor.Wander.State == WanderState.Blocked)
                    retireState.BlockedSeconds += Math.Max(0f, deltaSeconds);
                else
                    retireState.BlockedSeconds = 0f;

                if (outOfRange)
                {
                    _retiringWalkers.Remove(actor.DurableId);
                    actor.Wander.Unstage();
                    Hide(populationNpc);
                    actor.Wander.MarkUnloaded();
                }
                else if (!retireState.HasDoorTarget && reachedApproach)
                {
                    // Never vanish in plain sight: while still within visible range, walk further out of sight or try an alternate door (#13102).
                    retireState.ElapsedSeconds = 0f;
                    retireState.BlockedSeconds = 0f;
                    RetireDoorPlan nextPlan = TrySelectAlternateRetireDoorPlan(profile(), actor.Position, retireState.DoorPlaneLocal, retireState.TargetBuilding)
                        ?? SelectRetireDoorPlan(activeSiteProfile, activeSiteProfile.Site!.Value, actor.DurableId, actor.Position);
                    retireState.ApplyPlan(nextPlan);
                    if (nextPlan.TargetBuilding is { } nextBuilding)
                        _lastShelterBuildingByActor[actor.DurableId] = nextBuilding;
                    actor.Wander.Stage([nextPlan.ApproachLocal]);
                }
                else if (retireState.BlockedSeconds >= BlockedReplanSeconds || retireState.ElapsedSeconds >= RetireTimeoutSeconds)
                {
                    // Visible walker is blocked by a far/unreachable door (or timed out): replan promptly instead of stalling 45 s (#13102).
                    retireState.ElapsedSeconds = 0f;
                    retireState.BlockedSeconds = 0f;
                    if (ShutInBehind(activeSiteProfile, actor.Position) is var (indoors, _))
                    {
                        _retiringWalkers.Remove(actor.DurableId);
                        actor.Wander.Unstage();
                        AtHome(populationNpc, indoors);
                        actor.Wander.MarkUnloaded();
                    }
                    else if (TrySelectAlternateRetireDoorPlan(profile(), actor.Position, retireState.DoorPlaneLocal, retireState.TargetBuilding) is { } alternate)
                    {
                        retireState.ApplyPlan(alternate);
                        if (alternate.TargetBuilding is { } alternateBuilding)
                            _lastShelterBuildingByActor[actor.DurableId] = alternateBuilding;
                        actor.Wander.Stage([alternate.ApproachLocal]);
                    }
                    else
                    {
                        actor.Wander.Stage([retireState.GoalLocal]);
                    }
                }
            }
            else if (_emergingWalkers.TryGetValue(actor.DurableId, out EmergingWalkerState? emergeState))
            {
                emergeState.ElapsedSeconds += Math.Max(0f, deltaSeconds);
                StepOut(actor, emergeState);
            }
        }
    }

    /// <summary>Takes someone who comes out from one leg of it to the next.</summary>
    private void StepOut(ActorState actor, EmergingWalkerState emerging)
    {
        bool timedOut = emerging.ElapsedSeconds >= EmergeTimeoutSeconds;
        float left = actor.Position.HorizontalDistanceTo(emerging.GoalLocal);
        switch (emerging.Leg)
        {
            case EmergingLeg.Doorway when left <= DoorCrossingArrivalMeters:
                emerging.Go(EmergingLeg.Street);
                actor.Wander.Stage([emerging.GoalLocal]);
                break;
            case EmergingLeg.Doorway when timedOut || Doorway(emerging.DoorLocal, emerging.SourceBuilding) == DaggerfallResidentDoorway.Shut:
                // Someone stands in the way, or the door won't open or was shut on them. Trying again and again would only bang the door.
                _stayingIn[actor.DurableId] = today?.Invoke() ?? 0L;
                emerging.Go(EmergingLeg.Back);
                actor.Wander.Stage([emerging.GoalLocal]);
                break;
            case EmergingLeg.Back when timedOut || left <= DoorCrossingArrivalMeters:
                // One who can't even get back would be left standing in the door.
                if (timedOut) actor.ApplyPose(new ActorPose(emerging.GoalLocal, actor.HeadingYawRadians));
                _emergingWalkers.Remove(actor.DurableId);
                actor.Wander.Unstage();
                break;
            // They wait for the door to shut: their next way could lead back in.
            case EmergingLeg.Street when timedOut
                || left <= EmergeArrivalMeters && Doorway(emerging.DoorLocal, emerging.SourceBuilding) != DaggerfallResidentDoorway.ShutsBehindThem:
                _emergingWalkers.Remove(actor.DurableId);
                actor.Wander.Unstage();
                break;
        }
    }

    private DaggerfallResidentDoorway Doorway(WorldPoint doorLocal, DaggerfallSiteBuildingId? building) =>
        _residentDoorway?.Invoke(doorLocal, building) ?? DaggerfallResidentDoorway.Open;

    /// <summary>Has a walker who stands before a door open it and go in.</summary>
    private void GoIn(ActorState actor, RetiringWalkerState retiring)
    {
        _ = _openResidentDoor?.Invoke(retiring.DoorPlaneLocal, retiring.TargetBuilding);
        actor.Wander.Stage([retiring.InsideDoorLocal]);
    }

    /// <summary>
    /// Whether the player is right ahead of someone who crosses their own doorway, who then stands: walkers keep clear of each
    /// other, but not of the player.
    /// </summary>
    private bool PlayerInDoorway(ActorState actor)
    {
        if (!IsCrossingDoor(actor.DurableId) && !(_emergingWalkers.TryGetValue(actor.DurableId, out EmergingWalkerState? emerging) && emerging.Leg != EmergingLeg.Street)) return false;
        if (player.Position is not { } standing || actor.Wander.Route is not [var goal]) return false;
        Vector3 off = standing.ToVector() - actor.Position.ToVector(), way = goal.ToVector() - actor.Position.ToVector();
        return MathF.Abs(off.Y) < DoorwayHeightMeters && (off.X * way.X) + (off.Z * way.Z) > 0F
            && (off.X * off.X) + (off.Z * off.Z) < DoorwayRoomMeters * DoorwayRoomMeters;
    }

    /// <summary>Whether someone has given up on their own door for today.</summary>
    private bool StaysIn(long actorId) => _stayingIn.TryGetValue(actorId, out long day) && day == (today?.Invoke() ?? 0L);

    private void RetireOrHide(DaggerfallSiteProfile active, DaggerfallSiteId siteId, DaggerfallNpc npc)
    {
        if (npc.Presence != DaggerfallNpcPresence.Active
            || _isWithParty(npc.DurableId)
            || IsPromotedCombatant(npc.DurableId)
            || !actors.TryGet(npc.DurableId, out ActorState? actor)
            || !actor.Actor.Has<WanderMemoryComponent>())
        {
            _retiringWalkers.Remove(npc.DurableId);
            CancelEmergence(npc.DurableId);
            Hide(npc);
            return;
        }

        CancelEmergence(npc.DurableId);
        if (_retiringWalkers.ContainsKey(npc.DurableId))
            return;

        if (!IsWithinVisibleTransitionRange(actor.Position))
        {
            if (_resolveShelterBuilding?.Invoke(siteId, npc.DurableId) is { } assignedOffscreen)
                _lastShelterBuildingByActor[npc.DurableId] = assignedOffscreen;
            Hide(npc);
            return;
        }

        if (ShutInBehind(active, actor.Position) is var (indoors, _))
        {
            AtHome(npc, indoors);
            return;
        }

        RetireDoorPlan plan = SelectRetireDoorPlan(active, siteId, npc.DurableId, actor.Position);
        if (plan.TargetBuilding is { } chosenBuilding)
            _lastShelterBuildingByActor[npc.DurableId] = chosenBuilding;
        _retiringWalkers[npc.DurableId] = new RetiringWalkerState(plan);
        actor.Wander.Stage([plan.ApproachLocal]);
    }

    /// <summary>Has a walker who stands at a door, or right behind it, open it and step out onto the street.</summary>
    private void Emerge(ActorState actor, WorldPoint doorLocal, WorldPoint stepOutLocal, DaggerfallSiteBuildingId? building, WorldPoint? behindLocal = null)
    {
        _ = _openResidentDoor?.Invoke(doorLocal, building);
        EmergingWalkerState emerging = new(doorLocal, stepOutLocal, building, behindLocal);
        _emergingWalkers[actor.DurableId] = emerging;
        actor.Wander.Stage([emerging.GoalLocal]);
    }

    /// <summary>Someone called indoors who already is, shut in: they are home where they stand, with no door opened and no walk.</summary>
    private void AtHome(DaggerfallNpc npc, RetireDoorPlan indoors)
    {
        if (indoors.TargetBuilding is { } building)
            _lastShelterBuildingByActor[npc.DurableId] = building;
        Hide(npc);
    }

    /// <summary>Whether the time has come for a walker to look whether they are shut in (<see cref="ShutInLookSeconds"/>).</summary>
    private bool LooksWhetherShutIn(long actorId, float deltaSeconds)
    {
        if (wayTo is null) return false;
        float left = (_shutInLooks.TryGetValue(actorId, out float waiting) ? waiting : ShutInLookSeconds * (ownShare?.Invoke(actorId) ?? 0F)) - deltaSeconds;
        bool due = left <= 0F;
        _shutInLooks[actorId] = due ? ShutInLookSeconds : left;
        return due;
    }

    /// <summary>
    /// The shut house door someone stands behind with no way out, and the nearest ground behind it; none when there is a way, or
    /// nothing is known yet. It goes by where they stand, however they got there: a town's block maps put people on clear ground, some of it inside its
    /// houses, and a door can shut behind anyone.
    /// </summary>
    private (RetireDoorPlan Door, WorldPoint Ground)? ShutInBehind(DaggerfallSiteProfile active, WorldPoint standing)
    {
        if (wayTo is null) return null;
        StreetDoor[] cachedDoors = EnsureDoorCache(active).All;
        if (cachedDoors.Length == 0) return null;
        float maxDistSq = ShutInDoorRangeMeters * ShutInDoorRangeMeters;
        Span<int> topIndices = stackalloc int[ShutInDoors];
        Span<float> topDists = stackalloc float[ShutInDoors];
        int count = 0;
        for (int i = 0; i < cachedDoors.Length; i++)
        {
            StreetDoor candidate = cachedDoors[i];
            if (candidate.Building is null) continue;
            float dx = standing.X - candidate.DoorPlaneLocal.X;
            float dz = standing.Z - candidate.DoorPlaneLocal.Z;
            float distSq = (dx * dx) + (dz * dz);
            if (distSq > maxDistSq) continue;
            if (count == ShutInDoors && distSq >= topDists[count - 1]) continue;
            int pos = count < ShutInDoors ? count++ : ShutInDoors - 1;
            while (pos > 0 && distSq < topDists[pos - 1])
            {
                topDists[pos] = topDists[pos - 1];
                topIndices[pos] = topIndices[pos - 1];
                pos--;
            }
            topDists[pos] = distSq;
            topIndices[pos] = i;
        }
        (RetireDoorPlan Door, WorldPoint Ground)? behind = null;
        for (int i = 0; i < count; i++)
        {
            StreetDoor entry = cachedDoors[topIndices[i]];
            RetireDoorPlan door = BuildDoorPlan(entry.ApproachLocal, entry.DoorPlaneLocal, entry.OutwardNormal, standing, entry.Building);
            WayOut way = WayToDoorstep(wayTo, standing, door.ApproachLocal, door.OutwardNormal);
            // With a way to any doorstep they are outdoors, and a doorstep nobody can walk to is not theirs.
            if (way.Open) return null;
            if (behind is not null) continue;
            if (way.Nearest is not { } nearest)
            {
                if (RightBehind(wayTo, door, standing)) behind = (door, new(door.InsideDoorLocal.X, standing.Y, door.InsideDoorLocal.Z));
                continue;
            }
            // Someone in the house gets as near the street as the ground behind its door.
            Vector3 off = new(nearest.X - door.DoorPlaneLocal.X, 0f, nearest.Z - door.DoorPlaneLocal.Z);
            if (Vector3.Dot(off, door.OutwardNormal) < 0F && off.Length() <= ShutInGroundMeters) behind = (door, nearest);
        }
        return behind;
    }

    /// <summary>
    /// Whether someone stands right behind a shut door, in the cells it closes, where the grid tells nothing of them though it
    /// is there: those do who went in and are called out again while nobody sees it.
    /// </summary>
    private static bool RightBehind(Func<WorldPoint, WorldPoint, WayOut> wayTo, RetireDoorPlan door, WorldPoint standing)
    {
        Vector3 off = new(standing.X - door.DoorPlaneLocal.X, 0F, standing.Z - door.DoorPlaneLocal.Z);
        float outward = Vector3.Dot(off, door.OutwardNormal);
        if (outward is >= 0F or < -ShutInLeafMeters || (off - (door.OutwardNormal * outward)).Length() > DoorCrossingLateralMaxMeters
            || MathF.Abs(standing.Y - door.DoorPlaneLocal.Y) > DoorwayHeightMeters) return false;
        foreach (float further in (ReadOnlySpan<float>)[ShutInAskedMeters, EmergeStepOutMeters])
        {
            WorldPoint street = WorldPoint.From(door.ApproachLocal.ToVector() + (door.OutwardNormal * further));
            if (wayTo(street, street).Open) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether someone has a way to a doorstep, and how near they get without one. The ground nearest a spot further out may lie
    /// in another wing of the house, but the doorstep itself can lie in the door's own closed cells, and then tells nothing.
    /// </summary>
    internal static WayOut WayToDoorstep(Func<WorldPoint, WorldPoint, WayOut> wayTo, WorldPoint standing, WorldPoint doorstep, Vector3 outward)
    {
        foreach (float further in (ReadOnlySpan<float>)[0F, ShutInAskedMeters, EmergeStepOutMeters])
            if (wayTo(standing, WorldPoint.From(doorstep.ToVector() + (outward * further))) is { } way && (way.Open || way.Nearest is not null)) return way;
        return default;
    }

    private void CancelRetirement(long actorId)
    {
        if (_retiringWalkers.Remove(actorId)
            && actors.TryGet(actorId, out ActorState? actor)
            && actor.Actor.Has<WanderMemoryComponent>())
        {
            actor.Wander.Unstage();
        }
    }

    private void CancelEmergence(long actorId)
    {
        if (_emergingWalkers.Remove(actorId)
            && actors.TryGet(actorId, out ActorState? actor)
            && actor.Actor.Has<WanderMemoryComponent>())
        {
            actor.Wander.Unstage();
        }
    }

    private void ClearTransientTransitions()
    {
        _shutInLooks.Clear();
        if (_retiringWalkers.Count > 0)
        {
            foreach (long actorId in _retiringWalkers.Keys.ToArray())
                CancelRetirement(actorId);
        }
        if (_emergingWalkers.Count > 0)
        {
            foreach (long actorId in _emergingWalkers.Keys.ToArray())
                CancelEmergence(actorId);
        }
    }

    /// <summary>Whether an actor is close enough to the player that schedule transitions should play out visibly through doors.</summary>
    internal bool IsWithinVisibleTransitionRange(WorldPoint actorPosition)
    {
        if (player.Position is not WorldPoint playerPos)
            return false;
        float dist = actorPosition.HorizontalDistanceTo(playerPos);
        return dist <= VisibleTransitionRangeMeters || IsWithinPlayerCameraFrustum(actorPosition);
    }

    internal bool IsWithinPlayerCameraFrustum(WorldPoint actorPosition)
    {
        if (player.Position is not WorldPoint playerPos)
            return false;
        Vector3 toActor = new(actorPosition.X - playerPos.X, 0f, actorPosition.Z - playerPos.Z);
        float distSq = toActor.LengthSquared();
        if (distSq > VisibleFrustumGraceRangeMeters * VisibleFrustumGraceRangeMeters)
            return false;
        if (distSq < 1e-4f)
            return true;
        Vector3 forward = ActorHeading.Forward(player.YawRadians);
        float dot = Vector3.Dot(toActor / MathF.Sqrt(distSq), forward);
        return dot >= VisibleFrustumCosThreshold;
    }

    private RetireDoorPlan SelectRetireDoorPlan(
        DaggerfallSiteProfile active,
        DaggerfallSiteId siteId,
        long actorId,
        WorldPoint actorLocal)
    {
        WorldPoint? playerPos = player.Position;

        // 1. Prefer a doorway of the exact exterior building assigned by #11104 DaggerfallScheduleShelterResolver.
        StreetDoor[] own = _resolveShelterBuilding?.Invoke(siteId, actorId) is { } assigned
            ? [.. DoorsOf(active, siteId, assigned).Where(InRange)] : [];
        if (NearestWalkable(own, actorLocal) is { } home) return Plan(home);

        // 2. Next the nearest other one, leaving out those right by a player who is nearer to it than they are.
        StreetDoor[] any = [.. StreetDoors(active).Where(InRange).Where(door => playerPos is not WorldPoint p
            || door.ApproachLocal.HorizontalDistanceTo(p) is var toPlayer && (toPlayer >= 3.5f || toPlayer + 1f >= actorLocal.HorizontalDistanceTo(p)))];
        if (NearestWalkable(any, actorLocal) is { } other) return Plan(other);

        // 3. Someone closed off from every door makes for the nearest, and tries others from there.
        if ((Nearest(own, actorLocal) ?? Nearest(any, actorLocal)) is { } nearest) return Plan(nearest);

        // 4. Fallback: move away from the player until clear of visible transition range.
        Vector3 away = playerPos is WorldPoint standing
            ? new Vector3(actorLocal.X - standing.X, 0f, actorLocal.Z - standing.Z)
            : ActorHeading.Forward(player.YawRadians);
        if (away.LengthSquared() < 1e-4f)
        {
            Vector3 forward = ActorHeading.Forward(player.YawRadians);
            away = new Vector3(-forward.Z, 0f, forward.X);
        }
        away = Vector3.Normalize(away);
        WorldPoint fallback = new(
            actorLocal.X + away.X * RetireFallbackAwayMeters,
            actorLocal.Y,
            actorLocal.Z + away.Z * RetireFallbackAwayMeters);
        return new RetireDoorPlan(fallback, fallback, fallback, Vector3.Zero, TargetBuilding: null, HasDoorTarget: false);

        bool InRange(StreetDoor door) => actorLocal.HorizontalDistanceTo(door.ApproachLocal) <= RetireDoorSearchRangeMeters;
        RetireDoorPlan Plan(StreetDoor door) => BuildDoorPlan(door.ApproachLocal, door.DoorPlaneLocal, door.OutwardNormal, actorLocal, door.Building);
    }

    private RetireDoorPlan? TrySelectAlternateRetireDoorPlan(
        DaggerfallSiteProfile active,
        WorldPoint actorLocal,
        WorldPoint blockedDoorPlaneLocal,
        DaggerfallSiteBuildingId? blockedBuilding)
    {
        StreetDoor[] others = [.. StreetDoors(active).Where(door => (blockedBuilding is null || door.Building != blockedBuilding)
            && door.DoorPlaneLocal.HorizontalDistanceTo(blockedDoorPlaneLocal) >= 1.5f
            && actorLocal.HorizontalDistanceTo(door.ApproachLocal) <= RetireDoorSearchRangeMeters)];
        return (NearestWalkable(others, actorLocal) ?? Nearest(others, actorLocal)) is { } door
            ? BuildDoorPlan(door.ApproachLocal, door.DoorPlaneLocal, door.OutwardNormal, actorLocal, door.Building) : null;
    }

    private (DaggerfallWorldProfileKey Key, WorldPoint Origin, StreetDoor[] All, Dictionary<DaggerfallSiteBuildingId, StreetDoor[]> ByBuilding)? _cachedDoors;

    private (StreetDoor[] All, Dictionary<DaggerfallSiteBuildingId, StreetDoor[]> ByBuilding) EnsureDoorCache(DaggerfallSiteProfile active)
    {
        WorldPoint origin = profileToLocal(default);
        if (_cachedDoors is { } cached && cached.Key == active.ProfileKey && cached.Origin == origin)
            return (cached.All, cached.ByBuilding);

        List<StreetDoor> all = new(active.Doors.Count + active.Portals.Count);
        Dictionary<DaggerfallSiteBuildingId, List<StreetDoor>> grouped = [];
        foreach (DaggerfallRdbDoorDefinition door in active.Doors)
        {
            if (door.ExteriorBuilding is not { } building || door.Kind == DaggerfallDoorKind.Special) continue;
            (WorldPoint approach, WorldPoint plane, Vector3 outward) = ExteriorDoorGeometryLocal(door);
            StreetDoor entry = new(approach, plane, outward, building);
            all.Add(entry);
            if (!grouped.TryGetValue(building, out List<StreetDoor>? list))
                grouped[building] = list = [];
            list.Add(entry);
        }
        foreach (DaggerfallSitePortal portal in active.Portals)
            all.Add(PortalDoor(portal, TryParsePortalBuilding(portal)));

        StreetDoor[] allArray = [.. all];
        Dictionary<DaggerfallSiteBuildingId, StreetDoor[]> byBuilding = new(grouped.Count);
        foreach ((DaggerfallSiteBuildingId building, List<StreetDoor> list) in grouped)
            byBuilding[building] = [.. list];
        _cachedDoors = (active.ProfileKey, origin, allArray, byBuilding);
        return (allArray, byBuilding);
    }

    /// <summary>Every door of a town's houses, and the explicit doorway portals that synthetic profiles and transition portals have.</summary>
    private IEnumerable<StreetDoor> StreetDoors(DaggerfallSiteProfile active) => EnsureDoorCache(active).All;

    private IEnumerable<StreetDoor> HouseDoors(DaggerfallSiteProfile active)
    {
        foreach (DaggerfallRdbDoorDefinition door in active.Doors)
        {
            if (door.ExteriorBuilding is not { } building || door.Kind == DaggerfallDoorKind.Special) continue;
            (WorldPoint approach, WorldPoint plane, Vector3 outward) = ExteriorDoorGeometryLocal(door);
            yield return new(approach, plane, outward, building);
        }
    }

    /// <summary>The doors of one house, or its portals where it has no door.</summary>
    private StreetDoor[] DoorsOf(DaggerfallSiteProfile active, DaggerfallSiteId siteId, DaggerfallSiteBuildingId building)
    {
        if (EnsureDoorCache(active).ByBuilding.TryGetValue(building, out StreetDoor[]? doors) && doors.Length > 0)
            return doors;
        string interior = DaggerfallWorldProfileIds.Interior(siteId, building).LogicalId;
        return [.. active.Portals.Where(portal => StringComparer.Ordinal.Equals(portal.DestinationLogicalProfile, interior)).Select(portal => PortalDoor(portal, building))];
    }

    private StreetDoor PortalDoor(DaggerfallSitePortal portal, DaggerfallSiteBuildingId? building)
    {
        WorldPoint plane = profileToLocal(portal.Position);
        return new(plane, plane, portal.Normal is Vector3 normal ? HorizontalNormal(normal) : Vector3.Zero, building);
    }

    /// <summary>The closest door to <paramref name="from"/> without sorting the full town door list (#12926).</summary>
    private static StreetDoor? Nearest(StreetDoor[] doors, WorldPoint from)
    {
        if (doors.Length == 0) return null;
        Vector3 origin = from.ToVector();
        int best = 0;
        float bestDistSq = Vector3.DistanceSquared(origin, doors[0].ApproachLocal.ToVector());
        for (int i = 1; i < doors.Length; i++)
        {
            float d = Vector3.DistanceSquared(origin, doors[i].ApproachLocal.ToVector());
            if (d < bestDistSq)
            {
                bestDistSq = d;
                best = i;
            }
        }
        return doors[best];
    }

    /// <summary>
    /// The nearest door someone has a way to, or else the nearest where that can't be told. Some houses have a second door on
    /// an upper floor, a rampart or a walled yard, which may well be the nearer one, and nobody gets to it from the street (#12840).
    /// </summary>
    private StreetDoor? NearestWalkable(StreetDoor[] doors, WorldPoint from)
    {
        if (doors.Length == 0) return null;
        if (wayTo is null) return Nearest(doors, from);
        Vector3 origin = from.ToVector();
        int take = Math.Min(WalkableDoors, doors.Length);
        Span<int> topIndices = stackalloc int[take];
        Span<float> topDists = stackalloc float[take];
        int count = 0;
        for (int i = 0; i < doors.Length; i++)
        {
            float distSq = Vector3.DistanceSquared(origin, doors[i].ApproachLocal.ToVector());
            if (count == take && distSq >= topDists[count - 1]) continue;
            int pos = count < take ? count++ : take - 1;
            while (pos > 0 && distSq < topDists[pos - 1])
            {
                topDists[pos] = topDists[pos - 1];
                topIndices[pos] = topIndices[pos - 1];
                pos--;
            }
            topDists[pos] = distSq;
            topIndices[pos] = i;
        }
        StreetDoor? untold = null;
        for (int i = 0; i < count; i++)
        {
            StreetDoor door = doors[topIndices[i]];
            WayOut way = WayToDoorstep(wayTo, from, door.ApproachLocal, door.OutwardNormal);
            if (way.Open) return door;
            if (way.Nearest is null) untold ??= door;
        }
        return untold;
    }

    private static RetireDoorPlan BuildDoorPlan(
        WorldPoint approachLocal,
        WorldPoint doorPlaneLocal,
        Vector3 outwardNormal,
        WorldPoint actorLocal,
        DaggerfallSiteBuildingId? building)
    {
        Vector3 outward = outwardNormal.LengthSquared() > 1e-4f
            ? Vector3.Normalize(outwardNormal)
            : HorizontalNormal(new Vector3(actorLocal.X - doorPlaneLocal.X, 0f, actorLocal.Z - doorPlaneLocal.Z));
        WorldPoint insideLocal = outward.LengthSquared() > 1e-4f
            ? new WorldPoint(
                doorPlaneLocal.X - (outward.X * DoorCrossingInsideDepthMeters),
                doorPlaneLocal.Y,
                doorPlaneLocal.Z - (outward.Z * DoorCrossingInsideDepthMeters))
            : doorPlaneLocal;
        return new RetireDoorPlan(approachLocal, doorPlaneLocal, insideLocal, outward, building, HasDoorTarget: true);
    }

    private bool TryResolveEmergeDoorLocal(
        DaggerfallSiteProfile active,
        DaggerfallSiteId siteId,
        long actorId,
        DaggerfallPopulationPlacement placement,
        out WorldPoint doorLocal,
        out WorldPoint stepOutLocal,
        out DaggerfallSiteBuildingId? buildingId)
    {
        doorLocal = default;
        stepOutLocal = default;
        buildingId = null;

        // Whoever was seen to go in comes out by the same door.
        WorldPoint streetAnchorLocal = profileToLocal(_wentInFrom.TryGetValue(actorId, out Vector3 street) ? WorldPoint.From(street) : placement.Position);

        // 1. Building this walker last sheltered in, or their deterministic #11104 family residence.
        DaggerfallSiteBuildingId? preferredBuilding = _lastShelterBuildingByActor.TryGetValue(actorId, out DaggerfallSiteBuildingId lastBuilding)
            ? lastBuilding
            : _resolveHomeBuilding?.Invoke(siteId, placement.FamilyId, placement.Id);

        StreetDoor[] own = preferredBuilding is { } target ? DoorsOf(active, siteId, target) : [];

        // 2. Fallback: nearest exterior building door or doorway portal to the walker's street placement.
        if (own.Length == 0) own = [.. StreetDoors(active).Where(door => streetAnchorLocal.HorizontalDistanceTo(door.ApproachLocal) <= RetireDoorSearchRangeMeters)];
        if ((NearestWalkable(own, streetAnchorLocal) ?? Nearest(own, streetAnchorLocal)) is not { } chosen)
            return false;

        doorLocal = chosen.ApproachLocal;
        stepOutLocal = ComputeStepOut(chosen.ApproachLocal, chosen.OutwardNormal, streetAnchorLocal);
        buildingId = chosen.Building;
        return true;
    }

    private (WorldPoint ApproachLocal, WorldPoint DoorPlaneLocal, Vector3 OutwardNormal) ExteriorDoorGeometryLocal(DaggerfallRdbDoorDefinition door)
    {
        Vector3 normal = HorizontalNormal(Vector3.Transform(Vector3.UnitZ, door.Rotation));
        Vector3 planeProfile = door.Position + new Vector3(0f, door.BoundsMin.Y, 0f);
        Vector3 thresholdProfile = planeProfile + (normal * 0.75f);
        return (profileToLocal(WorldPoint.From(thresholdProfile)), profileToLocal(WorldPoint.From(planeProfile)), normal);
    }

    private static WorldPoint ComputeStepOut(WorldPoint doorLocal, Vector3 outwardNormal, WorldPoint streetAnchorLocal)
    {
        Vector3 dir = outwardNormal.LengthSquared() > 1e-4f
            ? Vector3.Normalize(outwardNormal)
            : HorizontalNormal(new Vector3(streetAnchorLocal.X - doorLocal.X, 0f, streetAnchorLocal.Z - doorLocal.Z));
        if (dir.LengthSquared() < 1e-4f)
            dir = Vector3.UnitZ;
        return new WorldPoint(
            doorLocal.X + (dir.X * EmergeStepOutMeters),
            doorLocal.Y,
            doorLocal.Z + (dir.Z * EmergeStepOutMeters));
    }

    private static Vector3 HorizontalNormal(Vector3 value)
    {
        Vector3 flat = new(value.X, 0f, value.Z);
        return flat.LengthSquared() > 1e-4f ? Vector3.Normalize(flat) : Vector3.Zero;
    }

    private static float YawToward(WorldPoint from, WorldPoint toward)
    {
        Vector3 delta = new(toward.X - from.X, 0f, toward.Z - from.Z);
        return delta.LengthSquared() > 1e-4f ? ActorHeading.Yaw(delta) : 0f;
    }

    private static DaggerfallSiteBuildingId? TryParsePortalBuilding(DaggerfallSitePortal portal) =>
        DaggerfallWorldProfileIds.TryParse(portal.DestinationLogicalProfile, out _, out DaggerfallSiteBuildingId? building)
            ? building
            : null;

    private bool IsScheduledOutdoors(DaggerfallSiteId siteId, string logicalProfileId, DaggerfallPopulationPlacement placement, int totalPopulationCount)
    {
        if (_isPlacementScheduledOutdoors is null)
            return isDay();
        long deterministicId = DaggerfallPeopleSlots.SeededSlotIdentity(siteId, $"{logicalProfileId}/{placement.Id}");
        return _isPlacementScheduledOutdoors(siteId, placement, deterministicId, totalPopulationCount);
    }

    private void Hide(DaggerfallNpc npc)
    {
        if (npc.Presence == DaggerfallNpcPresence.Removed || _isWithParty(npc.DurableId) || IsPromotedCombatant(npc.DurableId)
            || (_actorLedger.TryGet(npc.DurableId, out ActorLedgerEntry? ledgerEntry) && ledgerEntry?.Location?.Kind == ActorLocationKind.WithParty))
            return;
        npcs.SetPresence(npc.DurableId, DaggerfallNpcPresence.Hidden);
        DaggerfallSiteAppearance shown = appearance();
        if (shown.HasActor(npc.DurableId)) shown.RetireActor(npc.DurableId);
    }

    private WorldPoint PlayerProfilePosition(DaggerfallSiteProfile active)
    {
        if (player.Position is WorldPoint local)
            return WorldPoint.From(localToProfile(local.ToVector()));
        return active.Project.PlayerPosition ?? new WorldPoint(0F, 0F, 0F);
    }

    private static bool IsWithinSourceRange(IReadOnlyList<DaggerfallPopulationPlacement> placements, WorldPoint player)
    {
        if (placements.Count == 0) return false;
        float minX = placements.Min(placement => placement.Position.X) - MaximumOutsideRangeMeters;
        float maxX = placements.Max(placement => placement.Position.X) + MaximumOutsideRangeMeters;
        float minZ = placements.Min(placement => placement.Position.Z) - MaximumOutsideRangeMeters;
        float maxZ = placements.Max(placement => placement.Position.Z) + MaximumOutsideRangeMeters;
        return player.X >= minX && player.X <= maxX && player.Z >= minZ && player.Z <= maxZ;
    }

    private bool IsPlacementAdmitted(DaggerfallPopulationPlacement placement, DaggerfallNpc? existing,
        WorldPoint playerProfile)
    {
        WorldPoint placementLocal = profileToLocal(placement.Position);
        WorldPoint playerLocal = profileToLocal(playerProfile);
        float distance = playerLocal.HorizontalDistanceTo(placementLocal);
        if (distance > NavGridSpawnRadiusMeters) return false;
        if (existing is { Presence: DaggerfallNpcPresence.Active })
        {
            if (actors.TryGet(existing.DurableId, out ActorState? actor))
                distance = actor.Position.HorizontalDistanceTo(playerLocal);
            return distance <= tuning.RecycleDistanceMeters;
        }

        // Visible population is allowed to change inside the donor's 120m hysteresis range;
        // the larger grid radius only bounds which source pool entries can be considered.
        return distance <= VisiblePopulationRangeMeters;
    }

    /// <summary>
    /// Resolves the race <paramref name="site"/>'s townsfolk are from the climate cell the site lies in.
    /// Returns <see langword="null"/> when the climate names no race or a race the catalog lacks.
    /// </summary>
    internal static string? TryResolveClimateRace(DaggerfallDefinitions definitions, DaggerfallSiteRecord site, out DaggerfallClimateCell climate)
    {
        climate = definitions.Grids.Climate.GetCell(site.MapPixelX + 1, site.MapPixelY);
        string people = climate.People;
        return definitions.Catalogs.Races.FirstOrDefault(race => StringComparer.OrdinalIgnoreCase.Equals(race.Id, people))?.Id;
    }

    /// <summary>Whether <paramref name="placement"/> carries a resolvable billboard and faction for population admission.</summary>
    internal static bool IsEligiblePlacement(DaggerfallSiteProfile profile, DaggerfallDefinitions definitions, DaggerfallPopulationPlacement placement) =>
        profile.BillboardSprites.ContainsKey((placement.BillboardArchive, placement.BillboardRecord))
        && (placement.FactionId == 0 || definitions.Factions.Factions.ContainsKey(placement.FactionId));

    /// <summary>Builds the canonical appearance, role, and service facts for an eligible source population placement.</summary>
    internal static (DaggerfallNpcAppearance Appearance, string Role, IReadOnlyList<string> Services) ResolvePlacementIdentity(
        DaggerfallDefinitions definitions, DaggerfallPopulationPlacement placement, string race, bool underworldNight = false,
        DaggerfallGuardAppearanceOverride? guardAppearance = null)
    {
        int effectiveFactionId = guardAppearance is { UsesLiegeLivery: true, FactionId: > 0 }
            ? guardAppearance.FactionId
            : placement.FactionId;
        DaggerfallFactionDefinition? faction = effectiveFactionId == 0
            ? null
            : definitions.Factions.Factions.GetValueOrDefault(effectiveFactionId);
        DaggerfallNpcAppearance look = new(race, (placement.Flags & FemalePopulationFlag) != 0 ? "Female" : "Male",
            placement.BillboardArchive, placement.BillboardRecord, placement.NameSeed, effectiveFactionId);
        (string role, IReadOnlyList<string> services) = DaggerfallNpcServiceFacts.Resolve(
            definitions, faction, placement.SourceBuildingType, placement.SourceBuildingFactionId,
            placement.IsGuard ? "guard" : underworldNight ? "underworld" : "civilian");
        return (look, role, services);
    }

    private void ApplyGuardPlacementAppearance(ActorState actor, DaggerfallNpcAppearance look, DaggerfallGuardAppearanceOverride? guardAppearance)
    {
        int? regionalPeopleId = profile().Site is { } siteId
            ? DaggerfallPeopleSlots.ResolveRegionalPeopleFaction(definitions.Factions, siteId.Region)?.Id
            : null;
        int? primaryFactionId = look.FactionId != 0 ? look.FactionId : regionalPeopleId;
        if (actor.Actor.TryGet<FactionComponent>(out FactionComponent? faction))
            faction.SetPeopleFactions(primaryFactionId, regionalPeopleId);
        if (actor.Actor.TryGet<ActorInstanceIdentity>(out ActorInstanceIdentity? existingId) && primaryFactionId is int fid)
        {
            string factionKey = fid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!string.Equals(existingId.FactionId, factionKey, StringComparison.Ordinal))
                actor.Actor.Replace(new ActorInstanceIdentity(existingId.SpawnerId, existingId.TemplateId, existingId.Gender, existingId.Race, factionKey));
        }
        if (actor.Actor.TryGet<ActorRenderComponent>(out ActorRenderComponent? render))
        {
            Rusty.Engine.Color? targetTint = guardAppearance?.Tint;
            string? targetLiveryKey = guardAppearance?.LiveryKey;
            if (render.Spec.Tint != targetTint || !string.Equals(render.Spec.LiveryKey, targetLiveryKey, StringComparison.Ordinal))
                render.SetVisual(render.Spec with { Tint = targetTint, LiveryKey = targetLiveryKey });
        }
        appearance().SetActorTint(actor.DurableId, guardAppearance?.Tint);
    }

    private void EnsureGatePostRoute(ActorState actor, DaggerfallPopulationPlacement placement)
    {
        if (!actor.Actor.Has<WanderMemoryComponent>())
            return;
        WorldPoint postLocal = profileToLocal(placement.Position);
        IReadOnlyList<WorldPoint>? currentRoute = actor.Wander.Route;
        if (currentRoute is not [var existingPoint]
            || existingPoint.HorizontalDistanceTo(postLocal) > GateOfficerPostToleranceMeters
            || MathF.Abs(existingPoint.Y - postLocal.Y) > GateOfficerPostToleranceMeters)
        {
            actor.Wander.Stage([postLocal]);
        }
        if (placement.GatePostAnchor is { } gateAnchor
            && actor.Wander.State == WanderState.Idle
            && actor.Position.HorizontalDistanceTo(postLocal) <= GateOfficerFacingRadiusMeters)
        {
            WorldPoint gateLocal = profileToLocal(gateAnchor);
            if (postLocal.HorizontalDistanceTo(gateLocal) > 0.05F)
            {
                float gateYaw = YawToward(postLocal, gateLocal);
                actor.ApplyPose(new ActorPose(actor.Position, gateYaw));
                if (actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? originComp)
                    && !originComp.IsRelocated)
                {
                    originComp.RecordIdleWanderPose(WorldPoint.From(localToProfile(actor.Position.ToVector())), gateYaw);
                }
            }
        }
    }

    /// <summary>
    /// The race <paramref name="site"/>'s townsfolk are, as the donor's PopulationManager takes it: the People of the
    /// climate cell the site lies in. A site whose climate names none, or a race the catalog lacks, has no townsfolk,
    /// said once; no race is made up for it.
    /// </summary>
    private string? Race(DaggerfallSiteRecord site)
    {
        if (TryResolveClimateRace(definitions, site, out DaggerfallClimateCell climate) is { } race)
            return race;
        if (raceless.Add(site.Id))
            report($"{site.Name} ({site.Id}) has no townsfolk: its climate {climate.Value} ({climate.Name}) names " +
                (string.IsNullOrWhiteSpace(climate.People) ? "no race for them." : $"the race '{climate.People}', which the race catalog lacks."));
        return null;
    }

    /// <summary>Applies the donor's bounded active population pool to real normalized placements.</summary>
    /// <summary>
    /// A town's own walkers, which count towards its size, schedules and capacity; the reserve watch a crackdown calls
    /// out (<see cref="DaggerfallPopulationPlacement.CrackdownGuard"/>) walks on top of them.
    /// </summary>
    internal static int OrdinaryCount(IReadOnlyList<DaggerfallPopulationPlacement> population) =>
        population.Count(placement => placement.CrackdownGuard == 0);

    /// <summary>
    /// Who of <paramref name="population"/> walks <paramref name="site"/>'s streets now, in the active town or a resident
    /// one: of those <paramref name="walks"/> lets out, the town's own walkers in <paramref name="order"/> up to its
    /// capacity, and on top of them every reserve guard a crackdown calls out.
    /// </summary>
    internal static IReadOnlyList<DaggerfallPopulationPlacement> Admitted(DaggerfallSiteRecord site,
        IReadOnlyList<DaggerfallPopulationPlacement> population, Func<DaggerfallPopulationPlacement, bool> walks,
        Func<IEnumerable<DaggerfallPopulationPlacement>, IEnumerable<DaggerfallPopulationPlacement>> order) =>
        [.. order(population.Where(placement => placement.CrackdownGuard == 0 && walks(placement))).Take(Capacity(site, OrdinaryCount(population))),
            .. population.Where(placement => placement.CrackdownGuard > 0 && walks(placement))];

    internal static int Capacity(DaggerfallSiteRecord site, int sourceCount)
    {
        ArgumentNullException.ThrowIfNull(site);
        if (sourceCount <= 0) return 0;
        int totalBlocks = site.Exterior?.Blocks.Count ?? 0;
        if (totalBlocks <= 0) return sourceCount;
        int bands = Math.Clamp(totalBlocks / PopulationBlocksPerBand, MinimumPopulationBands, MaximumPopulationBands);
        return Math.Min(sourceCount, checked(bands * PopulationBandSize));
    }

    /// <summary>Maps the source faction's filed type to the role consumers use for crime and dialogue.</summary>
    internal static string Role(DaggerfallFactionDefinition? faction) =>
        faction?.Type == 10 || StringComparer.Ordinal.Equals(faction?.TypeName, "KnightlyGuard")
            ? "guard"
            : "civilian";
}

/// <summary>Whether someone has a way to a place, or how near they get to it without one; neither while nothing is known.</summary>
internal readonly record struct WayOut(bool Open, WorldPoint? Nearest);

/// <summary>How a door stands that a resident goes through.</summary>
internal enum DaggerfallResidentDoorway
{
    Shut,
    /// <summary>Open, or opening, and left so.</summary>
    Open,
    /// <summary>Opened for a resident, or closing: it is soon shut by itself.</summary>
    ShutsBehindThem,
}
