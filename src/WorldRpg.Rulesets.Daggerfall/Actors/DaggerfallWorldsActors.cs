using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Walking;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldsOrigin = RustyWorlds.Actors.ActorOrigin;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>Sparse runtime actor data kept in Rusty Worlds' <see cref="Ledger{TKept, TNotes}"/>.</summary>
internal sealed record DaggerfallWorldsActorKept(string? Side);

/// <summary>Optional note carried by Rusty Worlds' <see cref="Ledger{TKept, TNotes}"/> for a Daggerfall actor.</summary>
internal sealed record DaggerfallWorldsActorNote(string? Kind);

/// <summary>
/// Rusty Worlds <see cref="Ledger"/>, <see cref="Roster"/> and <see cref="Sides"/> bridge for Daggerfall actors
/// (DEC-14): owns unified actor presence (awake / asleep when far / away), side membership, and personal grudges
/// (forced hostility and pacification) so <see cref="Sides.Of"/> is the single authority for hostility and alliances.
/// </summary>
internal sealed class DaggerfallWorldsActors : IDisposable
{
    private const string ActivePlace = "active";
    private const string PlayerSide = "player-ally";

    private readonly EntityStore _store;
    private readonly Ledger<DaggerfallWorldsActorKept, DaggerfallWorldsActorNote> _ledger;
    private readonly Roster _roster;
    private readonly Sides _sides;
    private readonly DaggerfallCreatureFactionSet _factions;
    private readonly Dictionary<long, ActorId> _ids = [];
    private readonly Dictionary<long, string?> _syncedSides = [];
    private readonly HashSet<long> _sleeping = [];
    private double _now;

    internal DaggerfallWorldsActors(DaggerfallCreatureFactionSet factions)
    {
        _factions = factions ?? throw new ArgumentNullException(nameof(factions));
        _store = new EntityStore();
        _store.Register(EngineComponentTypes.Transform);
        _ledger = new Ledger<DaggerfallWorldsActorKept, DaggerfallWorldsActorNote>(new Maker());
        _roster = new Roster(_store, _ledger, new Rules(), _now);
        _sides = new Sides(_ledger, _roster, Between);
        // Ensure the player is always registered on the player-ally side.
        Sync(DaggerfallActorIdentity.PlayerEntityId, PlayerSide, Vector3.Zero, 0f);
    }

    internal Ledger Ledger => _ledger;
    internal Roster Roster => _roster;
    internal Sides Sides => _sides;

    /// <summary>Maps Daggerfall's 22 creature-family factions and player-ally onto Rusty Worlds <see cref="Attitude"/>.</summary>
    internal Attitude Between(string sideA, string sideB)
    {
        if (string.Equals(sideA, sideB, StringComparison.Ordinal))
            return Attitude.Friendly;
        DaggerfallCreatureFactionRelation relation = _factions.Relation(sideA, sideB);
        if (relation == DaggerfallCreatureFactionRelation.Ally)
            return Attitude.Friendly;
        if (relation == DaggerfallCreatureFactionRelation.Enemy)
            return Attitude.Hostile;
        if (string.Equals(sideB, PlayerSide, StringComparison.Ordinal) || string.Equals(sideA, PlayerSide, StringComparison.Ordinal))
            return Attitude.Hostile;
        return Attitude.Neutral;
    }

    /// <summary>Synchronizes a live Daggerfall actor's side, position, personal disposition grudge, and sleep state into Worlds' <see cref="Roster"/>.</summary>
    internal ActorId Sync(long durableId, string? side, Vector3 feet, float yaw,
        bool forcedHostile = false, bool pacified = false, bool sleeping = false)
    {
        string normalizedSide = string.IsNullOrWhiteSpace(side) ? "neutral" : side;
        if (!_ids.TryGetValue(durableId, out ActorId id))
        {
            WorldsOrigin origin = WorldsOrigin.Named($"dagger:{durableId}");
            id = _ledger.Know(origin);
            _ids[durableId] = id;
            _roster.Belong(ActivePlace, [new Placing(origin, new Spot(ActivePlace, feet, yaw))]);
            _roster.Step(_now);
        }
        else if (_roster.PresenceOf(id) == Presence.Away)
        {
            WorldsOrigin origin = _ledger.OriginOf(id);
            _roster.Belong(ActivePlace, [new Placing(origin, new Spot(ActivePlace, feet, yaw))]);
            _roster.Step(_now);
        }
        else
        {
            _roster.Walk(id, feet, yaw);
        }

        if (_roster.TryGet(id, out Actor? actor))
        {
            if (!_syncedSides.TryGetValue(durableId, out string? prior) || !string.Equals(prior, normalizedSide, StringComparison.Ordinal))
            {
                if (actor.Has<Side>()) actor.Replace(new Side(normalizedSide));
                else actor.Add(new Side(normalizedSide));
                _syncedSides[durableId] = normalizedSide;
            }
        }

        if (durableId != DaggerfallActorIdentity.PlayerEntityId && _ids.TryGetValue(DaggerfallActorIdentity.PlayerEntityId, out ActorId playerId))
        {
            Attitude? grudge = forcedHostile ? Attitude.Hostile : pacified ? Attitude.Friendly : null;
            _ledger.Hold(id, playerId, grudge);
        }

        if (durableId != DaggerfallActorIdentity.PlayerEntityId)
        {
            if (sleeping && _sleeping.Add(durableId))
            {
                _roster.Sleep(id);
                _roster.Step(_now);
            }
            else if (!sleeping && _sleeping.Remove(durableId))
            {
                _roster.Wake(id);
                _roster.Step(_now);
            }
        }
        return id;
    }

    /// <summary>Advances the Worlds roster clock by <paramref name="deltaSeconds"/>.</summary>
    internal void Step(double deltaSeconds)
    {
        if (deltaSeconds > 0d) _now += deltaSeconds;
        _roster.Step(_now);
    }

    /// <summary>Whether <paramref name="durableId"/> is currently asleep in Worlds' <see cref="Roster"/> (sleeping when far).</summary>
    internal bool IsAsleep(long durableId) =>
        _ids.TryGetValue(durableId, out ActorId id) && _roster.PresenceOf(id) == Presence.Asleep;

    /// <summary>Queries Rusty Worlds <see cref="Sides.Of"/> for the attitude of <paramref name="observerId"/> toward <paramref name="targetId"/>.</summary>
    internal Attitude AttitudeOf(long observerId, string? observerSide, long targetId, string? targetSide,
        bool observerForcedHostile = false, bool observerPacified = false)
    {
        ActorId who = Sync(observerId, observerSide, Vector3.Zero, 0f, observerForcedHostile, observerPacified);
        ActorId toward = Sync(targetId, targetSide, Vector3.Zero, 0f);
        return _sides.Of(who, toward);
    }

    /// <summary>Whether <paramref name="observerId"/> is hostile to <paramref name="targetId"/> under Worlds <see cref="Sides"/>.</summary>
    internal bool AreHostile(long observerId, string? observerSide, long targetId, string? targetSide,
        bool observerForcedHostile = false, bool observerPacified = false) =>
        AttitudeOf(observerId, observerSide, targetId, targetSide, observerForcedHostile, observerPacified) == Attitude.Hostile;

    /// <summary>Whether <paramref name="observerId"/> and <paramref name="targetId"/> are allies under Worlds <see cref="Sides"/>.</summary>
    internal bool AreAllies(long observerId, string? observerSide, long targetId, string? targetSide) =>
        AttitudeOf(observerId, observerSide, targetId, targetSide) == Attitude.Friendly;

    /// <summary>Whether two teams are hostile for quest infighting (any distinct non-allied teams, respecting pacification toward player-ally).</summary>
    internal bool AreInfightingHostile(long observerId, string? observerSide, long targetId, string? targetSide, bool observerPacified)
    {
        if (string.Equals(observerSide, targetSide, StringComparison.Ordinal)) return false;
        if (string.Equals(targetSide, PlayerSide, StringComparison.Ordinal) && observerPacified) return false;
        return !AreAllies(observerId, observerSide, targetId, targetSide);
    }

    /// <summary>Removes an actor from the active Worlds roster when it leaves the scene.</summary>
    internal void Leave(long durableId)
    {
        if (durableId == DaggerfallActorIdentity.PlayerEntityId) return;
        _sleeping.Remove(durableId);
        _syncedSides.Remove(durableId);
        if (_ids.TryGetValue(durableId, out ActorId id))
        {
            _roster.Leave(id);
            _roster.Step(_now);
        }
    }

    /// <summary>Leaves all non-player actors when changing scenes.</summary>
    internal void ClearActive()
    {
        _sleeping.Clear();
        foreach (long id in _ids.Keys.Where(k => k != DaggerfallActorIdentity.PlayerEntityId).ToArray())
        {
            _syncedSides.Remove(id);
            _roster.Leave(_ids[id]);
        }
        _roster.Step(_now);
    }

    public void Dispose() => _store.Dispose();

    private sealed class Maker : IActorMaker<DaggerfallWorldsActorKept, DaggerfallWorldsActorNote>
    {
        public void Make(ActorId who, Actor actor, WorldsOrigin origin, DaggerfallWorldsActorKept? kept, DaggerfallWorldsActorNote? notes)
        {
            actor.Add(new Body(new BodySize(0.45f, 1.8f)));
            if (kept?.Side is { Length: > 0 } side) actor.Add(new Side(side));
        }

        public DaggerfallWorldsActorKept? Read(ActorId who, Actor actor, WorldsOrigin origin) =>
            actor.TryGet(out Side? side) ? new DaggerfallWorldsActorKept(side.Name) : null;
    }

    private sealed class Rules : IRosterRules
    {
        public Ground GroundAt(in Spot spot) => Ground.Ready;
        public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
        public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    }
}
