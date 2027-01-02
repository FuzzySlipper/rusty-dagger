using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using Worlds = RustyWorlds.Walking;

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
    /// Whether this is a melee attacker that takes its turn among those striking its target up close (#11470); ranged
    /// attackers and casters don't.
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
/// Entity-local memory for one actor's current pursuit decision: what it does, in Dagger's own words, over what Rusty Worlds'
/// pursuit remembers of its target.
/// </summary>
public sealed class PursuitMemoryComponent
{
    private Worlds.PursuitMemory _walked;

    public PursuitState State { get; private set; } = PursuitState.Idle;

    /// <summary>How many steps running nothing has joined it to where it is going, or its body hasn't got on.</summary>
    public uint NavigationFailures => _walked.Failures;

    /// <summary>Where it last noticed its target; null while it remembers none.</summary>
    public WorldPoint? LastKnownPosition => _walked.Target is null ? null : WorldPoint.From(_walked.LastSeen);

    /// <summary>Where it looks for a target it no longer notices.</summary>
    internal WorldPoint Looking => WorldPoint.From(_walked.LastSeen + _walked.Heading * _walked.Searched);

    /// <summary>What Rusty Worlds' pursuit keeps up to date in its step.</summary>
    internal ref Worlds.PursuitMemory Walked => ref _walked;

    /// <summary>How fast it turns, to the target it strikes or the way it walks, in radians a second; it stands still at 0.</summary>
    internal float TurnRate;

    /// <summary>How far aside of where it faced its target stood in its last step, in radians.</summary>
    internal float Off;

    /// <summary>Has the actor do something its pursuit didn't come to, or records what it came to.</summary>
    public PursuitState TransitionTo(PursuitState next)
    {
        PursuitState previous = State;
        State = next;
        // Going idle by itself, it has not lost anyone.
        _walked = _walked with
        {
            State = next == PursuitState.Idle ? Worlds.PursuitState.Idle : next == PursuitState.Chase ? Worlds.PursuitState.Chase : _walked.State,
            Failures = next is PursuitState.Idle or PursuitState.Attack or PursuitState.TargetLost or PursuitState.Unloaded or PursuitState.Dead ? 0 : _walked.Failures,
        };
        return previous;
    }

    public void ForgetTarget() => _walked = _walked with { Target = null, LastSeen = default, Heading = default, Searched = 0f };

    /// <summary>The world's origin has moved, and what the actor remembers of places with it.</summary>
    public void MoveOrigin(Vector3 by) => _walked = _walked.MoveOrigin(by);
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

/// <summary>
/// How one that stands to strike keeps its target before it: between two blows it turns there, and it begins none while its
/// target stands further aside than it aims.
/// </summary>
/// <param name="RadiansPerSecond">How fast it turns.</param>
/// <param name="EaseSeconds">How long it takes to turn that fast, and to stop again.</param>
/// <param name="MostOffRadians">How far aside its target may stand for it to begin a blow.</param>
public readonly record struct StrikeTurning(float RadiansPerSecond, float EaseSeconds, float MostOffRadians)
{
    public StrikeTurning Validate()
    {
        if (!float.IsFinite(RadiansPerSecond) || RadiansPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(RadiansPerSecond));
        if (!float.IsFinite(EaseSeconds) || EaseSeconds <= 0f) throw new ArgumentOutOfRangeException(nameof(EaseSeconds));
        if (!(MostOffRadians is > 0f and <= MathF.PI)) throw new ArgumentOutOfRangeException(nameof(MostOffRadians));
        return this;
    }
}

/// <summary>How one that walks turns to the way it goes. Its steps go where they go; only its heading takes its time.</summary>
/// <param name="RadiansPerSecond">How fast it turns.</param>
/// <param name="EaseSeconds">How long it takes to turn that fast, and to stop again.</param>
public readonly record struct WalkTurning(float RadiansPerSecond, float EaseSeconds)
{
    public WalkTurning Validate()
    {
        if (!float.IsFinite(RadiansPerSecond) || RadiansPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(RadiansPerSecond));
        if (!float.IsFinite(EaseSeconds) || EaseSeconds <= 0f) throw new ArgumentOutOfRangeException(nameof(EaseSeconds));
        return this;
    }
}

/// <summary>Ruleset-selected perception and navigation limits for one pursuit update, and how a striker and a walker turn.</summary>
public readonly record struct PursuitTuning(
    double DetectionDistance,
    double MinimumFacingCosine,
    float ChaseSpeedUnitsPerSecond,
    uint NavigationMaximumVisited,
    StrikeTurning StrikeTurning,
    WalkTurning WalkTurning)
{
    public PursuitTuning Validate()
    {
        if (!double.IsFinite(DetectionDistance) || DetectionDistance <= 0d) throw new ArgumentOutOfRangeException(nameof(DetectionDistance));
        if (!double.IsFinite(MinimumFacingCosine) || MinimumFacingCosine is < -1d or > 1d) throw new ArgumentOutOfRangeException(nameof(MinimumFacingCosine));
        if (!float.IsFinite(ChaseSpeedUnitsPerSecond) || ChaseSpeedUnitsPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(ChaseSpeedUnitsPerSecond));
        if (NavigationMaximumVisited == 0) throw new ArgumentOutOfRangeException(nameof(NavigationMaximumVisited));
        StrikeTurning.Validate();
        WalkTurning.Validate();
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
    ActorStep? Navigation)
{
    public bool AttackEligible { get; init; }
    /// <summary>Whether it faces its target closely enough to begin a blow.</summary>
    public bool Aimed { get; init; }
    /// <summary>Its turn among those striking its target up close, when it took part in that this update.</summary>
    public Worlds.MeleeTurn? MeleeTurn { get; init; }
}

/// <summary>The current observation given to the explicitly composed maneuver policy.</summary>
public readonly record struct PursuitObservation(bool Visible, double Distance, double? Reach)
{
    /// <summary>
    /// Whether a wall or a shut door stands before the actor's middle, short of the front of its body it sees from: it knows
    /// of its target, and can't strike them from here.
    /// </summary>
    public bool Walled { get; init; }
}

/// <summary>
/// One actor's pursuit, in the order it goes: Engine visibility, the ruleset's decision over what was seen, then Rusty Worlds'
/// <see cref="Worlds.Pursuit"/>, which says what that comes to and where the actor steps, and a named attack capability.
/// Rulesets choose targets, tuning, and the meaning they publish from a transition. One that flies or swims goes straight,
/// at its hover or at its target's own height.
/// </summary>
public sealed class PursuitCoordinator<TFact> where TFact : IWorldRpgFact
{
    private readonly IPerceptionService _perception;
    private readonly SpatialMovementSystem _spatial;
    private readonly ActorSteps _steps;
    private readonly IAttackCapabilities<TFact> _attacks;
    private readonly IActorSight _sight;
    private readonly Func<ReadOnlyMemory<SpatialEntityCollider>> _occluders;
    private readonly Worlds.IMeleeTurns? _turns;
    private readonly Worlds.Pursuit _pursuit;
    private readonly Func<long, float> _bodyRadius;

    /// <param name="sight">Where the pursuer looks from and the target is looked at; the poses themselves by default.</param>
    /// <param name="occluders">
    /// What blocks sight beside the scene's own collision, such as a shut door the scene does not hold; nothing by default.
    /// </param>
    /// <param name="turns">Who of the <see cref="PursuitPolicy.MeleeSlot"/> attackers closes in and strikes, and where the rest wait; none, no turns.</param>
    /// <param name="bodyRadius">How far a target's body reaches about its feet, by durable id; none, the character capsule's.</param>
    public PursuitCoordinator(
        IPerceptionService perception,
        SpatialMovementSystem spatial,
        ActorSteps steps,
        IAttackCapabilities<TFact> attacks,
        IActorSight? sight = null,
        Func<ReadOnlyMemory<SpatialEntityCollider>>? occluders = null,
        Worlds.IMeleeTurns? turns = null,
        Func<long, float>? bodyRadius = null)
    {
        _turns = turns;
        _bodyRadius = bodyRadius ?? (_ => spatial.CurrentController.Shape.Radius);
        _sight = sight ?? PoseSight.Instance;
        _occluders = occluders ?? (() => ReadOnlyMemory<SpatialEntityCollider>.Empty);
        _perception = perception ?? throw new ArgumentNullException(nameof(perception));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _steps = steps ?? throw new ArgumentNullException(nameof(steps));
        _attacks = attacks ?? throw new ArgumentNullException(nameof(attacks));
        _pursuit = new Worlds.Pursuit(steps.Ways, turns);
        steps.Gone += _pursuit.Forget;
    }

    /// <summary>The world's origin has moved, and everyone with it. What each pursuer remembers is moved with its <see cref="PursuitMemoryComponent"/>.</summary>
    public void MoveOrigin(Vector3 by) => _pursuit.MoveOrigin(by);

    /// <summary>
    /// Runs one policy-selected pursuit update. Visibility, path admission, and pose movement remain
    /// Engine-backed; the ruleset's policy only chooses the intent.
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

        // A target can leave the admitted site while its durable identity is still known.  Keep that distinction visible to
        // the owning policy instead of chasing a stale pose.
        if (actor.IsDefeated || !target.IsLoaded)
        {
            PursuitState gone = actor.IsDefeated ? PursuitState.Dead : PursuitState.Unloaded;
            _turns?.Release(checked((ulong)actor.DurableId));
            PursuitState before = memory.TransitionTo(gone);
            memory.ForgetTarget();
            _attacks.InterruptPendingAttack(actor.DurableId, generation);
            return new(before, gone, null, null);
        }

        (Vector3 eye, Vector3 seen) = _sight.Line(actor.DurableId, actor.Position, target.DurableId, target.Position);
        PerceptionReadoutResult visibility = QueryVisibility(actor, target, eye, seen, tuning, perceptionOptions);
        PerceptionPair[] pairs = [.. visibility.Pairs.ToArray()
            .Where(value => value.Observer == checked((ulong)actor.DurableId) && value.Target == checked((ulong)target.DurableId))
            .OrderBy(value => value.Distance)];
        PerceptionPair pair = pairs.FirstOrDefault();
        bool visible = pairs.Length == 1 && pair.Kind == PerceptionPairKind.Visible;
        double? reach = _attacks.ReachOf(actor.DurableId);
        bool walled = visible && Walled(actor.Position.ToVector() with { Y = eye.Y }, eye, seen, _bodyRadius(target.DurableId));
        if (selectPolicy is not null) policy = selectPolicy(new(visible, pair.Distance, reach) { Walled = walled }).Validate();
        reach = policy.AttackReach ?? reach;
        bool observed = policy.TargetObserved ?? visible;

        // A blow once begun is carried through on the spot, wherever its target goes. The pursuit is still asked, or the
        // striker would lose its turn, but it goes nowhere, and what it finds in the blow counts neither as lost nor blocked.
        bool blow = InBlow(actor, generation, simulationStep);
        (Worlds.PursuitState stateBefore, uint failuresBefore) = (memory.Walked.State, memory.Walked.Failures);
        Worlds.PursuitOrder order = Order(policy, reach);
        Worlds.Walker walker = _steps.About(actor, simulationStep);
        Worlds.PursuitStep came = _pursuit.Step(
            walker,
            ref memory.Walked,
            // How far its strike has to go, measured along the sight line as an attack's reach is.
            new Worlds.Quarry(checked((ulong)target.DurableId), target.Position.ToVector(), _bodyRadius(target.DurableId), observed, visible && !walled,
                visible ? (float)pair.Distance : Vector3.Distance(eye, seen)),
            order,
            new Worlds.Gait(checked(tuning.ChaseSpeedUnitsPerSecond * deltaSeconds * policy.SpeedMultiplier), deltaSeconds,
                _steps.Grids(policy.NavigationMode, walker, target.Position.ToVector()), tuning.NavigationMaximumVisited, simulationStep)
            {
                Height = Height(actor, memory, target, policy, observed),
            });
        if (blow) memory.Walked = memory.Walked with { State = stateBefore, Failures = failuresBefore, Stood = null };
        PursuitState desired = blow ? PursuitState.Attack : came.State switch
        {
            Worlds.PursuitState.Chase => PursuitState.Chase,
            Worlds.PursuitState.Retreat => PursuitState.Retreat,
            Worlds.PursuitState.Strafe => PursuitState.Strafe,
            Worlds.PursuitState.Flee => PursuitState.Flee,
            Worlds.PursuitState.Strike => PursuitState.Attack,
            Worlds.PursuitState.Wait => PursuitState.Wait,
            Worlds.PursuitState.Search => PursuitState.Search,
            Worlds.PursuitState.Lost => policy.EmitTargetLost ? PursuitState.TargetLost : PursuitState.Idle,
            Worlds.PursuitState.Blocked => PursuitState.Blocked,
            _ => PursuitState.Idle,
        };
        (float facing, float turning, float wasOff) = (actor.HeadingYawRadians, MathF.Abs(memory.TurnRate), memory.Off);
        ActorStep? navigation = !blow ? Walk(actor, memory, target, tuning, policy, observed, desired, came.Walk, deltaSeconds)
            : Flies(policy) ? HoldHeight(actor, tuning, policy, desired, deltaSeconds) : null;
        // A blow, shot or cast goes the way it began, however either of the two moves, so one who steps aside in it is missed.
        // Before and after it whoever strikes, circles, backs off or waits turns to its target, and everyone else to the way
        // their step went.
        float turned = InMotion(actor, generation, simulationStep) ? Held(facing)
            : came.StrikeDue || desired is PursuitState.Strafe or PursuitState.Retreat or PursuitState.Wait ? Turned(facing)
            : ActorHeading.Ease(facing, actor.HeadingYawRadians, ref memory.TurnRate, tuning.WalkTurning.RadiansPerSecond, tuning.WalkTurning.EaseSeconds, deltaSeconds);
        if (actor.HeadingYawRadians != turned) actor.ApplyPose(new(actor.Position, turned));
        // One still turning to its target finishes that first, or a creature that strikes without a pause would never get round
        // to it; one that was turning the other way as it walked has that to stop first. One whose target runs round it, so
        // that it turns no faster and gains nothing, strikes as it stands.
        float aside = Aside(actor.HeadingYawRadians), off = memory.Off = MathF.Abs(aside);
        bool turns = off > Faced && (memory.TurnRate * aside < 0f || MathF.Abs(memory.TurnRate) > turning + Steady || off < wasOff - Steady);
        bool aimed = off <= tuning.StrikeTurning.MostOffRadians && !turns;

        PursuitState previous = memory.TransitionTo(desired);
        // Spending the last arrow switches the next decision to melee chase while the already-accepted
        // bow draw is still releasing; do not interrupt that pending shot mid-release.
        bool finishingShot = actor.Attack.Pending is { } pendingShot
            && pendingShot.Request.Generation == generation
            && actor.Activity.At(generation, simulationStep).Kind == ActorActivityKind.Shoot;
        if (!came.StrikeDue && !blow && !finishingShot)
            _attacks.InterruptPendingAttack(actor.DurableId, generation);
        else if (admitAttack && aimed)
            _attacks.TryBeginEnemyAttack(actor.DurableId, target.DurableId, generation, simulationStep, deltaSeconds, facts);
        return new PursuitEvidence(previous, desired, visibility, navigation) { AttackEligible = came.StrikeDue, Aimed = aimed, MeleeTurn = came.Turn };

        float Turned(float from) => Way(actor.Position.ToVector(), target.Position) is float to
            ? ActorHeading.Ease(from, to, ref memory.TurnRate, tuning.StrikeTurning.RadiansPerSecond, tuning.StrikeTurning.EaseSeconds, deltaSeconds) : Held(from);

        float Held(float from)
        {
            memory.TurnRate = 0f;
            return from;
        }

        float Aside(float yaw) => Way(actor.Position.ToVector(), target.Position) is float to ? ActorHeading.Between(yaw, to) : 0f;

        // None on top of a place, where every way is as good.
        static float? Way(Vector3 from, WorldPoint to)
        {
            Vector3 way = (to.ToVector() - from) with { Y = 0f };
            return way.LengthSquared() > 1e-4f ? ActorHeading.Yaw(way) : null;
        }
    }

    /// <summary>Whether an actor is in a blow it strikes with its body or what it holds, which it carries through where it stands: from its warning until its motion has played out.</summary>
    public static bool InBlow(ActorState actor, ulong generation, ulong step) => InMotion(actor, generation, step)
        && actor.Activity.At(generation, step).Kind is not (ActorActivityKind.Shoot or ActorActivityKind.Cast);

    /// <summary>Whether an actor is in a blow, shot or cast: from its warning until its motion has played out.</summary>
    private static bool InMotion(ActorState actor, ulong generation, ulong step) => actor.Attack.Pending is { } pending && pending.Request.Generation == generation
        || actor.Activity.At(generation, step).Kind is ActorActivityKind.Strike or ActorActivityKind.Shoot or ActorActivityKind.Cast;

    /// <summary>
    /// Whether a wall or a shut door stands before an actor's middle, short of the front of its body it sees from. Beside a
    /// doorway its front may stick through the wall: it knows of its target, and its blow, which goes from its middle, would
    /// meet the wall. A blow may land on either side of the target, so both must be free. It is looked for on the way to the
    /// target and not level, or stairs before it would count.
    /// </summary>
    private bool Walled(Vector3 middle, Vector3 front, Vector3 seen, float breadth)
    {
        Vector2 across = new(seen.X - middle.X, seen.Z - middle.Z);
        float ahead = new Vector2(front.X - middle.X, front.Z - middle.Z).Length(), whole = across.Length();
        if (ahead <= LeastFront || whole <= ahead) return false;
        // A body is a box, broader seen from its corner than from its side.
        float half = breadth * (MathF.Abs(across.X) + MathF.Abs(across.Y)) / whole;
        Vector3 aside = new Vector3(-across.Y, 0f, across.X) * (half / whole);
        return Meets(seen + aside) || Meets(seen - aside);

        bool Meets(Vector3 side)
        {
            Vector3 way = (side - middle) * (ahead / whole);
            float far = way.Length();
            return _spatial.CastRay(middle, way / far, far, _occluders()).Present;
        }
    }

    /// <summary>How far aside a target may stand for its attacker to have it before it, in radians: about 5 degrees.</summary>
    private const float Faced = .09f;

    /// <summary>A turn that gains less than this in a step, in radians or radians a second, gains nothing.</summary>
    private const float Steady = .0005f;

    /// <summary>A body that reaches no further than this before its middle has no wall between the two worth looking for, in metres.</summary>
    private const float LeastFront = .1f;

    /// <summary>What the ruleset's policy asks of the pursuit.</summary>
    private static Worlds.PursuitOrder Order(PursuitPolicy policy, double? reach)
    {
        Worlds.PursuitMove move = policy.Maneuver switch
        {
            PursuitState.Flee => Worlds.PursuitMove.Flee,
            PursuitState.Retreat when policy.CanRetreat => Worlds.PursuitMove.Retreat,
            PursuitState.Strafe when policy.CanStrafe => Worlds.PursuitMove.Strafe,
            PursuitState.Idle => Worlds.PursuitMove.Hold,
            _ => Worlds.PursuitMove.Chase,
        };
        Worlds.PursuitOrder order = new(move, (float?)reach)
        {
            MayStrike = policy.AllowAttack,
            TakesTurn = policy.MeleeSlot,
            Side = policy.StrafeDirection,
            Refuge = policy.Destination?.ToVector() ?? default,
            Search = policy.SearchLastKnownPosition ? new(policy.SearchDistance, policy.SearchStep) : null,
            BlockedAfter = policy.BlockedFailures,
        };
        return move switch
        {
            Worlds.PursuitMove.Retreat => order with { Aside = policy.RetreatDistance },
            Worlds.PursuitMove.Strafe => order with { Aside = policy.StrafeDistance },
            _ => order,
        };
    }

    /// <summary>Moves the actor's body as its pursuit says, and says how that went; null when it only stands.</summary>
    private ActorStep? Walk(ActorState actor, PursuitMemoryComponent memory, PursuitTarget target, PursuitTuning tuning, PursuitPolicy policy,
        bool observed, PursuitState desired, Worlds.WalkStep walk, float deltaSeconds)
    {
        bool flies = Flies(policy), stands = desired is PursuitState.Idle or PursuitState.Attack or PursuitState.Wait or PursuitState.TargetLost;
        // A flyer or swimmer that stands only sees to its height.
        if (flies && stands)
            return desired is PursuitState.Idle or PursuitState.Attack ? HoldHeight(actor, tuning, policy, desired, deltaSeconds) : null;

        ActorStep? went = null;
        if (!stands || walk.Kind != Worlds.WalkKind.Stay || walk.Waypoint is not null)
        {
            bool aside = observed && policy.Maneuver is PursuitState.Retreat or PursuitState.Strafe;
            // One on foot that backs off or circles goes no further than this step.
            WorldPoint goal = aside && !flies ? WorldPoint.From(walk.Feet) : Goal(memory, target, policy, observed);
            if (Hovers(policy) && FloorUnder(goal) is float floor) goal = goal with { Y = floor + policy.HoverHeight };
            bool straight = flies && !aside && walk.Kind == Worlds.WalkKind.Straight;
            went = _steps.Take(actor, new ActorNavigationRequest(goal, checked(tuning.ChaseSpeedUnitsPerSecond * deltaSeconds * policy.SpeedMultiplier),
                tuning.NavigationMaximumVisited, policy.NavigationMode, deltaSeconds), walk, straightToGoal: straight);
        }
        return went;
    }

    /// <summary>What the actor makes for when it goes anywhere but aside: its refuge, its target, or where it looks for them.</summary>
    private static WorldPoint Goal(PursuitMemoryComponent memory, PursuitTarget target, PursuitPolicy policy, bool observed) =>
        policy.Maneuver == PursuitState.Flee ? policy.Destination!.Value : observed || memory.LastKnownPosition is null ? target.Position : memory.Looking;

    private static bool Flies(PursuitPolicy policy) => policy.NavigationMode is ActorNavigationMode.Flying or ActorNavigationMode.Swimming;

    private static bool Hovers(PursuitPolicy policy) => policy.NavigationMode == ActorNavigationMode.Flying && policy.HoverHeight > 0f;

    /// <summary>
    /// The height over the floor a flyer or swimmer goes at, for Rusty Worlds' pursuit: its hover, or how high its goal is.
    /// Backing off or circling, it keeps its own.
    /// </summary>
    private float? Height(ActorState actor, PursuitMemoryComponent memory, PursuitTarget target, PursuitPolicy policy, bool observed)
    {
        if (!Flies(policy)) return null;
        if (Hovers(policy)) return policy.HoverHeight;
        WorldPoint at = policy.Maneuver is PursuitState.Retreat or PursuitState.Strafe ? actor.Position : Goal(memory, target, policy, observed);
        return FloorUnder(at) is float floor ? MathF.Max(0f, at.Y - floor) : 0f;
    }

    /// <summary>
    /// Holds a hovering flyer that pursues no one (its ruleset gave it no target) at its height over its own floor, or on
    /// the floor perched, as it would hold while it waits with one; nothing for any other actor.
    /// </summary>
    public ActorStep? Hold(ActorState actor, PursuitTuning tuning, PursuitPolicy policy, float deltaSeconds)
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
    private ActorStep? HoldHeight(ActorState actor, PursuitTuning tuning, PursuitPolicy policy, PursuitState desired, float deltaSeconds)
    {
        if (!Hovers(policy) || FloorUnder(actor.Position) is not float floor)
            return null;
        float held = policy.Perched && desired == PursuitState.Idle ? 0f : policy.HoverHeight;
        // Landed, it stands on its floor as a walker does: flight stops short of the floor by the controller's clearance.
        if (held == 0f && actor.Position.Y - floor is >= 0f and <= PerchSettle)
        {
            if (actor.Position.Y != floor) actor.ApplyPose(new(actor.Position with { Y = floor }, actor.HeadingYawRadians));
            return null;
        }
        if (MathF.Abs(floor + held - actor.Position.Y) <= HoverSlack)
            return null;
        return _steps.Motor.Step(actor, new ActorNavigationRequest(
            actor.Position with { Y = floor + held },
            checked(tuning.ChaseSpeedUnitsPerSecond * deltaSeconds * policy.SpeedMultiplier),
            tuning.NavigationMaximumVisited,
            policy.NavigationMode,
            deltaSeconds));
    }

    /// <summary>How far above its floor a perched flyer settles onto it rather than flying down.</summary>
    private const float PerchSettle = .25f;

    /// <summary>How far a waiting or striking flyer may sit off its hover height before it climbs or sinks back to it.</summary>
    private const float HoverSlack = .1f;

    /// <summary>How far above a point its floor is looked for, and how far below.</summary>
    private const float FloorLift = .25f, FloorSearch = 16f;

    /// <summary>The floor a short ray finds under a point, or null with none within reach below it.</summary>
    private float? FloorUnder(WorldPoint point)
    {
        SpatialHit floor = _spatial.CastRay(point.ToVector() + (Vector3.UnitY * FloorLift), -Vector3.UnitY, FloorLift + FloorSearch);
        return floor.Present ? floor.Point.Y : null;
    }

    private PerceptionReadoutResult QueryVisibility(ActorState actor, PursuitTarget target, Vector3 eye, Vector3 seen, PursuitTuning tuning,
        PursuitPerceptionOptions options) => _perception.QueryVisibility(new PerceptionQueryRequest(
            _spatial.Session,
            new PerceptionObserver[] { new(checked((ulong)actor.DurableId), eye, ActorHeading.Forward(actor.HeadingYawRadians), tuning.DetectionDistance, tuning.MinimumFacingCosine, 1d) },
            new PerceptionTarget[] { new(checked((ulong)target.DurableId), seen) },
            _occluders(),
            options.Cursor,
            options.PageSize));
}
