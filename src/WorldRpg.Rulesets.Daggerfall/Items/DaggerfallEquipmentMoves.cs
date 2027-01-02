using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;
using SlotId = WorldRpg.Kit.Inventory.EquipmentSlotId;
using UniqueItem = WorldRpg.Kit.Inventory.UniqueInventoryItem;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>What one typed equipment move decided. The caller phrases the message.</summary>
internal enum EquipmentMoveOutcome
{
    Applied,
    UnknownItem,
    Incompatible,
    ConflictsNeedClearing,
    InvalidDestination,
    Rejected,
}

/// <summary>The accepted item and every displaced item from one Engine equipment mutation.</summary>
internal sealed record EquipmentMoveResult(
    EquipmentMoveOutcome Outcome,
    string? Detail = null,
    UniqueItem? Equipped = null,
    IReadOnlyList<UniqueItem>? Removed = null,
    DaggerfallEquipmentChange? Change = null)
{
    internal IReadOnlyList<UniqueItem> RemovedItems { get; } = Removed ?? [];
}

/// <summary>Remaining admitted gameplay time before each hand can attack.</summary>
internal sealed record DaggerfallHandEquipCountdown(double RightSeconds, double LeftSeconds)
{
    internal void Validate()
    {
        if (!double.IsFinite(RightSeconds) || RightSeconds < 0 || !double.IsFinite(LeftSeconds) || LeftSeconds < 0)
            throw new ArgumentException("Equipment countdowns must be finite and nonnegative.");
    }
}

/// <summary>Typed meaning of one accepted equipment mutation for UI, held effects, and attack readiness.</summary>
internal sealed record DaggerfallEquipmentChange(
    UniqueItem? Equipped,
    IReadOnlyList<UniqueItem> Removed,
    DaggerfallHandEquipTiming Timing,
    DaggerfallEquipmentCue Cue);

/// <summary>Per-hand delays from removing and equipping items, using the donor's timing table.</summary>
internal sealed record DaggerfallHandEquipTiming(int RightHandMilliseconds, int LeftHandMilliseconds)
{
    internal static DaggerfallHandEquipTiming None { get; } = new(0, 0);
}

/// <summary>The presentation cue selected by an accepted equipment mutation.</summary>
internal enum DaggerfallEquipmentCue { Equip, Unequip, Transfer }

/// <summary>
/// Typed inventory/equipment move operations over live Engine state. The UI adapter translates one
/// semantic action into these calls; future AI/scripts call them directly with typed identities.
/// Grid arrangement lives here because only moves change it. Dagger eligibility and slot policy
/// comes from <see cref="DaggerfallEquipmentPolicy"/>; the Engine mutation itself goes through the
/// existing Kit coordinators, which stay atomic.
/// </summary>
internal sealed class DaggerfallEquipmentMoves(
    MechanicsInventoryCoordinator inventory,
    MechanicsEquipmentCoordinator equipment,
    DaggerfallDefinitions definitions,
    Func<IReadOnlyList<string>>? forbiddenEquipment = null,
    DaggerfallItemInstances? itemInstances = null,
    Func<bool>? beastForm = null)
{
    /// <summary>
    /// How many places the durable pack grid accepts (multiple of 6, aligned with Rusty Worlds
    /// <c>PackLayout</c>'s 10,000-cell ceiling so manual moves past row 13 persist cleanly across saves).
    /// </summary>
    internal const int GridCapacity = 9_996;
    private readonly InventoryGridLayout _layout = new(GridCapacity);

    private const string UniquePrefix = "unique:";
    private const string StackPrefix = "stack:";
    internal static string LayoutKey(ulong entity) =>
        UniquePrefix + entity.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal static string LayoutKey(UniqueItem item) => LayoutKey(item.EntityId);
    internal static string LayoutKey(InventoryStackId stack) => StackPrefix + stack.Value;

    internal InventoryView ReadInventory() => inventory.Read();
    internal EquipmentRead ReadEquipment() => equipment.Read();
    internal ulong LayoutRevision => _layout.Revision;
    internal int? GridPosition(string key) => _layout.Position(key);
    internal event Action<DaggerfallEquipmentChange>? Changed;
    /// <summary>Publishes a completed grouped inventory mutation through the ordinary equipment owner.</summary>
    internal void NotifyRemoved(EquipmentRead before, IReadOnlyList<UniqueItem> removed)
    {
        if (removed.Count == 0) return;
        ReconcileLayout();
        Changed?.Invoke(new(null, removed, Timing(before, equipment.Read()), DaggerfallEquipmentCue.Unequip));
    }

    /// <summary>Arranges every unequipped item from the authoritative reads. Reads call this.</summary>
    internal void ReconcileLayout()
    {
        InventoryView current = inventory.Read();
        HashSet<ulong> equipped = equipment.Read().Assignments.Select(assignment => assignment.Item.EntityId).ToHashSet();
        _layout.Reconcile(current.Stacks.Select(stack => LayoutKey(stack.Id))
            .Concat(current.UniqueItems.Where(item => !equipped.Contains(item.Entity.Value)).Select(item => LayoutKey(new UniqueItem(item.Entity.Value, new InventoryItemId(item.Definition.Value))))));
    }

    /// <summary>
    /// The pack's cells as they stand, for a save: a stack by its id, a unique item by its durable identity,
    /// since layout keys name session-local entities.
    /// </summary>
    internal DaggerfallPackLayoutSave CaptureLayout()
    {
        ReconcileLayout();
        return new([.. _layout.Positions.OrderBy(entry => entry.Value).Select(entry => entry.Key.StartsWith(StackPrefix, StringComparison.Ordinal)
            ? new DaggerfallPackPlaceSave(entry.Value, StackId: entry.Key[StackPrefix.Length..])
            : new DaggerfallPackPlaceSave(entry.Value, ItemEntityId: equipment.GetDurableItemId(new Rusty.Engine.Entities.EntityId(
                ulong.Parse(entry.Key.AsSpan(UniquePrefix.Length), System.Globalization.CultureInfo.InvariantCulture))).Value))]);
    }

    /// <summary>Puts the restored pack's items back in the cells a save left them in. The inventory is restored first.</summary>
    internal void RestoreLayout(DaggerfallPackLayoutSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        Dictionary<ulong, string> uniques = inventory.Read().UniqueItems
            .ToDictionary(item => equipment.GetDurableItemId(item.Entity).Value, item => LayoutKey(item.Entity.Value));
        _layout.Restore(saved.Places.Select(place => KeyValuePair.Create(place.StackId is { } stack
            ? LayoutKey(InventoryStackId.Parse(stack))
            : uniques.TryGetValue(place.ItemEntityId!.Value, out string? key) ? key
            : throw new InvalidOperationException($"The saved pack places item {place.ItemEntityId} in cell {place.Cell}, but the restored pack does not hold it."), place.Cell)));
        ReconcileLayout();
    }

    /// <summary>Lays the pack out in the given order of layout keys, from the first cell.</summary>
    internal void ArrangeGrid(IEnumerable<string> orderedKeys)
    {
        ReconcileLayout();
        _layout.Arrange(orderedKeys);
    }

    /// <summary>
    /// Synchronizes the durable grid layout with live <c>PackLayout</c> cell placements (from <c>worlds.pack</c>
    /// drag/drop or sort), preserving gaps and manual positions for save/restore.
    /// </summary>
    internal void SyncFromPackPlaces(IEnumerable<KeyValuePair<string, int>> places)
    {
        ArgumentNullException.ThrowIfNull(places);
        List<KeyValuePair<string, int>> valid = [];
        HashSet<string> seenKeys = new(StringComparer.Ordinal);
        HashSet<int> seenCells = [];
        foreach ((string key, int cell) in places)
        {
            if (cell < 0 || cell >= GridCapacity) continue;
            if (!seenKeys.Add(key) || !seenCells.Add(cell)) continue;
            valid.Add(KeyValuePair.Create(key, cell));
        }
        _layout.Restore(valid);
        ReconcileLayout();
    }

    internal EquipmentMoveResult MoveStackToGrid(InventoryStackId stack, int target)
    {
        if (target < 0 || target >= GridCapacity) return new(EquipmentMoveOutcome.InvalidDestination);
        if (!inventory.Read().Stacks.Any(entry => entry.Id == stack))
            return new(EquipmentMoveOutcome.UnknownItem);
        _layout.Place(LayoutKey(stack), target);
        return new(EquipmentMoveOutcome.Applied);
    }

    internal EquipmentMoveResult MoveToGrid(UniqueItem item, int target)
    {
        if (target < 0 || target >= GridCapacity) return new(EquipmentMoveOutcome.InvalidDestination);
        if (!IsContained(item)) return new(EquipmentMoveOutcome.UnknownItem);
        string key = LayoutKey(item);
        if (!IsEquipped(item.EntityId))
        {
            _layout.Place(key, target);
            return new(EquipmentMoveOutcome.Applied);
        }

        string? occupantKey = _layout.At(target);
        if (occupantKey is not null && occupantKey != key)
        {
            // The occupant takes the mover's equipment slot; a stack cannot, so it stays put and the
            // move is refused rather than crashing on an entity parse.
            if (!TryResolveOccupant(occupantKey, out UniqueItem occupant, out bool occupantIsStack))
                return new(EquipmentMoveOutcome.UnknownItem);
            if (occupantIsStack) return new(EquipmentMoveOutcome.Incompatible, "Stacked items cannot be equipped.");
            SlotId firstSlot = equipment.Read().Assignments.First(assignment => assignment.Item.EntityId == item.EntityId).Slot;
            // This is one transfer requested from the grid, rather than two independently
            // published operations (equip the occupant, then remove the mover).
            EquipmentMoveResult seated = MoveToSlot(occupant, firstSlot, DaggerfallEquipmentCue.Transfer, publish: false);
            if (seated.Outcome != EquipmentMoveOutcome.Applied) return seated;
            ReconcileLayout();
            if (_layout.Position(key) is not null) _layout.Move(key, target);
            if (seated.Change is { } transfer) Changed?.Invoke(transfer);
            return seated;
        }

        // Seating the occupant displaces the mover through the same Swap/Reassign path, so only
        // unequip when the mover is still equipped.
        if (IsEquipped(item.EntityId))
        {
            EquipmentRead before = equipment.Read();
            try
            {
                equipment.Unequip(item);
            }
            catch (Exception error) when (error is MechanicsException or ArgumentException or InvalidOperationException)
            {
                return new(EquipmentMoveOutcome.Rejected, "That item cannot be unequipped right now.");
            }
            DaggerfallEquipmentChange change = new(null, [item], Timing(before, equipment.Read()), DaggerfallEquipmentCue.Unequip);
            ReconcileLayout();
            if (_layout.Position(key) is null)
            {
                // Arrangement is full, but the Engine mutation already applied: the item stays safe in
                // the authoritative read rather than failing the whole operation for a grid cell.
                Changed?.Invoke(change);
                return new(EquipmentMoveOutcome.Applied, Removed: [item], Change: change);
            }
            _layout.Move(key, target);
            Changed?.Invoke(change);
            return new(EquipmentMoveOutcome.Applied, Removed: [item], Change: change);
        }
        ReconcileLayout();
        return new(EquipmentMoveOutcome.Applied);
    }

    /// <summary>Transforms both hands together and publishes one complete equipment change.</summary>
    internal void UnequipHands()
    {
        var before = equipment.Read();
        var removed = before.Assignments.Where(value => value.Slot.Value is "right-hand" or "left-hand")
            .Select(value => value.Item).DistinctBy(value => value.EntityId).ToArray();
        foreach (var item in removed) equipment.Unequip(item);
        NotifyRemoved(before, removed);
    }

    internal EquipmentMoveResult MoveToSlot(UniqueItem item, SlotId slot) =>
        MoveToSlot(item, slot, DaggerfallEquipmentCue.Equip, publish: true);

    /// <summary>
    /// Removes an equipped item whose ruleset condition has reached zero. The caller owns the
    /// condition mutation; this keeps the Engine equipment mutation, relationship state, layout,
    /// and one visible unequip notification together.
    /// </summary>
    internal EquipmentMoveResult RemoveBroken(UniqueItem item)
        => UnequipForItemMutation(item);

    /// <summary>Unequips an item before its enchantment meaning changes, so a later equip admits its effects once.</summary>
    internal EquipmentMoveResult UnequipForEnchantment(UniqueItem item)
        => UnequipForItemMutation(item);

    private EquipmentMoveResult UnequipForItemMutation(UniqueItem item)
    {
        if (!IsContained(item)) return new(EquipmentMoveOutcome.UnknownItem);
        if (!IsEquipped(item.EntityId)) return new(EquipmentMoveOutcome.Applied);
        EquipmentRead before = equipment.Read();
        try
        {
            equipment.Unequip(item);
        }
        catch (Exception error) when (error is MechanicsException or ArgumentException or InvalidOperationException)
        {
            return new(EquipmentMoveOutcome.Rejected, "That item cannot be unequipped right now.");
        }
        DaggerfallEquipmentChange change = new(null, [item], Timing(before, equipment.Read()), DaggerfallEquipmentCue.Unequip);
        ReconcileLayout();
        Changed?.Invoke(change);
        return new(EquipmentMoveOutcome.Applied, Removed: [item], Change: change);
    }

    /// <summary>Resolves a live Engine item to its durable item identity after containment is checked.</summary>
    internal ulong RequireDurableIdentity(UniqueItem item)
    {
        if (!IsContained(item)) throw new InvalidOperationException($"Unique item '{item.EntityId}' is no longer in this inventory.");
        return equipment.GetDurableItemId(new Rusty.Engine.Entities.EntityId(item.EntityId)).Value;
    }

    /// <summary>
    /// Why the player cannot equip an item they carry in any slot, or null when some slot would take it.
    /// The same rules the move applies, read without moving: a stack, an item no slot takes, a career
    /// restriction, a broken item, or hands-only equipment in beast form.
    /// </summary>
    internal string? EquipRefusal(DaggerfallItemDefinition definition, bool unique, int? currentCondition)
    {
        string[] slots = [.. definitions.EquipmentSlots.Keys.Select(slot => slot.Value)
            .Where(slot => DaggerfallEquipmentPolicy.IsCompatible(definitions, definition, slot))];
        if (!unique || slots.Length == 0) return "This item cannot be equipped.";
        if (forbiddenEquipment?.Invoke() is { } restrictions && DaggerfallCustomCareerPolicy.Forbids(definition, restrictions, out string restriction))
            return restriction;
        if (currentCondition is < 1) return "That item is broken.";
        if (beastForm?.Invoke() == true && slots.All(slot => slot is "right-hand" or "left-hand"))
            return "You cannot equip your hands in beast form.";
        return null;
    }

    private EquipmentMoveResult MoveToSlot(UniqueItem item, SlotId slot, DaggerfallEquipmentCue cue, bool publish)
    {
        if (!definitions.TryResolveItem(new DaggerfallItemId(item.Definition.Value), out DaggerfallItemDefinition definition))
            return new(EquipmentMoveOutcome.UnknownItem);
        if (!IsContained(item)) return new(EquipmentMoveOutcome.UnknownItem);
        if (beastForm?.Invoke() == true && slot.Value is "right-hand" or "left-hand")
            return new(EquipmentMoveOutcome.Rejected, "You cannot equip your hands in beast form.");
        if (forbiddenEquipment?.Invoke() is { } restrictions
            && DaggerfallCustomCareerPolicy.Forbids(definition, restrictions, out string restriction))
            return new(EquipmentMoveOutcome.Rejected, restriction);
        if (itemInstances is not null
            && itemInstances.RequireUnique(equipment.GetDurableItemId(new Rusty.Engine.Entities.EntityId(item.EntityId)).Value).CurrentCondition < 1)
            return new(EquipmentMoveOutcome.Rejected, "That item is broken.");
        if (!DaggerfallEquipmentPolicy.IsCompatible(definitions, definition, slot.Value))
            return new(EquipmentMoveOutcome.Incompatible, "The item does not fit this equipment slot.");
        IReadOnlyList<SlotId> slots = DaggerfallEquipmentPolicy.TargetSlots(definition, slot);
        EquipmentRead before = equipment.Read();
        IReadOnlyList<UniqueItem> conflicts =
            DaggerfallEquipmentPolicy.ConflictingEquipped(definitions, before, item, definition, slots);
        int? previousGrid = _layout.Position(LayoutKey(item));
        try
        {
            if (before.Assignments.Any(assignment => assignment.Item.EntityId == item.EntityId) || conflicts.Count > 1)
                equipment.Reassign(item, slots, conflicts);
            else if (conflicts.Count == 1) equipment.Swap(conflicts[0], item, slots);
            else equipment.Equip(item, slots);
        }
        catch (Exception error) when (error is MechanicsException or ArgumentException or InvalidOperationException)
        {
            // Engine candidates reject atomically; layout changes only follow accepted mutations. The
            // Engine's refusal detail names slots and entities, so the player reads a fixed sentence.
            return new(EquipmentMoveOutcome.Rejected, "That item cannot be equipped there right now.");
        }

        // A displaced occupant takes the mover's old grid cell when it has arrangement.
        ReconcileLayout();
        if (conflicts.Count == 1 && previousGrid is int targetGrid
            && _layout.Position(LayoutKey(conflicts[0])) is not null)
            _layout.Move(LayoutKey(conflicts[0]), targetGrid);
        DaggerfallEquipmentChange change = new(item, conflicts, Timing(before, equipment.Read()), cue);
        if (publish) Changed?.Invoke(change);
        return new(EquipmentMoveOutcome.Applied, Equipped: item, Removed: conflicts, Change: change);
    }

    /// <summary>Removes equipment made ineligible by a newly committed custom career.</summary>
    internal int UnequipForbidden()
    {
        IReadOnlyList<string> restrictions = forbiddenEquipment?.Invoke() ?? [];
        EquipmentRead before = equipment.Read();
        List<UniqueItem> removed = [];
        foreach (UniqueItem item in equipment.Read().Assignments.Select(assignment => assignment.Item).DistinctBy(item => item.EntityId).ToArray())
        {
            if (!definitions.TryResolveItem(new DaggerfallItemId(item.Definition.Value), out DaggerfallItemDefinition definition)
                || !DaggerfallCustomCareerPolicy.Forbids(definition, restrictions, out _)) continue;
            equipment.Unequip(item);
            removed.Add(item);
        }
        if (removed.Count == 0) return 0;
        ReconcileLayout();
        Changed?.Invoke(new(null, removed, Timing(before, equipment.Read()), DaggerfallEquipmentCue.Unequip));
        return removed.Count;
    }

    private bool IsContained(UniqueItem item) =>
        inventory.Read().UniqueItems.Any(entry => entry.Entity.Value == item.EntityId && entry.Definition.Value == item.Definition.Value);

    private bool IsEquipped(ulong entity) =>
        equipment.Read().Assignments.Any(assignment => assignment.Item.EntityId == entity);

    private bool TryResolveOccupant(string key, out UniqueItem occupant, out bool isStack)
    {
        occupant = new UniqueItem(0, new InventoryItemId(string.Empty));
        isStack = false;
        InventoryView current = inventory.Read();
        if (key.StartsWith(UniquePrefix, StringComparison.Ordinal)
            && ulong.TryParse(key.AsSpan(UniquePrefix.Length), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ulong entity))
        {
            if (!current.UniqueItems.Any(entry => entry.Entity.Value == entity)) return false;
            var found = current.UniqueItems.First(entry => entry.Entity.Value == entity);
            occupant = new UniqueItem(entity, new InventoryItemId(found.Definition.Value));
            return true;
        }
        if (key.StartsWith(StackPrefix, StringComparison.Ordinal))
        {
            string id = key[StackPrefix.Length..];
            if (!current.Stacks.Any(entry => entry.Id.Value == id)) return false;
            isStack = true;
            return true;
        }
        return false;
    }

    private DaggerfallHandEquipTiming Timing(EquipmentRead before, EquipmentRead after) => new(
        HandTiming(before, after, "right-hand"),
        HandTiming(before, after, "left-hand"));

    private int HandTiming(EquipmentRead before, EquipmentRead after, string slot)
    {
        UniqueItem? earlier = before.TryGet(new SlotId(slot), out UniqueItem oldItem) ? oldItem : null;
        UniqueItem? current = after.TryGet(new SlotId(slot), out UniqueItem newItem) ? newItem : null;
        if (earlier == current) return 0;
        return Delay(earlier) + Delay(current);
    }

    private int Delay(UniqueItem? item)
    {
        if (item is not UniqueItem value
            || !definitions.TryResolveItem(new DaggerfallItemId(value.Definition.Value), out DaggerfallItemDefinition definition)
            || definitions.SourceTemplateFor(definition) is not { } template) return 0;
        int index = template.Groups.Contains("Weapons", StringComparer.Ordinal) ? template.ClassicIndex - 113
            : template.Groups.Contains("Armor", StringComparer.Ordinal) ? template.Index - 102
            : -1;
        return index is >= 0 and < 18 ? EquipDelayMilliseconds[index] : 0;
    }

    // WeaponManager.EquipDelayTimes, indexed by the donor's retained weapon/armor group index.
    private static readonly int[] EquipDelayMilliseconds = [500, 700, 1200, 900, 900, 1800, 1600, 1700, 1700, 3000, 3400, 2000, 2200, 2000, 2200, 2000, 4000, 5000];
}

/// <summary>The pack grid as the player left it: the cell of every placed item, in the player's save.</summary>
internal sealed record DaggerfallPackLayoutSave(DaggerfallPackPlaceSave[] Places)
{
    /// <summary>
    /// Refuses a layout the saved pack disagrees with, since loading it would show an order the player never had:
    /// a cell outside the grid or used twice, a place naming an item the pack does not hold or that is worn, or a
    /// pack item with no cell while the grid has room.
    /// </summary>
    internal void Validate(DaggerfallInventorySave pack)
    {
        ArgumentNullException.ThrowIfNull(Places);
        HashSet<string> carried = [.. pack.Stacks.Select(stack => StackKey(stack.StackId)),
            .. pack.UniqueItems.Select(item => item.EntityId).Except(pack.Equipment.Select(worn => worn.ItemEntityId)).Select(UniqueKey)];
        HashSet<int> cells = [];
        HashSet<string> placed = [];
        foreach (DaggerfallPackPlaceSave place in Places)
        {
            if (place is null || (place.StackId is null) == (place.ItemEntityId is null))
                throw new ArgumentException($"The saved pack's cell {place?.Cell} names no item or two: a place names exactly one stack or one item.");
            string item = place.StackId is { } stack ? StackKey(stack) : UniqueKey(place.ItemEntityId!.Value);
            if (place.Cell < 0 || place.Cell >= DaggerfallEquipmentMoves.GridCapacity || !cells.Add(place.Cell))
                throw new ArgumentException($"The saved pack places {item} in cell {place.Cell}, outside the grid or taken.");
            if (!carried.Contains(item) || !placed.Add(item))
                throw new ArgumentException($"The saved pack places {item} in cell {place.Cell}, but the saved pack does not carry it unworn, or places it twice.");
        }
        if (Places.Length < DaggerfallEquipmentMoves.GridCapacity && carried.Except(placed).FirstOrDefault() is { } unplaced)
            throw new ArgumentException($"The saved pack carries {unplaced} with no cell while the grid has room.");
    }

    private static string StackKey(string stack) => $"stack {stack}";
    private static string UniqueKey(ulong item) => $"item {item}";
}

/// <summary>One placed item's cell: a stack by its owner-scoped id, or a unique item by its durable identity.</summary>
internal sealed record DaggerfallPackPlaceSave(int Cell, string? StackId = null, ulong? ItemEntityId = null);
