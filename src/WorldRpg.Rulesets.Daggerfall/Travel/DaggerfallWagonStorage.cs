using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Transport;

/// <summary>One Engine-backed wagon owner and its durable Daggerfall identity.</summary>
internal sealed record DaggerfallWagon(long Id, EntityId Owner);

/// <summary>One current wagon save, including the same item meaning used by every other container.</summary>
internal sealed record DaggerfallWagonSave(long Id, DaggerfallInventorySave Inventory)
{
    internal DaggerfallWagonSave Validate()
    {
        if (Id <= 0) throw new ArgumentOutOfRangeException(nameof(Id));
        ArgumentNullException.ThrowIfNull(Inventory);
        Inventory.Validate();
        if (Inventory.Equipment.Length != 0)
            throw new ArgumentException("A wagon cannot carry equipped items.", nameof(Inventory));
        return this;
    }
}

/// <summary>The player's wagon: when it can be reached, what it refuses, and the items that go into and out of it.</summary>
internal sealed class DaggerfallWagonStorage
{
    private readonly DaggerfallContainers _containers;
    private readonly DaggerfallQuestItemExits _exits;
    private readonly DaggerfallDefinitions _definitions;
    private readonly EntityId _player;
    private readonly DurableIdentityAllocator _identities;
    private readonly DaggerfallTransportTuning _tuning;
    private DaggerfallWagon? _wagon;

    internal DaggerfallWagonStorage(DaggerfallContainers containers, DaggerfallDefinitions definitions, EntityId player,
        DurableIdentityAllocator identities, DaggerfallTransportTuning tuning, DaggerfallQuestItemExits exits)
    {
        _exits = exits ?? throw new ArgumentNullException(nameof(exits));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        if (player.Value == 0) throw new ArgumentOutOfRangeException(nameof(player));
        _player = player;
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
    }

    internal DaggerfallWagon? Current => _wagon;
    internal long? Id => _wagon?.Id;
    internal bool Exists => _wagon is not null;
    internal DaggerfallTransportTuning Tuning => _tuning;
    internal long CurrentWeightClassicUnits => Read() is { } contents
        ? contents.Capacity.Where(value => value.Metric == DaggerfallEncumbrancePolicy.ClassicWeightMetric).Sum(value => checked((long)value.Used))
        : 0;

    /// <summary>Makes the wagon's storage when a cart first needs it.</summary>
    internal DaggerfallWagon EnsureCreated()
    {
        if (_wagon is not null) return _wagon;
        DurableIdentityReference identity = _identities.Allocate(DurableIdentityKind.Container);
        return _wagon = new DaggerfallWagon(checked((long)identity.Value), _containers.Create(identity, DaggerfallItemContainers.Wagon));
    }

    internal InventoryView? Read() => _wagon is DaggerfallWagon wagon ? _containers.Read(wagon.Owner) : null;

    internal bool CanAccess(InventoryView player, DaggerfallTransportAccessContext context)
    {
        ArgumentNullException.ThrowIfNull(player);
        context.Validate();
        return context.WagonAllowed(HasCart(player), _tuning.WagonAccessRange);
    }

    /// <summary>Stores what the player chose, whole. Throws, and nothing changes, when the wagon can't take it.</summary>
    internal void TransferToWagon(InventoryContainerSelection selection, DaggerfallTransportAccessContext context, ulong expectedWorldRevision)
    {
        ArgumentNullException.ThrowIfNull(selection);
        EnsureAccessible(context, expectedWorldRevision);
        _exits.RequireMayLeave(selection, _containers.Entities);
        bool isNew = !Exists;
        DaggerfallWagon wagon = EnsureCreated();
        using DaggerfallContainerEdit edit = _containers.Edit();
        edit.Move(new DaggerfallContainer(_player), new Hold(wagon, this), selection);
        if (edit.Publish()) return;
        if (isNew) Discard(wagon);
        throw new InvalidOperationException($"The wagon cannot store that: {edit.Refusal}.");
    }

    /// <summary>Takes what the player chose into the pack, all of it. Throws, and nothing changes, when any part can't go.</summary>
    internal void TransferFromWagon(IEnumerable<InventoryContainerSelection> selections, DaggerfallTransportAccessContext context, ulong expectedWorldRevision)
    {
        ArgumentNullException.ThrowIfNull(selections);
        DaggerfallWagon wagon = _wagon ?? throw new InvalidOperationException("The wagon has no materialized storage.");
        EnsureAccessible(context, expectedWorldRevision);
        DaggerfallContainer hold = new(wagon.Owner), pack = new(_player, Arrivals(wagon));
        using DaggerfallContainerEdit edit = _containers.Edit();
        foreach (InventoryContainerSelection selection in selections) edit.Move(hold, pack, selection);
        if (!edit.Publish()) throw new InvalidOperationException($"That cannot be taken from the wagon: {edit.Refusal}.");
    }

    internal DaggerfallWagonSave? Capture() => _wagon is DaggerfallWagon wagon
        ? new DaggerfallWagonSave(wagon.Id, _containers.Capture(wagon.Owner)).Validate() : null;

    /// <summary>Rebuilds the wagon and what it holds from a save.</summary>
    internal void Restore(DaggerfallWagonSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate();
        if (_wagon is not null) throw new InvalidOperationException("Wagon storage is already materialized.");
        DurableIdentityReference identity = Identity(saved.Id);
        if (_identities.Classify(identity) != DurableIdentityClassification.Live)
            throw new ArgumentException($"Saved wagon {saved.Id} is not live in the persisted identity ledger.", nameof(saved));
        EntityId owner = _containers.Create(identity, DaggerfallItemContainers.Wagon);
        try
        {
            _containers.Add(owner, DaggerfallNewItem.Of(saved.Inventory.Stacks, saved.Inventory.UniqueItems));
        }
        catch
        {
            _containers.Destroy(identity);
            throw;
        }
        _wagon = new DaggerfallWagon(saved.Id, owner);
    }

    /// <summary>The item definitions the player carries that the wagon refuses to store.</summary>
    internal IReadOnlyList<string> RefusedDefinitions(InventoryView player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return player.Stacks.Select(stack => stack.Definition.Value)
            .Concat(player.UniqueItems.Select(item => item.Definition.Value))
            .Distinct(StringComparer.Ordinal)
            .Where(IsTransportation)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private void EnsureAccessible(DaggerfallTransportAccessContext context, ulong expectedWorldRevision)
    {
        InventoryView player = _containers.Read(_player);
        if (!CanAccess(player, context))
            throw new InvalidOperationException("The wagon is unavailable here. A cart and a reachable dungeon exit are required.");
        if (player.StoreRevision != expectedWorldRevision)
            throw new InvalidOperationException("Inventory changed. Choose the item again.");
    }

    private void Discard(DaggerfallWagon wagon)
    {
        _containers.Destroy(Identity(wagon.Id));
        _identities.Remove(Identity(wagon.Id));
        _wagon = null;
    }

    private bool IsTransportation(string item) =>
        _definitions.RequireItem(new DaggerfallItemId(item)).Template?.Groups.Contains("Transportation", StringComparer.Ordinal) == true;

    private static bool HasCart(InventoryView inventory) => inventory.UniqueItems.Any(item => item.Definition.Value == DaggerfallTransportPolicy.CartItemId);

    private static DurableIdentityReference Identity(long id) => new(DurableIdentityKind.Container, checked((ulong)id));

    private static string Arrivals(DaggerfallWagon wagon) => $"daggerfall.wagon.{wagon.Id}";

    /// <summary>The wagon as something to fill: no horse, cart or ship, and only so much weight.</summary>
    private sealed class Hold(DaggerfallWagon wagon, DaggerfallWagonStorage storage) : DaggerfallContainer(wagon.Owner, Arrivals(wagon))
    {
        public override bool Takes(ItemDefinition item) => !storage.IsTransportation(item.Id.Value);

        public override ulong? Limit(CapacityMetricId measure) => measure == DaggerfallEncumbrancePolicy.ClassicWeightMetric
            ? checked((ulong)storage._tuning.WagonCapacityClassicUnits) : null;
    }
}
