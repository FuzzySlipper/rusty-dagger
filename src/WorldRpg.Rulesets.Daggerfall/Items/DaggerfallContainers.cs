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

    /// <summary>Underlying Rusty Worlds <see cref="ItemContainers"/> store for shared pack presentation and edits.</summary>
    internal ItemContainers Inner => _containers;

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

    /// <summary>Makes a live, empty holder under an identity that is already issued.</summary>
    internal EntityId Create(DurableIdentityReference identity, EntityTypeId kind)
    {
        EntityId owner = entities.Create(identity, kind);
        Register(owner);
        return owner;
    }

    /// <summary>Takes an empty holder out of play; its identity stays issued. Throws for one that still holds something.</summary>
    internal void Destroy(DurableIdentityReference identity)
    {
        using DaggerfallContainerEdit edit = Edit();
        edit.Remove(new DaggerfallContainer(entities.Resolve(identity)));
        if (!edit.Publish()) throw new InvalidOperationException($"Container {identity.Value} could not be removed: {edit.Refusal}.");
        entities.Destroy(identity);
    }

    internal EntityDirectory Entities => entities;

    internal InventoryView Read(EntityId owner) => store.View(owner);

    /// <summary>Whether <paramref name="item"/> is currently equipped by <paramref name="wearer"/>.</summary>
    internal bool IsEquipped(EntityId wearer, EntityId item) =>
        store.TryGetEquipment(wearer, out EquipmentState? worn) && worn!.Assignments.Any(assignment => assignment.Item == item);

    /// <summary>What a save keeps of a holder's items, which <see cref="DaggerfallNewItem.Of"/> reads back.</summary>
    internal DaggerfallInventorySave Capture(EntityId owner)
    {
        var (stacks, uniqueItems) = DaggerfallInventorySaveBoundary.CaptureContents(Read(owner), DaggerfallItemOwnership.Of(entities, owner), instances, entities);
        return new(stacks, uniqueItems, []);
    }

    /// <summary>Starts a change to any number of holders, all of them registered. Nothing happens until it is published.</summary>
    /// <param name="byQuest">Whether a quest moves its own items, which it isn't told of as the player's doing.</param>
    internal DaggerfallContainerEdit Edit(bool byQuest = false) => new(_containers.Edit(), store, entities, items, instances, byQuest);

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
        public bool CanJoin(DetailsSource moving, DetailsSource onto) => Of(moving).IsStackCompatibleWith(Of(onto));

        public void Carry(IReadOnlyList<(DetailsSource From, StackPlace To)> made, IReadOnlyCollection<StackPlace> gone) => instances.Carry(
            [.. made.Select(stack => (Held(Existing(stack.From)), Held(stack.To)))], [.. gone.Select(Held)]);

        private DaggerfallItemInstanceMetadata Of(DetailsSource source)
        {
            (DaggerfallItemOwner owner, InventoryStackId stack) = Held(Existing(source));
            return instances.RequireStack(owner, stack);
        }

        private (DaggerfallItemOwner Owner, InventoryStackId Stack) Held(StackPlace stack) => (DaggerfallItemOwnership.Of(entities, stack.Owner), stack.Stack);

        /// <summary>The stack the details come from. New items never come this way: <see cref="DaggerfallContainerEdit.Add"/> puts them in.</summary>
        private static StackPlace Existing(DetailsSource source) =>
            source.Stack ?? throw new InvalidOperationException("New items go in through DaggerfallContainerEdit.Add, which registers their details.");
    }
}

/// <summary>
/// One change to any number of holders: Rusty Worlds' <see cref="ContainerEdit"/> with new items under durable
/// identities, and word to the quests and held effects once it has happened. A move goes whole or refuses the edit.
/// </summary>
internal sealed class DaggerfallContainerEdit(ContainerEdit edit, InventoryStore store, EntityDirectory entities,
    IReadOnlyDictionary<InventoryItemId, ItemDefinition> items, DaggerfallItemInstances instances, bool byQuest) : IDisposable
{
    private readonly List<(ContainerMove Move, DaggerfallItemOwner From, DaggerfallItemOwner To)> _moves = [];
    private readonly List<(DaggerfallItemOwner Owner, DaggerfallNewItem Item)> _added = [];
    private readonly List<(DaggerfallItemOwner Owner, InventoryStackId Stack)> _ended = [];
    private readonly List<DurableIdentityReference> _destroyed = [];
    private bool _published;

    /// <summary>Why this edit won't publish, or None while it will.</summary>
    internal ContainerStop Refusal => edit.Refusal;

    internal ContainerMove MoveStack(Container from, Container to, InventoryStackId stack, ulong quantity, InventoryStackId? onto = null) =>
        Follow(edit.MoveStack(from, to, stack, quantity, WhenFull.RefuseAll, onto), from, to);

    internal ContainerMove MoveUnique(Container from, Container to, EntityId item) =>
        Follow(edit.MoveUnique(from, to, item, WhenFull.RefuseAll), from, to);

    internal ContainerMove MoveAll(Container from, Container to) => Follow(edit.MoveAll(from, to, WhenFull.RefuseAll), from, to);

    /// <summary>Moves what the player chose from a list of one holder's items.</summary>
    internal ContainerMove Move(Container from, Container to, DaggerfallContainerSelection selection) => selection.UniqueEntityId is ulong unique
        ? MoveUnique(from, to, new EntityId(unique))
        : MoveStack(from, to, selection.Stack!, selection.Quantity, selection.DestinationStack);

    /// <summary>Takes off everything a wearer has on, so that it can move or end in this edit.</summary>
    internal void TakeOffAll(EntityId wearer)
    {
        if (Refusal != ContainerStop.None || !store.TryGetEquipment(wearer, out EquipmentState? worn)) return;
        foreach (EntityId item in worn!.Assignments.Select(assignment => assignment.Item).Distinct().ToArray()) edit.Inventory.Unequip(wearer, item);
    }

    /// <summary>Takes one item off a wearer who has it on, so that it can move or end in this edit.</summary>
    internal void TakeOff(EntityId wearer, EntityId item)
    {
        if (Refusal == ContainerStop.None && store.TryGetEquipment(wearer, out EquipmentState? worn) && worn!.Assignments.Any(assignment => assignment.Item == item))
            edit.Inventory.Unequip(wearer, item);
    }

    /// <summary>
    /// Puts a new item in a holder. Do this after the moves of the same edit: a new stack has no details yet for an
    /// arriving one to be compared with.
    /// </summary>
    /// <param name="join">Whether a stack the holder already has under that id takes this one in. It throws when the two differ.</param>
    internal void Add(EntityId owner, DaggerfallNewItem item, bool join = false)
    {
        if (Refusal != ContainerStop.None) return;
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
            bool held = edit.Inventory.View(owner).Stacks.Any(stack => stack.Id == item.Stack);
            if (held && !(join && Details(holder, item.Stack!).IsStackCompatibleWith(item.Metadata)))
                throw new InvalidOperationException($"Item stack '{item.Stack!.Value}' is already placed for {holder.Scope} {holder.Id}.");
            edit.Inventory.Grant(owner, definition, item.Stack!, item.Quantity);
            if (!held) _added.Add((holder, item));
        }
    }

    /// <summary>Gives a unique item a weight of its own, or with null its definition's.</summary>
    internal void SetWeight(EntityId item, ulong? classicUnits)
    {
        if (Refusal == ContainerStop.None) edit.Inventory.SetCapacityCosts(item, DaggerfallEncumbrancePolicy.CapacityOverride(classicUnits));
    }

    /// <summary>Uses up some of one stack. Refuses the edit when it holds fewer.</summary>
    internal void UseStack(EntityId holder, InventoryStack stack, ulong quantity)
    {
        DaggerfallContainer from = new(holder);
        Use(from, () => edit.UseStack(from, stack.Id, quantity));
    }

    /// <summary>Uses up a number of one kind of item, in the order the holder gives them up. Refuses the edit when it has fewer.</summary>
    internal void Use(Container from, ItemDefinitionId item, ulong quantity) => Use(from, () => edit.Use(from, item, quantity));

    /// <summary>Uses something up, and notes which stacks ended with it.</summary>
    private void Use(Container from, Func<bool> use)
    {
        if (Refusal != ContainerStop.None) return;
        InventoryStackId[] before = Stacks(from);
        if (!use()) return;
        DaggerfallItemOwner owner = DaggerfallItemOwnership.Of(entities, from.Owner);
        _ended.AddRange(before.Except(Stacks(from)).Select(stack => (owner, stack)));
    }

    /// <summary>Destroys one unique item. Its durable identity stays issued until the caller retires it.</summary>
    internal DurableIdentityReference Destroy(EntityId item)
    {
        DurableIdentityReference identity = entities.IdentityOf(item);
        if (Refusal != ContainerStop.None) return identity;
        edit.Inventory.DestroyUnique(item);
        _destroyed.Add(identity);
        return identity;
    }

    /// <summary>
    /// Destroys everything a holder has. Returns the unique items, whose durable identities stay issued: when they really
    /// end, the caller retires those too.
    /// </summary>
    /// <param name="ended">Whether the items end here, which their quests are told of, or live on in what an unloaded site keeps.</param>
    internal IReadOnlyList<DurableIdentityReference> Empty(Container holder, bool ended)
    {
        if (Refusal != ContainerStop.None) return [];
        if (ended)
        {
            DaggerfallItemOwner owner = DaggerfallItemOwnership.Of(entities, holder.Owner);
            _ended.AddRange(Stacks(holder).Select(stack => (owner, stack)));
        }
        DurableIdentityReference[] unique = [.. edit.Empty(holder).Select(entities.IdentityOf)];
        _destroyed.AddRange(unique);
        return unique;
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
        foreach ((ContainerMove move, DaggerfallItemOwner from, DaggerfallItemOwner to) in _moves) instances.Moved(move, from, to, entities, byQuest);
        foreach ((DaggerfallItemOwner owner, InventoryStackId stack) in _ended) instances.Ended(owner, stack);
        foreach (DurableIdentityReference item in _destroyed)
        {
            instances.RemoveUnique(item.Value);
            entities.Destroy(item);
        }
        return true;
    }

    public void Dispose()
    {
        edit.Dispose();
        if (_published) return;
        foreach ((_, DaggerfallNewItem item) in _added)
            if (item.Unique is { } identity) entities.Destroy(identity);
    }

    /// <summary>What a stack is. One that arrived in this edit still has its details where it came from.</summary>
    private DaggerfallItemInstanceMetadata Details(DaggerfallItemOwner holder, InventoryStackId stack)
    {
        foreach ((ContainerMove move, DaggerfallItemOwner from, DaggerfallItemOwner to) in Enumerable.Reverse(_moves))
            if (to == holder && move.Stacks.Any(moved => moved.To == stack))
                (holder, stack) = (from, move.Stacks.First(moved => moved.To == stack).From);
        return instances.RequireStack(holder, stack);
    }

    private InventoryStackId[] Stacks(Container holder) => [.. edit.Inventory.View(holder.Owner).Stacks.Select(stack => stack.Id)];

    private ContainerMove Follow(ContainerMove move, Container from, Container to)
    {
        if (move.Moved > 0) _moves.Add((move, DaggerfallItemOwnership.Of(entities, from.Owner), DaggerfallItemOwnership.Of(entities, to.Owner)));
        return move;
    }
}

/// <summary>A holder of items with no limit of its own.</summary>
/// <param name="arrivals">
/// What the ids of arriving stacks begin with. A stack then joins the first one like it, by id, and gets such an id of its
/// own when there is none. Without this it arrives under the id it has, or not at all when the holder already has that id.
/// </param>
internal class DaggerfallContainer(EntityId owner, string? arrivals = null) : Container(owner)
{
    public override IEnumerable<InventoryStackId> FillOrder(InventoryView contents, InventoryStack arriving)
    {
        if (arrivals is null) return contents.Stacks.Any(stack => stack.Id == arriving.Id) ? [] : [arriving.Id];
        string id = $"{arrivals}.{arriving.Id.Value}", free = id;
        for (int copy = 2; contents.Stacks.Any(stack => stack.Id.Value == free); copy++) free = $"{id}.{copy}";
        return [.. contents.Stacks.Where(stack => stack.Definition == arriving.Definition).Select(stack => stack.Id)
            .OrderBy(stack => stack.Value, StringComparer.Ordinal), InventoryStackId.Parse(free)];
    }
}

/// <summary>The player's pack where what the player can carry counts. An overloaded player takes nothing, not even what weighs nothing.</summary>
internal sealed class DaggerfallPack(EntityId owner, DaggerfallEncumbrancePolicy encumbrance, string? arrivals = null) : DaggerfallContainer(owner, arrivals)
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
