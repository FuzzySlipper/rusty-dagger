using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;

namespace WorldRpg.Rulesets.Daggerfall.Property;

/// <summary>What the player keeps in each house and ship they own: one container for each, under the property's own key.</summary>
internal sealed class DaggerfallPropertyStorage(DaggerfallContainers containers, DurableIdentityAllocator identities,
    DaggerfallPropertyState state, EntityId player, DaggerfallQuestItemExits exits)
{
    private readonly Dictionary<DaggerfallPropertyStorageKey, Binding> _bindings = [];

    /// <summary>A property's storage, which a newly bought one gets when it is first asked for.</summary>
    internal EntityId Ensure(DaggerfallPropertyStorageKey key) => Bind(key).Owner;

    internal InventoryView Read(DaggerfallPropertyStorageKey key) => containers.Read(Ensure(key));

    internal DaggerfallItemOwner DaggerfallItemOwnerFor(DaggerfallPropertyStorageKey key) => DaggerfallItemOwner.Property(Bind(key).Id);

    /// <summary>Rebuilds every saved storage and what it holds.</summary>
    internal void Restore(DaggerfallPropertySave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate();
        if (_bindings.Count != 0)
            throw new InvalidOperationException("Property storage is already materialized.");
        foreach (DaggerfallPropertyStorageSave storage in saved.Storage) Restore(storage);
    }

    /// <summary>What a save keeps of a storage: what it holds now, or what was saved of one that nothing has asked for yet.</summary>
    internal DaggerfallInventorySave Capture(DaggerfallPropertyStorageKey key)
    {
        if (_bindings.TryGetValue(key.Validate(), out Binding? binding)) return containers.Capture(binding.Owner);
        return state.TryGetStorageSave(key, out DaggerfallPropertyStorageSave saved) ? saved.Inventory : new([], [], []);
    }

    /// <summary>Stores what the player chose, whole. Throws, and nothing changes, when it can't go in.</summary>
    internal void TransferTo(DaggerfallPropertyStorageKey key, DaggerfallContainerSelection selection, ulong expectedWorldRevision)
    {
        ArgumentNullException.ThrowIfNull(selection);
        exits.RequireMayLeave(selection, containers.Entities);
        Binding storage = Bind(key);
        Move(new DaggerfallContainer(player), new DaggerfallContainer(storage.Owner, Arrivals(storage)), selection, expectedWorldRevision);
    }

    /// <summary>Takes what the player chose into the pack, whole. Throws, and nothing changes, when it can't go.</summary>
    internal void TransferFrom(DaggerfallPropertyStorageKey key, DaggerfallContainerSelection selection, ulong expectedWorldRevision)
    {
        ArgumentNullException.ThrowIfNull(selection);
        Binding storage = Bind(key);
        Move(new DaggerfallContainer(storage.Owner), new DaggerfallContainer(player, Arrivals(storage)), selection, expectedWorldRevision);
    }

    private void Move(DaggerfallContainer from, DaggerfallContainer to, DaggerfallContainerSelection selection, ulong expectedWorldRevision)
    {
        if (containers.Read(from.Owner).StoreRevision != expectedWorldRevision)
            throw new InvalidOperationException("Inventory changed. Choose the item again.");
        using DaggerfallContainerEdit edit = containers.Edit();
        edit.Move(from, to, selection);
        if (!edit.Publish()) throw new InvalidOperationException($"That cannot be moved into or out of property storage: {edit.Refusal}.");
    }

    private Binding Bind(DaggerfallPropertyStorageKey key)
    {
        if (_bindings.TryGetValue(key.Validate(), out Binding? binding)) return binding;
        if (state.TryGetStorageSave(key, out DaggerfallPropertyStorageSave saved)) return Restore(saved);
        DurableIdentityReference identity = identities.Allocate(DurableIdentityKind.Container);
        try
        {
            return Bind(key, identity, []);
        }
        catch
        {
            identities.Remove(identity);
            throw;
        }
    }

    private Binding Restore(DaggerfallPropertyStorageSave saved)
    {
        saved.Validate();
        DaggerfallPropertyStorageKey key = new DaggerfallPropertyStorageKey(saved.Key).Validate();
        if (_bindings.ContainsKey(key))
            throw new InvalidOperationException($"Property storage key '{key.Value}' is already materialized.");
        DurableIdentityReference identity = new(DurableIdentityKind.Container, checked((ulong)saved.ContainerId));
        if (identities.Classify(identity) != DurableIdentityClassification.Live)
            throw new ArgumentException($"Saved property storage {saved.ContainerId} is not live in the persisted identity ledger.", nameof(saved));
        return Bind(key, identity, DaggerfallNewItem.Of(saved.Inventory.Stacks, saved.Inventory.UniqueItems));
    }

    private Binding Bind(DaggerfallPropertyStorageKey key, DurableIdentityReference identity, IEnumerable<DaggerfallNewItem> contents)
    {
        long id = checked((long)identity.Value);
        EntityId owner = containers.Create(identity, DaggerfallItemContainers.Property);
        try
        {
            state.BindStorage(key, id);
            containers.Add(owner, contents);
        }
        catch
        {
            containers.Destroy(identity);
            throw;
        }
        return _bindings[key] = new Binding(id, owner);
    }

    private static string Arrivals(Binding storage) => $"daggerfall.property.{storage.Id}";

    private sealed record Binding(long Id, EntityId Owner);
}
