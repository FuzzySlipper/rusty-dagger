using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallGroundContainersTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mixed_quest_placement_retires_only_emptied_source_piles(bool retainOtherContents)
    {
        using EntityDirectory entities = new();
        InventoryStore store = new();
        EntityId player = entities.Create(new(DurableIdentityKind.Actor, 1), new("player"));
        store.RegisterInventory(new InventoryState(player));
        entities.Store.Add(player, new InventoryComponent(store, player));
        ItemDefinition apples = new(ItemDefinitionId.Parse("apple"), ItemKind.Fungible, 20);
        DaggerfallItemInstances instances = new();
        DaggerfallContainers containers = new(store, entities,
            new Dictionary<InventoryItemId, ItemDefinition> { [new("apple")] = apples }, instances);
        var stack = InventoryStackId.Parse("player.apples");
        new InventoryComponent(store, player).Grant(apples, stack, 5);
        instances.RegisterStack(DaggerfallItemOwner.Player, stack, Metadata(DaggerfallItemOwner.Player));
        DurableIdentityAllocator identities = new(DurableIdentityKind.Container, 100);
        DaggerfallGroundContainers ground = new(containers, instances, new DaggerfallContainer(player), identities,
            Profile(DaggerfallWorldProfileKind.Exterior, "charing-exterior"), QuestItemDropsFake.Exits(instances));
        var old = ground.Drop(new(new("apple"), 3, stack), default, store.Revision);
        var dropped = containers.Read(old.Owner).Stacks.Single().Id;
        if (retainOtherContents)
        {
            var other = InventoryStackId.Parse("other.apples");
            containers.Add(old.Owner, [new(Metadata(DaggerfallItemOwner.Ground(old.Id)), other, 1)]);
        }
        (DaggerfallItemOwner, string)[] stacks = [(DaggerfallItemOwner.Ground(old.Id), dropped.Value), (new DaggerfallItemOwner("player", 0), stack.Value)];
        ground.PlaceQuestItem([], stacks, new(4, 0, 8), [DaggerfallItemOwner.Ground(old.Id), DaggerfallItemOwner.Player], target =>
        {
            var destination = entities.Resolve(new(DurableIdentityKind.Container, checked((ulong)target.Id)));
            using DaggerfallContainerEdit edit = containers.Edit();
            foreach ((EntityId source, InventoryStackId moved) in new[] { (old.Owner, dropped), (player, stack) })
                edit.MoveStack(new DaggerfallContainer(source), new DaggerfallContainer(destination), moved, containers.Read(source).Stacks.Single(value => value.Id == moved).Quantity);
            Assert.True(edit.Publish());
        });
        Assert.Equal(retainOtherContents, ground.TryGet(old.Id, out _));
        Assert.Equal(retainOtherContents, store.TryGetInventory(old.Owner, out _));
        Assert.Equal(retainOtherContents, entities.TryResolve(new(DurableIdentityKind.Container, checked((ulong)old.Id)), out _));
        Assert.Equal(retainOtherContents ? DurableIdentityClassification.Live : DurableIdentityClassification.Removed,
            identities.Classify(new(DurableIdentityKind.Container, checked((ulong)old.Id))));
        Assert.Equal(5UL, ground.Capture().Single(value => value.Id != old.Id).Inventory.Stacks.Aggregate(0UL, (sum, value) => sum + value.Quantity));
        if (retainOtherContents) Assert.Equal(1UL, ground.Read(old.Id)!.Stacks.Single().Quantity);
    }

    [Fact]
    public void Drop_and_partial_take_are_engine_transfers_and_profile_scoped()
    {
        using EntityDirectory entities = new();
        InventoryStore store = new();
        EntityId player = entities.Create(new DurableIdentityReference(DurableIdentityKind.Actor, 1), new EntityTypeId("player"));
        store.RegisterInventory(new InventoryState(player));
        entities.Store.Add(player, new InventoryComponent(store, player));
        ItemDefinition apples = new(ItemDefinitionId.Parse("apple"), ItemKind.Fungible, 20);
        DaggerfallItemInstances instances = new();
        DaggerfallContainers containers = new(store, entities, new Dictionary<InventoryItemId, ItemDefinition>
        {
            [new InventoryItemId("apple")] = apples,
        }, instances);
        InventoryStackId playerStack = InventoryStackId.Parse("player.apples");
        new InventoryComponent(store, player).Grant(apples, playerStack, 5);
        List<DaggerfallStackChange> changes = [];
        instances.StackChanged += changes.Add;
        instances.RegisterStack(DaggerfallItemOwner.Player, playerStack, Metadata(DaggerfallItemOwner.Player));
        DaggerfallWorldProfileKey exterior = Profile(DaggerfallWorldProfileKind.Exterior, "charing-exterior");
        DaggerfallWorldProfileKey interior = Profile(DaggerfallWorldProfileKind.Interior, "charing-interior");
        DurableIdentityAllocator identities = new(DurableIdentityKind.Container, 100);
        DaggerfallGroundContainers ground = new(containers, instances, new DaggerfallContainer(player), identities, exterior, QuestItemDropsFake.Exits(instances));

        Assert.Throws<InvalidOperationException>(() => ground.Drop(new(new InventoryItemId("apple"), 3, playerStack),
            new WorldPoint(4, 0, 8), store.Revision - 1));
        Assert.Empty(ground.All);
        Assert.Equal(5UL, containers.Read(player).Stacks.Single().Quantity);
        DaggerfallGroundContainer pile = ground.Drop(new(new InventoryItemId("apple"), 3, playerStack), new WorldPoint(4, 0, 8), store.Revision);

        Assert.Equal(100, pile.Id);
        Assert.Equal(exterior, pile.Profile);
        Assert.Equal(2UL, containers.Read(player).Stacks.Single().Quantity);
        Assert.Equal(3UL, Assert.Single(ground.Read(pile.Id)!.Stacks).Quantity);
        InventoryStackId droppedStack = ground.Read(pile.Id)!.Stacks.Single().Id;
        Assert.Equal(DaggerfallItemOwner.Ground(pile.Id), instances.RequireStack(DaggerfallItemOwner.Ground(pile.Id), droppedStack).Owner);

        ground.SwitchProfile(interior);
        Assert.Empty(ground.All);
        Assert.False(store.TryGetInventory(pile.Owner, out _));
        Assert.False(entities.Store.IsAlive(pile.Owner));
        Assert.Equal(DurableEntityResolution.Unloaded,
            entities.Classify(new(DurableIdentityKind.Container, checked((ulong)pile.Id)), identities));
        Assert.Equal(3UL, ground.Capture().Single().Inventory.Stacks.Single().Quantity);
        Assert.Null(ground.Read(pile.Id));
        Assert.Throws<InvalidOperationException>(() => ground.Take(pile.Id,
            new(new InventoryItemId("apple"), 1, playerStack, InventoryStackId.Parse("return.apples")), store.Revision));
        Assert.Equal(2UL, containers.Read(player).Stacks.Single().Quantity);

        ground.SwitchProfile(exterior);
        Assert.NotEqual(pile.Owner, ground.All[pile.Id].Owner);
        Assert.Equal(DurableEntityResolution.Materialized,
            entities.Classify(new(DurableIdentityKind.Container, checked((ulong)pile.Id)), identities));
        InventoryStackId destination = ground.ResolveTakeDestination(pile.Id, droppedStack, InventoryStackId.Parse("return.apples"));
        _ = ground.Take(pile.Id, new(new InventoryItemId("apple"), 2, droppedStack, destination), store.Revision);

        Assert.Equal(4UL, containers.Read(player).Stacks.Single().Quantity);
        Assert.Equal(1UL, Assert.Single(ground.Read(pile.Id)!.Stacks).Quantity);
        Assert.Equal(DaggerfallItemOwner.Player, instances.RequireStack(DaggerfallItemOwner.Player, destination).Owner);
        Assert.Equal(new(DaggerfallItemOwner.Ground(pile.Id), droppedStack, DaggerfallItemOwner.Player, destination, SourceRetired: false), changes.Last());

        _ = ground.Take(pile.Id, new(new InventoryItemId("apple"), 1, droppedStack, destination), store.Revision);
        Assert.Equal(new(DaggerfallItemOwner.Ground(pile.Id), droppedStack, DaggerfallItemOwner.Player, destination), changes.Last());
        Assert.Empty(ground.All);
        Assert.Empty(ground.Capture());
        Assert.Null(ground.Read(pile.Id));
        Assert.False(store.TryGetInventory(pile.Owner, out _));
        Assert.Equal(DurableIdentityClassification.Removed,
            identities.Classify(new DurableIdentityReference(DurableIdentityKind.Container, (ulong)pile.Id)));
    }

    [Fact]
    public void Unloaded_mixed_pile_survives_save_rebase_and_readmission_without_reissuing_identities()
    {
        using EntityDirectory entities = new();
        InventoryStore store = new();
        EntityId player = entities.Create(new(DurableIdentityKind.Actor, 1), new("player"));
        store.RegisterInventory(new InventoryState(player));
        entities.Store.Add(player, new InventoryComponent(store, player));
        var definitions = new Dictionary<InventoryItemId, ItemDefinition>
        {
            [new("apple")] = new(ItemDefinitionId.Parse("apple"), ItemKind.Fungible, 20),
            [new("ring")] = new(ItemDefinitionId.Parse("ring"), ItemKind.Unique, 1),
        };
        DaggerfallItemInstances instances = new();
        DaggerfallContainers containers = new(store, entities, definitions, instances);
        var ledger = DurableIdentityAllocator.Restore(new([
            new(DurableIdentityKind.Container, 100, [99], []),
            new(DurableIdentityKind.Item, 201, [200], []),
        ]));
        var profile = Profile(DaggerfallWorldProfileKind.Exterior, "charing-exterior");
        DaggerfallGroundContainers ground = new(containers, instances, new DaggerfallContainer(player), ledger, profile, QuestItemDropsFake.Exits(instances));
        var saved = new DaggerfallGroundContainerSave(DaggerfallWorldProfileKeySave.Capture(profile), 99, 819.3f, 2, -4,
            new([new("apples", "apple", 3, Metadata(DaggerfallItemOwner.Ground(99)).Capture())],
                [new("ring", 200, Metadata(DaggerfallItemOwner.Ground(99)).Capture())], []));
        ground.Restore([saved]);
        var oldOwner = ground.All[99].Owner;
        var oldItem = entities.Resolve(new(DurableIdentityKind.Item, 200));
        var origin = DaggerfallExteriorWorldOrigin.At(new(10, 10));
        ground.ReconcileExteriorResidency(DaggerfallExteriorSessionOrigin.ResidentAt([new(10, 10)], origin));
        Assert.Empty(ground.All);
        Assert.False(store.TryGetInventory(oldOwner, out _));
        Assert.False(entities.Store.IsAlive(oldOwner));
        Assert.False(entities.Store.IsAlive(oldItem));
        Assert.Equal(DurableEntityResolution.Unloaded, entities.Classify(new(DurableIdentityKind.Container, 99), ledger));
        Assert.Equal(DurableEntityResolution.Unloaded, entities.Classify(new(DurableIdentityKind.Item, 200), ledger));
        Assert.Equal(DurableEntityResolution.NeverIssued, entities.Classify(new(DurableIdentityKind.Item, 900), ledger));
        var delta = new System.Numerics.Vector3(-819, -2, 0);
        ground.RebaseActive(delta);
        var captured = Assert.Single(ground.Capture());
        Assert.Equal(saved.X + delta.X, captured.X);
        Assert.Equal(saved.Inventory.Stacks, captured.Inventory.Stacks);
        Assert.Equal(saved.Inventory.UniqueItems, captured.Inventory.UniqueItems);
        Assert.Equal(saved.Inventory.Equipment, captured.Inventory.Equipment);

        using EntityDirectory restoredEntities = new();
        InventoryStore restoredStore = new();
        EntityId restoredPlayer = restoredEntities.Create(new(DurableIdentityKind.Actor, 1), new("player"));
        restoredStore.RegisterInventory(new InventoryState(restoredPlayer));
        restoredEntities.Store.Add(restoredPlayer, new InventoryComponent(restoredStore, restoredPlayer));
        var restoredLedger = DurableIdentityAllocator.Restore(ledger.CaptureState());
        DaggerfallItemInstances restoredInstances = new();
        DaggerfallGroundContainers restored = new(new(restoredStore, restoredEntities, definitions, restoredInstances), restoredInstances,
            new DaggerfallContainer(restoredPlayer), restoredLedger, profile, QuestItemDropsFake.Exits(restoredInstances));
        restored.ReconcileExteriorResidency(DaggerfallExteriorSessionOrigin.ResidentAt([new(10, 10)], origin with { Compensation = delta }));
        restored.Restore([captured]);
        Assert.Equal(DurableEntityResolution.Unloaded, restoredEntities.Classify(new(DurableIdentityKind.Container, 99), restoredLedger));
        restored.ReconcileExteriorResidency(DaggerfallExteriorSessionOrigin.ResidentAt([new(11, 10)], origin with { Compensation = delta }));
        Assert.Equal(3UL, restored.Read(99)!.Stacks.Single().Quantity);
        Assert.Single(restored.Read(99)!.UniqueItems);
        Assert.Equal(DurableEntityResolution.Materialized, restoredEntities.Classify(new(DurableIdentityKind.Item, 200), restoredLedger));
        Assert.Equal(100UL, restoredLedger.NextIdentity(DurableIdentityKind.Container));
        Assert.Equal(201UL, restoredLedger.NextIdentity(DurableIdentityKind.Item));
        restored.ReconcileExteriorResidency(DaggerfallExteriorSessionOrigin.ResidentAt([new(11, 10)], origin with { Compensation = delta }));
        Assert.Single(restored.All);
        Assert.Equal(2, restoredStore.InventoryOwners.Count());
    }

    [Fact]
    public void A_loose_pile_moves_where_its_body_rests_and_is_saved_there_while_source_piles_stay_put()
    {
        using EntityDirectory entities = new();
        InventoryStore store = new();
        EntityId player = entities.Create(new(DurableIdentityKind.Actor, 1), new("player"));
        store.RegisterInventory(new InventoryState(player));
        entities.Store.Add(player, new InventoryComponent(store, player));
        ItemDefinition apples = new(ItemDefinitionId.Parse("apple"), ItemKind.Fungible, 20);
        DaggerfallItemInstances instances = new();
        DaggerfallContainers containers = new(store, entities, new Dictionary<InventoryItemId, ItemDefinition> { [new("apple")] = apples }, instances);
        var stack = InventoryStackId.Parse("player.apples");
        new InventoryComponent(store, player).Grant(apples, stack, 5);
        instances.RegisterStack(DaggerfallItemOwner.Player, stack, Metadata(DaggerfallItemOwner.Player));
        DaggerfallGroundContainers ground = new(containers, instances, new DaggerfallContainer(player), new(DurableIdentityKind.Container, 100),
            Profile(DaggerfallWorldProfileKind.Interior, "charing-interior"), QuestItemDropsFake.Exits(instances));
        DaggerfallGroundContainer pile = ground.Drop(new(new("apple"), 3, stack), new WorldPoint(1, .9f, 2), store.Revision);

        Assert.Equal([pile.Id], ground.Loose.Select(value => value.Id));
        // Three apples of the template's two quarter-kilograms each.
        Assert.Equal(1.5, ground.Kilograms(pile.Id, _ => new DaggerfallItemDefinition(new("apple"), DaggerfallItemKind.Fungible, 20, 2, 1)), 6);
        ground.Move(pile.Id, new WorldPoint(1.4f, 0, 2.5f));
        DaggerfallGroundContainerSave saved = Assert.Single(ground.Capture());
        Assert.Equal((1.4f, 0f, 2.5f), (saved.X, saved.Y, saved.Z));
        Assert.Throws<InvalidOperationException>(() => ground.Move(pile.Id + 1, new WorldPoint(0, 0, 0)));
    }

    [Fact]
    public void Furniture_is_restocked_once_a_day_and_keeps_what_it_held_when_that_fails()
    {
        using GuildMakerFixture f = new();
        DurableIdentityAllocator identities = new(DurableIdentityKind.Container, 100);
        DaggerfallGroundContainers ground = new(f.ItemContainers, f.Instances, new DaggerfallContainer(f.PlayerEntity), identities,
            Profile(DaggerfallWorldProfileKind.Interior, "charing-interior"), QuestItemDropsFake.Exits(f.Instances));
        DaggerfallPropertyContainerPlacement rack = new("rack", new WorldPoint(1, 0, 1), ["Weapons"], []);
        DaggerfallItemFactory factory = new(f.Definitions, RandomMinimum.Create());
        ulong[] Stock(long day, Func<string, int, int, int> draw)
        {
            DaggerfallGroundContainer placed = ground.EnsureProperty(rack, day, false, factory, f.UniqueItems, draw, 1, "breton", "male");
            return Held(placed);
        }
        ulong[] Held(DaggerfallGroundContainer placed) => [.. f.ItemContainers.Read(placed.Owner).UniqueItems.Select(item => f.Entities.IdentityOf(item.Entity).Value)];
        int Never(string key, int minimum, int maximum) => key.Contains(":continue:") ? maximum : minimum;

        ulong first = Assert.Single(Stock(5, Never));
        Assert.Equal([first], Stock(5, Never));
        ulong second = Assert.Single(Stock(6, Never));
        Assert.NotEqual(first, second);
        Assert.False(f.Instances.ContainsUnique(first));
        Assert.True(f.Instances.ContainsUnique(second));

        Assert.Throws<InvalidOperationException>(() => Stock(7, (key, minimum, maximum) =>
            key.Contains(":continue:") ? throw new InvalidOperationException("The draw failed.") : minimum));
        DaggerfallGroundContainer kept = Assert.Single(ground.All.Values);
        Assert.Equal([second], Held(kept));
        Assert.Equal(6, kept.StockedDay);
        Assert.NotEqual(second, Assert.Single(Stock(7, Never)));
    }

    private static DaggerfallWorldProfileKey Profile(DaggerfallWorldProfileKind kind, string id) =>
        new DaggerfallWorldProfileKey(new DaggerfallSiteId(1, 2), kind, id).Validate();

    private static DaggerfallItemInstanceMetadata Metadata(DaggerfallItemOwner owner) =>
        new DaggerfallItemInstanceMetadata("apple", "none", 0, 0, 0, true, false, null, null, null, owner).Validate();
}
