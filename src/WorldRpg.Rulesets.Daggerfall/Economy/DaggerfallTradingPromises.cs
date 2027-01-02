using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Trading;
using RustyWorlds.Walking;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Shared Rusty Worlds <see cref="Promises"/> and <see cref="Ownership"/> factory for Daggerfall trade
/// commitments (regional bank loans and merchant repair custody; DEC-14).
/// </summary>
internal static class DaggerfallTradingPromises
{
    private sealed class EmptyMaker : IActorMaker<object, object>
    {
        public void Make(ActorId who, Actor actor, WorldsActorOrigin origin, object? kept, object? notes) { }
        public object? Read(ActorId who, Actor actor, WorldsActorOrigin origin) => null;
    }

    private sealed class EmptyRosterRules : IRosterRules
    {
        public Ground GroundAt(in Spot spot) => default;
        public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
        public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    }

    private sealed class TradeOwnerRules : IOwnerRules
    {
        public Owner Around(string thing, in Spot began) => Owner.Nobody;
        public Leave May(in Asking asking, Verb verb, in Owner owner) => Leave.Free;
        public bool IsOf(ActorId who, string group) => false;
        public Owner? After(in Owner gone) => null;
        public string Says(in Owner owner) => owner.Group ?? "someone";
    }

    /// <summary>Creates a standalone Rusty Worlds <see cref="Promises"/> ledger backed by Worlds <see cref="Ownership"/>.</summary>
    internal static Promises Create(IPromiseRules rules)
    {
        EntityStore store = new();
        Things things = new(store, new EmptyRosterRules(), _ => { });
        Ledger<object, object> ledger = new(new EmptyMaker());
        Ownership ownership = new(things, ledger, new ItemMarks(), new TradeOwnerRules());
        return new Promises(rules, ownership);
    }
}
