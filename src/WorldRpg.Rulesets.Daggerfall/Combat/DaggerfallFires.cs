using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Walking;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>What in the world hurts by touch: open fires, and how far a sprung hurt trap reaches.</summary>
/// <param name="BurningProps">The props that burn, by texture archive and record: campfires and braziers, not torches.</param>
/// <param name="FireRadius">How close to a fire's foot a body burns, across the ground, in metres.</param>
/// <param name="FireHeight">How far above or below a fire's foot a body can be and still burn.</param>
/// <param name="BodyBurnPerSecond">The health a body thrown into a fire loses each second.</param>
/// <param name="BodyBurnSeconds">How long such a body goes on burning after its last touch of the fire.</param>
/// <param name="PlayerBurnStart">The health a player loses each second on first touching a fire, so brushing one does little.</param>
/// <param name="PlayerBurnRamp">How much that rate rises for each second the player stays in.</param>
/// <param name="PlayerBurnMaximum">The most it rises to.</param>
/// <param name="PlayerCoolRate">How many seconds of heat each second out of the fire takes off.</param>
/// <param name="TrapRadius">How far from the player a hurt trap the player sets off reaches others, in metres.</param>
internal sealed record DaggerfallHazardTuning(IReadOnlySet<(int Archive, int Record)> BurningProps, float FireRadius, float FireHeight,
    double BodyBurnPerSecond, double BodyBurnSeconds, double PlayerBurnStart, double PlayerBurnRamp, double PlayerBurnMaximum, double PlayerCoolRate, float TrapRadius)
{
    internal static DaggerfallHazardTuning Default { get; } = new(new HashSet<(int, int)> { (210, 0), (210, 1), (210, 19) }, .7f, 2f, 5d, 3d, .5d, 2d, 10d, 2d, 3f);

    internal static DaggerfallHazardTuning Read(JsonElement root) => new(
        new HashSet<(int, int)>(root.GetProperty("burningProps").EnumerateArray().Select(prop => (prop[0].GetInt32(), prop[1].GetInt32()))),
        (float)Positive(root, "fireRadius"), (float)Positive(root, "fireHeight"), Positive(root, "bodyBurnPerSecond"), Positive(root, "bodyBurnSeconds"),
        Positive(root, "playerBurnStart"), Positive(root, "playerBurnRamp"), Positive(root, "playerBurnMaximum"), Positive(root, "playerCoolRate"), (float)Positive(root, "trapRadius"));

    private static double Positive(JsonElement parent, string name) => parent.GetProperty(name).GetDouble() is > 0d and var value && double.IsFinite(value)
        ? value : throw new InvalidOperationException($"Hazard tuning '{name}' must be positive.");
}

/// <summary>
/// Who is burning, backed by Rusty Worlds <see cref="Zones"/> and <see cref="Bodies"/>. Open fires are laid as
/// <see cref="Zone"/>s of <see cref="ZoneKind"/>; the player burns while standing in one with a heat ramp, and a body
/// thrown into a fire carries a lingering burning <see cref="Effect"/> on Worlds <see cref="Bodies"/>. Burning lasts
/// moments, so it isn't saved.
/// </summary>
internal sealed class DaggerfallFires : IZoneRules, IBodyRules, IHarmRules, IRosterRules, IActorMaker<ConditionState, string>
{
    private const string Place = "daggerfall-fires";
    private const string BurnFrom = "open-fire-ignited";
    private static readonly TrackId Health = TrackId.Parse(DaggerfallMechanicsIds.Health.Value);
    private static readonly BodySize FireActorBody = new(.25f, 1.8f);

    private readonly DaggerfallHazardTuning _tuning;
    private readonly EntityStore _store = new();
    private readonly Ledger<ConditionState, string> _ledger;
    private readonly Roster _roster;
    private readonly Harm _harm;
    private readonly Bodies _bodies;
    private readonly Zones _zones;
    private readonly ZoneKind _fireZoneKind;
    private readonly EffectKind _zoneEffectKind;
    private readonly EffectKind _bodyBurnEffectKind;
    private readonly ActorId _playerId;
    private readonly Dictionary<long, ActorId> _actorIds = [];
    private readonly Dictionary<long, double> _bodyCarry = [];
    private readonly Dictionary<ActorId, double> _bodyBurnSecondsLeft = [];
    private readonly List<Zone> _laidFires = [];
    private Vector3[] _syncedFires = [];
    private double _now;
    private double _heat;
    private double _playerCarry;

    internal DaggerfallFires(DaggerfallHazardTuning tuning)
    {
        _tuning = tuning;
        _store.Register(EngineComponentTypes.Transform);
        _ledger = new Ledger<ConditionState, string>(this);
        _roster = new Roster(_store, _ledger, this, 0d);
        _harm = new Harm(_ledger, _roster, this);
        _bodies = new Bodies(_ledger, _roster, _harm, this);
        _zones = new Zones(_ledger, _roster, _bodies, this);

        _zoneEffectKind = new EffectKind("open-fire-zone") { Second = SecondDose.Nothing, Every = 1d };
        _bodyBurnEffectKind = new EffectKind("open-fire-body") { Second = SecondDose.Replaces, Every = 1d };
        _fireZoneKind = new ZoneKind("open-fire", _zoneEffectKind, ZoneShape.Round(tuning.FireRadius, tuning.FireHeight))
        {
            OfPlace = true,
            Shunned = true,
        };

        WorldsActorOrigin playerOrigin = WorldsActorOrigin.Seeded(Place, "player");
        _playerId = _ledger.Know(playerOrigin);
        _roster.Belong(Place, [new Placing(playerOrigin, new Spot(Place, new Vector3(1e5f, 0f, 1e5f)))]);
        _roster.Step(_now);
        if (_roster.TryGet(_playerId, out Actor? playerActor))
            _bodies.Live(_playerId, playerActor, _now);
    }

    /// <summary>The Rusty Worlds <see cref="Zones"/> tracking open fires for this site.</summary>
    internal Zones Zones => _zones;

    /// <summary>Synchronizes the active site's open fires as Rusty Worlds <see cref="Zone"/>s.</summary>
    internal void SyncFires(IReadOnlyList<Vector3> fires)
    {
        if (SameSpots(_syncedFires, fires)) return;
        foreach (Zone old in _laidFires) _zones.End(old);
        _laidFires.Clear();
        _syncedFires = [.. fires];
        foreach (Vector3 spot in _syncedFires)
            _laidFires.Add(_zones.Lay(_fireZoneKind, Place, spot));
    }

    internal bool Near(Vector3 body, IReadOnlyList<Vector3> fires)
    {
        SyncFires(fires);
        foreach (Zone zone in _laidFires)
            if (zone.Holds(body)) return true;
        return false;
    }

    /// <summary>
    /// Steps Worlds <see cref="Zones"/> for the player at <paramref name="playerFeet"/> against the synced open fires
    /// and computes the player's ramped fire burn for this step.
    /// </summary>
    internal int StepPlayer(Vector3 playerFeet, IReadOnlyList<Vector3> fires, double seconds, double felt = 1d)
    {
        SyncFires(fires);
        _roster.Walk(_playerId, playerFeet, 0f);
        _zones.Step();
        bool inFire = _zones.Since(_playerId, _fireZoneKind) is not null;
        return BurnPlayer(inFire, seconds, felt);
    }

    /// <summary>
    /// One step of the player's burn; the whole points of health it costs. <paramref name="felt"/> is the share of it that
    /// gets through their resistance, taken before whole points are, since a step's burn is well under a point.
    /// </summary>
    internal int BurnPlayer(bool inFire, double seconds, double felt = 1d)
    {
        if (!inFire)
        {
            _heat = Math.Max(0d, _heat - seconds * _tuning.PlayerCoolRate);
            return 0;
        }
        _playerCarry += Math.Min(_tuning.PlayerBurnMaximum, _tuning.PlayerBurnStart + _heat * _tuning.PlayerBurnRamp) * seconds * felt;
        _heat += seconds;
        return Take(ref _playerCarry);
    }

    /// <summary>A thrown body touched a fire: it carries a timed burning <see cref="Effect"/> on Worlds <see cref="Bodies"/>.</summary>
    internal void Ignite(long actor)
    {
        ActorId id = EnsureActor(actor);
        if (_roster.TryGet(id, out Actor? body))
            _bodies.Live(id, body, _now);
        _bodies.Give(id, _bodyBurnEffectKind, _tuning.BodyBurnPerSecond, _tuning.BodyBurnSeconds, from: BurnFrom);
        _bodyBurnSecondsLeft[id] = _tuning.BodyBurnSeconds;
    }

    /// <summary>One step of every burning body: who loses whole points of health, and how many, each after the share <paramref name="felt"/> gives it.</summary>
    internal IReadOnlyList<(long Actor, int Damage)> BurnBodies(double seconds, Func<long, double>? felt = null)
    {
        if (_actorIds.Count == 0) return [];
        double next = _now + seconds;
        List<(long, int)> burned = [];
        foreach ((long actor, ActorId id) in _actorIds.OrderBy(pair => pair.Key).ToArray())
        {
            if (!_bodyBurnSecondsLeft.TryGetValue(id, out double remaining) || remaining <= 0d) continue;
            double active = Math.Min(seconds, remaining);
            double carry = _bodyCarry.GetValueOrDefault(actor);
            carry += _tuning.BodyBurnPerSecond * active * (felt?.Invoke(actor) ?? 1d);
            if (Take(ref carry) is > 0 and var damage) burned.Add((actor, damage));
            _bodyCarry[actor] = carry;
            remaining -= seconds;
            if (remaining <= 0d)
            {
                _bodyBurnSecondsLeft.Remove(id);
                _bodyCarry.Remove(actor);
            }
            else
            {
                _bodyBurnSecondsLeft[id] = remaining;
            }
        }
        _now = next;
        _bodies.Happen(_now);
        _roster.Step(_now);
        return burned;
    }

    private ActorId EnsureActor(long actor)
    {
        if (_actorIds.TryGetValue(actor, out ActorId existing)) return existing;
        WorldsActorOrigin origin = WorldsActorOrigin.Seeded(Place, actor.ToString(CultureInfo.InvariantCulture));
        ActorId created = _ledger.Know(origin);
        _actorIds[actor] = created;
        RebuildPlacings();
        if (_roster.TryGet(created, out Actor? body))
            _bodies.Live(created, body, _now);
        return created;
    }

    private void RebuildPlacings()
    {
        List<Placing> placings =
        [
            new Placing(WorldsActorOrigin.Seeded(Place, "player"), new Spot(Place, _roster.PresenceOf(_playerId) != Presence.Away ? _roster.StandingOf(_playerId).Feet : new Vector3(1e5f, 0f, 1e5f))),
        ];
        foreach ((long actor, ActorId id) in _actorIds)
        {
            Vector3 at = _roster.PresenceOf(id) != Presence.Away ? _roster.StandingOf(id).Feet : new Vector3(1e5f, 0f, 1e5f);
            placings.Add(new Placing(WorldsActorOrigin.Seeded(Place, actor.ToString(CultureInfo.InvariantCulture)), new Spot(Place, at)));
        }
        _roster.Belong(Place, placings);
        _roster.Step(_now);
    }

    private static bool SameSpots(Vector3[] current, IReadOnlyList<Vector3> next)
    {
        if (current.Length != next.Count) return false;
        for (int i = 0; i < current.Length; i++)
            if (current[i] != next[i]) return false;
        return true;
    }

    private static int Take(ref double carry)
    {
        int whole = (int)carry;
        carry -= whole;
        return whole;
    }

    // --- RustyWorlds contracts ---

    double IBodyRules.Mends(ActorId who, Actor actor) => 0d;

    TrackId IHarmRules.Health => Health;
    bool IHarmRules.Protects(ActorId who, WorldsActorOrigin origin) => true;
    Fate IHarmRules.WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Down;
    void IHarmRules.FateChanged(in FateChange change, Actor actor) => _bodies.FateChanged(change, actor);

    void IActorMaker<ConditionState, string>.Make(ActorId who, Actor actor, WorldsActorOrigin origin, ConditionState? kept, string? notes)
    {
        actor.Add(FireActorBody);
        Condition.Give(actor, kept ?? new ConditionState(0, [], []), name => name == _zoneEffectKind.Name ? _zoneEffectKind : _bodyBurnEffectKind, []);
    }

    ConditionState? IActorMaker<ConditionState, string>.Read(ActorId who, Actor actor, WorldsActorOrigin origin) => Condition.Read(actor);
    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) => _bodies.CatchUp(who, actor, lapse);
}
