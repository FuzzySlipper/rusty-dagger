using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Moving;
using RustyWorlds.Places;
using RustyWorlds.Walking;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Ruleset values for Engine-admitted swimming and the classic breath cadence.</summary>
internal sealed record DaggerfallSwimmingTuning(
    float Speed,
    float Acceleration,
    float Drag,
    float GravityScale,
    float Buoyancy,
    float BreathSecondsPerPoint)
{
    internal static DaggerfallSwimmingTuning Classic { get; } = new(2f, 12f, 4f, 0f, 1f, 19f / 60f);

    internal DaggerfallSwimmingTuning Validate()
    {
        if (!float.IsFinite(Speed) || Speed <= 0f) throw new ArgumentOutOfRangeException(nameof(Speed));
        if (!float.IsFinite(Acceleration) || Acceleration <= 0f) throw new ArgumentOutOfRangeException(nameof(Acceleration));
        if (!float.IsFinite(Drag) || Drag < 0f) throw new ArgumentOutOfRangeException(nameof(Drag));
        if (!float.IsFinite(GravityScale) || GravityScale < 0f) throw new ArgumentOutOfRangeException(nameof(GravityScale));
        if (!float.IsFinite(Buoyancy) || Buoyancy < 0f) throw new ArgumentOutOfRangeException(nameof(Buoyancy));
        if (!float.IsFinite(BreathSecondsPerPoint) || BreathSecondsPerPoint <= 0f) throw new ArgumentOutOfRangeException(nameof(BreathSecondsPerPoint));
        return this;
    }

    internal static DaggerfallSwimmingTuning Read(JsonElement section) => new DaggerfallSwimmingTuning(
        section.GetProperty("speed").GetSingle(),
        section.GetProperty("acceleration").GetSingle(),
        section.GetProperty("drag").GetSingle(),
        section.GetProperty("gravityScale").GetSingle(),
        section.GetProperty("buoyancy").GetSingle(),
        section.GetProperty("breathSecondsPerPoint").GetSingle()).Validate();
}

/// <summary>Current swimming continuation, including the timer that may be saved mid-submersion.</summary>
internal sealed record DaggerfallSwimmingSave(
    bool Swimming,
    bool HeadSubmerged,
    int CurrentBreath,
    double BreathSeconds,
    ulong? ActiveWaterTrigger = null)
{
    internal static DaggerfallSwimmingSave Empty { get; } = new(false, false, 0, 0d);

    internal DaggerfallSwimmingSave Validate()
    {
        if (CurrentBreath < 0) throw new ArgumentOutOfRangeException(nameof(CurrentBreath));
        if (!double.IsFinite(BreathSeconds) || BreathSeconds < 0d) throw new ArgumentOutOfRangeException(nameof(BreathSeconds));
        if (ActiveWaterTrigger is 0) throw new ArgumentOutOfRangeException(nameof(ActiveWaterTrigger));
        if (!Swimming && HeadSubmerged) throw new ArgumentException("A saved submerged state must be swimming.", nameof(HeadSubmerged));
        if (!Swimming && ActiveWaterTrigger is not null) throw new ArgumentException("An inactive saved swimmer cannot retain a water trigger.", nameof(ActiveWaterTrigger));
        return this;
    }
}

/// <summary>Accepted movement facts and consequence request produced by one swimming step.</summary>
internal readonly record struct DaggerfallSwimmingStep(
    bool Swimming,
    bool HeadSubmerged,
    bool Drowning,
    double GameSeconds)
{
    internal static DaggerfallSwimmingStep None => new(false, false, false, 0d);
}

/// <summary>
/// Daggerfall swimming policy over the Engine's movement facts, trigger admission, and Rusty Worlds'
/// <see cref="Airway"/> and <see cref="Bodies"/> breath gauge. Water geometry and overlap remain Engine and world
/// projection responsibilities.
/// </summary>
internal sealed class DaggerfallSwimmingPolicy : IActorMaker<ConditionState, string>, IRosterRules, IHarmRules, IBodyRules
{
    private const string Place = "daggerfall-airway";
    private static readonly StatId HealthMaxStat = StatId.Parse("health-max");
    private static readonly TrackId HealthTrack = TrackId.Parse("health");
    private static readonly StatId BreathMaxStat = StatId.Parse("breath-max");
    private static readonly TrackId BreathTrack = TrackId.Parse("breath");
    private static readonly GaugeMark BreathDepleted = new("depleted", 0d, 1e-6d);
    private static readonly GaugeKind BreathGauge = new("breath", BreathTrack) { Marks = [BreathDepleted] };

    private readonly DaggerfallSwimmingTuning _tuning;
    private readonly List<ulong> _overlapping = [];
    private readonly EntityStore _store = new();
    private readonly Ledger<ConditionState, string> _ledger;
    private readonly Roster _roster;
    private readonly Harm _harm;
    private readonly Bodies _bodies;
    private readonly Airway _airway;
    private readonly InWater _inWater;
    private readonly ActorId _playerId;
    private readonly Actor _playerActor;
    private readonly Stat _breathMax;
    private readonly Track _breathTrack;

    private ulong? _activeWaterTrigger;
    private bool _swimming;
    private bool _headSubmerged;
    private bool _waterBreathing;
    private bool _drownedThisStep;
    private double _now;

    internal DaggerfallSwimmingPolicy(DaggerfallSwimmingTuning tuning)
    {
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        _store.Register(EngineComponentTypes.Transform);
        _breathMax = new Stat(1, 1, 10_000);
        _breathTrack = new Track(_breathMax, 1d, 0d, TrackMaximumChangePolicy.PreserveCurrent);

        _ledger = new Ledger<ConditionState, string>(this);
        _roster = new Roster(_store, _ledger, this, 0d);
        _harm = new Harm(_ledger, _roster, this);
        _bodies = new Bodies(_ledger, _roster, _harm, this);
        _airway = new Airway(new AirRules
        {
            Air = BreathGauge,
            Depleted = BreathDepleted,
            DrainRate = 1d / _tuning.BreathSecondsPerPoint,
            InstantRefill = true,
            NeedsAir = (_, _) => !_waterBreathing,
            Consequence = AirConsequence.Immediate("drowning"),
            MayAdvanceUnseen = (_, under) => under || _swimming ? "You cannot rest under water." : null,
        });
        _inWater = new InWater(new SwimTuning
        {
            WadeDepth = 0f,
            Speed = _tuning.Speed,
            Acceleration = _tuning.Acceleration,
            Drag = _tuning.Drag,
            GravityScale = _tuning.GravityScale,
            Buoyancy = _tuning.Buoyancy,
            DiveBuoyancy = _tuning.Buoyancy,
            RiseBuoyancy = _tuning.Buoyancy,
            MaxAboveSurface = float.MaxValue / 4f,
        });

        WorldsActorOrigin origin = WorldsActorOrigin.Seeded(Place, "player");
        _playerId = _ledger.Know(origin);
        _roster.Belong(Place, [new Placing(origin, new Spot(Place, Vector3.Zero))]);
        _roster.Step(0d);
        if (!_roster.TryGet(_playerId, out Actor? actor))
            throw new InvalidOperationException("Failed to admit swimming airway body.");
        _playerActor = actor;
        _bodies.Live(_playerId, _playerActor, _now);
    }

    internal bool IsSwimming => _swimming;
    internal bool HeadSubmerged => _headSubmerged;
    internal InWater Water => _inWater;

    internal int CurrentBreath
    {
        get
        {
            if (!_headSubmerged || _waterBreathing || !_airway.IsSubmerged(_playerId)) return 0;
            double remaining = _breathTrack.Current;
            return remaining <= 1e-9d ? 0 : (int)Math.Ceiling(remaining - 1e-9d);
        }
    }

    private double BreathSeconds
    {
        get
        {
            int current = CurrentBreath;
            if (current <= 0) return 0d;
            double elapsed = (current - _breathTrack.Current) * _tuning.BreathSecondsPerPoint;
            return elapsed > 1e-12d ? elapsed : 0d;
        }
    }

    internal DaggerfallBreathRead? ReadBreath(int endurance, bool waterBreathing)
    {
        if (!_headSubmerged || waterBreathing) return null;
        int current = CurrentBreath;
        return new(current, Math.Max(1, DaggerfallFormulaPolicy.MaxBreath(endurance)), current < (endurance >> 3) + 4);
    }

    /// <summary>Whether resting/waiting/fast-forward is refused underwater, delegated to Worlds <see cref="Airway.RefusesUnseen"/>.</summary>
    internal string? RefusesUnseen() => _airway.RefusesUnseen(_playerId, _playerActor);

    internal ulong? ActiveWaterTrigger => _activeWaterTrigger;

    /// <summary>Applies Engine enter/exit facts to the current water identity without retaining geometry.</summary>
    internal void ObserveTriggers(ReadOnlySpan<SpatialTriggerFact> facts, ulong playerEntity, ReadOnlySpan<CharacterWaterVolume> volumes)
    {
        if (playerEntity == 0) throw new ArgumentOutOfRangeException(nameof(playerEntity));
        foreach (SpatialTriggerFact fact in facts)
        {
            if (fact.Subject != playerEntity || !Holds(volumes, fact.Trigger)) continue;
            _overlapping.Remove(fact.Trigger);
            if (fact.Enter) _overlapping.Add(fact.Trigger);
        }

        // A river's boxes overlap: leaving one still leaves the swimmer in the one entered last.
        for (int index = _overlapping.Count - 1; index >= 0; index--)
            if (!Holds(volumes, _overlapping[index])) _overlapping.RemoveAt(index);
        _activeWaterTrigger = _overlapping.Count == 0 ? null : _overlapping[^1];
    }

    private static bool Holds(ReadOnlySpan<CharacterWaterVolume> volumes, ulong trigger)
    {
        foreach (CharacterWaterVolume volume in volumes)
            if (volume.Validate().Trigger == trigger) return true;
        return false;
    }

    internal CharacterWaterVolume? ActiveVolume(ReadOnlySpan<CharacterWaterVolume> volumes)
    {
        if (_activeWaterTrigger is not ulong active) return null;
        foreach (CharacterWaterVolume volume in volumes)
            if (volume.Validate().Trigger == active) return volume;
        return null;
    }

    /// <summary>Builds one product movement request via Rusty Worlds <see cref="InWater.Prepare"/>; Engine resolves capsule immersion and accepted mode.</summary>
    internal CharacterMovementRequest Movement(CharacterWaterVolume volume, float verticalIntent)
    {
        volume.Validate();
        if (!float.IsFinite(verticalIntent)) throw new ArgumentOutOfRangeException(nameof(verticalIntent));
        Vector3 feet = new((volume.Minimum.X + volume.Maximum.X) * .5f, volume.Minimum.Y, (volume.Minimum.Z + volume.Maximum.Z) * .5f);
        WaterFact water = WaterFact.Still(volume.Maximum.Y, MathF.Min(volume.Minimum.Y, volume.Maximum.Y - 1f));
        SwimPlan plan = _inWater.Prepare(water, feet, new BodySize(.35f, 1.8f), verticalIntent, 1f / 60f, default);
        return plan.Movement with { Minimum = volume.Minimum, Maximum = volume.Maximum };
    }

    /// <summary>
    /// Settles the accepted Engine movement through Rusty Worlds <see cref="Airway"/> and <see cref="Bodies"/>.
    /// Breath starts full when the head first needs air, drains at the classic cadence in admitted real seconds,
    /// refills immediately upon surfacing or water breathing, and requests a terminal consequence once depleted.
    /// </summary>
    internal DaggerfallSwimmingStep Complete(CharacterStepReceipt? receipt, bool waterBreathing, int endurance,
        double realSeconds, double gameSeconds, long gameMinute, Action<DaggerfallSkillUse> recordSkillUse,
        long? firstGameMinute = null)
    {
        ArgumentNullException.ThrowIfNull(recordSkillUse);
        if (endurance < 0) throw new ArgumentOutOfRangeException(nameof(endurance));
        if (!double.IsFinite(realSeconds) || realSeconds <= 0d) throw new ArgumentOutOfRangeException(nameof(realSeconds));
        if (!double.IsFinite(gameSeconds) || gameSeconds <= 0d) throw new ArgumentOutOfRangeException(nameof(gameSeconds));
        if (firstGameMinute > gameMinute) throw new ArgumentOutOfRangeException(nameof(firstGameMinute));
        if (receipt is not { } accepted) return DaggerfallSwimmingStep.None;

        _swimming = accepted.Movement.Mode == CharacterMovementMode.Swimming;
        _headSubmerged = _swimming && accepted.Movement.HeadSubmerged;
        _waterBreathing = waterBreathing;
        _inWater.Place(_headSubmerged ? WaterState.Submerged : _swimming ? WaterState.Swimming : WaterState.Dry, _headSubmerged);
        if (_swimming)
        {
            // Every minute occupied by accepted swimming reaches the existing persisted cadence
            // gate. Adjacent slices share their boundary minute; the gate suppresses that duplicate.
            for (long minute = firstGameMinute ?? gameMinute; ; minute = checked(minute + 1))
            {
                recordSkillUse(new DaggerfallSkillUse("swimming", DaggerfallSkillUseReason.Swimming,
                    DaggerfallSkillUseOutcome.Accepted, minute));
                if (minute == gameMinute) break;
            }
        }

        _drownedThisStep = false;
        int maximumBreath = Math.Max(1, DaggerfallFormulaPolicy.MaxBreath(endurance));
        bool needsBreath = _headSubmerged && !waterBreathing;

        if (!needsBreath)
        {
            ReviveAirwayBody();
            _breathMax.BaseValue = maximumBreath;
            _airway.SetSubmerged(_playerId, false, _bodies, _roster, _harm);
            _breathTrack.SetCurrent(maximumBreath, clamp: true);
            return new DaggerfallSwimmingStep(_swimming, _headSubmerged, false, gameSeconds);
        }

        bool wasSubmerged = _airway.IsSubmerged(_playerId);
        if (!wasSubmerged || _breathTrack.Current <= 1e-9d)
        {
            ReviveAirwayBody();
            _breathMax.BaseValue = maximumBreath;
            _breathTrack.SetCurrent(maximumBreath, clamp: true);
            if (!wasSubmerged) _airway.SetSubmerged(_playerId, true, _bodies, _roster, _harm);
        }
        else
        {
            _breathMax.BaseValue = maximumBreath;
        }

        _bodies.Live(_playerId, _playerActor, _now);
        _now += realSeconds;
        _bodies.Happen(_now);
        _bodies.Live(_playerId, _playerActor, _now);
        _roster.Step(_now);
        bool drowning = _drownedThisStep || _breathTrack.Current <= 1e-9d;
        return new DaggerfallSwimmingStep(_swimming, _headSubmerged, drowning, gameSeconds);
    }

    internal DaggerfallSwimmingSave Capture() => new DaggerfallSwimmingSave(
        _swimming,
        _headSubmerged,
        CurrentBreath,
        BreathSeconds,
        _activeWaterTrigger).Validate();

    internal void Restore(DaggerfallSwimmingSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate();
        _swimming = saved.Swimming;
        _headSubmerged = saved.HeadSubmerged;
        _waterBreathing = false;
        _drownedThisStep = false;
        _inWater.Place(saved.HeadSubmerged ? WaterState.Submerged : saved.Swimming ? WaterState.Swimming : WaterState.Dry, saved.HeadSubmerged);
        _activeWaterTrigger = saved.ActiveWaterTrigger;
        _overlapping.Clear();
        if (saved.ActiveWaterTrigger is ulong active) _overlapping.Add(active);

        ReviveAirwayBody();
        if (saved.HeadSubmerged && saved.CurrentBreath > 0)
        {
            _breathMax.BaseValue = Math.Max(1, saved.CurrentBreath);
            double remaining = Math.Max(0d, saved.CurrentBreath - saved.BreathSeconds / _tuning.BreathSecondsPerPoint);
            _breathTrack.SetCurrent(remaining, clamp: true);
            _airway.Restore(new AirwayState([_playerId]));
        }
        else
        {
            _airway.Restore(null);
            _breathTrack.SetCurrent(_breathTrack.MaximumValue, clamp: true);
        }
    }

    private void ReviveAirwayBody()
    {
        if (_ledger.FateOf(_playerId) == Fate.Down) _harm.Heal(_playerId, 1d, "surfaced");
    }

    // --- RustyWorlds Living / Moving.Airway bridge ---

    void IActorMaker<ConditionState, string>.Make(ActorId who, Actor actor, WorldsActorOrigin origin, ConditionState? kept, string? notes)
    {
        StatsComponent stats = new();
        Stat healthMax = new(1, 1, 1);
        stats.AddStat(HealthMaxStat, healthMax);
        stats.AddTrack(HealthTrack, new Track(healthMax, 1d, 0d, TrackMaximumChangePolicy.PreserveCurrent));
        stats.AddStat(BreathMaxStat, _breathMax);
        stats.AddTrack(BreathTrack, _breathTrack);
        actor.Add(stats);
        Condition.Give(actor, kept, static name => throw new InvalidOperationException($"Unexpected effect kind '{name}'."), [BreathGauge]);
    }

    ConditionState? IActorMaker<ConditionState, string>.Read(ActorId who, Actor actor, WorldsActorOrigin origin) => Condition.Read(actor);

    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) => _bodies.CatchUp(who, actor, lapse);

    TrackId IHarmRules.Health => HealthTrack;
    bool IHarmRules.Protects(ActorId who, WorldsActorOrigin origin) => true;
    Fate IHarmRules.WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Down;

    void IHarmRules.FateChanged(in FateChange change, Actor actor)
    {
        _bodies.FateChanged(change, actor);
        if (change.Is == Fate.Down && change.Cause == "drowning") _drownedThisStep = true;
    }

    double IBodyRules.Mends(ActorId who, Actor actor) => 0d;
    double IBodyRules.Rate(ActorId who, Actor actor, GaugeKind gauge, double at) => _airway.Rate(who, actor, gauge);
    void IBodyRules.Reached(ActorId who, Actor actor, GaugeKind gauge, GaugeMark mark) => _airway.Reached(who, actor, gauge, mark, _bodies, _harm);
    void IBodyRules.Recovered(ActorId who, Actor actor, GaugeKind gauge, GaugeMark mark) => _airway.Recovered(who, actor, gauge, mark, _bodies);
}

internal sealed record DaggerfallBreathRead(int Current, int Maximum, bool Low);
