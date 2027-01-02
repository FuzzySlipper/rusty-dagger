using System.Numerics;
using System.Text.Json.Serialization;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Where the player is, as quests read it: the site profile, the town or other place outside, and a dungeon's type.</summary>
internal sealed record DaggerfallQuestLocationRead(DaggerfallSiteProfile Profile, DaggerfallSiteRecord? ExteriorLocation, int? DungeonType);

/// <summary>
/// The session consequences a crossing reaches that it does not own, beside those the exterior reaches. The crossing
/// calls each at one fixed point of the transition; the session answers.
/// </summary>
internal interface IDaggerfallSiteTransitionHost : IDaggerfallExteriorHost
{
    /// <summary>The destination became the active site; site-scoped session presentation moves on.</summary>
    void EnteredSite();

    /// <summary>
    /// An exterior arrival has its terrain window admitted and the player stood in it; the location's wandering population
    /// is admitted around them now that both are placed in the world.
    /// </summary>
    void ReconcileArrivalPopulation();

    /// <summary>The departing projection is about to be released; retire what it was still timing.</summary>
    void RetireDepartingProjection(DaggerfallSiteProjection source);

    /// <summary>Boards any staged hired party members into <c>WithParty</c> before departing a site.</summary>
    IReadOnlyList<long> BeforeSiteTransition() => [];

    /// <summary>Re-stages previously staged party members beside the player after arriving at (or rolling back to) a site.</summary>
    void AfterSiteTransition(IReadOnlyList<long> boardedPartyIds) { }

    /// <summary>Relocates active following companions beside the player after a same-profile teleport (e.g. RDB brick teleporter).</summary>
    void AfterSameProfileRelocation() { }

    /// <summary>Admits deterministic exterior and off-hours scheduled visitors into a newly materialized interior.</summary>
    void ReconcileInteriorScheduledVisitors(DaggerfallSiteProfile destination, DaggerfallSiteAppearance appearance) { }
}

/// <summary>
/// Crossing the door: the hand-off between the exterior (<see cref="DaggerfallExteriorWorld"/>) and places entered through
/// a door (<see cref="DaggerfallInteriors"/>). It holds what crosses: which site is active and its live projection, the
/// profile a return leads back to, the admitted catalog, the inactive sites' detached deltas and the site-bound bank
/// provider. Every site change goes through here (entering, leaving, travel, a recall, walking into a town, and loading
/// into either) and a failed one restores the source.
/// </summary>
/// <remarks>
/// Entering from outside, the exterior captures the town and its neighbours into the deltas, returns the origin to zero
/// and lets go of its window; the crossing admits the destination's projection, actors and collision, stands the arrival
/// and hands the interior its arrival. Leaving, the crossing admits the town's projection, the exterior admits its window
/// at the destination's origin and the player is stood in it. Neither owner names the session.
/// </remarks>
internal sealed class DaggerfallSiteCrossing : IDaggerfallExteriorSite
{
    private readonly IEngineContext _engine;
    private readonly ActorsState _actors;
    private readonly PlayerControlState _player;
    private readonly Action _footIndoors;
    private readonly DaggerfallDefinitions _definitions;
    private readonly DaggerfallSiteTuning _tuning;
    private readonly IRandomService _random;
    private readonly DaggerfallWorldTime _time;
    private readonly DaggerfallSiteContext _site;
    private readonly SpatialMovementSystem _spatial;
    private readonly DaggerfallSiteAudioBundles? _audioBundles;
    private readonly DaggerfallActorRoster _roster;
    private readonly IDaggerfallSiteDeltas _siteDeltas;
    private readonly Func<long, string, Vector3, DaggerfallSiteRuntimeDelta> _captureActor;
    private readonly DaggerfallGroundContainers _groundContainers;
    private readonly DaggerfallEnemyBehaviorModule _enemyBehavior;
    private readonly IDaggerfallSiteTransitionHost _host;
    private readonly Dictionary<DaggerfallWorldProfileKey, DaggerfallSiteRuntimeDelta> _deltas = [];
    private readonly DaggerfallExteriorWorld _exterior;

    /// <summary>The session-wide classic presentation every site projection draws held items and effects from.</summary>
    private readonly NormalizedClassicPresentation? _sessionPresentation;

    /// <param name="footIndoors">Puts the player on foot as an interior is entered (Travel's transport).</param>
    /// <param name="captureActor">One dynamic actor's state as a delta (its id, definition and the frame offset it moves by).</param>
    internal DaggerfallSiteCrossing(IEngineContext engine, IRandomService random, ActorsState actors, DaggerfallNpcRegistry npcs, PlayerControlState player,
        DaggerfallEffects effects, Action footIndoors, DaggerfallDefinitions definitions,
        DaggerfallSiteTuning tuning, DaggerfallWorldTime time, DaggerfallSiteContext site, SpatialMovementSystem spatial,
        FirstPersonCameraSystem camera, DaggerfallSiteAudioBundles? audioBundles, DaggerfallActorRoster roster,
        IDaggerfallSiteDeltas siteDeltas, Func<long, string, Vector3, DaggerfallSiteRuntimeDelta> captureActor,
        DaggerfallGroundContainers groundContainers, DaggerfallEnemyBehaviorModule enemyBehavior,
        DaggerfallInteriors interiors, IDaggerfallSiteTransitionHost host,
        DaggerfallSiteProjection projection, DaggerfallSiteProfiles? profiles,
        DaggerfallWorldProfileKey activeProfile, DaggerfallWorldProfileKey? returnProfile,
        NormalizedClassicPresentation? sessionPresentation = null)
    {
        _sessionPresentation = sessionPresentation;
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _actors = actors ?? throw new ArgumentNullException(nameof(actors));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _footIndoors = footIndoors ?? throw new ArgumentNullException(nameof(footIndoors));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _tuning = tuning ?? throw new ArgumentNullException(nameof(tuning));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _site = site ?? throw new ArgumentNullException(nameof(site));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _audioBundles = audioBundles;
        _roster = roster ?? throw new ArgumentNullException(nameof(roster));
        _siteDeltas = siteDeltas ?? throw new ArgumentNullException(nameof(siteDeltas));
        _captureActor = captureActor ?? throw new ArgumentNullException(nameof(captureActor));
        _groundContainers = groundContainers ?? throw new ArgumentNullException(nameof(groundContainers));
        _enemyBehavior = enemyBehavior ?? throw new ArgumentNullException(nameof(enemyBehavior));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        Projection = projection ?? throw new ArgumentNullException(nameof(projection));
        Interiors = interiors ?? throw new ArgumentNullException(nameof(interiors));
        Profiles = profiles;
        ActiveProfile = activeProfile;
        ReturnProfile = returnProfile;
        _exterior = new DaggerfallExteriorWorld(engine, random, actors, npcs, player, effects, definitions, tuning, time, site,
            spatial, camera, audioBundles, roster, siteDeltas, groundContainers, this, host, _deltas, sessionPresentation);
    }

    /// <summary>The cells streamed around the player and the towns placed on them.</summary>
    internal DaggerfallExteriorWorld Exterior => _exterior;

    /// <summary>The active site's live projection: doors, motion, appearance, lighting and portals.</summary>
    internal DaggerfallSiteProjection Projection { get; private set; }

    /// <summary>Places entered through a door, as every site change reaches them.</summary>
    internal DaggerfallInteriors Interiors { get; }

    /// <summary>The admitted site catalog, once composition has admitted it.</summary>
    internal DaggerfallSiteProfiles? Profiles { get; private set; }

    internal DaggerfallWorldProfileKey ActiveProfile { get; private set; }

    /// <summary>The profile a return portal leads back to, when the player entered from one.</summary>
    internal DaggerfallWorldProfileKey? ReturnProfile { get; private set; }

    DaggerfallWorldProfileKey IDaggerfallExteriorSite.ActiveProfile => ActiveProfile;
    DaggerfallSiteProjection IDaggerfallExteriorSite.Projection => Projection;
    DaggerfallSiteProfiles? IDaggerfallExteriorSite.Profiles => Profiles;

    void IDaggerfallExteriorSite.RebaseActionTriggers(Vector3 delta) => Interiors.ActionTriggers.RebaseActive(delta);

    void IDaggerfallExteriorSite.RebaseRestoredPlayerTriggers() =>
        Interiors.ActionTriggers.RebaseRestoredPlayer(_player, _actors.Player.Actor.Entity);

    /// <summary>All live appearance owners share the session's admitted animation and retirement boundaries.</summary>
    internal IEnumerable<DaggerfallSiteAppearance> Appearances
    {
        get
        {
            yield return Projection.Appearance;
            foreach (DaggerfallSiteAppearance resident in _exterior.ResidentAppearances)
                yield return resident;
        }
    }

    /// <summary>Inactive sites' detached actor, door, effect and motion state, by profile.</summary>
    internal IReadOnlyDictionary<DaggerfallWorldProfileKey, DaggerfallSiteRuntimeDelta> Deltas => _deltas;

    /// <summary>The live banking provider the player opened at this site; leaving the bank's page or the site closes it.</summary>
    internal DaggerfallServiceProvider? BankProvider { get; set; }

    internal DaggerfallSiteProfiles RequireProfiles() =>
        Profiles ?? throw new InvalidOperationException("Site profiles have not been admitted.");

    /// <summary>Adds the saved inactive sites' structural deltas paired with their detached ledger actors; ResolveRestore admitted each profile once.</summary>
    internal void RestoreDeltas(IEnumerable<DaggerfallSiteDeltaSave> saved, IEnumerable<ActorLedgerEntry> ledger)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(ledger);
        ActorLedgerEntry[] entries = [.. ledger];
        foreach (DaggerfallSiteDeltaSave delta in saved)
        {
            DaggerfallWorldProfileKey profile = delta.Profile.Require();
            _deltas.Add(profile, BuildRuntimeDelta(delta, profile, entries));
        }
    }

    internal static DaggerfallSiteRuntimeDelta BuildRuntimeDelta(DaggerfallSiteDeltaSave structural,
        DaggerfallWorldProfileKey profile, IEnumerable<ActorLedgerEntry> ledger)
    {
        List<DaggerfallActorSave> authored = [];
        List<DaggerfallDynamicActorSave> dynamic = [];
        List<DaggerfallActorInventorySave> inventories = [];
        List<DaggerfallCorpseSave> corpses = [];
        List<DaggerfallActiveEffectSave> effects = [];
        List<long> banished = [];

        foreach (ActorLedgerEntry entry in ledger)
        {
            if (entry.Origin.IsFixedPlacement && entry.Location?.Kind == ActorLocationKind.Removed
                && entry.Origin.SiteProfile?.Require() == profile)
            {
                banished.Add(entry.DurableId);
                continue;
            }
            if (entry.Location is not { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Detached: true, Profile: { } savedProfile }
                || savedProfile.Require() != profile
                || entry.Vitals is not { } vitals
                || entry.Pose is not { } pose)
                continue;

            ActorCombatStateDiff? combat = entry.Combat;
            if (entry.Origin.IsFixedPlacement)
            {
                authored.Add(new DaggerfallActorSave(entry.DurableId, pose.X, pose.Y, pose.Z, pose.HeadingRadians, vitals.Stats)
                {
                    WabbajackDefinition = combat?.WabbajackDefinition,
                    ForcedHostile = combat?.ForcedHostile ?? false,
                    LanguagePacified = combat?.LanguagePacified ?? false,
                    MagicallyPacified = combat?.MagicallyPacified ?? false,
                    LairTruce = combat?.LairTruce,
                });
            }
            else if (entry.Origin.Kind == ActorOriginKind.Minted)
            {
                dynamic.Add(new DaggerfallDynamicActorSave(entry.DurableId, entry.Origin.DefinitionId!,
                    pose.X, pose.Y, pose.Z, pose.HeadingRadians, vitals.Stats)
                {
                    Level = entry.Origin.Level ?? 1,
                    SpawnDistance = combat?.SpawnDistance ?? 0,
                    Passive = combat?.Passive ?? false,
                    WabbajackActive = combat?.WabbajackActive ?? false,
                    ForcedHostile = combat?.ForcedHostile ?? false,
                    LanguagePacified = combat?.LanguagePacified ?? false,
                    MagicallyPacified = combat?.MagicallyPacified ?? false,
                    PlayerAllied = combat?.PlayerAllied ?? false,
                    CorruptionOrigin = combat?.CorruptionOrigin,
                    Gender = entry.Origin.Gender,
                    TeamOverride = combat?.TeamOverride,
                    PromotedArchetype = combat?.PromotedArchetype,
                    EncounterBandId = combat?.EncounterBandId,
                    EncounterGeneration = combat?.EncounterGeneration,
                    EncounterConditionTokenId = combat?.EncounterConditionTokenId,
                    LairTruce = combat?.LairTruce ?? false,
                    FactionInfighting = combat?.InfightingOverride ?? false,
                });
            }
            else
            {
                // Non-fixed SeededSlot/CastIndividual detached state stays in ActorLedger and is hydrated by ApplySparseLedgerDelta.
                continue;
            }
            if (combat?.DetachedInventory is { } inventory) inventories.Add(inventory);
            if (combat?.DetachedCorpse is { } corpse) corpses.Add(corpse);
            if (combat?.DetachedEffects is { Length: > 0 } detachedEffects) effects.AddRange(detachedEffects);
        }

        return new DaggerfallSiteRuntimeDelta(
            [.. authored.OrderBy(a => a.EntityId)],
            [.. dynamic.OrderBy(a => a.EntityId)],
            [.. inventories.OrderBy(i => i.EntityId)],
            [.. corpses.OrderBy(c => c.ActorId)],
            structural.Doors,
            [.. effects],
            structural.Motion)
        {
            BanishedActors = [.. banished.Order()],
        };
    }

    /// <summary>The inactive sites' structural deltas as the save holds them, in the stable order of their profiles.</summary>
    internal static DaggerfallSiteDeltaSave[] CaptureDeltas(IReadOnlyDictionary<DaggerfallWorldProfileKey, DaggerfallSiteRuntimeDelta> deltas) =>
        [.. deltas.OrderBy(entry => entry.Key.Site.Region).ThenBy(entry => entry.Key.Site.Index).ThenBy(entry => entry.Key.LogicalId, StringComparer.Ordinal).Select(entry => new DaggerfallSiteDeltaSave(
            DaggerfallWorldProfileKeySave.Capture(entry.Key), entry.Value.Doors)
        {
            Motion = entry.Value.Motion
                ?? throw new InvalidOperationException($"Inactive site '{entry.Key.LogicalId}' has no captured dungeon motion snapshot."),
        })];

    /// <summary>Replaces one inactive site's delta after an owner edited its detached state.</summary>
    /// <summary>The one inactive site delta that keeps a dynamic actor, or null when none does.</summary>
    internal (DaggerfallWorldProfileKey Profile, DaggerfallSiteRuntimeDelta Delta, DaggerfallDynamicActorSave Actor)? RetainedActor(long actorId) =>
        DaggerfallSiteRuntimeDelta.Retaining(_deltas, actorId);

    /// <summary>Every delta but the one that kept a retired detached actor drops the effects it cast or bore there.</summary>
    internal void ForgetRetainedActorEffects(DaggerfallWorldProfileKey profileKey, long actorId)
    {
        foreach (var entry in _deltas.Where(value => value.Key != profileKey).ToArray())
            if (entry.Value.WithoutEffectsOf(actorId) is { } kept) ReplaceDelta(entry.Key, kept);
    }

    /// <summary>Clears persisted <c>ForcedHostile</c> for an unloaded actor across inactive site deltas (e.g. blood-feud truce or settlement).</summary>
    internal void ClearDetachedForcedHostile(long actorId)
    {
        foreach ((DaggerfallWorldProfileKey profile, DaggerfallSiteRuntimeDelta delta) in _deltas.ToArray())
        {
            bool hasActor = delta.Actors.Any(a => a.EntityId == actorId && a.ForcedHostile);
            bool hasDyn = delta.DynamicActors.Any(a => a.EntityId == actorId && a.ForcedHostile);
            if (!hasActor && !hasDyn)
                continue;
            _deltas[profile] = delta with
            {
                Actors = hasActor
                    ? delta.Actors.Select(a => a.EntityId == actorId ? a with { ForcedHostile = false } : a).ToArray()
                    : delta.Actors,
                DynamicActors = hasDyn
                    ? delta.DynamicActors.Select(a => a.EntityId == actorId ? a with { ForcedHostile = false } : a).ToArray()
                    : delta.DynamicActors,
            };
        }
    }

    internal void ReplaceDelta(DaggerfallWorldProfileKey profile, DaggerfallSiteRuntimeDelta delta)
    {
        if (!_deltas.ContainsKey(profile))
            throw new InvalidOperationException($"Site '{profile.LogicalId}' has no inactive delta to replace.");
        _deltas[profile] = delta ?? throw new ArgumentNullException(nameof(delta));
    }

    /// <summary>Admits the full selected site catalog once composition has constructed this session.</summary>
    internal void AdmitProfiles(DaggerfallSiteProfiles profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (Profiles is not null)
        {
            if (ReferenceEquals(Profiles, profiles)) return;
            throw new InvalidOperationException("Daggerfall site profiles are already admitted for this session.");
        }
        // The catalog resolves profiles lazily: the active one is admitted now, and every other profile's
        // action graph, triggers and audio are admitted when the session first enters it.
        DaggerfallSiteProfile active = profiles.Require(ActiveProfile);
        Profiles = profiles;
        Interiors.AdmitActions(ActiveProfile, active);
    }

    internal DaggerfallAudioBundle? AudioFor(DaggerfallSiteProfile inputs) => _audioBundles?.Require(inputs);

    /// <summary>
    /// Admits a constructed session's site, new or restored: outdoors, the exterior's window and town (from their saves
    /// on a restore); inside, the place's own collision.
    /// </summary>
    internal void Load(DaggerfallExteriorCellResidencySave? savedExterior, DaggerfallExteriorLocationResidencySave? savedLocation)
    {
        if (ActiveProfile.Kind == DaggerfallWorldProfileKind.Exterior) _exterior.AdmitInitialResidency(savedExterior, savedLocation);
        else _exterior.AdmitLocationArtifact(Projection.Inputs);
    }

    /// <summary>
    /// Relocates the existing player to an admitted named anchor. The destination is resolved
    /// before a source projection is touched, so a missing anchor cannot unload the player or
    /// source actors. Cross-profile relocation reuses the one site-transition lifecycle.
    /// </summary>
    internal bool TryRelocate(DaggerfallRelocationDestination destination)
    {
        destination = (destination ?? throw new ArgumentNullException(nameof(destination))).Validate();
        DaggerfallSiteProfile target = RequireProfiles().Require(destination.Profile);
        DaggerfallSiteAnchor anchor = target.RequireAnchor(destination.AnchorId);
        if (destination.ActorId != DaggerfallActorIdentity.PlayerEntityId)
        {
            if (!_actors.TryGet(destination.ActorId, out _))
                throw new InvalidOperationException($"Actor {destination.ActorId} is not live in the active profile.");
            // Moving an actor into a site the player is not in edits that site's delta; no caller
            // needs it yet, and a temporary round trip through the player's own transition is not
            // how it should be done, so it is refused rather than approximated.
            if (destination.Profile != ActiveProfile)
                throw new InvalidOperationException($"Actor {destination.ActorId} cannot relocate to an inactive world profile.");
            ActorState actor = _actors.TryGet(destination.ActorId, out ActorState? live)
                ? live
                : throw new InvalidOperationException($"Actor {destination.ActorId} is not live in the active profile.");
            actor.ApplyPose(new ActorPose(_exterior.ProfileToLocal(anchor.Position), anchor.YawRadians));
            return true;
        }
        return TryRelocatePlayer(destination.Profile, anchor);
    }

    /// <summary>Recalls a saved pose through the same admission and movement owner as named anchors.</summary>
    /// <summary>
    /// Where a new character starts in a profile: a dungeon's Enter marker rather than the door-side Start marker
    /// (StartGameBehaviour.StartNewCharacter prefers it; Privateer's Hold's is the quiet cave); null to stay put.
    /// </summary>
    internal static DaggerfallSiteAnchor? NewCharacterAnchor(DaggerfallWorldProfileKind kind, IReadOnlyDictionary<string, DaggerfallSiteAnchor> anchors) =>
        kind == DaggerfallWorldProfileKind.Dungeon && anchors.TryGetValue(DaggerfallLocationAssembly.EnterAnchor, out DaggerfallSiteAnchor? enter)
            ? enter : null;

    /// <summary>Stands a new character where the start profile has them begin.</summary>
    internal void PlaceNewCharacter()
    {
        DaggerfallWorldProfileKey start = ActiveProfile;
        if (NewCharacterAnchor(start.Kind, Projection.Inputs.Anchors) is { } anchor)
            _ = TryRelocatePlayer(start, anchor);
    }

    internal bool TryRelocatePlayer(DaggerfallWorldProfileKey profile, DaggerfallSiteAnchor pose)
    {
        profile.Validate();
        if (profile != ActiveProfile) _ = RequireProfiles().Require(profile);
        pose.Validate();
        if (profile == ActiveProfile)
        {
            _host.RelocatePlayer(_exterior.ProfileToLocal(pose.Position), pose.YawRadians, pose.PitchRadians, pose.Stance);
            if (profile.Kind == DaggerfallWorldProfileKind.Exterior) _exterior.FollowRecall();
            _exterior.StandArrivingPlayer();
            if (profile.Kind == DaggerfallWorldProfileKind.Exterior) _host.ReconcileArrivalPopulation();
            _host.AfterSameProfileRelocation();
            return true;
        }
        return TryTransitionTo(profile, pose, useReturnDestination: false);
    }

    /// <summary>
    /// Relocates the player to a pose already expressed in the destination exterior site's cell-origin frame
    /// (such as a saved ship return pose), loading terrain around that pose and standing the player on its ground.
    /// </summary>
    internal bool TryRelocatePlayerInExteriorOriginFrame(DaggerfallWorldProfileKey profile, DaggerfallSiteAnchor pose)
    {
        profile.Validate();
        if (profile.Kind != DaggerfallWorldProfileKind.Exterior)
            throw new ArgumentException($"Exterior origin relocation requires an exterior profile, got '{profile.LogicalId}'.", nameof(profile));
        if (profile != ActiveProfile) _ = RequireProfiles().Require(profile);
        pose.Validate();
        if (profile == ActiveProfile)
        {
            DaggerfallSiteProfile active = Projection.Inputs;
            if (!_exterior.TryExteriorProfileCell(active, out DaggerfallExteriorCellId siteCell))
                throw new InvalidOperationException($"Exterior profile '{active.ProfileKey.LogicalId}' has no normalized map-pixel identity.");
            Vector3 frameOffset = _exterior.ExteriorProfileTranslation(active, DaggerfallExteriorWorldOrigin.At(siteCell));
            return TryRelocatePlayer(profile, pose with { Position = DaggerfallSceneOrigin.Shift(pose.Position, -frameOffset) });
        }
        return TryTransitionTo(profile, pose, useReturnDestination: false, arrivalInOriginFrame: true);
    }

    /// <summary>
    /// A vampire's awakening: the player wakes inside one of the cemeteries of the region they stand in (or, with no
    /// active site, the infection's), as the donor's GetRandomCemetery collects them from the region's map table, at
    /// its enter marker or else its start, with no doorway back. <paramref name="pick"/> chooses one of that many.
    /// Null once the player is there, else why they could not be moved.
    /// </summary>
    internal string? AwakenInCemetery(int infectionRegion, Func<int, int> pick)
    {
        int region = _site.ActiveSite?.Region ?? infectionRegion;
        var candidates = Profiles is { } profiles
            ? _site.Records.Where(site => site.Region == region && site.DungeonType == 18)
                .Select(site => DaggerfallWorldProfileIds.Dungeon(site.Id)).Where(profiles.Contains)
                .OrderBy(key => key.Site.Index).ToArray()
            : [];
        if (candidates.Length == 0) return $"No cemetery destination is published for region {region}.";
        var destination = Profiles!.Require(candidates[pick(candidates.Length)]);
        // The donor respawns the player inside the dungeon, preferring its enter marker to its start marker.
        var arrival = destination.Anchors.GetValueOrDefault(DaggerfallLocationAssembly.EnterAnchor)
            ?? (destination.Project.PlayerPosition is { } position
                ? new DaggerfallSiteAnchor("vampire-awakening", position, destination.InitialLook.YawRadians, destination.InitialLook.PitchRadians)
                : throw new InvalidOperationException($"Cemetery '{destination.ProfileKey.LogicalId}' has no source arrival."));
        if (!TryRelocatePlayer(destination.ProfileKey, arrival)) return "The cemetery destination could not be admitted.";
        ClearReturnDestination();
        return null;
    }

    /// <summary>World relocation has no doorway back; its caller may own a different return workflow.</summary>
    internal void ClearReturnDestination()
    {
        ReturnProfile = null;
        _site.ClearReturnDestination();
    }

    internal void RestoreReturnDestination(DaggerfallWorldProfileKey? profile, DaggerfallSiteReturnPose? pose)
    {
        if ((profile is null) != (pose is null)) throw new ArgumentException("A saved entrance requires its profile and pose together.");
        if (profile is { } destination) _ = RequireProfiles().Require(destination);
        _site.RestoreReturnDestination(profile?.Site, pose);
        ReturnProfile = profile;
    }

    /// <summary>
    /// Attempts one real site transition; failed destination admission leaves the source projection live. A
    /// remembered entrance back into the destination wins; otherwise the player lands at the named arrival
    /// anchor, or at the destination's start. An authored destination may publish no landing for a door an
    /// assembled location names, and then receives the player at its start as any entrance without one does.
    /// </summary>
    internal bool TryTransitionTo(DaggerfallWorldProfileKey destination, string? arrivalAnchor = null)
    {
        DaggerfallSiteAnchor? arrival = null;
        if (arrivalAnchor is not null && RequireProfiles().Require(destination).Anchors.TryGetValue(arrivalAnchor, out DaggerfallSiteAnchor? anchor))
            arrival = anchor;
        return TryTransitionTo(destination, arrival, useReturnDestination: true);
    }

    internal bool TryEnterBuilding(DaggerfallWorldProfileKey destination, DaggerfallSiteAnchor arrival) =>
        TryTransitionTo(destination, arrival, useReturnDestination: false);

    /// <summary>Walking into a streamed town changes its gameplay owner without relocating the player.</summary>
    internal bool ActivateLocationAtPlayer()
    {
        if (_exterior.LocationAtPlayer() is not { } location || location.Id == ActiveProfile.Site) return false;
        return TryTransitionTo(DaggerfallWorldProfileIds.Exterior(location.Id), null,
            useReturnDestination: false, walking: true);
    }

    private bool TryTransitionTo(DaggerfallWorldProfileKey destination, DaggerfallSiteAnchor? arrival, bool useReturnDestination,
        bool walking = false, bool arrivalInOriginFrame = false)
    {
        DaggerfallSiteProfile target = RequireProfiles().Require(destination);
        PlayerControlState player = _player;
        _ = player.Position ?? throw new InvalidOperationException("A site transition requires a player position.");
        // Detached site state and return poses use the profile's authored frame. Restore that
        // frame before capture and before replacing the native artifact (which retains its origin).
        if (ActiveProfile.Kind == DaggerfallWorldProfileKind.Exterior)
            _exterior.NormalizeExteriorOrigin();
        WorldPoint sourcePosition = player.Position.Value;
        DaggerfallSiteReturnDestination? returnDestination = useReturnDestination && ReturnProfile == destination
            ? _site.RequireReturnDestination()
            : null;
        DaggerfallSiteProjection source = Projection;
        DaggerfallWorldProfileKey sourceProfile = ActiveProfile;
        DaggerfallWorldProfileKey? sourceReturnProfile = ReturnProfile;
        DaggerfallServiceProvider? sourceBankProvider = BankProvider;
        DaggerfallSiteContextCheckpoint sourceSite = _site.CaptureCheckpoint();
        float sourceYawRadians = player.YawRadians;
        float sourcePitchRadians = player.PitchRadians;
        CharacterStance sourceStance = player.Motion.Stance;
        bool sourceLocationLoaded = _exterior.ActiveLocationLoaded;
        DaggerfallExteriorCellId? sourceLocationCell = _exterior.LocationCell;
        Dictionary<DaggerfallWorldProfileKey, DaggerfallSiteRuntimeDelta> sourceDeltas = new(_deltas);
        IReadOnlyList<long> boardedPartyIds = [];
        DaggerfallSiteRuntimeDelta? sourceDelta = null;
        DaggerfallSiteRuntimeDelta? sourceLiveActorDelta = null;
        DaggerfallExteriorCellResidencySave? sourceExterior = null;
        DaggerfallSiteRuntimeDelta? destinationDelta = null;
        DaggerfallSiteProjection? candidate = null;
        bool spatialReplaced = false;
        bool sourceProjectionSuspended = false;
        bool sourceLightingSuspended = false;
        bool sourceActorsUnloaded = false;
        bool groundProfileSwitched = false;
        bool playerRelocated = false;
        bool exteriorCleared = false;
        bool adjacentLocationsRetired = false;
        try
        {
            boardedPartyIds = _host.BeforeSiteTransition();
            IReadOnlySet<long> sourceDynamicActorIds = _exterior.ActiveDynamicActorIds();
            Vector3 sourceFrameOffset = sourceProfile.Kind == DaggerfallWorldProfileKind.Exterior
                ? _exterior.ExteriorProfileTranslation(source.Inputs)
                : Vector3.Zero;
            if (sourceLocationLoaded)
            {
                sourceDelta = _siteDeltas.Capture(source.Inputs, source, _roster.Dynamic,
                    sourceDynamicActorIds, sourceFrameOffset);
            }
            else
            {
                DaggerfallSiteRuntimeDelta detachedSource = _deltas.TryGetValue(sourceProfile, out DaggerfallSiteRuntimeDelta? savedSource)
                    ? savedSource
                    : throw new InvalidOperationException($"Unloaded source profile '{sourceProfile.LogicalId}' has no detached delta.");
                (sourceDelta, sourceLiveActorDelta) = CaptureDetachedLiveActors(detachedSource, sourceDynamicActorIds, sourceFrameOffset);
            }
            sourceExterior = _exterior.CaptureExteriorResidency();
            DaggerfallExteriorWorldOrigin? destinationOrigin = null;
            Vector3 destinationFrameOffset = Vector3.Zero;
            if (target.ProfileKind == DaggerfallWorldProfileKind.Exterior)
            {
                if (!_exterior.TryExteriorProfileCell(target, out DaggerfallExteriorCellId destinationCell))
                    throw new InvalidOperationException($"Exterior profile '{target.ProfileKey.LogicalId}' has no normalized map-pixel identity.");
                // Travel establishes the destination cell as the local origin. Keeping
                // the source map origin here would add a far-away map translation to the authored arrival
                // pose in a float Vector3, irreversibly dropping sub-cell precision before the destination
                // profile can read it back through ExteriorSitePosition. Walking preserves the admitted
                // window's frame and the player's accepted movement instead of landing at an anchor.
                destinationOrigin = walking && sourceExterior is { } walkingExterior
                    ? walkingExterior.WorldOrigin : DaggerfallExteriorWorldOrigin.At(destinationCell);
                destinationFrameOffset = _exterior.ExteriorProfileTranslation(target, destinationOrigin.Value);
            }
            _deltas.TryGetValue(destination, out destinationDelta);
            if (_exterior.CaptureResidentLocation(destination) is { } residentDelta)
            {
                destinationDelta = residentDelta;
                // A resident destination was just detached into _deltas above. Include that snapshot in
                // rollback state so a later admission failure can restore the resident with its captured
                // identity and values instead of recreating a fresh profile with no delta.
                sourceDeltas = new(_deltas);
            }
            // A resident destination already owns these door/entity identities. Its state was
            // captured above; retire that owner before constructing the active projection.
            if (_exterior.HoldsResidentLocation(destination))
            {
                _exterior.RetireResidentExteriorLocation(destination, capture: false);
                adjacentLocationsRetired = true;
            }
            candidate = DaggerfallSiteProjection.Create(_engine, _actors.Entities, _random, _tuning, _time.Calendar,
                target, AudioFor(target), _spatial, _host.ConfigureSiteAppearance, destinationDelta?.Doors, destinationDelta?.Motion,
                deferMotionCollisionAdmission: true, sessionPresentation: _sessionPresentation, definitions: _definitions);
            if (target.ProfileKind == DaggerfallWorldProfileKind.Exterior)
                candidate.Rebase(destinationFrameOffset);
            if (sourceExterior is not null)
            {
                _exterior.RetireResidentExteriorLocations(capture: true);
                adjacentLocationsRetired = true;
                _exterior.ClearExteriorResidency();
                exteriorCleared = true;
            }
            _exterior.ApplyLocationResidency(target, destinationOrigin,
                sourceLocationLoaded ? DaggerfallExteriorWorld.LocationPlacementIds(source.Inputs) : [],
                target.Geometry.NavigationGridId);
            spatialReplaced = true;
            candidate.ActivateMotionCollisionResidency();
            // Admit the destination collision models before retiring the source.  The Engine
            // residency seam is additive, so this keeps a transition continuously covered while
            // the source actors and their projection are being torn down.
            if (sourceLocationLoaded)
            {
                source.Suspend();
                sourceProjectionSuspended = true;
            }
            else
            {
                source.Lighting.Suspend();
                sourceLightingSuspended = true;
            }
            // A profile can already have its location detached while a caller still holds a
            // live spawned actor in the one canonical roster.  Capture and retire that actor at the
            // same profile boundary; otherwise the durable entity remains materialized while the
            // source site is inactive and can be mistaken for a destination actor on re-entry.
            if (sourceLocationLoaded || sourceLiveActorDelta is not null)
            {
                _roster.UnloadSite(source.Inputs, sourceDelta.DynamicActors);
                sourceActorsUnloaded = true;
            }
            Projection = candidate;
            candidate = null;
            MaterializeSiteActors(target, destinationDelta);
            if (target.ProfileKind == DaggerfallWorldProfileKind.Exterior)
                _exterior.RebaseActors(_exterior.ProfileActorIds(target, destinationDelta), destinationFrameOffset);
            _groundContainers.SwitchProfile(destination);
            groundProfileSwitched = true;
            // Activation depends only on the admitted candidate projection.  Prepare it before
            // mutating player or site state so an Engine service rejection has nothing semantic
            // to roll back.
            _host.RebuildActivation();
            bool recordDoorwayReturn = destination.Kind != DaggerfallWorldProfileKind.Exterior;
            if (walking)
            {
                _site.Enter(destination.Site);
                _site.ClearReturnDestination();
            }
            else if (returnDestination is { } returned)
            {
                _site.Leave();
                playerRelocated = true;
                // The player entered facing the doorway; as the donor's exit leaves them outside it, still
                // facing the way they walked out, they stand where they entered turned away from the door.
                _host.RelocatePlayer(DaggerfallSceneOrigin.Shift(returned.Pose.Position, destinationFrameOffset),
                    MathF.IEEERemainder(returned.Pose.YawRadians + MathF.PI, MathF.Tau), returned.Pose.PitchRadians,
                    returned.Pose.Stance);
            }
            else
            {
                if (recordDoorwayReturn)
                {
                    // A return belongs to the departed profile, independent of which town anchored
                    // the terrain window before the player walked here.
                    _site.Enter(destination.Site, DaggerfallSceneOrigin.Shift(sourcePosition, -sourceFrameOffset),
                        player.YawRadians, player.PitchRadians, sourceStance);
                }
                else
                {
                    // Arriving at an exterior (map travel, guild teleport, court release, coming ashore)
                    // has no doorway back to the departed site.
                    _site.Enter(destination.Site);
                    _site.ClearReturnDestination();
                }
                playerRelocated = true;
                if (arrival is { } selected)
                    _host.RelocatePlayer(destination.Kind == DaggerfallWorldProfileKind.Exterior && !arrivalInOriginFrame
                        ? DaggerfallSceneOrigin.Shift(selected.Position, destinationFrameOffset)
                        : selected.Position, selected.YawRadians, selected.PitchRadians, selected.Stance);
                else
                    _host.RelocatePlayer(destination.Kind == DaggerfallWorldProfileKind.Exterior && !arrivalInOriginFrame
                        ? DaggerfallSceneOrigin.Shift(target.Project.PlayerPosition ?? sourcePosition, destinationFrameOffset)
                        : target.Project.PlayerPosition ?? sourcePosition, player.YawRadians, player.PitchRadians);
            }
            _deltas[sourceProfile] = sourceDelta;
            _deltas.Remove(destination);
            ActiveProfile = destination;
            // Entering a place retires the previous world's loop: the donor gives a dungeon a new song
            // per location rather than carrying the last one through the door.
            _host.EnteredSite();
            BankProvider = null;
            if (destination.Kind == DaggerfallWorldProfileKind.Exterior)
            {
                _exterior.RecordLocation(true, _exterior.ActiveExteriorCell());
                // The player pose was translated from the captured destination origin above. The
                // residency coordinator was cleared while replacing the source artifact, so the
                // no-argument overload would derive a new At(site) frame and interpret that pose
                // in the wrong map cell. Re-admit the target window in the same canonical frame.
                _exterior.UpdateExteriorResidency(destinationOrigin
                    ?? throw new InvalidOperationException("An exterior transition did not resolve its destination origin."));
            }
            else _exterior.RecordLocation(true, null);
            // A returning player resumes the standing pose they left; an arrival lands on its anchor's floor.
            if (returnDestination is null && !walking) _exterior.StandArrivingPlayer();
            if (destination.Kind == DaggerfallWorldProfileKind.Exterior) _host.ReconcileArrivalPopulation();
            if (destination.Kind != DaggerfallWorldProfileKind.Exterior)
                _footIndoors();
            ReturnProfile = !walking && returnDestination is null && recordDoorwayReturn ? sourceProfile : null;
            _enemyBehavior.ClearPerceptionMemory();
            Interiors.Enter(destination, target);
            _host.AfterSiteTransition(boardedPartyIds);
        }
        catch (Exception failure)
        {
            List<Exception> failures = [failure];
            DaggerfallSiteProjection? rejectedProjection = null;
            if (!ReferenceEquals(Projection, source))
            {
                rejectedProjection = Projection;
                Projection = source;
            }
            if (groundProfileSwitched)
            {
                try { _groundContainers.SwitchProfile(sourceProfile); }
                catch (Exception groundFailure) { failures.Add(groundFailure); }
            }
            if (sourceActorsUnloaded)
            {
                try { _roster.UnloadSite(target, destinationDelta?.DynamicActors); }
                catch (Exception teardownFailure) { failures.Add(teardownFailure); }
                try
                {
                    if (sourceLocationLoaded && sourceDelta is not null)
                        MaterializeSiteActors(source.Inputs, sourceDelta, sourceLocationLoaded);
                    else if (sourceLiveActorDelta is not null)
                        RestoreDetachedLiveActors(sourceLiveActorDelta, source);
                }
                catch (Exception restoreFailure) { failures.Add(restoreFailure); }
            }
            if (spatialReplaced)
            {
                try
                {
                    if (sourceLocationLoaded)
                        _exterior.ApplyLocationResidency(source.Inputs, sourceExterior is { } saved ? saved.WorldOrigin : null,
                            DaggerfallExteriorWorld.LocationPlacementIds(target), source.Inputs.Geometry.NavigationGridId);
                    else
                        _exterior.ApplyLocationResidency(null, null, DaggerfallExteriorWorld.LocationPlacementIds(target), source.Inputs.Geometry.NavigationGridId);
                }
                catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
                // Whole-content replacement removes every incremental resident collider. Drop the
                // destination coordinator's remembered set before restoring the source window;
                // otherwise overlapping cells would be skipped as already admitted.
                try { _exterior.ClearExteriorResidency(); }
                catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            }
            if (sourceProjectionSuspended)
            {
                try { source.Resume(); }
                catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            }
            else if (sourceLightingSuspended)
            {
                try { source.Lighting.RestoreSky(); }
                catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            }
            try { source.Lighting.ApplyBackground(); }
            catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            try { _site.RestoreCheckpoint(sourceSite); }
            catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            _deltas.Clear();
            foreach ((DaggerfallWorldProfileKey key, DaggerfallSiteRuntimeDelta delta) in sourceDeltas) _deltas.Add(key, delta);
            ActiveProfile = sourceProfile;
            if (boardedPartyIds.Count > 0)
            {
                try { _host.AfterSiteTransition(boardedPartyIds); }
                catch (Exception partyFailure) { failures.Add(partyFailure); }
            }
            _exterior.RecordLocation(sourceLocationLoaded, sourceLocationCell);
            ReturnProfile = sourceReturnProfile;
            BankProvider = sourceBankProvider;
            if (sourceExterior is { } priorExterior)
            {
                if (exteriorCleared || adjacentLocationsRetired)
                {
                    try
                    {
                        _exterior.RestoreAfterFailedCrossing(priorExterior, exteriorCleared, sourceLocationLoaded,
                            sourceLocationLoaded && sourceProfile.Kind == DaggerfallWorldProfileKind.Exterior ? source.Inputs : null,
                            sourceDelta!, adjacentLocationsRetired);
                    }
                    catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
                }
            }
            else if (exteriorCleared && _exterior.ExteriorResidencyInitialized)
            {
                try { _exterior.ClearExteriorResidency(); }
                catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            }
            try { Interiors.Reactivate(sourceProfile); }
            catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            if (playerRelocated)
            {
                try { _host.RelocatePlayer(sourcePosition, sourceYawRadians, sourcePitchRadians, sourceStance); }
                catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            }
            try { _host.RebuildActivation(); }
            catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            try { candidate?.Dispose(); }
            catch (Exception disposeFailure) { failures.Add(disposeFailure); }
            try { rejectedProjection?.Dispose(); }
            catch (Exception disposeFailure) { failures.Add(disposeFailure); }
            if (failures.Count == 1) throw;
            throw new AggregateException("Site transition failed and source restoration was incomplete.", failures);
        }

        Interiors.Left(sourceProfile, source.Inputs, destination, sourcePosition);

        // Releasing the old projection happens only after every durable and live owner has
        // committed to the destination. A disposal failure therefore leaves the destination as
        // the honest current state instead of pretending the torn-down source can be restored.
        _host.RetireDepartingProjection(source);
        source.Dispose();
        return true;
    }

    /// <summary>Creates a destination's actors and reapplies the detached values its delta kept.</summary>
    private void MaterializeSiteActors(DaggerfallSiteProfile destination, DaggerfallSiteRuntimeDelta? delta,
        bool restoreAuthoredAppearance = false)
    {
        _roster.MaterializeSite(destination, delta?.Actors, delta?.DynamicActors, delta?.BanishedActors, restoreAuthoredAppearance);
        _roster.MaterializeStaticNpcs(destination);
        _host.ReconcileInteriorScheduledVisitors(destination, Projection.Appearance);
        if (delta is null) return;
        _siteDeltas.Restore(delta);
        Projection.Appearance.SyncRestoredDefeat(_actors);
    }

    /// <summary>Quest location facts read the accepted player position in the current world frame.</summary>
    internal DaggerfallQuestLocationRead ReadQuestLocation()
    {
        if (ActiveProfile.Kind != DaggerfallWorldProfileKind.Exterior)
            return new(Projection.Inputs, _site.ActiveSite, _site.ActiveSite?.DungeonType);
        return new(Projection.Inputs, _exterior.LocationAtPlayer(), null);
    }

    /// <summary>
    /// Merges live actors that escaped an already-detached source into that source's durable delta.
    /// Their source-frame saves are kept separately so a rejected transition can restore precisely
    /// the live entities it retired without materializing the rest of the detached profile.
    /// </summary>
    private (DaggerfallSiteRuntimeDelta Delta, DaggerfallSiteRuntimeDelta? LiveActors) CaptureDetachedLiveActors(
        DaggerfallSiteRuntimeDelta detachedSource, IReadOnlySet<long> actorIds, Vector3 actorFrameOffset)
    {
        ArgumentNullException.ThrowIfNull(detachedSource);
        ArgumentNullException.ThrowIfNull(actorIds);
        if (actorIds.Count == 0) return (detachedSource, null);

        List<DaggerfallSiteRuntimeDelta> captured = [];
        foreach (long id in actorIds.Order())
        {
            if (!_roster.Dynamic.TryGetValue(id, out DaggerfallActorId definition)) continue;
            captured.Add(_captureActor(id, definition.Value, actorFrameOffset));
        }
        if (captured.Count == 0) return (detachedSource, null);

        HashSet<long> capturedIds = [.. captured.SelectMany(delta => delta.DynamicActors).Select(actor => actor.EntityId)];
        DaggerfallDynamicActorSave[] dynamicActors = [
            .. detachedSource.DynamicActors.Where(actor => !capturedIds.Contains(actor.EntityId)),
            .. captured.SelectMany(delta => delta.DynamicActors),
        ];
        DaggerfallActorInventorySave[] inventories = [
            .. detachedSource.ActorInventories.Where(inventory => !capturedIds.Contains(inventory.EntityId)),
            .. captured.SelectMany(delta => delta.ActorInventories),
        ];
        DaggerfallCorpseSave[] corpses = [
            .. detachedSource.Corpses.Where(corpse => !capturedIds.Contains(corpse.ActorId)),
            .. captured.SelectMany(delta => delta.Corpses),
        ];
        DaggerfallActiveEffectSave[] effects = [
            .. detachedSource.Effects.Where(effect => !capturedIds.Contains(effect.TargetId)),
            .. captured.SelectMany(delta => delta.Effects),
        ];
        DaggerfallSiteRuntimeDelta merged = detachedSource with
        {
            DynamicActors = [.. dynamicActors.OrderBy(actor => actor.EntityId)],
            ActorInventories = [.. inventories.OrderBy(inventory => inventory.EntityId)],
            Corpses = [.. corpses.OrderBy(corpse => corpse.ActorId)],
            Effects = effects,
        };
        DaggerfallSiteRuntimeDelta liveActors = new([], [.. captured.SelectMany(delta => delta.DynamicActors)],
            [.. captured.SelectMany(delta => delta.ActorInventories)], [.. captured.SelectMany(delta => delta.Corpses)], [],
            [.. captured.SelectMany(delta => delta.Effects)]);
        return (merged, liveActors);
    }

    /// <summary>Restores only actors that were live in a detached source before a transition failed.</summary>
    private void RestoreDetachedLiveActors(DaggerfallSiteRuntimeDelta liveActors, DaggerfallSiteProjection source)
    {
        foreach (DaggerfallDynamicActorSave actor in liveActors.DynamicActors.OrderBy(actor => actor.EntityId))
            _roster.MaterializeRetainedActor(actor, projectAppearance: true, siteProfile: source.Inputs, siteAppearance: source.Appearance);
        _siteDeltas.Restore(liveActors);
        source.Appearance.SyncRestoredDefeat(_actors);
    }
}

/// <summary>One inactive site's structural gameplay state (doors and motion); actor state lives in <see cref="DaggerfallActorLedger"/>.</summary>
internal sealed record DaggerfallSiteDeltaSave(
    DaggerfallWorldProfileKeySave Profile,
    DaggerfallDoorSave[] Doors)
{
    /// <summary>Detached current motion phases for this unloaded profile.</summary>
    [JsonRequired]
    public DaggerfallDungeonMotionSnapshot Motion { get; init; } = null!;

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Profile); Profile.Validate();
        ArgumentNullException.ThrowIfNull(Doors);
        ArgumentNullException.ThrowIfNull(Motion);
        Motion.Validate();
        foreach (DaggerfallDoorSave door in Doors) { ArgumentNullException.ThrowIfNull(door); door.Validate(); }
    }
}
