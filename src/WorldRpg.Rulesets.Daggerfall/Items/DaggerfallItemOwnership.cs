using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The Engine type of every Daggerfall item container that is not an actor's own inventory. A container's type
/// says which <see cref="DaggerfallItemOwner"/> scope its items belong to, so the types sit beside the owner.
/// </summary>
internal static class DaggerfallItemContainers
{
    internal static readonly EntityTypeId Corpse = new("daggerfall.corpse");
    internal static readonly EntityTypeId Ground = new("daggerfall.ground-container");
    internal static readonly EntityTypeId Wagon = new("daggerfall.wagon-container");
    internal static readonly EntityTypeId Property = new("daggerfall.property-container");
    internal static readonly EntityTypeId Merchant = new("daggerfall.merchant-container");
    internal static readonly EntityTypeId RepairCustody = new("daggerfall.repair-custody");
    internal static readonly EntityTypeId QuestCustody = new("daggerfall.quest-custody");
}

/// <summary>On a corpse's container: the actor whose body it is, which its items belong to.</summary>
internal sealed record DaggerfallCorpseOf(long ActorId);

/// <summary>
/// Who holds an item, both ways: the live inventory a durable owner stands for, and the durable owner a container
/// stands for. Every Daggerfall container is created with its owner's type and an identity whose value is the owner's
/// id. A corpse's items belong to its actor instead, which its container names in <see cref="DaggerfallCorpseOf"/>;
/// <paramref name="corpseContainer"/> reads the container for a corpse's actor id.
/// </summary>
internal sealed class DaggerfallItemOwnership(ActorsState actors, InventoryStore store, Func<long, EntityId> corpseContainer)
{
    /// <summary>The live inventory entity that holds <paramref name="owner"/>'s items.</summary>
    internal EntityId Entity(DaggerfallItemOwner owner) => owner.Scope switch
    {
        "player" => actors.Player.Actor.Entity,
        "actor" => actors.Get(owner.Id).Actor.Entity,
        "corpse" => corpseContainer(owner.Id),
        "ground" or "wagon" or "property" or "quest" => actors.Entities.Resolve(new(DurableIdentityKind.Container, checked((ulong)owner.Id))),
        _ => throw new InvalidOperationException($"No live inventory owner for {owner.Scope}."),
    };

    /// <summary>
    /// Who holds a resident unique item, read from the Engine: the item's container, then the durable owner that
    /// container stands for. An item no live container holds answers nothing, and its stored owner stands.
    /// </summary>
    internal DaggerfallItemOwner? ResidentOwner(ulong itemId) =>
        actors.Entities.TryResolve(new DurableIdentityReference(DurableIdentityKind.Item, itemId), out EntityId item)
            && store.TryGetContainer(item, out EntityId container) ? Find(actors.Entities, container) : null;

    /// <summary>The durable owner a live container stands for.</summary>
    internal static DaggerfallItemOwner Of(EntityDirectory entities, EntityId container) => Find(entities, container)
        ?? throw new InvalidOperationException($"Entity {container.Value} stands for no Daggerfall item owner.");

    private static DaggerfallItemOwner? Find(EntityDirectory entities, EntityId container)
    {
        if (!entities.Store.TryGet(container, out DurableEntityIdentity? held)) return null;
        long id = checked((long)held.Identity.Value);
        if (held.Identity.Kind == DurableIdentityKind.Actor)
            return id == DaggerfallActorIdentity.PlayerEntityId ? DaggerfallItemOwner.Player : DaggerfallItemOwner.Actor(id);
        if (held.Identity.Kind != DurableIdentityKind.Container) return null;
        EntityTypeId type = entities.Store.GetTypeId(container);
        if (type == DaggerfallItemContainers.Corpse) return DaggerfallItemOwner.Corpse(entities.Store.Get<DaggerfallCorpseOf>(container).ActorId);
        if (type == DaggerfallItemContainers.Ground) return DaggerfallItemOwner.Ground(id);
        if (type == DaggerfallItemContainers.Wagon) return DaggerfallItemOwner.Wagon(id);
        if (type == DaggerfallItemContainers.Property) return DaggerfallItemOwner.Property(id);
        if (type == DaggerfallItemContainers.Merchant) return DaggerfallItemOwner.Merchant(id);
        if (type == DaggerfallItemContainers.RepairCustody) return DaggerfallItemOwner.RepairCustody(id);
        if (type == DaggerfallItemContainers.QuestCustody) return DaggerfallItemOwner.Quest(id);
        return null;
    }
}
