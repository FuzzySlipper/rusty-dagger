using System.Numerics;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Rusty.Engine;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;
using Rusty.Engine.Mechanics;
using Worlds = RustyWorlds.Walking;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>
/// The live enemy behaviour for the Daggerfall ruleset: each step it selects an enemy's target, runs pursuit over
/// Engine perception and navigation, and admits the one action of the step through casting and combat. How an enemy
/// moves and which action it takes is its tactic's (<see cref="IDaggerfallEnemyTactic"/>, by its mobile record), asked
/// with an observation this module assembles. The Engine remains the authority for visibility, path projection and
/// movement admission. The old donor PatrolService is intentionally not ported: there is no authored patrol route or
/// wandering policy in this ruleset.
/// </summary>
internal sealed class DaggerfallEnemyBehaviorModule
{
    private readonly ActorReactions? _reactions;
    private readonly Func<long, PursuitTarget?> _selectTarget;
    private readonly Func<long, bool> _questRestrained;
    private readonly ActorsState _actors;
    private readonly ActorSteps _steps;
    private readonly PursuitCoordinator<IProductFact> _pursuit;
    /// <summary>The melee circle every melee target keeps, which melee enemies take turns in (#11470).</summary>
    internal Worlds.MeleeCircle MeleeCircle { get; }
    private readonly Func<long, long, DaggerfallEnemyPerceptionContext?> _contextProvider;
    private readonly Action<DaggerfallSkillUse> _recordSkillUse;
    /// <summary>
    /// Fixed pursuit configuration admitted once at composition. Detection, chase, and query
    /// bounds come from module tuning and never change per actor or per update; only the target,
    /// pose, and timeline inputs vary per call. Validated here, not per frame.
    /// </summary>
    private readonly PursuitTuning _pursuitTuning;
    private readonly PursuitPerceptionOptions _perceptionOptions;
    private readonly IAttackCapabilities<IProductFact> _combat;
    private readonly Func<long, bool> _isPlayerAllied;
    private readonly Func<long, ActorControlRestrictions> _controlRestrictions;
    private DaggerfallEnemyTactics? _tactics;
    private Func<DaggerfallEnemySpellAttempt, ulong, ulong, List<DaggerfallDecisionGate>?, bool>? _cast;
    private Func<ActorState, PursuitTarget, bool>? _laneClear;
    private readonly Dictionary<long, double> _lastTargetDistances = [];
    // One Engine outer update can contain several admitted fixed steps.  Keep the action door
    // closed for an actor after either spell or physical admission so catch-up cannot turn one
    // decision into two different attacks.
    private readonly HashSet<long> _admittedActions = [];
    private readonly Func<long, PursuitPolicy> _movementPolicy;
    private readonly Func<long, bool> _canOpenDoors;
    private readonly Func<ActorState, bool>? _openBlockedDoor;
    private readonly ActorWanderCoordinator _wander;
    private readonly Func<long, long, DaggerfallEnemyMotorContext> _motorContext;
    private readonly Func<long, long, double, (double Reach, bool Ranged)?>? _attackAtDistance;
    private readonly DaggerfallPursuitManeuverTuning _maneuvers;
    private readonly Func<long> _gameMinute;
    /// <summary>Which perching flyers are down on the floor; they land and take off by each one's decision.</summary>
    private readonly DaggerfallFlyerPerches? _perches;
    /// <summary>The protected spectres' drift, which they take in place of a fight.</summary>
    private readonly DaggerfallSpectreDrift? _drift;
    /// <summary>Rusty Worlds Noticing + Knowledge owner backing enemy senses and pack cries (DEC-14).</summary>
    private readonly DaggerfallEnemyNoticing _noticing;
    /// <summary>Rusty Worlds Ledger / Roster / Sides bridge backing actor sides and sleeping-when-far (DEC-14).</summary>
    private readonly DaggerfallWorldsActors? _worldsActors;
    private readonly Func<long, string?>? _effectiveTeam;
    private float _currentDeltaSeconds = 1f / 60f;
    private WorldPoint _currentPlayerPosition;
    private const float SleepingDistanceMetres = 115f;

    internal DaggerfallEnemyBehaviorModule(
        IPerceptionService perception,
        SpatialMovementSystem spatial,
        ActorSteps steps,
        ActorsState actors,
        IAttackCapabilities<IProductFact> combat,
        DaggerfallEnemyBehaviorTuning tuning,
        Func<long, long, DaggerfallEnemyPerceptionContext?> contextProvider,
        Action<DaggerfallSkillUse> recordSkillUse,
        Func<long, long, DaggerfallEnemyMotorContext> motorContext, Func<long, PursuitTarget?> selectTarget,
        Func<long, bool>? isPlayerAllied = null,
        Func<long, ActorControlRestrictions>? controlRestrictions = null,
        Func<long, PursuitPolicy>? movementPolicy = null,
        Func<long, bool>? canOpenDoors = null,
        Func<ActorState, bool>? openBlockedDoor = null, Func<long, bool>? questRestrained = null, Func<long, long, double, (double Reach, bool Ranged)?>? attackAtDistance = null,
        ActorReactions? reactions = null, Func<long>? gameMinute = null, IActorSight? sight = null,
        DaggerfallFlyerPerches? perches = null, Func<ReadOnlyMemory<SpatialEntityCollider>>? occluders = null,
        Func<long, float>? bodyRadius = null, DaggerfallSpectreDrift? drift = null,
        DaggerfallEnemyNoticing? noticing = null, DaggerfallWorldsActors? worldsActors = null,
        Func<long, string?>? effectiveTeam = null)
    {
        _drift = drift;
        _noticing = noticing ?? new DaggerfallEnemyNoticing();
        _worldsActors = worldsActors;
        _effectiveTeam = effectiveTeam;
        _perches = perches;
        _gameMinute = gameMinute ?? (() => 0L);
        _reactions = reactions;
        _motorContext = motorContext;
        _attackAtDistance = attackAtDistance;
        _maneuvers = tuning.Maneuvers;
        _selectTarget = selectTarget ?? throw new ArgumentNullException(nameof(selectTarget));
        _questRestrained = questRestrained ?? (_ => false);
        _combat = combat;
        _isPlayerAllied = isPlayerAllied ?? (_ => false);
        _controlRestrictions = controlRestrictions ?? (_ => default);
        _movementPolicy = movementPolicy ?? (_ => new PursuitPolicy());
        _canOpenDoors = canOpenDoors ?? (_ => false);
        _openBlockedDoor = openBlockedDoor;
        _actors = actors ?? throw new ArgumentNullException(nameof(actors));
        _contextProvider = contextProvider ?? throw new ArgumentNullException(nameof(contextProvider));
        _recordSkillUse = recordSkillUse ?? throw new ArgumentNullException(nameof(recordSkillUse));
        DaggerfallEnemyBehaviorTuning admitted = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        // EnemySenses admits its own 102.4-unit / 180-degree query envelope; the Daggerfall
        // perception policy then decides within it.
        double detectionDistance = Math.Max(admitted.DetectionDistance, DaggerfallPerceptionQueryDefaults.SightRadius);
        double minimumFacingCosine = DaggerfallPerceptionQueryDefaults.MinimumFacingCosine;
        _pursuitTuning = new PursuitTuning(detectionDistance, minimumFacingCosine, admitted.ChaseSpeedUnitsPerSecond, admitted.NavigationMaximumVisited,
            admitted.StrikeTurning, admitted.WalkTurning).Validate();
        _perceptionOptions = new PursuitPerceptionOptions(DaggerfallPerceptionPaging.FirstPairCursor, DaggerfallPerceptionPaging.CompleteQueryPageSize).Validate();
        // Melee attackers take turns in their target's circle; a slot stands where the grid lets a body strike from.
        MeleeCircle = new Worlds.MeleeCircle(admitted.MeleeCircle, (target, place, radius) =>
        {
            CharacterShapeConfig capsule = spatial.CurrentController.Shape;
            Worlds.BodySize body = new(radius, capsule.StandingHeight) { WalksIn = capsule.Radius < radius ? capsule.Radius : null };
            return steps.Ways.Reaches(target.Feet, place, body, steps.Grids(ActorNavigationMode.Ground, new(target.Id, target.Feet, 0F, body), target.Feet));
        });
        _pursuit = new PursuitCoordinator<IProductFact>(new DaggerfallEnemyPerceptionService(perception, Filter), spatial, steps, combat, sight, occluders,
            MeleeCircle, bodyRadius);
        _wander = new ActorWanderCoordinator(steps);
        _steps = steps;
    }

    internal IReadOnlyDictionary<long, EnemyBehaviorEvidence> LastEvidence { get; private set; } = new Dictionary<long, EnemyBehaviorEvidence>();
    internal IReadOnlyDictionary<long, DaggerfallEnemyPerceptionDecision> LastPerception { get; private set; } = new Dictionary<long, DaggerfallEnemyPerceptionDecision>();
    /// <summary>The senses each creature's last perception decision was judged with: its sight and hearing radii and modifiers.</summary>
    internal IReadOnlyDictionary<long, DaggerfallEnemyPerceptionSource> LastSenses => _lastSources;
    /// <summary>How far the perception query looks for a creature's target; the policy decides within it.</summary>
    internal double DetectionDistance => _pursuitTuning.DetectionDistance;
    private readonly Dictionary<long, DaggerfallEnemyPerceptionSource> _lastSources = [];

    /// <summary>The developer's run-only overrides, read at this module's own inputs.</summary>
    internal DaggerfallEnemyOverrides Overrides { get; } = new();
    /// <summary>The opt-in decision trace of one enemy.</summary>
    internal DaggerfallEnemyDecisionTrace Trace { get; } = new();
    /// <summary>The traced actor's gates while its decision is being made; null for every other actor.</summary>
    private List<DaggerfallDecisionGate>? _gates;
    /// <summary>What the traced actor's motor last weighed, for the attack gate's reason.</summary>
    private (PursuitObservation Observation, PursuitPolicy Policy)? _tracedMotor;
    /// <summary>The target whose perception pair the current actor's pursuit is reading, for the senses filter.</summary>
    private long? _sensing;

    /// <summary>
    /// Attaches the decisions, once casting exists: the tactics that choose for each enemy, the release of a chosen
    /// spell (whether it took the action) and the missile lane an observation reports.
    /// </summary>
    internal void BindDecisions(DaggerfallEnemyTactics tactics, Func<DaggerfallEnemySpellAttempt, ulong, ulong, List<DaggerfallDecisionGate>?, bool> cast,
        Func<ActorState, PursuitTarget, bool> laneClear)
    {
        _tactics = tactics ?? throw new ArgumentNullException(nameof(tactics));
        _cast = cast ?? throw new ArgumentNullException(nameof(cast));
        _laneClear = laneClear ?? throw new ArgumentNullException(nameof(laneClear));
    }

    internal void ClearEnemyMagic()
    {
        _lastTargetDistances.Clear();
        _admittedActions.Clear();
    }

    /// <summary>Starts the one action-admission window owned by the next Engine outer update.</summary>
    internal void BeginAdmittedUpdate() => _admittedActions.Clear();

    /// <summary>
    /// Resolves the movement medium and close-range choices from the authored mobile record.  The
    /// source behaviour names are retained in the catalog; this adapter only maps them to the Kit
    /// movement policy and never invents a second navigation implementation.
    /// </summary>
    internal static PursuitPolicy PolicyFor(long actorId,
        IReadOnlyDictionary<long, DaggerfallActorDefinition> actors,
        DaggerfallDefinitions definitions,
        DaggerfallPursuitManeuverTuning maneuvers,
        bool waterWalking = false,
        bool levitating = false,
        bool perched = false)
    {
        if (!actors.TryGetValue(actorId, out DaggerfallActorDefinition? actor))
            return new PursuitPolicy();

        ActorNavigationMode mode = actor.TemplateId is not null
            ? actor.Capabilities.Movement switch
            {
                ActorMovementMedium.Aquatic => ActorNavigationMode.Swimming,
                ActorMovementMedium.Flying or ActorMovementMedium.Spectral => ActorNavigationMode.Flying,
                _ => ActorNavigationMode.Ground,
            }
            : ActorNavigationMode.Ground;
        if (actor.TemplateId is null && actor.MobileId is int mobileId && definitions.Mobiles.Mobiles.TryGetValue(mobileId, out DaggerfallMobileDefinition? mobile))
        {
            mode = mobile.Behaviour switch
            {
                "Aquatic" => ActorNavigationMode.Swimming,
                "Flying" or "Spectral" => ActorNavigationMode.Flying,
                _ => ActorNavigationMode.Ground,
            };
        }
        // The effect owner may grant a non-player actor the same movement protections as the
        // player. Those typed capabilities select the Engine mode; no actor-local vertical or
        // water timer is introduced here.
        // A flyer holds its template's hover height above the floor, its body about the height of a face, as the donor's
        // flyers aim for the face and keep off the floor; one only levitating flies at its target's own height.
        float hover = mode == ActorNavigationMode.Flying ? actor.Capabilities.Hover : 0F;
        if (levitating) mode = ActorNavigationMode.Flying;
        else if (waterWalking) mode = ActorNavigationMode.WaterWalking;
        return new PursuitPolicy(mode, CanRetreat: true, CanStrafe: true, maneuvers.RetreatDistance, maneuvers.StrafeDistance, EmitTargetLost: true)
        {
            HoverHeight = hover,
            Perched = perched && hover > 0F,
            // A walker that fights hand to hand takes its turn in its target's melee circle; a caster keeps its distance.
            MeleeSlot = mode == ActorNavigationMode.Ground && !definitions.EnemySpells.IsCaster(actor),
        };

    }

    /// <summary>Reads the donor EnemyBasics CanOpenDoors fact from the composed mobile catalog.</summary>
    internal static bool CanOpenDoors(long actorId,
        IReadOnlyDictionary<long, DaggerfallActorDefinition> actors,
        DaggerfallDefinitions definitions)
    {
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(definitions);
        return actors.TryGetValue(actorId, out DaggerfallActorDefinition? actor)
            && (actor.Capabilities.CanOpenDoors
                || (actor.TemplateId is null
                    && actor.MobileId is int mobileId
                    && definitions.Mobiles.Mobiles.TryGetValue(mobileId, out DaggerfallMobileDefinition? mobile)
                    && mobile.CanOpenDoors));
    }

    /// <summary>
    /// Reads the retained disposition for the same enemy memory that the live
    /// policy mutates. The session uses this to feed the next admitted context;
    /// it does not keep a second hostility cache.
    /// </summary>
    /// <summary>How an actor moves, which is how a blow throws it.</summary>
    internal ActorNavigationMode NavigationMode(long actorId) => _movementPolicy(actorId).NavigationMode;

    /// <summary>Whether the actor is a protected spectre, which drifts about instead of standing.</summary>
    internal bool Drifts(long actorId) => _drift?.Drifts(actorId) == true;

    internal bool IsPacified(long actorId) => _actors.TryGet(actorId, out ActorState actor) && !Overrides.IsHostile(actorId)
        && (Senses(actor).Pacified || _questRestrained(actorId));

    internal bool IsForcedHostile(long actorId) =>
        Overrides.IsHostile(actorId)
        || (_actors.TryGet(actorId, out ActorState actor) && Senses(actor).ForcedHostile);

    /// <summary>
    /// How long one on its way has to stand before it rests idle, in seconds. One that finds room again within a step or two
    /// goes on in its stride: in the recorded fights those pauses last up to a fifth of a second, and real waits a third or more.
    /// </summary>
    internal const float StandSeconds = .25f;

    /// <inheritdoc cref="ActorSteps.LeastWalk"/>
    internal const float StandSpeed = ActorSteps.LeastWalk;

    private const float AllyFollowStartDistance = 3.0f;
    private const float AllyFollowStopDistance = 2.0f;
    private const float AllyCorridorYieldDistance = 0.95f;
    private const float DungeonCatchUpHorizontalDistance = 14.0f;
    private const float DungeonCatchUpVerticalDistance = 3.5f;
    private const float DungeonCatchUpMinimumSeparation = 5.0f;
    private const int DungeonCatchUpBlockedTicks = 8;
    private Func<long, bool>? _shouldFollowPlayer;
    private Func<bool>? _isInDungeon;
    private Func<long, WorldPoint, ActorPose?>? _tryResolveCatchUpPose;
    private readonly Dictionary<long, int> _followBlockedTicks = [];
    // How long each has stood without a step, in seconds.
    private readonly Dictionary<long, float> _stood = [];

    /// <summary>Binds a predicate identifying staged <c>player-ally</c> retainers in <c>Follow</c> stance (#11105).</summary>
    internal void BindFollowPlayerLookup(Func<long, bool> shouldFollowPlayer) =>
        _shouldFollowPlayer = shouldFollowPlayer ?? throw new ArgumentNullException(nameof(shouldFollowPlayer));

    /// <summary>
    /// Binds dungeon context and an Engine-verified clear-floor pose resolver for blocked/separated retainer catch-up
    /// inside RDB dungeons (elevators, shafts, locked/blocked corridors) without introducing any downstream pathfinder (#11109).
    /// </summary>
    internal void BindDungeonCatchUp(Func<bool> isInDungeon, Func<long, WorldPoint, ActorPose?> tryResolveCatchUpPose)
    {
        _isInDungeon = isInDungeon ?? throw new ArgumentNullException(nameof(isInDungeon));
        _tryResolveCatchUpPose = tryResolveCatchUpPose ?? throw new ArgumentNullException(nameof(tryResolveCatchUpPose));
    }

    /// <summary>Notifies nearby active allies fighting the same target when a comrade falls so Worlds' Courage records the loss.</summary>
    internal void ObserveAllyFell(long fallenActorId, WorldPoint fallenPosition, float witnessRadius = 12f)
    {
        if (!LastEvidence.TryGetValue(fallenActorId, out EnemyBehaviorEvidence? fallenEvidence) || fallenEvidence.Target is not { } target)
            return;
        float radiusSquared = witnessRadius * witnessRadius;
        Vector3 at = fallenPosition.ToVector();
        foreach ((long otherId, EnemyBehaviorEvidence otherEvidence) in LastEvidence)
        {
            if (otherId == fallenActorId || otherEvidence.Target?.DurableId != target.DurableId) continue;
            if (!_actors.TryGet(otherId, out ActorState other) || other.IsDefeated) continue;
            if (Vector3.DistanceSquared(other.Position.ToVector(), at) > radiusSquared) continue;
            Senses(other).Tactic.Courage.Sees(RustyWorlds.Actors.Loss.Fell);
        }
    }

    /// <summary>Notifies listeners when a live actor transitions to forced-hostile or provoked against the player.</summary>
    internal event Action<long>? ActorMadeHostile;

    /// <summary>
    /// A blow tells an actor who struck it: it turns on its attacker, even from behind. It knows at once, since an
    /// actor that can't move skips its senses, and being struck is already an encounter no language can pacify.
    /// </summary>
    internal void Provoke(long actorId, long gameMinute)
    {
        if (!_actors.TryGet(actorId, out ActorState actor)) return;
        DaggerfallEnemyPerceptionMemory memory = Senses(actor);
        memory.ProvokedUntilMinute = gameMinute + 1;
        memory.Detected = memory.HasEncounteredPlayer = true;
        memory.AwarenessProgress = 1f;
        memory.LairTruce = false;
        memory.Reengage();
        _noticing.Touch(actorId, DaggerfallActorIdentity.PlayerEntityId, _currentPlayerPosition.ToVector());
        ActorMadeHostile?.Invoke(actorId);
    }

    /// <summary>Whether <paramref name="actorId"/> was recently struck/provoked and turns toward attackers from any direction.</summary>
    internal bool IsProvoked(long actorId, long gameMinute) =>
        _actors.TryGet(actorId, out ActorState actor)
        && Senses(actor).ProvokedUntilMinute is long until
        && until >= gameMinute;

    /// <summary>
    /// Whether <paramref name="actorId"/> is still held under static-dungeon <see cref="DaggerfallEnemyPerceptionMemory.LairTruce"/>,
    /// lifting the truce once the player enters wake proximity or alerts/lures the actor.
    /// </summary>
    internal bool IsUnderLairTruce(long actorId, WorldPoint? playerPosition, long gameMinute)
    {
        if (!_actors.TryGet(actorId, out ActorState actor)) return false;
        DaggerfallEnemyPerceptionMemory memory = Senses(actor);
        if (!memory.LairTruce) return false;
        bool nearPlayer = playerPosition is { } standing
            && Vector3.DistanceSquared(actor.Position.ToVector(), standing.ToVector())
                <= DaggerfallEnemyPerceptionMemory.LairTruceWakeRadius * DaggerfallEnemyPerceptionMemory.LairTruceWakeRadius;
        return memory.RefreshLairTruce(nearPlayer, gameMinute);
    }

    /// <summary>Lifts <see cref="DaggerfallEnemyPerceptionMemory.LairTruce"/> when an already-alerted rival is lured into close contact.</summary>
    internal void LiftLairTruce(long actorId)
    {
        if (_actors.TryGet(actorId, out ActorState actor))
            Senses(actor).LairTruce = false;
    }

    /// <summary>Whether <paramref name="actorId"/> is a free-fighting overland band or staged faction clash participant.</summary>
    internal bool JoinsFactionInfighting(long actorId) =>
        _actors.TryGet(actorId, out ActorState actor) && Senses(actor).FactionInfighting;

    /// <summary>Whether any live undefeated combatant in the scene is opted into free creature-faction infighting.</summary>
    internal bool HasFactionInfightingActors()
    {
        foreach (ActorState actor in _actors.All)
        {
            if (!actor.IsDefeated && Senses(actor).FactionInfighting)
                return true;
        }
        return false;
    }

    /// <summary>Whether an actor hasn't noticed the player. Its pursuit state can't say: paralysis idles an actor that knows.</summary>
    internal bool Unaware(long actorId) => _actors.TryGet(actorId, out ActorState actor) && !Senses(actor).Detected;

    internal void Pacify(long actorId)
    {
        if (!_actors.TryGet(actorId,out var actor) || actor.IsDefeated) return;
        var memory=Senses(actor);
        memory.SetForcedHostile(false);
        memory.MagicallyPacified=true;
        memory.HasEncounteredPlayer=true;
    }

    internal void MakeHostile(long actorId, bool includePlayerAllies = false)
    {
        if (!_actors.TryGet(actorId, out var actor) || actor.IsDefeated || !includePlayerAllies && _isPlayerAllied(actorId)) return;
        var memory = Senses(actor);
        memory.SetForcedHostile(true);
        ActorMadeHostile?.Invoke(actorId);
    }

    /// <summary>Clears forced hostility without marking an actor magically pacified (e.g. blood-feud truce or settlement).</summary>
    internal void CalmHostile(long actorId)
    {
        if (!_actors.TryGet(actorId, out var actor) || actor.IsDefeated) return;
        Senses(actor).SetForcedHostile(false);
    }

    /// <summary>The enemy-senses memory the actor factory attaches to every non-player actor.</summary>
    private static DaggerfallEnemyPerceptionMemory Senses(ActorState actor) => actor.Actor.Get<DaggerfallEnemyPerceptionMemory>();

    /// <summary>Applies a local action-door trespass to live enemies in the current site.</summary>
    internal void MakeActiveEnemiesHostile()
    {
        foreach (ActorState actor in _actors.All)
        {
            if (actor.IsDefeated || (actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && !harm.IsCombatant) || _isPlayerAllied(actor.DurableId)) continue;
            DaggerfallEnemyPerceptionMemory memory = Senses(actor);
            memory.SetForcedHostile(true);
            ActorMadeHostile?.Invoke(actor.DurableId);
        }
    }

    /// <summary>Moves the spectres' drifting rings, the places pursuers go to, and where each enemy last saw its target, with the world's origin.</summary>
    internal void Rebase(Vector3 delta)
    {
        _drift?.Rebase(delta);
        _pursuit.MoveOrigin(delta);
        _noticing.MoveOrigin(delta);
        foreach (ActorState actor in _actors.All) actor.Pursuit.MoveOrigin(delta);
    }

    /// <summary>Clears remembered detection and pacification when a site leaves the live world.</summary>
    internal void ClearPerceptionMemory()
    {
        foreach (ActorState actor in _actors.All)
        {
            Senses(actor).Clear();
            actor.Pursuit.ForgetTarget();
        }
        _noticing.Clear();
        _worldsActors?.ClearActive();
        _lastDecisions.Clear();
        _lastSources.Clear();
        _lastTargetDistances.Clear();
        _followBlockedTicks.Clear();
        _stood.Clear();
        _perches?.Clear();
        _drift?.Clear();
        LastPerception = new Dictionary<long, DaggerfallEnemyPerceptionDecision>();
    }

    internal void Update(PlayerControlState player, ulong generation, ulong simulationStep, float deltaSeconds, FactBuffer<IProductFact> facts)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(facts);
        if (player.Position is not WorldPoint playerPosition) return;
        _currentDeltaSeconds = deltaSeconds > 0f ? deltaSeconds : 1f / 60f;
        _currentPlayerPosition = playerPosition;
        _noticing.Step(_currentDeltaSeconds);
        _worldsActors?.Step(_currentDeltaSeconds);

        Dictionary<long, EnemyBehaviorEvidence> evidence = [];
        Dictionary<long, DaggerfallEnemyPerceptionDecision> perceptions = [];
        Vector3 playerVec = playerPosition.ToVector();
        float sleepDistanceSq = SleepingDistanceMetres * SleepingDistanceMetres;
        foreach (ActorState actor in _actors.All.OrderBy(value => value.DurableId))
        {
            if (actor.IsDefeated) _lastTargetDistances.Remove(actor.DurableId);
            // Non-combatant actors (law-protected civilians, protected statics/questors) carry the common
            // sense component for uniform actor/save layout, but never acquire hostile pursuit until promoted.
            if (actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && !harm.IsCombatant)
            {
                actor.Pursuit.TransitionTo(actor.IsDefeated ? PursuitState.Dead : PursuitState.Idle);
                _combat.InterruptPendingAttack(actor.DurableId, generation);
                _lastDecisions.Remove(actor.DurableId);
                _lastSources.Remove(actor.DurableId);
                // A protected spectre drifts about instead, unless something holds it still.
                if (_drift is not null && Drifts(actor.DurableId) && !Overrides.Frozen && !_controlRestrictions(actor.DurableId).Movement
                    && _reactions?.Holds(actor.DurableId) != true)
                    _drift.Step(actor, _movementPolicy(actor.DurableId).NavigationMode, generation, simulationStep, deltaSeconds);
                continue;
            }
            // Sleeping-when-far via Rusty Worlds Roster: distant unengaged enemies outside sight distance rest asleep.
            if (!actor.IsDefeated && _worldsActors is not null)
            {
                DaggerfallEnemyPerceptionMemory mem = Senses(actor);
                bool farAway = Vector3.DistanceSquared(actor.Position.ToVector(), playerVec) > sleepDistanceSq
                    && !mem.Detected && !mem.ForcedHostile && !Overrides.IsHostile(actor.DurableId)
                    && Overrides.Target(actor.DurableId) is null && Overrides.ForcedState(actor.DurableId) is null
                    && _shouldFollowPlayer?.Invoke(actor.DurableId) != true;
                _worldsActors.Sync(actor.DurableId, _effectiveTeam?.Invoke(actor.DurableId), actor.Position.ToVector(), actor.HeadingYawRadians,
                    mem.ForcedHostile || Overrides.IsHostile(actor.DurableId), mem.Pacified, sleeping: farAway);
                if (farAway && _worldsActors.IsAsleep(actor.DurableId))
                {
                    actor.Pursuit.TransitionTo(PursuitState.Idle);
                    evidence.Add(actor.DurableId, new(actor.DurableId, EnemyBehaviorState.Idle, null, null));
                    continue;
                }
            }
            _gates = Trace.Open(actor.DurableId);
            _tracedMotor = null;
            WorldPoint before = actor.Position;
            EnemyBehaviorState decided = UpdateEnemy(actor, playerPosition, generation, simulationStep, deltaSeconds, facts, evidence, perceptions);
            Rests(actor, decided, before, deltaSeconds, generation, simulationStep);
            _perches?.Settle(actor, decided, perceptions.TryGetValue(actor.DurableId, out DaggerfallEnemyPerceptionDecision? seen) && seen.InSight,
                deltaSeconds, generation, simulationStep);
            Trace.Close(_gates, decided, generation, simulationStep);
            _gates = null;
        }
        LastEvidence = evidence;
        LastPerception = perceptions;
    }

    /// <summary>A changed decision, told as a fact.</summary>
    private static void Transitioned(ActorState actor, EnemyBehaviorState previous, EnemyBehaviorState current, ulong generation,
        ulong simulationStep, FactBuffer<IProductFact> facts) =>
        facts.Append(new EnemyBehaviorTransitionFact(actor.DurableId, previous, current, generation, simulationStep));

    /// <summary>
    /// The rest an enemy's activity holds, which its strikes and flinches return to, by what its body did this step and not by
    /// what its state is called: moving as soon as it goes, even where it walks only as near as it can get to a target it
    /// can't reach. Once it stands it is idle: at once where its state has it stand, and after <see cref="StandSeconds"/> on
    /// its way somewhere, as one of a pack is that waits behind the others at a door. A flyer down on the floor rests as
    /// <see cref="DaggerfallFlyerPerches"/> says. One that steps aside for somebody walks until the end of a step finds it
    /// standing (<see cref="ActorSteps.StepsAside"/>), though it goes nowhere of its own.
    /// </summary>
    private void Rests(ActorState actor, EnemyBehaviorState state, WorldPoint before, float deltaSeconds, ulong generation, ulong simulationStep)
    {
        if (RestFor(state) is not { } rest || _perches?.Perched(actor.DurableId) == true || _steps.IsAside(actor))
        {
            _stood.Remove(actor.DurableId);
            return;
        }
        if (actor.Position.HorizontalDistanceTo(before) > StandSpeed * deltaSeconds)
        {
            _stood.Remove(actor.DurableId);
            actor.Activity.Rest(ActorActivityKind.Move, generation, simulationStep);
            return;
        }
        float stood = _stood[actor.DurableId] = _stood.GetValueOrDefault(actor.DurableId) + deltaSeconds;
        if (rest == ActorActivityKind.Idle || stood >= StandSeconds) actor.Activity.Rest(ActorActivityKind.Idle, generation, simulationStep);
    }

    /// <summary>What an enemy that doesn't move rests as in a behaviour state: moving still for a moment, on its way somewhere; none for death, which <c>ReactToDeath</c> writes.</summary>
    internal static ActorActivityKind? RestFor(EnemyBehaviorState state) => state switch
    {
        EnemyBehaviorState.Chase or EnemyBehaviorState.Search or EnemyBehaviorState.Retreat or EnemyBehaviorState.Strafe
            or EnemyBehaviorState.Flee or EnemyBehaviorState.Blocked or EnemyBehaviorState.Wait => ActorActivityKind.Move,
        EnemyBehaviorState.Dead => null,
        _ => ActorActivityKind.Idle,
    };

    /// <summary>Whether an actor can't move of its own will: frozen, paralysed, or in the grip of a blow.</summary>
    internal bool Held(long actorId) => Overrides.Frozen || _controlRestrictions(actorId).Movement || _reactions?.Holds(actorId) == true;

    /// <summary>One enemy's decision this step: control, target, pursuit with its motor, then the single action.</summary>
    private EnemyBehaviorState UpdateEnemy(ActorState actor, WorldPoint playerPosition, ulong generation, ulong simulationStep,
        float deltaSeconds, FactBuffer<IProductFact> facts, Dictionary<long, EnemyBehaviorEvidence> evidence,
        Dictionary<long, DaggerfallEnemyPerceptionDecision> perceptions)
    {
        bool reacting = _reactions?.Holds(actor.DurableId) == true;
        if (!actor.IsDefeated && Held(actor.DurableId))
        {
            _gates?.Add(new("control", "movement", DaggerfallGateOutcome.Refused,
                Overrides.Frozen ? "ai.freeze" : reacting ? "reacting" : "restricted"));
            var restrictedPrevious = actor.Pursuit.TransitionTo(PursuitState.Idle);
            _combat.InterruptPendingAttack(actor.DurableId, generation);
            _lastDecisions.Remove(actor.DurableId);
            _lastSources.Remove(actor.DurableId);
            _lastTargetDistances.Remove(actor.DurableId);
            if (restrictedPrevious != PursuitState.Idle)
                Transitioned(actor, ToDaggerState(restrictedPrevious), EnemyBehaviorState.Idle, generation, simulationStep, facts);
            evidence.Add(actor.DurableId, new(actor.DurableId, EnemyBehaviorState.Idle, null, null));
            return EnemyBehaviorState.Idle;
        }
        PursuitTarget? target = SelectTarget(actor.DurableId, playerPosition);
        if (target is null)
        {
            // One whose foe fell to its blow finishes that before it comes along.
            if (!actor.IsDefeated && !PursuitCoordinator<IProductFact>.InBlow(actor, generation, simulationStep) && _shouldFollowPlayer?.Invoke(actor.DurableId) == true)
            {
                Vector3 delta = playerPosition.ToVector() - actor.Position.ToVector();
                float horizontalDistance = MathF.Sqrt((delta.X * delta.X) + (delta.Z * delta.Z));
                float verticalDistance = MathF.Abs(delta.Y);

                // 1-tile corridor anti-jamming: if the player steps directly into a following retainer, step aside/back
                // via Engine navigation so retainers never jam narrow doorways or camera sightlines (#11109).
                if (horizontalDistance < AllyCorridorYieldDistance && verticalDistance < 1.5f && deltaSeconds > 0f)
                {
                    Vector3 away = horizontalDistance > 1e-4f
                        ? new Vector3(-delta.X / horizontalDistance, 0f, -delta.Z / horizontalDistance)
                        : ActorHeading.Forward(actor.HeadingYawRadians);
                    WorldPoint yieldGoal = WorldPoint.From(actor.Position.ToVector() + away * 1.5f);
                    float yieldStep = MathF.Min(_pursuitTuning.ChaseSpeedUnitsPerSecond * deltaSeconds, 0.75f);
                    ActorStep yieldNav = _steps.Step(
                        actor,
                        new ActorNavigationRequest(
                            yieldGoal,
                            yieldStep,
                            _pursuitTuning.NavigationMaximumVisited,
                            _movementPolicy(actor.DurableId).NavigationMode,
                            deltaSeconds), simulationStep);
                    _followBlockedTicks.Remove(actor.DurableId);
                    PursuitState prevYield = actor.Pursuit.TransitionTo(PursuitState.Chase);
                    _combat.InterruptPendingAttack(actor.DurableId, generation);
                    _lastDecisions.Remove(actor.DurableId);
                    _lastSources.Remove(actor.DurableId);
                    _lastTargetDistances.Remove(actor.DurableId);
                    if (prevYield != PursuitState.Chase)
                        Transitioned(actor, ToDaggerState(prevYield), EnemyBehaviorState.Chase, generation, simulationStep, facts);
                    evidence.Add(actor.DurableId, new EnemyBehaviorEvidence(actor.DurableId, EnemyBehaviorState.Chase, null, yieldNav)
                    {
                        Target = new PursuitTarget(DaggerfallActorIdentity.PlayerEntityId, playerPosition),
                    });
                    return EnemyBehaviorState.Chase;
                }

                if ((horizontalDistance > AllyFollowStartDistance || verticalDistance > 2.5f) && deltaSeconds > 0f)
                {
                    float maxStep = MathF.Min(
                        _pursuitTuning.ChaseSpeedUnitsPerSecond * deltaSeconds,
                        MathF.Max(0.05f, MathF.Max(horizontalDistance - AllyFollowStopDistance, 0.25f)));
                    ActorStep navStep = _steps.Step(
                        actor,
                        new ActorNavigationRequest(
                            playerPosition,
                            maxStep,
                            _pursuitTuning.NavigationMaximumVisited,
                            _movementPolicy(actor.DurableId).NavigationMode,
                            deltaSeconds) { ToSomeone = true }, simulationStep);

                    // Open closed RDB/building doors along the follow path through the canonical door owner (#11109).
                    if (navStep.Outcome != NavigationPathOutcome.Reached
                        && _canOpenDoors(actor.DurableId)
                        && _openBlockedDoor?.Invoke(actor) == true)
                    {
                        _followBlockedTicks.Remove(actor.DurableId);
                    }
                    else if (_isInDungeon?.Invoke() == true
                        && (navStep.Outcome != NavigationPathOutcome.Reached
                            || verticalDistance > DungeonCatchUpVerticalDistance
                            || horizontalDistance > DungeonCatchUpHorizontalDistance))
                    {
                        int blocked = _followBlockedTicks.TryGetValue(actor.DurableId, out int prior) ? prior + 1 : 1;
                        if (blocked >= DungeonCatchUpBlockedTicks
                            && (horizontalDistance > DungeonCatchUpMinimumSeparation || verticalDistance > DungeonCatchUpVerticalDistance)
                            && _tryResolveCatchUpPose?.Invoke(actor.DurableId, playerPosition) is { } catchUpPose)
                        {
                            actor.ApplyPose(catchUpPose);
                            _followBlockedTicks.Remove(actor.DurableId);
                        }
                        else
                        {
                            _followBlockedTicks[actor.DurableId] = blocked;
                        }
                    }
                    else
                    {
                        _followBlockedTicks.Remove(actor.DurableId);
                    }

                    PursuitState prevFollow = actor.Pursuit.TransitionTo(PursuitState.Chase);
                    _combat.InterruptPendingAttack(actor.DurableId, generation);
                    _lastDecisions.Remove(actor.DurableId);
                    _lastSources.Remove(actor.DurableId);
                    _lastTargetDistances.Remove(actor.DurableId);
                    if (prevFollow != PursuitState.Chase)
                        Transitioned(actor, ToDaggerState(prevFollow), EnemyBehaviorState.Chase, generation, simulationStep, facts);
                    evidence.Add(actor.DurableId, new EnemyBehaviorEvidence(actor.DurableId, EnemyBehaviorState.Chase, null, navStep)
                    {
                        Target = new PursuitTarget(DaggerfallActorIdentity.PlayerEntityId, playerPosition),
                    });
                    return EnemyBehaviorState.Chase;
                }
                _followBlockedTicks.Remove(actor.DurableId);
            }
            else
            {
                _followBlockedTicks.Remove(actor.DurableId);
            }
            PursuitState desired = actor.IsDefeated ? PursuitState.Dead : PursuitState.Idle;
            // A hovering flyer with no one to pursue still holds its height, or its floor perched.
            _pursuit.Hold(actor, _pursuitTuning, _movementPolicy(actor.DurableId), deltaSeconds);
            PursuitState previousState = actor.Pursuit.TransitionTo(desired);
            _combat.InterruptPendingAttack(actor.DurableId, generation);
            _lastDecisions.Remove(actor.DurableId);
            _lastSources.Remove(actor.DurableId);
            _lastTargetDistances.Remove(actor.DurableId);
            if (previousState != desired)
                Transitioned(actor, ToDaggerState(previousState), ToDaggerState(desired), generation, simulationStep, facts);
            evidence.Add(actor.DurableId, new(actor.DurableId, ToDaggerState(desired), null, null));
            return ToDaggerState(desired);
        }
        IDaggerfallEnemyTactic tactic = (_tactics ?? throw new InvalidOperationException("Enemy decisions are not bound.")).For(actor.DurableId);
        _sensing = target.Value.DurableId;
        PursuitEvidence pursuit = _pursuit.Update(
            actor,
            actor.Pursuit,
            target.Value,
            _pursuitTuning,
            _perceptionOptions,
            generation,
            simulationStep,
            deltaSeconds,
            facts,
            _movementPolicy(actor.DurableId), admitAttack: false,
            selectPolicy: observation => SelectMotorPolicy(actor, tactic, target.Value, observation, generation, simulationStep, deltaSeconds));
        _sensing = null;
        if (pursuit.Current == PursuitState.Blocked
            && pursuit.Navigation is { Outcome: not NavigationPathOutcome.Reached }
            && _canOpenDoors(actor.DurableId)
            && _openBlockedDoor?.Invoke(actor) == true)
        {
            // The canonical door owner has changed state. Leave the Engine navigation receipt
            // and pursuit state intact; the next admitted step retries the same target through
            // the now-opened collision rather than introducing a local detour.
        }
        EnemyBehaviorState previous = ToDaggerState(pursuit.Previous);
        EnemyBehaviorState current = ToDaggerState(pursuit.Current);
        if (previous != current)
        {
            Transitioned(actor, previous, current, generation, simulationStep, facts);
        }
        EnemyBehaviorEvidence came = new(actor.DurableId, current, pursuit.Visibility, pursuit.Navigation) { Target = target };
        // A walker off every grid walks straight for its target: the trace says so.
        if (came.Route == EnemyBehaviorEvidence.StraightLine && NavigationMode(actor.DurableId) == ActorNavigationMode.Ground) _gates?.Add(new("navigation", "route", DaggerfallGateOutcome.Chose, "straight-line:off-every-grid"));
        evidence.Add(actor.DurableId, came);
        double targetRateOfApproach = 0d;
        PerceptionPair? observed = pursuit.Visibility?.Pairs.ToArray()
            .Where(pair => pair.Observer == checked((ulong)actor.DurableId)
                && pair.Target == checked((ulong)target.Value.DurableId))
            .OrderBy(pair => pair.Distance)
            .Select(pair => (PerceptionPair?)pair)
            .FirstOrDefault();
        if (observed is { } pair && double.IsFinite(pair.Distance) && pair.Distance >= 0d)
        {
            if (_lastTargetDistances.TryGetValue(actor.DurableId, out double previousDistance))
                targetRateOfApproach = Math.Max(0d, previousDistance - pair.Distance);
            _lastTargetDistances[actor.DurableId] = pair.Distance;
        }
        else
        {
            _lastTargetDistances.Remove(actor.DurableId);
        }
        bool actionAlreadyAdmitted = _admittedActions.Contains(actor.DurableId);
        // A perched flyer acts only once it is up: it takes off first, and its first strike or cast follows (#11353).
        bool grounded = _perches?.Grounded(actor, generation, simulationStep) == true;
        DaggerfallEnemyActionChoice choice = tactic.Act(new(actor, target.Value, pursuit.Visibility, SensesOf(actor.DurableId, target.Value.DurableId),
            targetRateOfApproach, !actionAlreadyAdmitted && !grounded, Lane(actor, target.Value), generation, simulationStep, deltaSeconds), _gates);
        bool magicAdmitted = !actionAlreadyAdmitted && !grounded && choice.Spell is { } spell && _cast!(spell, generation, simulationStep, _gates);
        bool struck = false;
        // The donor chooses a single action: an admitted spell owns this update's action window,
        // whether or not a strike was chosen or could be, and vetoes the delayed physical swing.
        // If magic declined or could not be admitted, the same attack owner receives the one
        // physical admission after the spell decision has had its chance.
        if (magicAdmitted)
        {
            _admittedActions.Add(actor.DurableId);
            _combat.InterruptPendingAttack(actor.DurableId, generation);
        }
        if (!choice.Strike)
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, "not-chosen"));
        else if (!pursuit.AttackEligible)
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused,
                pursuit.MeleeTurn is { Kind: Worlds.MeleeTurnKind.Wait } ? "waiting-for-a-slot" : IneligibleReason(), MotorValues()));
        else if (actionAlreadyAdmitted)
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, "action-taken-this-update"));
        else if (grounded)
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, "taking-off"));
        else if (magicAdmitted)
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, "spell-took-action"));
        // An enemy that is still swinging or recovering simply waits: its pacing is not a refused
        // request, and reporting it as one would put the enemy's cooldown on the player's line.
        else if (!_combat.IsReady(actor.DurableId, generation, simulationStep))
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, actor.Attack.Pending is null ? "recovering" : "swinging",
                new DaggerfallGateValue("readyAtStep", actor.Attack.ReadyAtStep), new DaggerfallGateValue("step", simulationStep)));
        // Its last strike, shot or cast plays out first, however soon the cooldown ends: its motion is how a watcher reads it.
        else if (actor.Activity.At(generation, simulationStep) is { Kind: ActorActivityKind.Strike or ActorActivityKind.Shoot or ActorActivityKind.Cast } motion)
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, "finishing-its-motion",
                new DaggerfallGateValue("endsAtStep", motion.StartedStep + motion.Steps), new DaggerfallGateValue("step", simulationStep)));
        else if (!pursuit.Aimed)
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, "turning-to-its-target"));
        else if (_combat.TryBeginEnemyAttack(actor.DurableId, target.Value.DurableId, generation, simulationStep, deltaSeconds, facts, choice.Attack))
        {
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Passed, "began", MotorValues()));
            _admittedActions.Add(actor.DurableId);
            struck = true;
        }
        else
            _gates?.Add(new("attack", "physical", DaggerfallGateOutcome.Refused, "refused-by-combat"));
        tactic.Admitted(actor, choice, magicAdmitted ? DaggerfallEnemyAdmission.Cast : struck ? DaggerfallEnemyAdmission.Struck : DaggerfallEnemyAdmission.None);
        if (actor.IsDefeated)
        {
            _lastDecisions.Remove(actor.DurableId);
            _lastSources.Remove(actor.DurableId);
        }
        else if (_lastDecisions.TryGetValue(actor.DurableId, out DaggerfallEnemyPerceptionDecision? decision))
            perceptions[actor.DurableId] = decision;
        return current;
    }

    /// <summary>
    /// Who an enemy pursues: none while passive; the developer's chosen target; the player when forced hostile; else
    /// the team rule's choice (the player, an ally's foe, or a foe across a quest's infighting).
    /// </summary>
    private PursuitTarget? SelectTarget(long actorId, WorldPoint playerPosition)
    {
        PursuitTarget player = new(DaggerfallActorIdentity.PlayerEntityId, playerPosition);
        if (Overrides.IsPassive(actorId))
        {
            _gates?.Add(new("target", "select", DaggerfallGateOutcome.Refused, "passive"));
            return null;
        }
        if (Overrides.Target(actorId) is { } chosen)
        {
            PursuitTarget? overridden = chosen == DaggerfallActorIdentity.PlayerEntityId ? player
                : _actors.TryGet(chosen, out ActorState other) && !other.IsDefeated ? new PursuitTarget(chosen, other.Position) : null;
            if (overridden is not null)
            {
                _gates?.Add(new("target", "select", DaggerfallGateOutcome.Chose, "actor.target", new DaggerfallGateValue("target", chosen)));
                return overridden;
            }
        }
        if (Overrides.IsHostile(actorId))
        {
            _gates?.Add(new("target", "select", DaggerfallGateOutcome.Chose, "actor.hostile", new DaggerfallGateValue("target", player.DurableId)));
            return player;
        }
        PursuitTarget? target = _selectTarget(actorId);
        if (_gates is not null)
            _gates.Add(target is { } selected
                ? new("target", "select", DaggerfallGateOutcome.Chose, selected.DurableId == player.DurableId ? "player" : "foe", new DaggerfallGateValue("target", selected.DurableId))
                : new("target", "select", DaggerfallGateOutcome.Refused, "none"));
        return target;
    }

    /// <summary>Why pursuit left the traced enemy's attack ineligible, from what its motor last weighed.</summary>
    private string IneligibleReason() => _tracedMotor is not { } motor ? "no-observation"
        : !motor.Policy.AllowAttack ? "held"
        : !motor.Observation.Visible ? "not-visible"
        : motor.Policy.AttackReach is not double reach ? "no-attack"
        : motor.Observation.Distance > reach ? "out-of-reach" : "not-observed";

    private DaggerfallGateValue[] MotorValues() => _tracedMotor is { } motor
        ? [new("distance", motor.Observation.Distance), new("reach", motor.Policy.AttackReach ?? 0)] : [];

    /// <summary>The tactic's movement intent from what this module shows it, then the developer's forced state over it.</summary>
    private PursuitPolicy SelectMotorPolicy(ActorState actor, IDaggerfallEnemyTactic tactic, PursuitTarget target, PursuitObservation observation,
        ulong generation, ulong step, float deltaSeconds)
    {
        (double Reach, bool Ranged)? attack = _attackAtDistance?.Invoke(actor.DurableId, target.DurableId, observation.Distance);
        PursuitPolicy chosen = tactic.Move(new(actor, target, observation, SensesOf(actor.DurableId, target.DurableId),
            attack, _motorContext(actor.DurableId, target.DurableId),
            _movementPolicy(actor.DurableId), MaySearch: !IsPacified(actor.DurableId), Lane(actor, target), generation, step, deltaSeconds)
        {
            Health = HealthOf(actor.Stats),
            TargetHealth = target.DurableId == _actors.Player.DurableId ? HealthOf(_actors.Player.Stats)
                : _actors.TryGet(target.DurableId, out ActorState foe) ? HealthOf(foe.Stats) : 1d,
            Allies = [.. LastEvidence.Values.Where(other => other.ActorId != actor.DurableId && other.Target?.DurableId == target.DurableId
                    && _actors.TryGet(other.ActorId, out ActorState ally) && !ally.IsDefeated)
                .Select(other => _actors.Get(other.ActorId).Position)],
            GameMinute = _gameMinute(),
        }, _gates);
        // Only a melee swing waits its turn in the circle: an archer drawing its bow at this distance shoots past it.
        chosen = chosen with { MeleeSlot = _movementPolicy(actor.DurableId).MeleeSlot && attack is not { Ranged: true } };
        if (Overrides.ForcedState(actor.DurableId) is { } forced)
        {
            chosen = Force(chosen, forced, Senses(actor).Motor.StrafeDirection);
            _gates?.Add(new("override", "force-state", DaggerfallGateOutcome.Chose, forced.ToString()));
        }
        if (_gates is not null) _tracedMotor = (observation, chosen);
        return chosen;
    }

    /// <summary>Health as a share of its most; full for an actor with no health track.</summary>
    private static double HealthOf(StatsComponent stats) =>
        stats.TryGetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value), out Track? health) && health.Maximum.Value > 0
            ? Math.Clamp(health.Current / health.Maximum.Value, 0d, 1d) : 1d;

    /// <summary>The senses' last judgement of an actor's target, if they judged that target; null where only the Engine's sight applies.</summary>
    private DaggerfallEnemyPerceptionDecision? SensesOf(long actorId, long targetId) =>
        _lastDecisions.TryGetValue(actorId, out DaggerfallEnemyPerceptionDecision? decision) && decision.TargetId == targetId ? decision : null;

    /// <summary>The missile lane from where the actor stands to its target, swept only if a tactic reads it.</summary>
    private Lazy<bool> Lane(ActorState actor, PursuitTarget target) =>
        new(() => _laneClear!(actor, target), LazyThreadSafetyMode.None);

    /// <summary>
    /// Holds a maneuver whatever the motor rolled: Chase closes without swinging, Attack closes and swings in reach,
    /// Retreat and Strafe move as the motor would, Search goes to where the target was last known, Idle stands still.
    /// The moving states act as if the enemy knew where its target is, so they hold even where it has only noticed
    /// the target (a dark dungeon) and would otherwise idle; the Engine's visibility still gates a swing. Idle also
    /// gives up searching where the target was last seen, which pursuit would otherwise do before any maneuver: a held
    /// enemy loses track of a target that leaves its sight.
    /// </summary>
    private PursuitPolicy Force(PursuitPolicy chosen, PursuitState state, int strafeDirection) => state switch
    {
        PursuitState.Chase => chosen with { Maneuver = PursuitState.Chase, AllowAttack = false, SpeedMultiplier = 1f, TargetObserved = true },
        PursuitState.Attack => chosen with { Maneuver = PursuitState.Chase, AllowAttack = true, SpeedMultiplier = 1f, TargetObserved = true },
        PursuitState.Retreat => chosen with { Maneuver = PursuitState.Retreat, SpeedMultiplier = .5f, TargetObserved = true },
        PursuitState.Strafe => chosen with { Maneuver = PursuitState.Strafe, SpeedMultiplier = .25f, StrafeDirection = strafeDirection, TargetObserved = true },
        PursuitState.Search => chosen with { TargetObserved = false, SearchLastKnownPosition = true,
            SearchDistance = _maneuvers.SearchDistance, SearchStep = _maneuvers.SearchStep },
        PursuitState.Idle => chosen with { Maneuver = PursuitState.Idle, AllowAttack = false, SearchLastKnownPosition = false },
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    /// <summary>Runs one source-backed civilian activity step through Engine navigation.</summary>
    internal WanderEvidence UpdateCivilian(ActorState actor, WanderPolicy policy,
        ulong simulationStep, float deltaSeconds)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.Actor.Has<WanderMemoryComponent>())
            throw new InvalidOperationException($"Actor {actor.DurableId} does not carry wander capability.");
        return _wander.Update(actor, actor.Wander, policy, simulationStep, deltaSeconds);
    }

    private readonly Dictionary<long, DaggerfallEnemyPerceptionDecision> _lastDecisions = [];

    private PerceptionReadoutResult Filter(long actorId, PerceptionReadoutResult receipt)
    {
        if (!_actors.TryGet(actorId, out ActorState actor))
        {
            _lastDecisions.Remove(actorId);
            _lastSources.Remove(actorId);
            return receipt;
        }
        if (actor.IsDefeated)
        {
            _lastDecisions.Remove(actorId);
            _lastSources.Remove(actorId);
            return receipt;
        }
        bool forcedHostile = Overrides.IsHostile(actorId);
        // The senses judge the pair with the pursued target where they have a rule for it (the player's stealth,
        // language and illusions); an ally's visibility of its foes is never reinterpreted by them. Elsewhere the
        // Engine's sight stands as it is.
        long targetId = _sensing ?? throw new InvalidOperationException("Enemy perception is read only inside an actor's pursuit.");
        DaggerfallEnemyPerceptionContext? sensed = !forcedHostile && _isPlayerAllied(actorId) ? null : _contextProvider(actorId, targetId);
        if (sensed is not { } context)
        {
            if (_gates is not null)
            {
                PerceptionPair[] seen = receipt.Pairs.ToArray().Where(value => value.Observer == checked((ulong)actorId)).ToArray();
                _gates.Add(new("perception", "engine", seen.Any(value => value.Kind == PerceptionPairKind.Visible) ? DaggerfallGateOutcome.Passed : DaggerfallGateOutcome.Refused,
                    seen.Length == 0 ? "no-pair" : seen[0].Kind.ToString().ToLowerInvariant(), [.. seen.Take(1).Select(value => new DaggerfallGateValue("distance", value.Distance))]));
            }
            return receipt;
        }
        PerceptionPair? pair = receipt.Pairs.ToArray()
            .Where(value => value.Observer == checked((ulong)actorId) && value.Target == checked((ulong)targetId))
            .OrderBy(value => value.Distance)
            .Select(value => (PerceptionPair?)value)
            .FirstOrDefault();
        DaggerfallEnemyPerceptionMemory memory = Senses(actor);

        if (memory.ForcedHostile || forcedHostile)
            context = context with { EnemyHostile = true, TargetPacified = false };
        DaggerfallEnemyPerceptionSource source = new(
            SeesThroughInvisibility: context.EnemySeesThroughInvisibility);
        bool wasDetected = memory.Detected;
        DaggerfallEnemyPerceptionDecision decision = _noticing.Evaluate(actorId, memory, pair, context, _currentDeltaSeconds);
        // Forced hostility overrides a pacification for the run without changing the saved disposition.
        if (forcedHostile && decision.Pacified) decision = decision with { Pacified = false };
        decision = decision with { TargetId = targetId };
        // Pack call-out: when an enemy first spots its target in sight, nearby same-team allies hear the cry via Worlds Noticing + Knowledge.
        if (decision.InSight && !wasDetected && !decision.Pacified && !memory.CalledPack && _effectiveTeam is not null)
        {
            memory.CalledPack = true;
            string? callerTeam = _effectiveTeam(actorId);
            if (!string.IsNullOrWhiteSpace(callerTeam))
            {
                IReadOnlyList<long> alerted = _noticing.CallPack(actorId, actor.Position.ToVector(), targetId, _currentPlayerPosition.ToVector(),
                    _actors.All.Where(other => other.DurableId != actorId && other.DurableId != DaggerfallActorIdentity.PlayerEntityId && !other.IsDefeated)
                        .Select(other =>
                        {
                            DaggerfallEnemyPerceptionMemory otherMem = Senses(other);
                            bool sameSide = string.Equals(_effectiveTeam(other.DurableId), callerTeam, StringComparison.Ordinal);
                            bool eligible = sameSide && !otherMem.Pacified && !otherMem.LairTruce && !otherMem.Detected
                                && (!other.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? h) || h.IsCombatant);
                            return (other.DurableId, other.Position.ToVector(), eligible);
                        }));
                foreach (long allyId in alerted)
                    if (_actors.TryGet(allyId, out ActorState ally))
                        Senses(ally).AlertedByPack = true;
            }
        }
        else if (!decision.Detected)
        {
            memory.CalledPack = false;
        }
        _lastDecisions[actorId] = decision;
        _gates?.Add(PerceptionGate(decision, pair));
        _lastSources[actorId] = source;
        foreach (DaggerfallSkillUse use in decision.SkillUses)
            _recordSkillUse(use);

        if (pair is null || decision.PursuitVisible == (pair.Value.Kind == PerceptionPairKind.Visible))
            return receipt;

        PerceptionPair[] projected = receipt.Pairs.ToArray();
        for (int index = 0; index < projected.Length; index++)
        {
            PerceptionPair value = projected[index];
            if (value.Observer != checked((ulong)actorId) || value.Target != checked((ulong)targetId)) continue;
            projected[index] = decision.PursuitVisible
                ? value with { Kind = PerceptionPairKind.Visible, FacingCosine = 1d }
                : value with { Kind = PerceptionPairKind.Occluded, Evidence = 0d };
        }
        return receipt with { Pairs = projected };
    }

    private static DaggerfallDecisionGate PerceptionGate(DaggerfallEnemyPerceptionDecision decision, PerceptionPair? pair)
    {
        List<DaggerfallGateValue> values = [new("inSight", decision.InSight ? 1 : 0), new("inEarshot", decision.InEarshot ? 1 : 0),
            new("stealthCheck", decision.StealthCheckAttempted ? 1 : 0)];
        if (pair is { } seen) values.Insert(0, new("distance", seen.Distance));
        if (decision.Pacification is { } attempt)
        {
            values.Add(new("pacifyChance", attempt.Chance));
            values.Add(new("pacifyRoll", attempt.Roll));
        }
        string reason = pair is null ? "no-pair" : decision.BlockedByIllusion ? "illusion" : decision.Pacified ? "pacified"
            : decision.Detected ? decision.InSight ? "seen" : decision.InEarshot ? "heard" : "stealth-roll" : "unnoticed";
        return new("perception", "senses", decision.PursuitVisible ? DaggerfallGateOutcome.Passed : DaggerfallGateOutcome.Refused, reason, [.. values]);
    }

    private static EnemyBehaviorState ToDaggerState(PursuitState value) => value switch
    {
        PursuitState.Idle => EnemyBehaviorState.Idle,
        PursuitState.Chase => EnemyBehaviorState.Chase,
        PursuitState.Retreat => EnemyBehaviorState.Retreat,
        PursuitState.Strafe => EnemyBehaviorState.Strafe,
        PursuitState.Attack => EnemyBehaviorState.Attack,
        PursuitState.Blocked => EnemyBehaviorState.Blocked,
        PursuitState.Search => EnemyBehaviorState.Search,
        PursuitState.TargetLost => EnemyBehaviorState.TargetLost,
        PursuitState.Unloaded => EnemyBehaviorState.Unloaded,
        PursuitState.Dead => EnemyBehaviorState.Dead,
        PursuitState.Flee => EnemyBehaviorState.Flee,
        PursuitState.Wait => EnemyBehaviorState.Wait,
        _ => throw new InvalidOperationException($"Unknown Daggerfall enemy behavior state '{value}'."),
    };
}

/// <summary>Copied Engine receipts used to explain one enemy's most recent ruleset decision.</summary>
internal sealed record EnemyBehaviorEvidence(long ActorId, EnemyBehaviorState State, PerceptionReadoutResult? Visibility, ActorStep? Navigation)
{
    /// <summary>Who the creature pursued in this decision: the player, an ally's foe, or none.</summary>
    internal PursuitTarget? Target { get; init; }

    /// <summary>What <see cref="Route"/> says of one that goes by no grid.</summary>
    internal const string StraightLine = "straight-line";

    /// <summary>How its step went: <c>grid:N</c> by navigation grid N, <c>straight-line</c> by none, or null with no step or one that
    /// needs no way: it stands, or goes the last bit to its place.</summary>
    internal string? Route => Navigation is not { } step ? null : step.Grid is ulong grid ? $"grid:{grid}" : step.Straight ? StraightLine : null;
}
