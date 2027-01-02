using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;

namespace WorldRpg.Rulesets.Daggerfall;

internal enum DaggerfallQuestItemResult { Changed, AlreadyCarried, NotCarried, Unavailable }
internal sealed record DaggerfallQuestCustodySave(string InstanceId, long Id, DaggerfallInventorySave Inventory);
internal sealed record DaggerfallQuestCustody(string InstanceId, long Id, EntityId Owner);

/// <summary>Retains taken quest items in actual Engine inventories for identity-preserving reoffers.</summary>
internal sealed class DaggerfallQuestItems(DaggerfallQuestInstances quests, DaggerfallContainers containers, MechanicsEquipmentCoordinator equipmentCoordinator,
    DaggerfallItemInstances itemInstances, Func<ulong, bool> receiveGold, Action refreshHeldPowers, DurableIdentityAllocator identities,
    DaggerfallUniqueItemAllocator uniqueItems, Func<DaggerfallItemOwner, EntityId> ownerEntity, DaggerfallEquipmentMoves equipmentMoves)
{
    private readonly Dictionary<string, DaggerfallQuestCustody> _custody = new(StringComparer.Ordinal);
    internal IEnumerable<DaggerfallQuestCustody> Custody => _custody.Values;

    private static string Symbol(string symbol) => DaggerfallQuestInstanceSave.Canonical(symbol, "quest item");
    private static DaggerfallQuestResourceState Resource(DaggerfallQuestRuntimeInstance instance, string symbol) =>
        instance.Resources.SingleOrDefault(value => value.Symbol == Symbol(symbol) && value.SelectedItem is not null)
        ?? throw new ArgumentException($"Quest '{instance.InstanceId}' has no selected Item '{symbol}'.");

    internal bool Have(DaggerfallQuestRuntimeInstance instance, string symbol)
    {
        _ = Resource(instance, symbol);
        return MatchingUnique(instance.InstanceId, Symbol(symbol), DaggerfallItemOwner.Player).Any()
            || MatchingStacks(instance.InstanceId, Symbol(symbol), DaggerfallItemOwner.Player).Any();
    }

    /// <summary>
    /// Returns true while a bound quest item still exists in any admitted container/instance (or has not yet been
    /// admitted or was made permanent); returns false when a bound quest item has been destroyed or consumed outside quest custody.
    /// </summary>
    internal bool IsBoundItemAlive(DaggerfallQuestResourceState resource)
    {
        if (resource.SelectedItem is null || resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Pending)
            return true;
        if (resource.SelectedItem.Metadata.QuestId is null)
            return true;
        if (resource.Binding.UniqueItemIds.Length > 0)
            return resource.Binding.UniqueItemIds.Any(itemInstances.ContainsUnique);
        if (resource.Binding.Stacks.Length > 0)
            return resource.Binding.Stacks.Any(stack =>
            {
                DaggerfallItemOwner owner = new(stack.Owner.Scope, stack.Owner.Id);
                InventoryStackId stackId = InventoryStackId.Parse(stack.StackId);
                return itemInstances.StackItems.Any(entry => entry.Owner == owner && entry.Stack == stackId);
            });
        return false;
    }

    internal DaggerfallQuestItemResult Take(DaggerfallQuestRuntimeInstance instance, string symbol)
    {
        var resource = Resource(instance, symbol);
        symbol = Symbol(symbol);
        var unique = MatchingUnique(instance.InstanceId, symbol, DaggerfallItemOwner.Player).ToArray();
        var stacks = MatchingStacks(instance.InstanceId, symbol, DaggerfallItemOwner.Player).ToArray();
        if (unique.Length == 0 && stacks.Length == 0) return DaggerfallQuestItemResult.NotCarried;
        bool newOwner = !_custody.ContainsKey(instance.InstanceId);
        var custody = RequireCustody(instance.InstanceId);
        var primaryUnique = resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Pending
            ? unique.Where(value => value.Value.ItemId == resource.SelectedItem!.Item.Value).OrderBy(value => value.Key).Take(1).ToArray()
            : unique.Where(value => resource.Binding.UniqueItemIds.Contains(value.Key)).Take(1).ToArray();
        var primaryStack = resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Pending
            ? stacks.Where(value => value.Metadata.ItemId == resource.SelectedItem!.Item.Value).OrderBy(value => value.Stack.Value, StringComparer.Ordinal).Take(1).ToArray()
            : stacks.Where(value => resource.Binding.Stacks.FirstOrDefault() is { } primary
                && primary.Owner.Scope == value.Owner.Scope && primary.Owner.Id == value.Owner.Id && primary.StackId == value.Stack.Value).Take(1).ToArray();
        if (!Move(primaryUnique, primaryStack, DaggerfallItemOwner.Quest(custody.Id), unique.Except(primaryUnique), stacks.Except(primaryStack)))
        {
            if (newOwner)
            {
                containers.Destroy(Identity(custody));
                Forget(custody);
            }
            return DaggerfallQuestItemResult.Unavailable;
        }
        if (primaryUnique.Length == 1)
            SetResource(instance, resource with { Binding = DaggerfallQuestResourceBinding.UniqueItem(primaryUnique[0].Key), SelectedItem = resource.SelectedItem! with { Metadata = primaryUnique[0].Value with { Owner = DaggerfallItemOwner.Player, HeldCast = null, Lit = false } } });
        else if (primaryStack.Length == 1)
        {
            var prototype = primaryStack[0];
            ulong quantity = Held(DaggerfallItemOwner.Quest(custody.Id), prototype.Stack).Quantity;
            var updated = instance.Resources.Single(value => value.Symbol == symbol);
            SetResource(instance, updated with { Binding = resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Pending ? DaggerfallQuestResourceBinding.Stack(new("quest", custody.Id), prototype.Stack.Value) : updated.Binding, SelectedItem = resource.SelectedItem! with { Quantity = quantity, Metadata = prototype.Metadata with { Owner = DaggerfallItemOwner.Player, HeldCast = null } } });
        }
        return DaggerfallQuestItemResult.Changed;
    }

    internal DaggerfallQuestItemResult Get(DaggerfallQuestRuntimeInstance instance, string symbol)
    {
        var resource = Resource(instance, symbol);
        var created = resource.SelectedItem!;
        if (created.TemplateIndex != 276 && Have(instance, symbol))
        {
            if (Take(instance, symbol) == DaggerfallQuestItemResult.Unavailable) return DaggerfallQuestItemResult.Unavailable;
            resource = Resource(instance, symbol);
            created = resource.SelectedItem!;
        }
        if (created.TemplateIndex == 276)
            return receiveGold(created.Quantity) ? DaggerfallQuestItemResult.Changed : DaggerfallQuestItemResult.Unavailable;
        // An already-carried canonical item needs no removal/recreation to be handed back.
        // Reoffers never reroll definitions or replace a live item's current meaning.
        if (resource.Binding.UniqueItemIds is [var id] && itemInstances.ContainsUnique(id))
        {
            var item = itemInstances.RequireUnique(id);
            if (item.Owner == DaggerfallItemOwner.Player) return DaggerfallQuestItemResult.AlreadyCarried;
            return Move([new(id, item)], [], DaggerfallItemOwner.Player) ? DaggerfallQuestItemResult.Changed : DaggerfallQuestItemResult.Unavailable;
        }
        if (resource.Binding.Stacks.Length > 0)
        {
            var stacks = resource.Binding.Stacks.Take(1).Select(value => (Owner: new DaggerfallItemOwner(value.Owner.Scope, value.Owner.Id), Stack: InventoryStackId.Parse(value.StackId)))
                .Where(value => value.Owner != DaggerfallItemOwner.Player)
                .Select(value => (value.Owner, value.Stack, Metadata: itemInstances.RequireStack(value.Owner, value.Stack))).ToArray();
            if (stacks.Length == 0) return DaggerfallQuestItemResult.AlreadyCarried;
            return Move([], stacks, DaggerfallItemOwner.Player) ? DaggerfallQuestItemResult.Changed : DaggerfallQuestItemResult.Unavailable;
        }
        if (resource.Binding.Kind != DaggerfallQuestResourceBindingKind.Pending)
            return DaggerfallQuestItemResult.Unavailable; // Consumption is not a new virtual resource.
        // The first grant publishes directly into its real owner. No seeded custody item
        // or resource binding exists before successful Engine admission.
        var binding = AdmitItem(created, DaggerfallItemOwner.Player, $"daggerfall.quest.{Uri.EscapeDataString(instance.InstanceId)}.{Symbol(symbol)}");
        SetResource(instance, resource with { Binding = binding });
        return DaggerfallQuestItemResult.Changed;
    }

    internal DaggerfallCreatedItem SnapshotItem(DaggerfallQuestResourceState resource)
    {
        var selected = resource.SelectedItem ?? throw new ArgumentException("A selected Item is required.");
        if (resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Pending) return selected;
        if (resource.Binding.UniqueItemIds is [var id])
        {
            if (!itemInstances.ContainsUnique(id)) throw new NotSupportedException("A consumed quest Item cannot be queued on a foe.");
            return selected with { Metadata = itemInstances.RequireUnique(id) };
        }
        if (resource.Binding.Stacks.FirstOrDefault() is { } stack)
        {
            var owner = new DaggerfallItemOwner(stack.Owner.Scope, stack.Owner.Id);
            var stackId = InventoryStackId.Parse(stack.StackId);
            return selected with { Metadata = itemInstances.RequireStack(owner, stackId), Quantity = Held(owner, stackId).Quantity };
        }
        throw new NotSupportedException("A consumed quest Item has no queueable prototype.");
    }

    internal DaggerfallQuestResourceBinding AdmitItem(DaggerfallCreatedItem created, DaggerfallItemOwner owner, string stackIdentity)
    {
        InventoryStackId? stack = created.Stackable ? InventoryStackId.Parse(stackIdentity) : null;
        DurableIdentityReference? identity = created.Stackable ? null : uniqueItems.AllocateReference();
        var binding = stack is not null ? DaggerfallQuestResourceBinding.Stack(new(owner.Scope, owner.Id), stack.Value)
            : DaggerfallQuestResourceBinding.UniqueItem(identity!.Value.Value);
        try { containers.Add(ownerEntity(owner), [stack is not null ? new(created.Metadata, stack, created.Quantity) : new(created.Metadata, identity!.Value)]); }
        catch
        {
            if (identity is { } issued) uniqueItems.Remove(issued);
            throw;
        }
        return binding;
    }

    internal DaggerfallQuestItemResult MakePermanent(DaggerfallQuestRuntimeInstance instance, string symbol)
    {
        var resource = Resource(instance, symbol);
        // The virtual prototype and all carried copies cease to be quest items. Ownership,
        // condition, enchantment and native containment remain unchanged.
        foreach (var item in MatchingUnique(instance.InstanceId, Symbol(symbol), DaggerfallItemOwner.Player).ToArray())
            itemInstances.ReplaceUnique(item.Key, Permanent(item.Value));
        foreach (var stack in MatchingStacks(instance.InstanceId, Symbol(symbol), DaggerfallItemOwner.Player).ToArray())
            itemInstances.ReplaceStack(stack.Owner, stack.Stack, Permanent(stack.Metadata));
        // A retained canonical prototype also carries the permanent meaning into a later Get.
        foreach (ulong id in resource.Binding.UniqueItemIds.Where(itemInstances.ContainsUnique))
            itemInstances.ReplaceUnique(id, Permanent(itemInstances.RequireUnique(id)));
        foreach (var stack in resource.Binding.Stacks)
        {
            var owner = new DaggerfallItemOwner(stack.Owner.Scope, stack.Owner.Id);
            var id = InventoryStackId.Parse(stack.StackId);
            itemInstances.ReplaceStack(owner, id, Permanent(itemInstances.RequireStack(owner, id)));
        }
        SetResource(instance, resource with { SelectedItem = resource.SelectedItem! with { Metadata = Permanent(resource.SelectedItem.Metadata) } });
        return DaggerfallQuestItemResult.Changed;
    }

    private static DaggerfallItemInstanceMetadata Permanent(DaggerfallItemInstanceMetadata metadata) => metadata with { QuestId = null, QuestItemSymbol = null };
    private void SetResource(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestResourceState resource) => quests.SetResource(instance.InstanceId, resource);
    private IEnumerable<KeyValuePair<ulong, DaggerfallItemInstanceMetadata>> MatchingUnique(string quest, string symbol, DaggerfallItemOwner owner) =>
        itemInstances.UniqueItems.Where(value => value.Value.Owner == owner && value.Value.QuestId == quest && value.Value.QuestItemSymbol == symbol);
    private IEnumerable<(DaggerfallItemOwner Owner, InventoryStackId Stack, DaggerfallItemInstanceMetadata Metadata)> MatchingStacks(string quest, string symbol, DaggerfallItemOwner owner) =>
        itemInstances.StackItems.Where(value => value.Owner == owner && value.Metadata.QuestId == quest && value.Metadata.QuestItemSymbol == symbol);

    private DaggerfallQuestCustody RequireCustody(string instanceId)
    {
        if (_custody.TryGetValue(instanceId, out var current)) return current;
        var identity = identities.Allocate(DurableIdentityKind.Container);
        var custody = new DaggerfallQuestCustody(instanceId, checked((long)identity.Value), containers.Create(identity, DaggerfallItemContainers.QuestCustody));
        _custody.Add(instanceId, custody);
        return custody;
    }

    private EntityId Entity(ulong uniqueItem) => containers.Entities.Resolve(new(DurableIdentityKind.Item, uniqueItem));
    private InventoryStack Held(DaggerfallItemOwner owner, InventoryStackId stack) => containers.Read(ownerEntity(owner)).Stacks.Single(value => value.Id == stack);

    /// <summary>
    /// Moves, discards and brings back a quest's items in one edit, which takes off what is worn. False, and nothing
    /// changes, when any part can't happen.
    /// </summary>
    /// <param name="returning">Items that come back from what an unloaded site keeps.</param>
    private bool Move(IReadOnlyList<KeyValuePair<ulong, DaggerfallItemInstanceMetadata>> unique,
        IReadOnlyList<(DaggerfallItemOwner Owner, InventoryStackId Stack, DaggerfallItemInstanceMetadata Metadata)> stacks, DaggerfallItemOwner destination,
        IEnumerable<KeyValuePair<ulong, DaggerfallItemInstanceMetadata>>? discardedUnique = null,
        IEnumerable<(DaggerfallItemOwner Owner, InventoryStackId Stack, DaggerfallItemInstanceMetadata Metadata)>? discardedStacks = null,
        IEnumerable<DaggerfallNewItem>? returning = null)
    {
        DaggerfallContainer target = new(ownerEntity(destination));
        var equipmentBefore = equipmentCoordinator.Read();
        HashSet<ulong> leaving = [.. unique.Concat(discardedUnique ?? []).Where(item => item.Value.Owner == DaggerfallItemOwner.Player).Select(item => Entity(item.Key).Value)];
        var removed = equipmentBefore.Assignments.Select(value => value.Item).DistinctBy(value => value.EntityId).Where(value => leaving.Contains(value.EntityId)).ToArray();
        List<DurableIdentityReference> ended = [];
        using DaggerfallContainerEdit edit = containers.Edit(byQuest: true);
        foreach (var item in unique)
        {
            EntityId source = ownerEntity(item.Value.Owner);
            edit.TakeOff(source, Entity(item.Key));
            edit.MoveUnique(new DaggerfallContainer(source), target, Entity(item.Key));
        }
        foreach (var stack in stacks)
            edit.MoveStack(new DaggerfallContainer(ownerEntity(stack.Owner)), target, stack.Stack, Held(stack.Owner, stack.Stack).Quantity, onto: stack.Stack);
        foreach (var item in discardedUnique ?? [])
        {
            edit.TakeOff(ownerEntity(item.Value.Owner), Entity(item.Key));
            ended.Add(edit.Destroy(Entity(item.Key)));
        }
        foreach (var stack in discardedStacks ?? [])
        {
            InventoryStack held = Held(stack.Owner, stack.Stack);
            edit.UseStack(ownerEntity(stack.Owner), held, held.Quantity);
        }
        foreach (DaggerfallNewItem item in returning ?? []) edit.Add(target.Owner, item, join: true);
        if (!edit.Publish()) return false;
        foreach (DurableIdentityReference item in ended) uniqueItems.Remove(item);
        equipmentMoves.NotifyRemoved(equipmentBefore, removed);
        refreshHeldPowers();
        return true;
    }

    /// <summary>
    /// Ends what a quest kept. What it made permanent is a real item and goes to the player; the rest is destroyed.
    /// </summary>
    internal void RemoveCustody(string instanceId)
    {
        if (!_custody.TryGetValue(instanceId, out var custody)) return;
        var owner = DaggerfallItemOwner.Quest(custody.Id);
        var permanentUnique = itemInstances.UniqueItems.Where(value => value.Value.Owner == owner && value.Value.QuestId is null).ToArray();
        var permanentStacks = itemInstances.StackItems.Where(value => value.Owner == owner && value.Metadata.QuestId is null).ToArray();
        if ((permanentUnique.Length != 0 || permanentStacks.Length != 0) && !Move(permanentUnique, permanentStacks, DaggerfallItemOwner.Player))
            throw new InvalidOperationException($"What quest '{instanceId}' leaves the player could not be handed over.");
        using DaggerfallContainerEdit edit = containers.Edit(byQuest: true);
        var ended = edit.Retire(new DaggerfallContainer(custody.Owner), ended: true);
        if (!edit.Publish()) throw new InvalidOperationException($"What quest '{instanceId}' kept could not be removed: {edit.Refusal}.");
        foreach (DurableIdentityReference item in ended) uniqueItems.Remove(item);
        containers.Entities.Destroy(Identity(custody));
        Forget(custody);
    }

    /// <summary>Moves a live bound item into its admitted world owner without reminting it.</summary>
    /// <param name="returning">The part of it that comes back from what unloaded sites keep.</param>
    /// <param name="returningStacks">Which of its stacks those are, by the owners they had.</param>
    internal void MoveBoundItem(DaggerfallQuestResourceBinding binding, DaggerfallItemOwner destination, IReadOnlyList<DaggerfallNewItem> returning,
        IReadOnlySet<(DaggerfallItemOwner Owner, string StackId)> returningStacks)
    {
        var unique = binding.UniqueItemIds.Where(id => !returning.Any(item => item.Unique?.Value == id))
            .Select(id => new KeyValuePair<ulong, DaggerfallItemInstanceMetadata>(id, itemInstances.RequireUnique(id))).ToArray();
        var stacks = binding.Stacks.Select(value => (Owner: new DaggerfallItemOwner(value.Owner.Scope, value.Owner.Id), Stack: InventoryStackId.Parse(value.StackId)))
            .Where(value => !returningStacks.Contains((value.Owner, value.Stack.Value)))
            .Select(value => (value.Owner, value.Stack, Metadata: itemInstances.RequireStack(value.Owner, value.Stack))).ToArray();
        if (unique.Length == 0 && stacks.Length == 0 && returning.Count == 0) throw new NotSupportedException("A consumed quest item has no physical owner to place again.");
        if (!Move(unique, stacks, destination, returning: returning)) throw new InvalidOperationException($"A quest item could not go to {destination.Scope} {destination.Id}.");
    }

    private static DurableIdentityReference Identity(DaggerfallQuestCustody custody) => new(DurableIdentityKind.Container, checked((ulong)custody.Id));

    private void Forget(DaggerfallQuestCustody custody)
    {
        _custody.Remove(custody.InstanceId);
        identities.Remove(Identity(custody));
    }

    internal void Restore(IEnumerable<DaggerfallQuestCustodySave> saved)
    {
        foreach (var value in saved)
        {
            var owner = containers.Create(new(DurableIdentityKind.Container, checked((ulong)value.Id)), DaggerfallItemContainers.QuestCustody);
            containers.Add(owner, DaggerfallNewItem.Of(value.Inventory.Stacks, value.Inventory.UniqueItems));
            _custody.Add(value.InstanceId, new(value.InstanceId, value.Id, owner));
        }
    }
}
