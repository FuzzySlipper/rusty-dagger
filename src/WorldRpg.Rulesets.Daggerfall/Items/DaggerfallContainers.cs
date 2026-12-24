using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Everything that holds items, over the session's one Engine store: gives a holder its inventory, reads it, and starts
/// the edits that move items between holders. The moves are Rusty Worlds'; this adds Daggerfall's owners, item details
/// and durable item identities.
/// </summary>
internal sealed class DaggerfallContainers(InventoryStore store, EntityDirectory entities,
    IReadOnlyDictionary<InventoryItemId, ItemDefinition> items, DaggerfallItemInstances instances)
{
    private readonly ItemContainers _containers = new(store, id => items[new InventoryItemId(id.Value)], new StackDetails(entities, instances));

    /// <summary>Gives a live entity an inventory with no capacity limit, which its <see cref="Container"/> may still set.</summary>
    internal void Register(EntityId owner)
    {
        if (!entities.Store.IsAlive(owner))
            throw new InvalidOperationException($"Inventory owner {owner.Value} is not a live Engine entity.");
        if (entities.Store.Has<InventoryComponent>(owner))
            throw new InvalidOperationException($"Inventory owner {owner.Value} already has an inventory component.");
        store.RegisterInventory(new InventoryState(owner));
        entities.Store.Add(owner, new InventoryComponent(store, owner));
    }

    internal EntityDirectory Entities => entities;

    internal InventoryView Read(EntityId owner) => store.View(owner);

    /// <summary>Starts a change to any number of holders, all of them registered. Nothing happens until it is published.</summary>
    internal DaggerfallContainerEdit Edit() => new(_containers.Edit(), store, entities, items, instances);

    /// <summary>Puts new items in one holder, all of them or, when it throws, none.</summary>
    internal void Add(EntityId owner, IEnumerable<DaggerfallNewItem> added)
    {
        using DaggerfallContainerEdit edit = Edit();
        foreach (DaggerfallNewItem item in added) edit.Add(owner, item);
        edit.Publish();
    }

    /// <summary>What Daggerfall knows about a stack, under the durable owner its container stands for.</summary>
    private sealed class StackDetails(EntityDirectory entities, DaggerfallItemInstances instances) : IItemDetails
    {
        public bool CanJoin(StackPlace moving, StackPlace onto) =>
            instances.RequireStack(Owner(moving), moving.Stack).IsStackCompatibleWith(instances.RequireStack(Owner(onto), onto.Stack));

        public void Carry(IReadOnlyList<(StackPlace From, StackPlace To)> made, IReadOnlyCollection<StackPlace> gone) => instances.Carry(
            [.. made.Select(stack => ((Owner(stack.From), stack.From.Stack), (Owner(stack.To), stack.To.Stack)))],
            [.. gone.Select(stack => (Owner(stack), stack.Stack))]);

        private DaggerfallItemOwner Owner(StackPlace stack) => DaggerfallItemOwnership.Of(entities, stack.Owner);
    }
}

/// <summary>
/// One change to any number of holders: Rusty Worlds' <see cref="ContainerEdit"/> with new items under durable
/// identities, and word to the quests and held effects once it has happened. A move goes whole or refuses the edit.
/// </summary>
internal sealed class DaggerfallContainerEdit(ContainerEdit edit, InventoryStore store, EntityDirectory entities,
    IReadOnlyDictionary<InventoryItemId, ItemDefinition> items, DaggerfallItemInstances instances) : IDisposable
{
    private readonly List<(ContainerMove Move, DaggerfallItemOwner From, DaggerfallItemOwner To)> _moves = [];
    private readonly List<(DaggerfallItemOwner Owner, DaggerfallNewItem Item)> _added = [];
    private readonly List<(DaggerfallItemOwner Owner, InventoryStackId Stack)> _ended = [];
    private bool _published;

    /// <summary>Why this edit won't publish, or None while it will.</summary>
    internal ContainerStop Refusal => edit.Refusal;

    internal ContainerMove MoveStack(Container from, Container to, InventoryStackId stack, ulong quantity, InventoryStackId? onto = null) =>
        Follow(edit.MoveStack(from, to, stack, quantity, WhenFull.RefuseAll, onto), from, to);

    internal ContainerMove MoveUnique(Container from, Container to, EntityId item) =>
        Follow(edit.MoveUnique(from, to, item, WhenFull.RefuseAll), from, to);

    internal ContainerMove MoveAll(Container from, Container to) => Follow(edit.MoveAll(from, to, WhenFull.RefuseAll), from, to);

    /// <summary>Moves what the player chose from a list of one holder's items.</summary>
    internal ContainerMove Move(Container from, Container to, InventoryContainerSelection selection) => selection.UniqueEntityId is ulong unique
        ? MoveUnique(from, to, new EntityId(unique))
        : MoveStack(from, to, selection.Stack!, selection.Quantity, selection.DestinationStack);

    /// <summary>Takes off everything a wearer has on, so that it can move or end in this edit.</summary>
    internal void TakeOffAll(EntityId wearer)
    {
        if (!store.TryGetEquipment(wearer, out EquipmentState? worn)) return;
        foreach (EntityId item in worn!.Assignments.Select(assignment => assignment.Item).Distinct().ToArray()) edit.Inventory.Unequip(wearer, item);
    }

    /// <summary>
    /// Puts a new item in a holder. Do this after the moves of the same edit: a new stack has no details yet for an
    /// arriving one to be compared with.
    /// </summary>
    internal void Add(EntityId owner, DaggerfallNewItem item)
    {
        ItemDefinition definition = items[new InventoryItemId(item.Metadata.ItemId)];
        DaggerfallItemOwner holder = DaggerfallItemOwnership.Of(entities, owner);
        item = item with { Metadata = (item.Metadata with { Owner = holder }).Validate() };
        if (item.Unique is { } identity)
        {
            if (instances.ContainsUnique(identity.Value)) throw new InvalidOperationException($"Unique item '{identity.Value}' is already placed.");
            EntityId entity = entities.CreateItemEntity(identity, new EntityTypeId(definition.Id.Value));
            _added.Add((holder, item));
            edit.Inventory.MaterializeUnique(new ItemState(entity, definition, DaggerfallEncumbrancePolicy.CapacityOverride(item.Metadata.WeightClassicUnits)), owner);
        }
        else
        {
            if (edit.Inventory.View(owner).Stacks.Any(stack => stack.Id == item.Stack))
                throw new InvalidOperationException($"Item stack '{item.Stack!.Value}' is already placed for {holder.Scope} {holder.Id}.");
            edit.Inventory.Grant(owner, definition, item.Stack!, item.Quantity);
            _added.Add((holder, item));
        }
    }

    /// <summary>Destroys everything a holder has. The caller retires the unique items returned once the edit is published.</summary>
    /// <param name="ended">Whether the items end here, which their quests are told of, or live on in what an unloaded site keeps.</param>
    internal IReadOnlyList<DurableIdentityReference> Empty(Container holder, bool ended)
    {
        if (ended)
        {
            DaggerfallItemOwner owner = DaggerfallItemOwnership.Of(entities, holder.Owner);
            _ended.AddRange(edit.Inventory.View(holder.Owner).Stacks.Select(stack => (owner, stack.Id)));
        }
        return [.. edit.Empty(holder).Select(entities.IdentityOf)];
    }

    /// <summary>Takes an empty holder's inventory out of the store. One that still holds something refuses the edit.</summary>
    internal void Remove(Container holder) => edit.Remove(holder);

    /// <summary>Destroys everything a holder has, as <see cref="Empty"/> does, and takes its inventory out of the store.</summary>
    internal IReadOnlyList<DurableIdentityReference> Retire(Container holder, bool ended)
    {
        IReadOnlyList<DurableIdentityReference> unique = Empty(holder, ended);
        edit.Remove(holder);
        return unique;
    }

    /// <summary>Makes every part happen, details included, then tells of it. False, and nothing changes, when any part was refused.</summary>
    internal bool Publish()
    {
        if (!edit.Publish()) return false;
        _published = true;
        foreach ((DaggerfallItemOwner owner, DaggerfallNewItem item) in _added)
        {
            if (item.Unique is { } identity) instances.RegisterUnique(identity.Value, item.Metadata);
            else instances.RegisterStack(owner, item.Stack!, item.Metadata);
        }
        foreach ((ContainerMove move, DaggerfallItemOwner from, DaggerfallItemOwner to) in _moves) instances.Moved(move, from, to, entities);
        foreach ((DaggerfallItemOwner owner, InventoryStackId stack) in _ended) instances.Ended(owner, stack);
        return true;
    }

    public void Dispose()
    {
        edit.Dispose();
        if (_published) return;
        foreach ((_, DaggerfallNewItem item) in _added)
            if (item.Unique is { } identity) entities.Destroy(identity);
    }

    private ContainerMove Follow(ContainerMove move, Container from, Container to)
    {
        if (move.Moved > 0) _moves.Add((move, DaggerfallItemOwnership.Of(entities, from.Owner), DaggerfallItemOwnership.Of(entities, to.Owner)));
        return move;
    }
}

/// <summary>
/// A holder of items with no limit of its own. A stack that is given no stack to join arrives under its own id, or not
/// at all when the holder already has that id.
/// </summary>
internal class DaggerfallContainer(EntityId owner) : Container(owner)
{
    public override IEnumerable<InventoryStackId> FillOrder(InventoryView contents, InventoryStack arriving) =>
        contents.Stacks.Any(stack => stack.Id == arriving.Id) ? [] : [arriving.Id];
}

/// <summary>The player's pack where what the player can carry counts. An overloaded player takes nothing, not even what weighs nothing.</summary>
internal sealed class DaggerfallPack(EntityId owner, DaggerfallEncumbrancePolicy encumbrance) : DaggerfallContainer(owner)
{
    public override bool Takes(ItemDefinition item) => encumbrance.Read().CanCarry;

    public override ulong? Limit(CapacityMetricId measure) => measure == DaggerfallEncumbrancePolicy.ClassicWeightMetric
        ? checked((ulong)encumbrance.Read().MaximumClassicUnits) : null;
}

/// <summary>An item that is about to exist in a holder: a stack under an id of its own there, or a unique item under its durable identity.</summary>
internal sealed record DaggerfallNewItem
{
    internal DaggerfallNewItem(DaggerfallItemInstanceMetadata metadata, InventoryStackId stack, ulong quantity) =>
        (Metadata, Stack, Quantity) = (metadata, stack, quantity);

    internal DaggerfallNewItem(DaggerfallItemInstanceMetadata metadata, DurableIdentityReference unique) =>
        (Metadata, Unique, Quantity) = (metadata, unique, 1);

    /// <summary>The items a save has for one holder, under the identities they had.</summary>
    internal static IEnumerable<DaggerfallNewItem> Of(DaggerfallStackSave[] stacks, DaggerfallUniqueSave[] uniqueItems) =>
    [
        .. stacks.Select(saved => new DaggerfallNewItem(DaggerfallItemInstanceMetadata.Restore(saved.ItemId, saved.Metadata),
            InventoryStackId.Parse(saved.StackId), saved.Quantity)),
        .. uniqueItems.Select(saved => new DaggerfallNewItem(DaggerfallItemInstanceMetadata.Restore(saved.ItemId, saved.Metadata),
            new DurableIdentityReference(DurableIdentityKind.Item, saved.EntityId))),
    ];

    internal DaggerfallItemInstanceMetadata Metadata { get; init; }
    internal InventoryStackId? Stack { get; }
    internal DurableIdentityReference? Unique { get; }
    internal ulong Quantity { get; }
}
