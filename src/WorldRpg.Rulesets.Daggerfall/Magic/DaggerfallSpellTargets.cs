using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Walking;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Whom a spell can reach: the actors that take part in spells (every gameplay-active actor but a static NPC), the
/// actor a cast resolves to, its magic profile, and the eligible actors within a blast radius of a point, powered by
/// Rusty Worlds <see cref="Blasts"/> (uniform reach with wall occlusion via <see cref="Barriers"/>) and Engine
/// perception for non-blast distance queries.
/// </summary>
/// <param name="gameplayActive">Whether an actor takes part in play now.</param>
/// <param name="definitionOf">A site actor's definition, when it has one.</param>
/// <param name="positions">Where the player and every gameplay-active actor stand now.</param>
/// <param name="queryVisibility">The Engine's perception query.</param>
internal sealed class DaggerfallSpellTargets : IRosterRules, IActorMaker<string, string>, IHarmRules, IStrikeRules, IBlastRules
{
    private const string Place = "daggerfall-blasts";
    private const float BlastBodyRadius = .001f;
    private const float BlastBodyHeight = 1.8f;
    private static readonly BodySize BlastBody = new(BlastBodyRadius, BlastBodyHeight);
    private static readonly TrackId HealthTrack = TrackId.Parse(DaggerfallMechanicsIds.Health.Value);

    private readonly DaggerfallDefinitions _definitions;
    private readonly ActorsState _actors;
    private readonly DaggerfallCharacterState _character;
    private readonly DaggerfallEffects _effects;
    private readonly SpatialMovementSystem? _spatial;
    private readonly Func<long, bool> _gameplayActive;
    private readonly Func<long, DaggerfallActorDefinition?> _definitionOf;
    private readonly Func<IReadOnlyDictionary<long, WorldPoint>> _positions;
    private readonly Func<PerceptionQueryRequest, PerceptionReadoutResult> _queryVisibility;

    private readonly EntityStore _blastStore = new();
    private readonly Ledger<string, string> _ledger;
    private readonly Roster _roster;
    private readonly Harm _harm;
    private SpatialSession? _barriersSession;
    private Strikes? _strikes;
    private Blasts? _blasts;
    private readonly Dictionary<long, ActorId> _byDaggerId = [];
    private readonly Dictionary<ActorId, long> _byWorldId = [];
    private readonly List<long> _blastHits = [];

    private long? _activeCaster;
    private bool _activeExcludeCaster;
    private bool _activeExclusive;
    private double _activeRadius;
    private Vector3 _activeCenter;
    private Func<long, bool>? _activePasses;
    private IReadOnlyDictionary<long, WorldPoint>? _activePositions;

    internal DaggerfallSpellTargets(DaggerfallDefinitions definitions, ActorsState actors, DaggerfallCharacterState character,
        DaggerfallEffects effects, SpatialMovementSystem? spatial, Func<long, bool> gameplayActive,
        Func<long, DaggerfallActorDefinition?> definitionOf, Func<IReadOnlyDictionary<long, WorldPoint>> positions,
        Func<PerceptionQueryRequest, PerceptionReadoutResult> queryVisibility)
    {
        _definitions = definitions;
        _actors = actors;
        _character = character;
        _effects = effects;
        _spatial = spatial;
        _gameplayActive = gameplayActive;
        _definitionOf = definitionOf;
        _positions = positions;
        _queryVisibility = queryVisibility;

        _blastStore.Register(EngineComponentTypes.Transform);
        _ledger = new Ledger<string, string>(this);
        _roster = new Roster(_blastStore, _ledger, this);
        _harm = new Harm(_ledger, _roster, this);
        EnsureBlasts();
    }

    internal Blasts? Blasts
    {
        get
        {
            EnsureBlasts();
            return _blasts;
        }
    }

    private void EnsureBlasts()
    {
        if (_spatial is null) return;
        if (_blasts is not null && ReferenceEquals(_barriersSession, _spatial.Session)) return;
        _barriersSession = _spatial.Session;
        _strikes = new Strikes(_ledger, _roster, _harm, new Barriers(_spatial.Spatial, _spatial.Session), this);
        _blasts = new Blasts(_strikes, this);
    }

    internal DaggerfallMagicTargetProfile MagicProfile(long id) => DaggerfallMagicProfiles.Create(
        (CastActor(id) ?? throw new ArgumentException($"Casting actor {id} is unavailable.")).Get<StatsComponent>(),
        _definitionOf(id), id == _actors.Player.DurableId ? _character : null,
        _definitions, _effects.MagicDefenseFor(id));

    internal Actor? CastActor(long id) => id == _actors.Player.DurableId ? _actors.Player.Actor
        : IsEligible(id) && _actors.TryGet(id, out ActorState actor) ? actor.Actor : null;

    internal bool IsEligible(long id) =>
        _gameplayActive(id)
        && (_actors.TryGet(id, out ActorState target) && target.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm)
            ? harm.CanBeAffectedBySpells
            : _definitionOf(id)?.Kind != DaggerfallActorKinds.StaticNpc);

    /// <summary>
    /// The eligible actors within a blast radius of <paramref name="center"/>, by id, evaluated through Rusty Worlds
    /// <see cref="Blasts"/> (uniform reach with wall occlusion via <see cref="Barriers"/> and sparing rules).
    /// </summary>
    /// <param name="caster">Whose spell it is; null for sourceless traps.</param>
    /// <param name="passes">Whom the spell goes through.</param>
    internal long[] Area(long? caster, Vector3 center, bool excludeCaster, double radius = 4d, bool exclusive = false, Func<long, bool>? passes = null)
    {
        if (radius <= 0d || !double.IsFinite(radius)) return [];
        IReadOnlyDictionary<long, WorldPoint> live = _positions();
        SyncBlastRoster(live);

        _blastHits.Clear();
        _activeCaster = caster;
        _activeExcludeCaster = excludeCaster;
        _activeExclusive = exclusive;
        _activeRadius = radius;
        _activeCenter = center;
        _activePasses = passes;
        _activePositions = live;
        try
        {
            EnsureBlasts();
            if (_blasts is null)
            {
                foreach ((long id, WorldPoint point) in live)
                {
                    if ((excludeCaster && id == caster) || !IsEligible(id) || passes?.Invoke(id) == true) continue;
                    double d = Vector3.Distance(center, point.ToVector());
                    if (exclusive ? d < radius : d <= radius) _blastHits.Add(id);
                }
            }
            else
            {
                ActorId? by = caster is long cid && _byDaggerId.TryGetValue(cid, out ActorId wid) ? wid : null;
                Charge charge = new(new Attack("spell-blast", (float)radius, 0f, 0f) { As = Reaching.Blow }) { Even = true };
                _blasts.GoesOff(new Burst(charge, Place, center, by));
            }
            _blastHits.Sort();
            return [.. _blastHits];
        }
        finally
        {
            _activePasses = null;
            _activePositions = null;
        }
    }

    /// <summary>Engine supplies current distances; callers decide strict range and target eligibility without a second spatial index.</summary>
    internal Dictionary<long, double> Nearby(long observer, Vector3 center,
        IEnumerable<KeyValuePair<long, WorldPoint>> candidatePositions, double radius, bool exclusive)
    {
        var candidates = candidatePositions.Select(pair => new PerceptionTarget(checked((ulong)pair.Key), pair.Value.ToVector())).ToArray();
        if (candidates.Length == 0) return [];
        PerceptionQueryRequest request = new(_spatial?.Session!,
            new[] { new PerceptionObserver(checked((ulong)observer), center, Vector3.UnitZ, radius, -1d, 1d) }, candidates,
            ReadOnlyMemory<SpatialEntityCollider>.Empty, 0, 64);
        Dictionary<long, double> contacts = [];
        PerceptionReadoutResult receipt;
        do
        {
            receipt = _queryVisibility(request);
            // Classic detection radii do not test line of sight.
            foreach (var pair in receipt.Pairs.ToArray())
                if (exclusive ? pair.Distance < radius : pair.Distance <= radius) contacts[checked((long)pair.Target)] = pair.Distance;
            if (receipt.HasNextPairCursor) request = request with { PairCursor = receipt.NextPairCursor };
        } while (receipt.HasNextPairCursor);
        return contacts;
    }

    internal static bool ValidDirection(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y)
        && float.IsFinite(value.Z) && value.LengthSquared() > .000001f;

    private void SyncBlastRoster(IReadOnlyDictionary<long, WorldPoint> live)
    {
        bool added = false;
        foreach ((long id, WorldPoint point) in live)
        {
            if (!_byDaggerId.ContainsKey(id))
            {
                WorldsActorOrigin origin = WorldsActorOrigin.Seeded(Place, id.ToString(CultureInfo.InvariantCulture));
                ActorId actorId = _ledger.Know(origin);
                _byDaggerId[id] = actorId;
                _byWorldId[actorId] = id;
                added = true;
            }
        }
        if (added)
        {
            List<Placing> placings = new(_byDaggerId.Count);
            foreach ((long id, _) in _byDaggerId)
            {
                Vector3 feet = live.TryGetValue(id, out WorldPoint point)
                    ? point.ToVector()
                    : new Vector3(1e6f, 0f, 1e6f);
                placings.Add(new Placing(WorldsActorOrigin.Seeded(Place, id.ToString(CultureInfo.InvariantCulture)), new Spot(Place, feet)));
            }
            _roster.Belong(Place, placings);
            _roster.Step(0d);
        }
        foreach ((long id, ActorId actorId) in _byDaggerId)
        {
            if (_roster.PresenceOf(actorId) == Presence.Away) continue;
            Vector3 feet = live.TryGetValue(id, out WorldPoint point)
                ? point.ToVector()
                : new Vector3(1e6f, 0f, 1e6f);
            _roster.Walk(actorId, feet, 0f);
        }
        _roster.Step(0d);
    }

    // --- RustyWorlds Blasts / Strikes / Harm / Roster contracts ---

    bool IBlastRules.Spares(in Burst blast, ActorId met)
    {
        if (!_byWorldId.TryGetValue(met, out long id)) return true;
        if (!IsEligible(id)) return true;
        if (_activeExcludeCaster && _activeCaster is long source && id == source) return true;
        if (_activePasses?.Invoke(id) == true) return true;
        return false;
    }

    Blow? IBlastRules.BlowOf(in Burst blast, ActorId met, float share, out string? why)
    {
        why = null;
        return null;
    }

    void IBlastRules.WentOff(in Burst blast, ReadOnlySpan<BurstMet> met)
    {
        foreach (BurstMet one in met)
        {
            if (one is not { Who: ActorId who, Share: > 0, Spared: false }) continue;
            if (!_byWorldId.TryGetValue(who, out long id)) continue;
            if (_activePositions is not null && _activePositions.TryGetValue(id, out WorldPoint pos))
            {
                double dist = Vector3.Distance(_activeCenter, pos.ToVector());
                if (_activeExclusive ? dist >= _activeRadius : dist > _activeRadius) continue;
            }
            _blastHits.Add(id);
        }
    }

    Attack? IStrikeRules.AttackOf(ActorId who, Actor actor, string deed, out string? why) { why = null; return null; }
    Blow? IStrikeRules.BlowOf(ActorId who, Attack attack, ActorId met, out string? why) { why = null; return null; }
    bool IStrikeRules.Spares(ActorId who, ActorId met) => false;

    TrackId IHarmRules.Health => HealthTrack;
    bool IHarmRules.Protects(ActorId who, WorldsActorOrigin origin) => true;
    Fate IHarmRules.WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Down;
    void IHarmRules.FateChanged(in FateChange change, Actor actor) { }

    void IActorMaker<string, string>.Make(ActorId who, Actor actor, WorldsActorOrigin origin, string? kept, string? notes) => actor.Add(new Body(BlastBody));
    string? IActorMaker<string, string>.Read(ActorId who, Actor actor, WorldsActorOrigin origin) => null;
    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
}
