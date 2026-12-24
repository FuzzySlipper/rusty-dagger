using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Loot;

/// <summary>Where a created item went: its owner and its stack, or its unique id.</summary>
internal sealed record DaggerfallPlacedItem(DaggerfallItemOwner Owner, InventoryStackId? Stack, ulong? UniqueId);

/// <summary>
/// The ground's piles and the furniture that holds things: each one's durable identity and position, whether it is
/// loaded, and what goes into and out of it.
/// </summary>
internal sealed class DaggerfallGroundContainers
{
    /// <summary>The first durable identity a ground pile's container takes.</summary>
    internal const ulong FirstIdentity = 2_000_000_000_000UL;
    private const long NeverStocked = -1;

    private readonly DaggerfallContainers _containers;
    private readonly DaggerfallItemInstances _instances;
    private readonly DaggerfallContainer _pack;
    private readonly DurableIdentityAllocator _identities;
    private readonly DaggerfallQuestItemExits _exits;
    private readonly Dictionary<long, DaggerfallGroundContainer> _ground = [];
    private readonly Dictionary<long, DaggerfallGroundContainerSave> _unloaded = [];
    private DaggerfallWorldProfileKey _activeProfile;
    private Func<WorldPoint, bool>? _resident;

    /// <param name="pack">What the player carries, with what limits it when something is taken.</param>
    internal DaggerfallGroundContainers(DaggerfallContainers containers, DaggerfallItemInstances instances,
        DaggerfallContainer pack, DurableIdentityAllocator identities, DaggerfallWorldProfileKey activeProfile, DaggerfallQuestItemExits exits)
    {
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _pack = pack ?? throw new ArgumentNullException(nameof(pack));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _activeProfile = activeProfile.Validate();
        _exits = exits ?? throw new ArgumentNullException(nameof(exits));
    }

    /// <summary>Only piles belonging to the profile currently projected by the session are interactable.</summary>
    internal IReadOnlyDictionary<long, DaggerfallGroundContainer> All => _ground.Values
        .Where(container => container.Profile == _activeProfile)
        .ToDictionary(container => container.Id);

    internal void RebaseActive(System.Numerics.Vector3 delta)
    {
        foreach (DaggerfallGroundContainer container in All.Values)
            _ground[container.Id] = container with { Position = DaggerfallSceneOrigin.Shift(container.Position, delta) };
        foreach (var value in _unloaded.Values.Where(value => value.Profile.Require() == _activeProfile).ToArray())
            _unloaded[value.Id] = value with { X = value.X + delta.X, Y = value.Y + delta.Y, Z = value.Z + delta.Z };
    }

    /// <summary>Detached values for issued piles with no current Engine owner.</summary>
    internal IReadOnlyCollection<DaggerfallGroundContainerSave> Unloaded => _unloaded.Values.ToArray();

    /// <summary>Completes a committed quest transfer from detached containment values.</summary>
    internal void RemoveRetainedContents(IReadOnlySet<ulong> uniqueItems, IReadOnlySet<(DaggerfallItemOwner Owner, string StackId)> stacks)
    {
        foreach (var value in _unloaded.Values.ToArray())
        {
            if (!value.Inventory.UniqueItems.Any(item => uniqueItems.Contains(item.EntityId))
                && !value.Inventory.Stacks.Any(item => stacks.Contains((DaggerfallItemOwner.Ground(value.Id), item.StackId)))) continue;
            var inventory = value.Inventory with
            {
                UniqueItems = value.Inventory.UniqueItems.Where(item => !uniqueItems.Contains(item.EntityId)).ToArray(),
                Stacks = value.Inventory.Stacks.Where(item => !stacks.Contains((DaggerfallItemOwner.Ground(value.Id), item.StackId))).ToArray(),
            };
            if (value.PropertyPlacement is null && value.TreasurePlacement is null && inventory.Stacks.Length == 0 && inventory.UniqueItems.Length == 0)
            {
                _unloaded.Remove(value.Id);
                _identities.Remove(new(DurableIdentityKind.Container, checked((ulong)value.Id)));
            }
            else _unloaded[value.Id] = value with { Inventory = inventory };
        }
    }

    internal DaggerfallGroundContainerSave[] Capture() => _ground.Values.Select(Capture)
        .Concat(_unloaded.Values).OrderBy(value => value.Id).ToArray();

    internal void SwitchProfile(DaggerfallWorldProfileKey profile)
    {
        profile.Validate();
        if (profile == _activeProfile) return;
        foreach (var container in _ground.Values.Where(value => value.Profile != profile).ToArray()) Unload(container);
        _activeProfile = profile;
        _resident = null;
        Reconcile();
    }

    /// <summary>
    /// Loose piles share the existing terrain window and the Engine's current origin: <paramref name="resident"/>
    /// answers whether a session-local position lies in a resident exterior cell, as the exterior judges it now.
    /// </summary>
    internal void ReconcileExteriorResidency(Func<WorldPoint, bool> resident)
    {
        ArgumentNullException.ThrowIfNull(resident);
        if (_activeProfile.Kind != DaggerfallWorldProfileKind.Exterior)
            throw new InvalidOperationException("Only an exterior profile has cell-owned ground piles.");
        _resident = resident;
        Reconcile();
    }

    private bool ShouldMaterialize(DaggerfallWorldProfileKey profile, WorldPoint position)
    {
        if (profile != _activeProfile) return false;
        return _resident?.Invoke(position) ?? true;
    }

    private void Reconcile()
    {
        foreach (var container in _ground.Values.Where(value => !ShouldMaterialize(value.Profile, value.Position)).ToArray()) Unload(container);
        foreach (var value in _unloaded.Values.Where(value => ShouldMaterialize(value.Profile.Require(), new(value.X, value.Y, value.Z))).ToArray())
        {
            Materialize(value);
            _unloaded.Remove(value.Id);
        }
    }

    private DaggerfallGroundContainerSave Capture(DaggerfallGroundContainer container)
    {
        var (stacks, uniques) = DaggerfallInventorySaveBoundary.CaptureContents(_containers.Read(container.Owner),
            DaggerfallItemOwner.Ground(container.Id), _instances, _containers.Entities);
        return new(DaggerfallWorldProfileKeySave.Capture(container.Profile), container.Id,
            container.Position.X, container.Position.Y, container.Position.Z, new(stacks, uniques, []), container.PropertyPlacement, container.StockedDay, container.TreasurePlacement);
    }

    private void Unload(DaggerfallGroundContainer container)
    {
        DaggerfallGroundContainerSave saved = Capture(container);
        using DaggerfallContainerEdit edit = _containers.Edit();
        IReadOnlyList<DurableIdentityReference> unique = edit.Retire(new DaggerfallContainer(container.Owner), ended: false);
        if (!edit.Publish()) throw new InvalidOperationException($"Ground container {container.Id} could not be unloaded: {edit.Refusal}.");
        _unloaded.Add(container.Id, saved);
        _ground.Remove(container.Id);
        foreach (DurableIdentityReference item in unique)
        {
            _instances.RemoveUnique(item.Value);
            _containers.Entities.Destroy(item);
        }
        _containers.Entities.Destroy(Identity(container.Id));
    }

    private static DurableIdentityReference Identity(long id) => new(DurableIdentityKind.Container, checked((ulong)id));

    /// <summary>Makes a live, empty container under an identity that is already issued.</summary>
    private EntityId CreateContainer(DurableIdentityReference identity)
    {
        EntityId owner = _containers.Entities.Create(identity, DaggerfallItemContainers.Ground);
        _containers.Register(owner);
        return owner;
    }

    /// <summary>Takes an empty container out of play; its identity stays issued.</summary>
    private void DestroyContainer(DurableIdentityReference identity)
    {
        using DaggerfallContainerEdit edit = _containers.Edit();
        edit.Remove(new DaggerfallContainer(_containers.Entities.Resolve(identity)));
        if (!edit.Publish()) throw new InvalidOperationException($"Ground container {identity.Value} could not be removed: {edit.Refusal}.");
        _containers.Entities.Destroy(identity);
    }

    /// <summary>Moves a current player selection into a new, positioned world pile.</summary>
    internal DaggerfallGroundContainer Drop(InventoryContainerSelection selection, WorldPoint position, ulong expectedWorldRevision)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position), "Ground placement must be finite.");
        // Validate the selected live source before allocating an irreversible durable container identity.
        InventoryView playerBefore = ValidatePlayerSelection(selection);
        if (playerBefore.StoreRevision != expectedWorldRevision)
            throw new InvalidOperationException("Inventory changed. Choose the item again.");
        _exits.RequireMayLeave(selection, _containers.Entities);
        DurableIdentityReference identity = _identities.Allocate(DurableIdentityKind.Container);
        if (selection.Stack is InventoryStackId source && selection.DestinationStack is null
            && playerBefore.Stacks.Single(stack => stack.Id == source).Quantity > selection.Quantity)
            selection = selection with { DestinationStack = InventoryStackId.Parse($"daggerfall.ground.drop.{identity.Value}.{source.Value}") };
        EntityId owner = CreateContainer(identity);
        using DaggerfallContainerEdit edit = _containers.Edit();
        edit.Move(_pack, new DaggerfallContainer(owner), selection);
        if (!edit.Publish())
        {
            DestroyContainer(identity);
            _identities.Remove(identity);
            throw new InvalidOperationException($"The item could not be dropped: {edit.Refusal}.");
        }
        return _ground.AddAndReturn(checked((long)identity.Value), new DaggerfallGroundContainer(_activeProfile, checked((long)identity.Value), owner, position));
    }

    internal bool TryGet(long id, out DaggerfallGroundContainer container) => _ground.TryGetValue(id, out container!)
        && container.Profile == _activeProfile;

    internal InventoryView? Read(long id) => TryGet(id, out DaggerfallGroundContainer? container)
        ? _containers.Read(container.Owner) : null;

    /// <summary>
    /// The active piles that lie loose, which a body moves: dropped or placed items, not a source treasure pile or furniture,
    /// which stay where the source put them.
    /// </summary>
    internal IEnumerable<DaggerfallGroundContainer> Loose => All.Values.Where(container => container.PropertyPlacement is null && container.TreasurePlacement is null);

    /// <summary>Moves a loose pile to where its body came to: it is saved there.</summary>
    internal void Move(long id, WorldPoint position)
    {
        if (!TryGet(id, out DaggerfallGroundContainer? container) || container.PropertyPlacement is not null || container.TreasurePlacement is not null)
            throw new InvalidOperationException($"Ground pile {id} is not a loose pile in the active site.");
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position), "Ground placement must be finite.");
        _ground[id] = container with { Position = position };
    }

    /// <summary>What a pile weighs in kilograms: each item's own recorded weight, else its template's, times how many.</summary>
    internal double Kilograms(long id, Func<string, DaggerfallItemDefinition> definitions)
    {
        if (Read(id) is not { } contents) return 0;
        DaggerfallItemOwner owner = DaggerfallItemOwner.Ground(id);
        return contents.Stacks.Sum(stack => DaggerfallEncumbrancePolicy.UnitKilograms(definitions(stack.Definition.Value), _instances.RequireStack(owner, stack.Id)) * stack.Quantity)
            + contents.UniqueItems.Sum(item => DaggerfallEncumbrancePolicy.UnitKilograms(definitions(item.Definition.Value),
                _instances.RequireUnique(_containers.Entities.IdentityOf(item.Entity).Value)));
    }

    /// <summary>Populates a source treasure pile once; an emptied pile remains as the current durable source state.</summary>
    /// <param name="position">Where the pile rests: the floor under its classic marker.</param>
    internal DaggerfallGroundContainer EnsureTreasure(DaggerfallDungeonTreasurePlacement placement, WorldPoint position, int dungeonType,
        int level, string race, string gender, DaggerfallLootPopulation population)
    {
        var prior = _ground.Values.SingleOrDefault(value => value.Profile == _activeProfile && value.TreasurePlacement == placement.Id);
        if (prior is not null) return prior;
        var identity = _identities.Allocate(DurableIdentityKind.Container);
        long id = checked((long)identity.Value);
        EntityId owner = CreateContainer(identity);
        try
        {
            _containers.Add(owner, population.Generate(new(new("world-treasure", identity.Value), DaggerfallItemOwner.Ground(id),
                Policies.DaggerfallDungeonLootTables.DungeonTableKey(dungeonType), level, 1, 1, race, gender,
                DungeonType: dungeonType)).Items);
        }
        catch
        {
            DestroyContainer(identity);
            _identities.Remove(identity);
            throw;
        }
        return _ground.AddAndReturn(id, new DaggerfallGroundContainer(_activeProfile, id, owner, position, TreasurePlacement: placement.Id));
    }

    /// <summary>Materializes source furniture through the same durable container and item owners as ground loot.</summary>
    internal DaggerfallGroundContainer EnsureProperty(DaggerfallPropertyContainerPlacement placement,
        long day, bool playerOwned, DaggerfallItemFactory factory, DaggerfallUniqueItemAllocator uniqueItems,
        Func<string, int, int, int> draw, int level, string race, string gender)
    {
        var container = All.Values.SingleOrDefault(value => value.PropertyPlacement == placement.Id);
        if (container is not null && (playerOwned || container.StockedDay >= day)) return container;
        if (container is null)
        {
            DurableIdentityReference identity = _identities.Allocate(DurableIdentityKind.Container);
            container = _ground.AddAndReturn(checked((long)identity.Value),
                new DaggerfallGroundContainer(_activeProfile, checked((long)identity.Value), CreateContainer(identity), placement.Position, placement.Id, NeverStocked));
        }
        // Source restocking replaces old generated furniture contents once per game day, in one edit.
        using DaggerfallContainerEdit edit = _containers.Edit();
        IReadOnlyList<DurableIdentityReference> replaced = edit.Empty(new DaggerfallContainer(container.Owner), ended: true);
        if (!playerOwned && placement.ItemGroups.Length != 0)
            foreach (DaggerfallNewItem item in Stock(container.Id, placement, day, factory, uniqueItems, draw, level, race, gender))
                edit.Add(container.Owner, item);
        if (!edit.Publish()) throw new InvalidOperationException($"Property container '{placement.Id}' could not be stocked: {edit.Refusal}.");
        foreach (DurableIdentityReference item in replaced)
        {
            _instances.RemoveUnique(item.Value);
            _containers.Entities.Destroy(item);
            uniqueItems.Remove(item);
        }
        return _ground[container.Id] = container with { StockedDay = day };
    }

    /// <summary>What a source container holds on one day: things of one of its groups, each further one less likely.</summary>
    private IEnumerable<DaggerfallNewItem> Stock(long id, DaggerfallPropertyContainerPlacement placement, long day, DaggerfallItemFactory factory,
        DaggerfallUniqueItemAllocator uniqueItems, Func<string, int, int, int> draw, int level, string race, string gender)
    {
        string key = $"property:{_activeProfile.LogicalId}:{placement.Id}:{day}";
        string group = DaggerfallItemFactory.PlayerGroup(placement.ItemGroups[draw(key + ":group", 0, placement.ItemGroups.Length - 1)], gender);
        // StockHouseContainer gives the player's race and gender only to the clothing, armor and magic items it draws.
        bool appearance = DaggerfallItemFactory.TakesAppearance(group);
        int continuation = 100;
        int ordinal = 0;
        do
        {
            DaggerfallCreatedItem item = factory.Create(new(group, $"{key}:{ordinal}", DaggerfallItemOwner.Ground(id), Level: level,
                Race: appearance ? race : null, Gender: appearance ? gender : null));
            yield return item.Stackable
                ? new(item.Metadata, InventoryStackId.Parse($"daggerfall.property.{id}.{day}.{ordinal}"), item.Quantity)
                : new(item.Metadata, uniqueItems.AllocateReference());
            ordinal++;
            continuation >>= 1;
        } while (draw(key + $":continue:{ordinal}", 0, 99) <= continuation);
    }

    /// <summary>Creates a selected quest item directly in the actual ground inventory owner, and answers where it is.</summary>
    internal DaggerfallPlacedItem CreateQuestItem(DaggerfallCreatedItem created, WorldPoint position,
        DaggerfallUniqueItemAllocator uniqueItems)
    {
        DurableIdentityReference identity = _identities.Allocate(DurableIdentityKind.Container);
        long id = checked((long)identity.Value);
        InventoryStackId? stack = created.Stackable ? InventoryStackId.Parse($"daggerfall.quest.ground.{id}") : null;
        DurableIdentityReference? unique = created.Stackable ? null : uniqueItems.AllocateReference();
        EntityId owner = CreateContainer(identity);
        try
        {
            _containers.Add(owner, [stack is not null ? new(created.Metadata, stack, created.Quantity) : new(created.Metadata, unique!.Value)]);
        }
        catch
        {
            if (unique is { } item) uniqueItems.Remove(item);
            DestroyContainer(identity);
            _identities.Remove(identity);
            throw;
        }
        _ground.Add(id, new(_activeProfile, id, owner, position));
        return new(DaggerfallItemOwner.Ground(id), stack, unique?.Value);
    }

    /// <summary>
    /// Places a quest item's unique item or stacks at a position: piles already on the ground move there, and anything
    /// else is transferred into a new pile, whose id is returned (null when the piles only moved).
    /// </summary>
    internal long? PlaceQuestItem(ulong[] uniqueItemIds, (DaggerfallItemOwner Owner, string StackId)[] stacks, WorldPoint position,
        DaggerfallItemOwner[] owners, Action<DaggerfallItemOwner> transfer)
    {
        if (owners.Length == 0) throw new NotSupportedException("A consumed quest item has no physical owner to place again.");
        if (owners.All(owner => owner.Scope == "ground" && _ground.ContainsKey(owner.Id)))
        {
            RelocateQuestItem(uniqueItemIds, stacks, position);
            return null;
        }
        var identity = _identities.Allocate(DurableIdentityKind.Container);
        long id = checked((long)identity.Value);
        EntityId owner = CreateContainer(identity);
        try
        {
            transfer(DaggerfallItemOwner.Ground(id));
            _ground.Add(id, new(_activeProfile, id, owner, position));
            foreach (long source in owners.Where(value => value.Scope == "ground").Select(value => value.Id).Distinct())
                RetireEmptyPile(source);
            return id;
        }
        catch
        {
            DestroyContainer(identity);
            _identities.Remove(identity);
            throw;
        }
    }

    private void RelocateQuestItem(ulong[] uniqueItemIds, (DaggerfallItemOwner Owner, string StackId)[] stacks, WorldPoint position)
    {
        if (uniqueItemIds.Length == 1 && !_instances.ContainsUnique(uniqueItemIds[0])
            || uniqueItemIds.Length == 0 && stacks.Length == 0)
            throw new NotSupportedException("A consumed quest item has no physical owner to place again.");
        DaggerfallItemOwner[] owners = uniqueItemIds.Length == 1
            ? [_instances.RequireUnique(uniqueItemIds[0]).Owner]
            : stacks.Select(stack => stack.Owner).Distinct().ToArray();
        if (owners.Any(owner => owner.Scope != "ground" || !_ground.ContainsKey(owner.Id)))
            throw new NotSupportedException("A quest item can be placed again only while all its canonical owners are ground piles.");
        foreach (var stack in stacks)
        {
            var owner = stack.Owner;
            var id = InventoryStackId.Parse(stack.StackId);
            var metadata = _instances.RequireStack(owner, id);
            if (!_containers.Read(_ground[owner.Id].Owner).Stacks.Any(value => value.Id == id && value.Definition.Value == metadata.ItemId && value.Quantity > 0))
                throw new NotSupportedException($"Quest stack '{stack.StackId}' has no actual ground contents to place.");
        }
        foreach (var owner in owners)
        {
            var container = _ground[owner.Id];
            _ground[container.Id] = container with { Profile = _activeProfile, Position = position };
        }
    }

    internal InventoryStackId ResolveTakeDestination(long id, InventoryStackId source, InventoryStackId freshDestination)
    {
        DaggerfallItemInstanceMetadata metadata = _instances.RequireStack(DaggerfallItemOwner.Ground(id), source);
        if (_ground[id].PropertyPlacement is not null)
            return InventoryStackId.Parse($"{freshDestination.Value}.{_containers.Read(_pack.Owner).StoreRevision}");
        return _containers.Read(_pack.Owner).Stacks.OrderBy(stack => stack.Id.Value, StringComparer.Ordinal)
            .Select(stack => (stack.Id, Metadata: _instances.RequireStack(DaggerfallItemOwner.Player, stack.Id)))
            .Where(candidate => metadata.IsStackCompatibleWith(candidate.Metadata))
            .Select(candidate => candidate.Id).FirstOrDefault() ?? freshDestination;
    }

    /// <summary>
    /// Moves what the player chose from a pile or furniture into the pack, whole or not at all: the answer's stop says why
    /// not, such as the weight the player can carry. A loose pile left empty goes.
    /// </summary>
    internal ContainerMove Take(long id, InventoryContainerSelection selection, ulong expectedWorldRevision)
    {
        if (!TryGet(id, out DaggerfallGroundContainer? container))
            throw new InvalidOperationException("That container is no longer available.");
        if (_containers.Read(_pack.Owner).StoreRevision != expectedWorldRevision)
            throw new InvalidOperationException("Inventory changed. Choose the item again.");
        using DaggerfallContainerEdit edit = _containers.Edit();
        ContainerMove taken = edit.Move(new DaggerfallContainer(container.Owner), _pack, selection);
        if (edit.Publish()) RetireEmptyPile(id);
        return taken;
    }

    private void RetireEmptyPile(long id)
    {
        if (!_ground.TryGetValue(id, out var container)) return;
        InventoryView remaining = _containers.Read(container.Owner);
        if (container.PropertyPlacement is null && container.TreasurePlacement is null && remaining.Stacks.Count == 0 && remaining.UniqueItems.Count == 0)
        {
            _ground.Remove(id);
            DestroyContainer(Identity(id));
            _identities.Remove(Identity(id));
        }
    }

    internal void Restore(IEnumerable<DaggerfallGroundContainerSave> saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        foreach (DaggerfallGroundContainerSave value in saved.OrderBy(value => value.Id))
        {
            value.Validate();
            DurableIdentityReference identity = new(DurableIdentityKind.Container, checked((ulong)value.Id));
            if (_identities.Classify(identity) != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved ground container {value.Id} is not live in the persisted identity ledger.");
            _unloaded.Add(value.Id, value);
        }
        Reconcile();
    }

    private void Materialize(DaggerfallGroundContainerSave value)
    {
        EntityId owner = CreateContainer(Identity(value.Id));
        try
        {
            _containers.Add(owner, DaggerfallNewItem.Of(value.Inventory.Stacks, value.Inventory.UniqueItems));
        }
        catch
        {
            DestroyContainer(Identity(value.Id));
            throw;
        }
        _ground.Add(value.Id, new DaggerfallGroundContainer(value.Profile.Require(), value.Id, owner, new WorldPoint(value.X, value.Y, value.Z), value.PropertyPlacement, value.StockedDay, value.TreasurePlacement));
    }

    private InventoryView ValidatePlayerSelection(InventoryContainerSelection selection)
    {
        InventoryView current = _containers.Read(_pack.Owner);
        if (selection.UniqueEntityId is ulong unique)
        {
            if (!current.UniqueItems.Any(item => item.Entity.Value == unique && item.Definition.Value == selection.Item.Value))
                throw new InvalidOperationException("That item is no longer in your inventory.");
            return current;
        }
        if (selection.Stack is not InventoryStackId stack || !current.Stacks.Any(item => item.Id == stack && item.Definition.Value == selection.Item.Value && item.Quantity >= selection.Quantity))
            throw new InvalidOperationException("That stack is no longer in your inventory with the requested quantity.");
        return current;
    }
}

internal static class DaggerfallGroundContainerDictionaryExtensions
{
    internal static TValue AddAndReturn<TKey, TValue>(this IDictionary<TKey, TValue> values, TKey key, TValue value) where TKey : notnull
    {
        values.Add(key, value);
        return value;
    }
}
