using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Places;
using RustyWorlds.Walking;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>
/// The player's combat Stamina between spends, powered by Rusty Worlds' <see cref="Bodies"/> and
/// <see cref="GaugeKind"/>: it keeps the pool's maximum from Strength, Endurance and Fatigue, and refills the
/// pool through Worlds' quiet-period and gauge-rate rules once the player stops spending it.
/// </summary>
internal sealed class DaggerfallPlayerStamina : IActorMaker<ConditionState, string>, IRosterRules, IHarmRules, IBodyRules
{
    private const string Place = "daggerfall-stamina";
    private static readonly TrackId Health = TrackId.Parse(DaggerfallMechanicsIds.Health.Value);
    private static readonly TrackId Stamina = TrackId.Parse(DaggerfallMechanicsIds.Stamina.Value);
    private static readonly TrackId Fatigue = TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value);

    internal static readonly GaugeMark ExhaustedMark = new("exhausted", 0d, 1e-6d);

    private readonly DaggerfallStaminaTuning _tuning;
    private readonly GaugeKind _staminaKind;
    private readonly GaugeKind _fatigueKind;
    private readonly EntityStore _store = new();
    private readonly Ledger<ConditionState, string> _ledger;
    private readonly Roster _roster;
    private readonly Harm _harm;
    private readonly Bodies _bodies;
    private readonly ActorId _playerId;

    private StatsComponent? _boundStats;
    private Actor? _boundActor;
    private double _now;
    private double _lastSeen;

    internal DaggerfallPlayerStamina(DaggerfallStaminaTuning tuning)
    {
        _tuning = tuning ?? throw new ArgumentNullException(nameof(tuning));
        _staminaKind = new GaugeKind("stamina", Stamina) { Quiet = tuning.QuietSeconds };
        _fatigueKind = new GaugeKind("fatigue", Fatigue) { Marks = [ExhaustedMark] };
        _store.Register(EngineComponentTypes.Transform);
        _ledger = new Ledger<ConditionState, string>(this);
        _roster = new Roster(_store, _ledger, this, 0d);
        _harm = new Harm(_ledger, _roster, this);
        _bodies = new Bodies(_ledger, _roster, _harm, this);
        _playerId = _ledger.Know(WorldsActorOrigin.Seeded(Place, "player"));
    }

    internal GaugeKind StaminaGauge => _staminaKind;
    internal GaugeKind FatigueGauge => _fatigueKind;

    internal void Step(StatsComponent player, double seconds)
    {
        ArgumentNullException.ThrowIfNull(player);
        EnsureBound(player);
        Track stamina = player.GetTrack(Stamina);
        if (stamina.Current < _lastSeen)
        {
            double spent = _lastSeen - stamina.Current;
            stamina.SetCurrent(_lastSeen, clamp: true);
            _ = _bodies.Change(_playerId, _staminaKind, -spent);
        }
        Refresh(player);
        if (seconds > 0d)
        {
            _bodies.Live(_playerId, _boundActor!, _now);
            _now += seconds;
            _bodies.Happen(_now);
            _bodies.Live(_playerId, _boundActor!, _now);
            _roster.Step(_now);
        }
        _lastSeen = stamina.Current;
    }

    /// <summary>Sets the pool's maximum from the player's attributes and Fatigue.</summary>
    internal void Refresh(StatsComponent player) =>
        player.GetStat(StatId.Parse(DaggerfallMechanicsIds.StaminaMaximum.Value)).BaseValue = _tuning.Maximum(
            player.GetStat(StatId.Parse(DaggerfallMechanicsIds.Strength.Value)).ValueInt,
            player.GetStat(StatId.Parse(DaggerfallMechanicsIds.Endurance.Value)).ValueInt,
            FatigueShare(player));

    /// <summary>Refills the pool outright, for time that passes outside admitted updates.</summary>
    internal void Fill(StatsComponent player)
    {
        ArgumentNullException.ThrowIfNull(player);
        Refresh(player);
        Track stamina = player.GetTrack(Stamina);
        if (_boundStats is not null && ReferenceEquals(_boundStats, player))
        {
            double missing = stamina.Maximum.Value - stamina.Current;
            if (missing > 0d) _ = _bodies.Change(_playerId, _staminaKind, missing);
        }
        else
        {
            stamina.SetCurrent(stamina.Maximum.Value);
        }
        _lastSeen = stamina.Current;
    }

    private void EnsureBound(StatsComponent player)
    {
        if (ReferenceEquals(_boundStats, player)) return;
        _boundStats = player;
        if (_roster.PresenceOf(_playerId) == Presence.Away)
        {
            _roster.Belong(Place, [new Placing(WorldsActorOrigin.Seeded(Place, "player"), new Spot(Place, Vector3.Zero))]);
            _roster.Step(_now);
        }
        _roster.TryGet(_playerId, out _boundActor);
        _bodies.Live(_playerId, _boundActor!, _now);
        _lastSeen = player.GetTrack(Stamina).Current;
    }

    private static double FatigueShare(StatsComponent player)
    {
        Track fatigue = player.GetTrack(Fatigue);
        return fatigue.Maximum.Value > 0d ? 1d - fatigue.Current / fatigue.Maximum.Value : 0d;
    }

    // --- RustyWorlds Living bridge ---

    void IActorMaker<ConditionState, string>.Make(ActorId who, Actor actor, WorldsActorOrigin origin, ConditionState? kept, string? notes)
    {
        StatsComponent stats = _boundStats ?? throw new InvalidOperationException("Player stats must be bound before admitting the stamina body.");
        actor.Add(stats);
        ConditionState initial = kept ?? new ConditionState(0, [],
        [
            new GaugeState(_staminaKind.Name, stats.GetTrack(Stamina).Current, []),
            new GaugeState(_fatigueKind.Name, stats.GetTrack(Fatigue).Current, []),
        ]);
        Condition.Give(actor, initial, static name => throw new InvalidOperationException($"Unexpected effect kind '{name}'."), [_staminaKind, _fatigueKind]);
    }

    ConditionState? IActorMaker<ConditionState, string>.Read(ActorId who, Actor actor, WorldsActorOrigin origin) => Condition.Read(actor);

    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) => _bodies.CatchUp(who, actor, lapse);

    TrackId IHarmRules.Health => Health;
    bool IHarmRules.Protects(ActorId who, WorldsActorOrigin origin) => true;
    Fate IHarmRules.WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Down;
    void IHarmRules.FateChanged(in FateChange change, Actor actor) => _bodies.FateChanged(change, actor);

    double IBodyRules.Mends(ActorId who, Actor actor) => 0d;

    double IBodyRules.Rate(ActorId who, Actor actor, GaugeKind gauge, double at) =>
        gauge == _staminaKind && actor.TryGet(out StatsComponent? stats)
            ? _tuning.RefillPerSecond * _tuning.RefillScale(FatigueShare(stats))
            : 0d;
}
