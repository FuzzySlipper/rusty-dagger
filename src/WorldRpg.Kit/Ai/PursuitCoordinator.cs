using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;

namespace WorldRpg.Kit.Ai;

public enum PursuitState
{
    Idle,
    Chase,
    Retreat,
    Strafe,
    Attack,
    Blocked,
    Search,
    TargetLost,
    Unloaded,
    Dead,
    /// <summary>Running to a ruleset-chosen destination away from the target, whether or not it is in sight.</summary>
    Flee,
    /// <summary>Standing on its target's waiting ring, facing the fight, until the melee circle gives it a slot (#11470).</summary>
    Wait,
}

/// <summary>Ruleset policy for an actor's movement medium and close-range maneuvers.</summary>
public readonly record struct PursuitPolicy(
    ActorNavigationMode NavigationMode = ActorNavigationMode.Ground,
    bool CanRetreat = false,
    bool CanStrafe = false,
    float RetreatDistance = 0f,
    float StrafeDistance = 0f,
    bool EmitTargetLost = false)
{
    /// <summary>The owning ruleset's current maneuver decision; capability alone never requests retreat.</summary>
    public PursuitState Maneuver { get; init; } = PursuitState.Chase;
    public bool AllowAttack { get; init; } = true;
    /// <summary>An observation-specific attack reach, for weapons selected by distance or available ammunition.</summary>
    public double? AttackReach { get; init; }
    public float SpeedMultiplier { get; init; } = 1f;
    public int StrafeDirection { get; init; } = 1;
    /// <summary>Whether this observation updates the remembered position; null uses visibility.</summary>
    public bool? TargetObserved { get; init; }
    public bool SearchLastKnownPosition { get; init; }
    public float SearchDistance { get; init; }
    public float SearchStep { get; init; }

    /// <summary>Consecutive failed navigation probes that make pursuit explicitly blocked; the first is a transient observation.</summary>
    public uint BlockedFailures { get; init; } = 2;
    /// <summary>Where a <see cref="PursuitState.Flee"/> maneuver runs to, by Engine navigation; required by it and read by nothing else.</summary>
    public WorldPoint? Destination { get; init; }
    /// <summary>
    /// How far above the floor a <see cref="ActorNavigationMode.Flying"/> actor's pose holds while it has a target: it flies
    /// at that height over the floor under where it heads, keeps it as it backs off or circles, and climbs or sinks to it
    /// over its own floor while it waits or strikes. Zero flies at its target's own height.
    /// </summary>
    public float HoverHeight { get; init; }
    /// <summary>Whether a hovering flyer has landed: while it waits it holds its own floor instead of its hover height.</summary>
    public bool Perched { get; init; }
    /// <summary>
    /// Whether this is a melee attacker that takes a slot in its target's <see cref="MeleeCircle"/> to close in and
    /// strike (#11470); ranged attackers and casters don't.
    /// </summary>
    public bool MeleeSlot { get; init; }

    public PursuitPolicy Validate()
    {
        if (AttackReach is double reach && (!double.IsFinite(reach) || reach <= 0)) throw new ArgumentOutOfRangeException(nameof(AttackReach));
        if (Maneuver is not (PursuitState.Chase or PursuitState.Idle or PursuitState.Retreat or PursuitState.Strafe or PursuitState.Flee)) throw new ArgumentOutOfRangeException(nameof(Maneuver));
        if (Maneuver == PursuitState.Flee && Destination is null) throw new ArgumentOutOfRangeException(nameof(Destination), "A flee needs a destination.");
        Destination?.Validate();
        if (!float.IsFinite(SpeedMultiplier) || SpeedMultiplier <= 0) throw new ArgumentOutOfRangeException(nameof(SpeedMultiplier));
        if (StrafeDirection is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(StrafeDirection));
        if (SearchLastKnownPosition && (!float.IsFinite(SearchDistance) || SearchDistance <= 0 || !float.IsFinite(SearchStep) || SearchStep <= 0))
            throw new ArgumentOutOfRangeException(nameof(SearchDistance));
        if (!Enum.IsDefined(NavigationMode)) throw new ArgumentOutOfRangeException(nameof(NavigationMode));
        if (CanRetreat && (!float.IsFinite(RetreatDistance) || RetreatDistance <= 0f)) throw new ArgumentOutOfRangeException(nameof(RetreatDistance));
        if (CanStrafe && (!float.IsFinite(StrafeDistance) || StrafeDistance <= 0f)) throw new ArgumentOutOfRangeException(nameof(StrafeDistance));
        if (BlockedFailures == 0) throw new ArgumentOutOfRangeException(nameof(BlockedFailures));
        if (!float.IsFinite(HoverHeight) || HoverHeight < 0f) throw new ArgumentOutOfRangeException(nameof(HoverHeight));
        return this;
    }
}


/// <summary>
/// Where a <see cref="PursuitState.Flee"/> runs: a point at a distance from the actor, directly away from the threat
/// on the ground plane, turned further aside on each later attempt (45 degrees either way, then 90, then 135) for a
/// ruleset whose earlier destination the Engine's navigation could not walk.
/// </summary>
public static class PursuitFlee
{
    private static readonly float[] TurnDegrees = [0f, 45f, -45f, 90f, -90f, 135f, -135f];

    /// <summary>How many distinct directions there are to try before none is left.</summary>
    public static int Directions => TurnDegrees.Length;

    public static WorldPoint Destination(WorldPoint from, WorldPoint threat, float distance, int attempt)
    {
        from.Validate();
        threat.Validate();
        if (!float.IsFinite(distance) || distance <= 0f) throw new ArgumentOutOfRangeException(nameof(distance));
        if (attempt < 0 || attempt >= TurnDegrees.Length) throw new ArgumentOutOfRangeException(nameof(attempt));
        Vector3 away = from.ToVector() - threat.ToVector();
        away.Y = 0f;
        // Standing on the threat gives no away; any direction serves, so take the same one every time.
        away = away.LengthSquared() > .0001f ? Vector3.Normalize(away) : Vector3.UnitZ;
        float turn = TurnDegrees[attempt] * MathF.PI / 180f;
        (float sin, float cos) = MathF.SinCos(turn);
        Vector3 turned = new(away.X * cos - away.Z * sin, 0f, away.X * sin + away.Z * cos);
        return WorldPoint.From(from.ToVector() + turned * distance);
    }
}

/// <summary>Entity-local memory for one actor's current pursuit decision.</summary>
public sealed class PursuitMemoryComponent
{
    public PursuitState State { get; private set; } = PursuitState.Idle;
    /// <summary>Consecutive Engine navigation failures for the current target.</summary>
    public uint NavigationFailures { get; private set; }

    public PursuitState TransitionTo(PursuitState next)
    {
        PursuitState previous = State;
        State = next;
        if (next is PursuitState.Idle or PursuitState.Attack or PursuitState.TargetLost or PursuitState.Unloaded or PursuitState.Dead)
            NavigationFailures = 0;
        return previous;
    }

    public WorldPoint? LastKnownPosition { get; private set; }
    private Vector3 _lastDirection;
    private long? _target;
    private float _searchDistance;

    internal void Observe(long target, WorldPoint position)
    {
        if (_target != target) ForgetTarget();
        if (LastKnownPosition is { } prior)
        {
            Vector3 difference = position.ToVector() - prior.ToVector();
            _lastDirection = difference.LengthSquared() > .0001f ? Vector3.Normalize(difference) : Vector3.Zero;
        }
        _target = target;
        LastKnownPosition = position;
        _searchDistance = 0;
    }

    internal WorldPoint? Search(long target, WorldPoint position, double reach, PursuitPolicy policy)
    {
        if (_target != target || LastKnownPosition is not { } known) return null;
        var destination = WorldPoint.From(known.ToVector() + _lastDirection * _searchDistance);
        Vector3 difference = position.ToVector() - destination.ToVector();
        if (policy.NavigationMode is ActorNavigationMode.Ground or ActorNavigationMode.WaterWalking) difference.Y = 0;
        if (difference.Length() <= reach)
        {
            if (_lastDirection == Vector3.Zero || _searchDistance >= policy.SearchDistance) { ForgetTarget(); return null; }
            _searchDistance = Math.Min(policy.SearchDistance, _searchDistance + policy.SearchStep);
            destination = WorldPoint.From(known.ToVector() + _lastDirection * _searchDistance);
        }
        return destination;
    }

    public void ForgetTarget() { _target = null; LastKnownPosition = null; _lastDirection = default; _searchDistance = 0; }

    internal uint RecordNavigationFailure() => ++NavigationFailures;
    internal void RecordNavigationSuccess() => NavigationFailures = 0;
}

/// <summary>One target supplied by a ruleset's target-selection policy.</summary>
public readonly record struct PursuitTarget(long DurableId, WorldPoint Position, bool IsLoaded = true)
{
    public PursuitTarget Validate()
    {
        if (DurableId <= 0) throw new ArgumentOutOfRangeException(nameof(DurableId));
        Position.Validate();
        return this;
    }
}

/// <summary>Ruleset-selected perception and navigation limits for one pursuit update.</summary>
public readonly record struct PursuitTuning(
    double DetectionDistance,
    double MinimumFacingCosine,
    float ChaseSpeedUnitsPerSecond,
    uint NavigationMaximumVisited)
{
    public PursuitTuning Validate()
    {
        if (!double.IsFinite(DetectionDistance) || DetectionDistance <= 0d) throw new ArgumentOutOfRangeException(nameof(DetectionDistance));
        if (!double.IsFinite(MinimumFacingCosine) || MinimumFacingCosine is < -1d or > 1d) throw new ArgumentOutOfRangeException(nameof(MinimumFacingCosine));
        if (!float.IsFinite(ChaseSpeedUnitsPerSecond) || ChaseSpeedUnitsPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(ChaseSpeedUnitsPerSecond));
        if (NavigationMaximumVisited == 0) throw new ArgumentOutOfRangeException(nameof(NavigationMaximumVisited));
        return this;
    }
}

/// <summary>Engine query handles selected by the owning product composition.</summary>
public readonly record struct PursuitPerceptionOptions(uint Cursor, uint PageSize)
{
    public PursuitPerceptionOptions Validate()
    {
        if (PageSize == 0) throw new ArgumentOutOfRangeException(nameof(PageSize));
        return this;
    }
}

/// <summary>Copied observations from one actor's pursuit update.</summary>
public sealed record PursuitEvidence(
    PursuitState Previous,
    PursuitState Current,
    PerceptionReadoutResult? Visibility,
    NavigationStepResult? Navigation)
{
    public bool AttackEligible { get; init; }
    /// <summary>Its turn in its target's melee circle, when it took part in one this update.</summary>
    public MeleeTurn? MeleeTurn { get; init; }
}

/// <summary>The current observation given to the explicitly composed maneuver policy.</summary>
public readonly record struct PursuitObservation(bool Visible, double Distance, double? Reach);

/// <summary>
/// Coordinates the reusable pursuit loop: Engine visibility, a state decision,
/// optional Engine navigation, and a named attack capability. Rulesets choose
/// targets, tuning, and the meaning they publish from a transition.
/// </summary>
public sealed class PursuitCoordinator<TFact> where TFact : IWorldRpgFact
{
    private readonly IPerceptionService _perception;
    private readonly SpatialMovementSystem _spatial;
    private readonly ActorNavigationCoordinator _navigation;
    private readonly IAttackCapabilities<TFact> _attacks;
    private readonly IActorSight _sight;
    private readonly Func<ReadOnlyMemory<SpatialEntityCollider>> _occluders;
    private readonly MeleeCircle? _circle;
    private readonly Func<long, float> _bodyRadius, _bodyCapsule;

    /// <param name="sight">Where the pursuer looks from and the target is looked at; the poses themselves by default.</param>
    /// <param name="occluders">
    /// What blocks sight beside the scene's own collision, such as a shut door the scene does not hold; nothing by default.
    /// </param>
    /// <param name="circle">The melee circle a <see cref="PursuitPolicy.MeleeSlot"/> attacker takes its turn in; none, no turns.</param>
    /// <param name="bodyRadius">How far a body reaches about its feet, by durable id, for the circle; none, the character capsule's.</param>
    /// <param name="bodyCapsule">
    /// The radius of the collision capsule a body strikes from and is struck in, by durable id, for the circle, where the
    /// sight measures reach between bodies; none, a point, as the poses' own sight measures it.
    /// </param>
    public PursuitCoordinator(
        IPerceptionService perception,
        SpatialMovementSystem spatial,
        ActorNavigationCoordinator navigation,
        IAttackCapabilities<TFact> attacks,
        IActorSight? sight = null,
        Func<ReadOnlyMemory<SpatialEntityCollider>>? occluders = null,
        MeleeCircle? circle = null,
        Func<long, float>? bodyRadius = null,
        Func<long, float>? bodyCapsule = null)
    {
        _circle = circle;
        _bodyRadius = bodyRadius ?? (_ => spatial.CurrentController.Shape.Radius);
        _bodyCapsule = bodyCapsule ?? (_ => 0f);
        _sight = sight ?? PoseSight.Instance;
        _occluders = occluders ?? (() => ReadOnlyMemory<SpatialEntityCollider>.Empty);
        _perception = perception ?? throw new ArgumentNullException(nameof(perception));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _attacks = attacks ?? throw new ArgumentNullException(nameof(attacks));
    }

    public PursuitEvidence Update(
        ActorState actor,
        PursuitMemoryComponent memory,
        PursuitTarget target,
        PursuitTuning tuning,
        PursuitPerceptionOptions perceptionOptions,
        ulong generation,
        ulong simulationStep,
        float deltaSeconds,
        FactBuffer<TFact> facts,
        bool admitAttack = true)
        => Update(actor, memory, target, tuning, perceptionOptions, generation, simulationStep, deltaSeconds, facts, new PursuitPolicy(), admitAttack);

    /// <summary>
    /// Runs one policy-selected pursuit update. Visibility, path admission, and pose movement remain
    /// Engine-backed; this method only chooses the ruleset's next intent from their receipts.
    /// </summary>
    public PursuitEvidence Update(
        ActorState actor,
        PursuitMemoryComponent memory,
        PursuitTarget target,
        PursuitTuning tuning,
        PursuitPerceptionOptions perceptionOptions,
        ulong generation,
        ulong simulationStep,
        float deltaSeconds,
        FactBuffer<TFact> facts,
        PursuitPolicy policy,
        bool admitAttack = true,
        Func<PursuitObservation, PursuitPolicy>? selectPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(facts);
        tuning.Validate();
        perceptionOptions.Validate();
        target.Validate();
        policy.Validate();
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0f) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));

        PerceptionReadoutResult? visibility = null;
        NavigationStepResult? navigation = null;
        PursuitState desired;
        bool attackEligible = false;
        MeleeTurn? turn = null;
        if (actor.IsDefeated)
        {
            desired = PursuitState.Dead;
        }
        else if (!target.IsLoaded)
        {
            // A target can leave the admitted site while its durable identity is still known.  Keep
            // that distinction visible to the owning policy instead of chasing a stale pose.
            desired = PursuitState.Unloaded;
        }
        else
        {
            visibility = QueryVisibility(actor, target, tuning, perceptionOptions);
            PerceptionPair[] pairs = visibility.Value.Pairs.ToArray()
                .Where(value => value.Observer == checked((ulong)actor.DurableId) && value.Target == checked((ulong)target.DurableId))
                .OrderBy(value => value.Distance)
                .ToArray();
            PerceptionPair pair = pairs.FirstOrDefault();
            bool visible = pairs.Length == 1 && pair.Kind == PerceptionPairKind.Visible;
            double? reach = _attacks.ReachOf(actor.DurableId);
            if (selectPolicy is not null) policy = selectPolicy(new(visible, pair.Distance, reach)).Validate();
            reach = policy.AttackReach ?? reach;
            bool observed = policy.TargetObserved ?? visible;
            if (observed) memory.Observe(target.DurableId, target.Position);
            WorldPoint? search = !observed && policy.SearchLastKnownPosition && reach is not null
                ? memory.Search(target.DurableId, actor.Position, reach.Value, policy) : null;
            if (!observed && !policy.SearchLastKnownPosition) memory.ForgetTarget();
            bool fleeing = policy.Maneuver == PursuitState.Flee;
            attackEligible = !fleeing && policy.AllowAttack && observed && visible && reach is not null && pair.Distance <= reach;
            // A flee runs to its destination whether or not the target is in sight or within any attack's reach.
            desired = fleeing ? PursuitState.Flee
                : reach is null ? PursuitState.Idle
                : !observed ? search is not null ? PursuitState.Search
                    : policy.EmitTargetLost && memory.State is not PursuitState.Idle and not PursuitState.TargetLost ? PursuitState.TargetLost : PursuitState.Idle
                : policy.Maneuver == PursuitState.Retreat && policy.CanRetreat ? PursuitState.Retreat
                : policy.Maneuver == PursuitState.Strafe && policy.CanStrafe ? PursuitState.Strafe
                : attackEligible ? PursuitState.Attack : policy.Maneuver == PursuitState.Idle ? PursuitState.Idle : PursuitState.Chase;
            // A melee attacker near its target takes its turn in the target's circle: without a slot it neither closes in
            // nor strikes, but keeps to its place on the waiting ring, standing there facing the fight once it arrives.
            WorldPoint? waitPlace = null, slotPlace = null;
            if (_circle is not null && policy.MeleeSlot && observed && reach is double meleeReach
                && desired is PursuitState.Chase or PursuitState.Attack or PursuitState.Strafe or PursuitState.Retreat)
            {
                turn = _circle.Claim(new(actor.DurableId, actor.Position.ToVector(), _bodyRadius(actor.DurableId), _bodyCapsule(actor.DurableId)),
                    new(target.DurableId, target.Position.ToVector(), _bodyRadius(target.DurableId), _bodyCapsule(target.DurableId)), meleeReach,
                    visible && pair.Distance <= meleeReach, simulationStep, deltaSeconds);
                // A holder closes in on its own slot, around the others, rather than straight for the target behind them.
                if (turn is { Kind: MeleeTurnKind.Slot } slot) slotPlace = WorldPoint.From(slot.Point);
                else if (turn is { Kind: MeleeTurnKind.Wait } wait)
                {
                    attackEligible = false;
                    if (wait.Standing) desired = PursuitState.Wait;
                    else
                    {
                        desired = PursuitState.Chase;
                        waitPlace = WorldPoint.From(wait.Point);
                    }
                }
            }
            // A hovering flyer's goal rides its hover height above the floor under where it heads.
            bool hovers = policy.NavigationMode == ActorNavigationMode.Flying && policy.HoverHeight > 0f;
            if (desired is PursuitState.Chase or PursuitState.Search or PursuitState.Retreat or PursuitState.Strafe or PursuitState.Flee)
            {
                WorldPoint destination = fleeing ? policy.Destination!.Value : waitPlace ?? slotPlace ?? search ?? target.Position;
                if (hovers && FloorUnder(destination) is float floor) destination = destination with { Y = floor + policy.HoverHeight };
                // Backing off or circling keeps the actor's own height, a hovering flyer's the height it holds.
                float keptHeight = hovers ? destination.Y : actor.Position.Y;
                WorldPoint navigationTarget = policy.NavigationMode is ActorNavigationMode.Ground or ActorNavigationMode.WaterWalking
                    ? new WorldPoint(destination.X, fleeing ? actor.Position.Y : GoalHeight(actor.Position, destination), destination.Z) : destination;
                if (desired == PursuitState.Retreat)
                {
                    Vector3 away = actor.Position.ToVector() - target.Position.ToVector();
                    away.Y = 0f;
                    if (away.LengthSquared() > .0001f)
                    {
                        away = Vector3.Normalize(away) * policy.RetreatDistance;
                        navigationTarget = WorldPoint.From(actor.Position.ToVector() + away) with { Y = keptHeight };
                    }
                }
                else if (desired == PursuitState.Strafe)
                {
                    Vector3 toward = target.Position.ToVector() - actor.Position.ToVector();
                    toward.Y = 0f;
                    if (toward.LengthSquared() > .0001f)
                    {
                        toward = Vector3.Normalize(toward);
                        Vector3 side = new Vector3(-toward.Z, 0f, toward.X) * policy.StrafeDistance * policy.StrafeDirection;
                        Vector3 radius = actor.Position.ToVector() - target.Position.ToVector();
                        radius.Y = 0;
                        Vector3 next = target.Position.ToVector() + Vector3.Normalize(radius + side) * radius.Length();
                        navigationTarget = new(next.X, keptHeight, next.Z);
                    }
                }
                Vector3 before = actor.Position.ToVector();
                float stride = checked(tuning.ChaseSpeedUnitsPerSecond * deltaSeconds * policy.SpeedMultiplier);
                navigation = _navigation.Evaluate(actor, new ActorNavigationRequest(
                    navigationTarget,
                    stride,
                    tuning.NavigationMaximumVisited,
                    policy.NavigationMode,
                    deltaSeconds));
                // A waiter that comes no nearer its place, queued behind others, waits where it stood, facing the fight,
                // rather than be slid about by the bodies in its way.
                if (waitPlace is { } place && Planar(before - place.ToVector()) - Planar(actor.Position.ToVector() - place.ToVector()) < stride * QueuedShare)
                {
                    desired = PursuitState.Wait;
                    actor.ApplyPose(new(WorldPoint.From(before), ActorHeading.Yaw(target.Position.ToVector() - before)));
                }
                if (navigation.Value.Outcome == NavigationPathOutcome.Reached)
                {
                    memory.RecordNavigationSuccess();
                    if (desired is PursuitState.Retreat or PursuitState.Strafe)
                        actor.ApplyPose(new(actor.Position, ActorHeading.Yaw(target.Position.ToVector() - actor.Position.ToVector())));
                }
                else if (memory.RecordNavigationFailure() >= policy.BlockedFailures)
                {
                    // The first failed probe is a normal transient collision/door observation.  A
                    // repeated failure becomes an explicit blocked state while retaining Engine's
                    // receipt for diagnostics and leaving the actor pose untouched.
                    desired = PursuitState.Blocked;
                }
            }
            else if (desired is PursuitState.Attack or PursuitState.Idle)
            {
                navigation = HoldHeight(actor, tuning, policy, desired, deltaSeconds);
            }
            else if (desired == PursuitState.Wait)
            {
                actor.ApplyPose(new(actor.Position, ActorHeading.Yaw(target.Position.ToVector() - actor.Position.ToVector())));
            }
        }
        if (turn is null) _circle?.Release(actor.DurableId);

        PursuitState previous = memory.TransitionTo(desired);
        if (desired is PursuitState.Dead or PursuitState.Unloaded) memory.ForgetTarget();
        if (attackEligible)
        {
            if (admitAttack)
                _attacks.TryBeginEnemyAttack(actor.DurableId, target.DurableId, generation, simulationStep, deltaSeconds, facts);
        }
        else
            _attacks.InterruptPendingAttack(actor.DurableId, generation);
        return new PursuitEvidence(previous, desired, visibility, navigation) { AttackEligible = attackEligible, MeleeTurn = turn };
    }

    /// <summary>
    /// Holds a hovering flyer that pursues no one (its ruleset gave it no target) at its height over its own floor, or on
    /// the floor perched, as it would hold while it waits with one; nothing for any other actor.
    /// </summary>
    public NavigationStepResult? Hold(ActorState actor, PursuitTuning tuning, PursuitPolicy policy, float deltaSeconds)
    {
        ArgumentNullException.ThrowIfNull(actor);
        tuning.Validate();
        policy.Validate();
        return actor.IsDefeated ? null : HoldHeight(actor, tuning, policy, PursuitState.Idle, deltaSeconds);
    }

    /// <summary>
    /// A hovering flyer waits and strikes at its height over its own floor: one placed on the floor, or that came within
    /// reach low, climbs or sinks to it in place; a perched one waiting sinks to the floor itself. Null when it is there.
    /// </summary>
    private NavigationStepResult? HoldHeight(ActorState actor, PursuitTuning tuning, PursuitPolicy policy, PursuitState desired, float deltaSeconds)
    {
        if (policy.NavigationMode != ActorNavigationMode.Flying || policy.HoverHeight <= 0f || FloorUnder(actor.Position) is not float floor)
            return null;
        float held = Held(policy, desired);
        // Landed, it stands on its floor as a walker does: flight stops short of the floor by the controller's clearance.
        if (held == 0f && actor.Position.Y - floor is >= 0f and <= PerchSettle)
        {
            if (actor.Position.Y != floor) actor.ApplyPose(new(actor.Position with { Y = floor }, actor.HeadingYawRadians));
            return null;
        }
        if (MathF.Abs(floor + held - actor.Position.Y) <= HoverSlack)
            return null;
        return _navigation.Evaluate(actor, new ActorNavigationRequest(
            actor.Position with { Y = floor + held },
            checked(tuning.ChaseSpeedUnitsPerSecond * deltaSeconds * policy.SpeedMultiplier),
            tuning.NavigationMaximumVisited,
            policy.NavigationMode,
            deltaSeconds));
    }

    /// <summary>The height over its own floor a hovering flyer holds while it waits or strikes: none while it waits perched.</summary>
    private static float Held(PursuitPolicy policy, PursuitState desired) =>
        policy.Perched && desired == PursuitState.Idle ? 0f : policy.HoverHeight;

    private static float Planar(Vector3 way) => new Vector2(way.X, way.Z).Length();

    /// <summary>The least share of its step a waiter must come nearer its place to count as on its way rather than queued.</summary>
    private const float QueuedShare = .25f;

    /// <summary>How far above its floor a perched flyer settles onto it rather than flying down.</summary>
    private const float PerchSettle = .25f;

    /// <summary>How far a waiting or striking flyer may sit off its hover height before it climbs or sinks back to it.</summary>
    private const float HoverSlack = .1f;

    /// <summary>How far above a ground goal its floor is looked for, and how far below.</summary>
    private const float GoalFloorLift = .25f, GoalFloorSearch = 16f;

    /// <summary>
    /// The height a ground walker's goal is asked at: the floor a short ray finds under the destination. A goal at the
    /// walker's own height lies under that floor when the target stands even a little uphill, or far above it downhill,
    /// and stands on no walkable cell either way, so the walker would be blocked. With no floor within reach below the
    /// destination, the walker's own height.
    /// </summary>
    private float GoalHeight(WorldPoint actor, WorldPoint destination) => FloorUnder(destination) ?? actor.Y;

    /// <summary>The floor a short ray finds under a point, or null with none within reach below it.</summary>
    private float? FloorUnder(WorldPoint point)
    {
        SpatialHit floor = _spatial.CastRay(point.ToVector() + (Vector3.UnitY * GoalFloorLift), -Vector3.UnitY, GoalFloorLift + GoalFloorSearch);
        return floor.Present ? floor.Point.Y : null;
    }

    private PerceptionReadoutResult QueryVisibility(
        ActorState actor,
        PursuitTarget target,
        PursuitTuning tuning,
        PursuitPerceptionOptions options)
    {
        Vector3 forward = ActorHeading.Forward(actor.HeadingYawRadians);
        (Vector3 eye, Vector3 seen) = _sight.Line(actor.DurableId, actor.Position, target.DurableId, target.Position);
        return _perception.QueryVisibility(new PerceptionQueryRequest(
            _spatial.Session,
            new PerceptionObserver[] { new(checked((ulong)actor.DurableId), eye, forward, tuning.DetectionDistance, tuning.MinimumFacingCosine, 1d) },
            new PerceptionTarget[] { new(checked((ulong)target.DurableId), seen) },
            _occluders(),
            options.Cursor,
            options.PageSize));
    }
}
