using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallTransportTests
{
    [Fact]
    public void Ship_return_pose_persists_its_detached_land_profile_pose_and_stance()
    {
        DaggerfallTransportPolicy policy = new(DaggerfallTuning.Defaults.Transport);
        Assert.True(policy.BoardShip(true, new(), new(new WorldPoint(1002, 3, 1004), .3f, .1f, CharacterStance.Crouched), new(new(17, 4), DaggerfallWorldProfileKind.Exterior, "land")).Applied);
        DaggerfallTransportPolicy restored = new(DaggerfallTuning.Defaults.Transport);
        restored.Restore(policy.Capture());
        DaggerfallTransportPose left = Assert.IsType<DaggerfallTransportPose>(restored.LeaveShip().Relocation);
        Assert.Equal(new WorldPoint(1002, 3, 1004), left.Position);
        Assert.Equal(.3f, left.YawRadians);
        Assert.Equal(.1f, left.PitchRadians);
        Assert.Equal(CharacterStance.Crouched, left.Stance);
    }

    [Fact]
    public void Mounting_the_horse_stops_running_and_an_interior_transition_leaves_it()
    {
        using Fixture fixture = new();
        fixture.AddCart(20);
        fixture.AddHorse(21);
        DaggerfallTransportPolicy policy = new(DaggerfallTuning.Defaults.Transport);

        DaggerfallTransportActionResult mounted = policy.SelectMount(DaggerfallTransportMode.Horse, fixture.ReadPlayer(), new());

        Assert.True(mounted.Applied);
        Assert.Equal(DaggerfallTransportMode.Horse, policy.Mode);
        Assert.False(policy.CanRun);
        Assert.Equal(128, policy.TravelModifier());

        policy.ForceFootOnInteriorTransition();

        Assert.Equal(DaggerfallTransportMode.Foot, policy.Mode);
        Assert.True(policy.IsOnFoot);
        Assert.True(policy.CanRun);
    }

    [Fact]
    public void Mounts_are_rejected_indoors_and_missing_owned_items_are_reported()
    {
        using Fixture fixture = new();
        DaggerfallTransportPolicy policy = new(DaggerfallTuning.Defaults.Transport);

        DaggerfallTransportActionResult missing = policy.SelectMount(DaggerfallTransportMode.Horse, fixture.ReadPlayer(), new());
        Assert.Equal(DaggerfallTransportRejection.MissingHorse, missing.Rejection);

        fixture.AddHorse(22);
        DaggerfallTransportActionResult indoor = policy.SelectMount(DaggerfallTransportMode.Horse, fixture.ReadPlayer(), new(IsIndoor: true));
        Assert.Equal(DaggerfallTransportRejection.Indoor, indoor.Rejection);
        Assert.Equal(DaggerfallTransportMode.Foot, policy.Mode);

        policy.SelectMount(DaggerfallTransportMode.Horse, fixture.ReadPlayer(), new());
        policy.Reconcile(fixture.ReadPlayer(), DaggerfallWorldProfileKind.Exterior);
        Assert.Equal(DaggerfallTransportMode.Horse, policy.Mode);
        // A profile that is not the exterior admits no mount, however the player came to be in it.
        policy.Reconcile(fixture.ReadPlayer(), DaggerfallWorldProfileKind.Dungeon);
        Assert.Equal(DaggerfallTransportMode.Foot, policy.Mode);

        policy.SelectMount(DaggerfallTransportMode.Horse, fixture.ReadPlayer(), new());
        fixture.DestroyUnique(22);
        policy.Reconcile(fixture.ReadPlayer(), DaggerfallWorldProfileKind.Exterior);
        Assert.Equal(DaggerfallTransportMode.Foot, policy.Mode);
    }

    [Fact]
    public void Ship_boarding_retains_return_pose_in_current_state_and_leaving_returns_it()
    {
        DaggerfallTransportPose pose = new(new WorldPoint(12, 3, -8), 1.2f, -0.3f, CharacterStance.Standing);
        DaggerfallTransportPolicy policy = new(DaggerfallTuning.Defaults.Transport);

        DaggerfallTransportActionResult boarded = policy.BoardShip(true, new(), pose, new(new(17, 4), DaggerfallWorldProfileKind.Exterior, "land"));

        Assert.True(boarded.Applied);
        Assert.True(policy.OnShip);
        Assert.Equal(DaggerfallTransportMode.Foot, policy.Mode);
        Assert.Equal(51, policy.OceanMinutesPerMapPixel());
        DaggerfallTransportSave saved = policy.Capture();

        DaggerfallTransportPolicy restored = new(DaggerfallTuning.Defaults.Transport);
        restored.Restore(saved);
        DaggerfallTransportActionResult left = restored.LeaveShip();

        Assert.True(left.Applied);
        Assert.Equal(pose, left.Relocation);
        Assert.Equal(DaggerfallTransportMode.Foot, restored.Mode);
        Assert.False(restored.OnShip);
        Assert.Equal(DaggerfallTransportSave.Foot, restored.Capture());
    }

    [Fact]
    public void Access_measures_a_dungeon_from_its_nearest_entrance_and_only_an_exterior_is_outdoors()
    {
        DaggerfallDungeonMapContent map = new([], [], [
            new("far", DaggerfallSiteMarkerKind.Entrance, new WorldPoint(10f, 0f, 0f)),
            new("near", DaggerfallSiteMarkerKind.Entrance, new WorldPoint(3f, 0f, 4f)),
            new("exit", DaggerfallSiteMarkerKind.Portal, new WorldPoint(1f, 0f, 0f), "outside")]);

        DaggerfallTransportAccessContext dungeon = DaggerfallTransportAccessContext.At(DaggerfallWorldProfileKind.Dungeon,
            new WorldPoint(0f, 0f, 0f), map, shipAccessAllowed: false);
        Assert.True(dungeon.IsIndoor);
        Assert.True(dungeon.IsDungeon);
        Assert.Equal(5f, dungeon.DungeonExitDistance);
        Assert.False(dungeon.ShipAccessAllowed);

        Assert.Null(DaggerfallTransportAccessContext.At(DaggerfallWorldProfileKind.Dungeon, null, map, true).DungeonExitDistance);
        DaggerfallTransportAccessContext interior = DaggerfallTransportAccessContext.At(DaggerfallWorldProfileKind.Interior,
            new WorldPoint(0f, 0f, 0f), map, true);
        Assert.True(interior.IsIndoor);
        Assert.False(interior.IsDungeon);
        Assert.Null(interior.DungeonExitDistance);
        DaggerfallTransportAccessContext outside = DaggerfallTransportAccessContext.At(DaggerfallWorldProfileKind.Exterior,
            new WorldPoint(0f, 0f, 0f), null, true);
        Assert.False(outside.IsIndoor);
        Assert.True(outside.MountsAllowed);
    }

    [Fact]
    public void A_mount_takes_the_ride_step_and_gallops_only_when_urged_and_allowed()
    {
        using Fixture fixture = new();
        fixture.AddHorse(21);
        DaggerfallTransportPolicy policy = new(DaggerfallTuning.Defaults.Transport);
        PlayerControlState player = new(new WorldPoint(0f, 0f, 0f), 0f, 0f);
        DaggerfallLocomotionStep foot = new(new CharacterStepControls(ForwardSpeed: 4f), false, false, SprintHeld: true);
        Assert.Null(policy.RideTuning);
        Assert.Throws<InvalidOperationException>(() => policy.RideStep(foot, new ProductUpdateState(1f), false, true, player));

        Assert.True(policy.SelectMount(DaggerfallTransportMode.Horse, fixture.ReadPlayer(), new()).Applied);
        ProductUpdateState update = new(1f) { PlanarIntent = new System.Numerics.Vector2(0f, 1f) };
        DaggerfallLocomotionStep held = foot;
        for (int i = 0; i < 20; i++) held = policy.RideStep(foot, update, false, mayGallop: false, player);
        Assert.False(held.Galloping);
        Assert.True(held.Controls.ForwardSpeed > 0f);

        DaggerfallLocomotionStep urged = foot;
        for (int i = 0; i < 20; i++) urged = policy.RideStep(foot, update, false, mayGallop: true, player);
        Assert.True(urged.Galloping);
    }

    [Fact]
    public void Donor_speed_and_travel_constants_are_exposed_as_one_policy()
    {
        using Fixture fixture = new();
        fixture.AddHorse(23);
        DaggerfallTransportPolicy policy = new(DaggerfallTuning.Defaults.Transport);

        Assert.Equal(256, policy.TravelModifier());
        Assert.Equal(255, policy.OceanMinutesPerMapPixel());
        Assert.Equal(150d / 39.5d, policy.MovementSpeed(0, 39.5d), 8);
        Assert.True(policy.SelectMount(DaggerfallTransportMode.Horse, fixture.ReadPlayer(), new()).Applied);
        Assert.Equal(375d / 39.5d, policy.MovementSpeed(0, 39.5d), 8);
    }

    [Fact]
    public void A_quest_item_is_refused_by_the_wagon_and_stays_in_the_pack()
    {
        using Fixture fixture = new();
        fixture.AddCart(30);
        InventoryStackId gold = fixture.AddGold(40, 10);
        fixture.Instances.ReplaceStack(DaggerfallItemOwner.Player, gold,
            fixture.Instances.RequireStack(DaggerfallItemOwner.Player, gold) with { QuestId = "wagon.test", QuestItemSymbol = "gold" });
        DaggerfallWagonStorage wagon = fixture.CreateWagonStorage();

        var refused = Assert.Throws<DaggerfallItemExitRefusedException>(() => wagon.TransferToWagon(
            new(new InventoryItemId("gold-piece"), 4, Stack: gold), new(), fixture.Store.Revision));

        Assert.Equal(DaggerfallQuestItemExits.Refused, refused.Message);
        Assert.Equal(10UL, fixture.ReadPlayer().Stacks.Single(stack => stack.Id == gold).Quantity);
    }

    [Fact]
    public void Wagon_transfer_uses_engine_container_and_preserves_daggerfall_owner_metadata()
    {
        using Fixture fixture = new();
        fixture.AddCart(30);
        InventoryStackId gold = fixture.AddGold(40, 10);
        DaggerfallWagonStorage wagon = fixture.CreateWagonStorage();

        wagon.TransferToWagon(
            new(new InventoryItemId("gold-piece"), 4, Stack: gold), new(), fixture.Store.Revision);

        Assert.Equal(6UL, fixture.ReadPlayer().Stacks.Single(stack => stack.Id == gold).Quantity);
        Assert.Equal(4UL, Assert.Single(wagon.Read()!.Stacks).Quantity);
        Assert.Equal(DaggerfallItemOwner.Wagon(100), fixture.Instances.RequireStack(DaggerfallItemOwner.Wagon(100),
            Assert.Single(wagon.Read()!.Stacks).Id).Owner);
        Assert.Equal(100, wagon.Id);

        InventoryStackId wagonStack = Assert.Single(wagon.Read()!.Stacks).Id;
        wagon.TransferFromWagon([new(new InventoryItemId("gold-piece"), 4, Stack: wagonStack)], new(), fixture.Store.Revision);

        Assert.Equal(10UL, fixture.ReadPlayer().Stacks.Single(stack => stack.Id == gold).Quantity);
        Assert.Empty(wagon.Read()!.Stacks);
        Assert.Throws<InvalidOperationException>(() => fixture.Instances.RequireStack(DaggerfallItemOwner.Wagon(100), wagonStack));
    }

    [Fact]
    public void Wagon_requires_cart_and_dungeon_exit_proximity_and_blocks_transport_items()
    {
        using Fixture fixture = new();
        DaggerfallWagonStorage wagon = fixture.CreateWagonStorage();
        Assert.False(wagon.CanAccess(fixture.ReadPlayer(), new()));

        fixture.AddCart(31);
        Assert.False(wagon.CanAccess(fixture.ReadPlayer(), new(IsDungeon: true, DungeonExitDistance: 6f)));
        Assert.True(wagon.CanAccess(fixture.ReadPlayer(), new(IsDungeon: true, DungeonExitDistance: 4.9f)));

        Assert.Throws<InvalidOperationException>(() => wagon.TransferToWagon(
            new(new InventoryItemId(DaggerfallTransportPolicy.CartItemId), 1, UniqueEntityId: 31), new(), fixture.Store.Revision));
        Assert.False(wagon.Exists);
    }

    [Fact]
    public void A_stack_that_no_longer_matches_stays_apart_into_the_wagon_and_back_out()
    {
        using Fixture fixture = new();
        fixture.AddCart(30);
        InventoryStackId gold = fixture.AddGold(40, 10);
        DaggerfallWagonStorage wagon = fixture.CreateWagonStorage();
        wagon.TransferToWagon(new(new InventoryItemId("gold-piece"), 4, Stack: gold), new(), fixture.Store.Revision);
        wagon.TransferToWagon(new(new InventoryItemId("gold-piece"), 1, Stack: gold), new(), fixture.Store.Revision);
        Assert.Equal(5UL, Assert.Single(wagon.Read()!.Stacks).Quantity);

        fixture.Instances.ReplaceStack(DaggerfallItemOwner.Player, gold, fixture.Instances.RequireStack(DaggerfallItemOwner.Player, gold) with { Stolen = true });
        wagon.TransferToWagon(new(new InventoryItemId("gold-piece"), 2, Stack: gold), new(), fixture.Store.Revision);
        wagon.TransferToWagon(new(new InventoryItemId("gold-piece"), 3, Stack: gold), new(), fixture.Store.Revision);

        Assert.Equal([(false, 5UL), (true, 5UL)], wagon.Read()!.Stacks
            .Select(stack => (fixture.Instances.RequireStack(DaggerfallItemOwner.Wagon(100), stack.Id).Stolen, stack.Quantity)).Order());
        Assert.Empty(fixture.ReadPlayer().Stacks);

        foreach (InventoryStack stack in wagon.Read()!.Stacks)
            wagon.TransferFromWagon([new(new InventoryItemId("gold-piece"), stack.Quantity, Stack: stack.Id)], new(), fixture.Store.Revision);
        Assert.Equal([(false, 5UL), (true, 5UL)], fixture.ReadPlayer().Stacks
            .Select(stack => (fixture.Instances.RequireStack(DaggerfallItemOwner.Player, stack.Id).Stolen, stack.Quantity)).Order());
        Assert.Empty(wagon.Read()!.Stacks);
    }

    [Fact]
    public void Wagon_capacity_and_save_restore_preserve_contents()
    {
        using Fixture fixture = new();
        fixture.AddCart(32);
        InventoryStackId gold = fixture.AddGold(41, 300_001);
        DaggerfallWagonStorage wagon = fixture.CreateWagonStorage();

        Assert.Throws<InvalidOperationException>(() => wagon.TransferToWagon(
            new(new InventoryItemId("gold-piece"), 300_001, Stack: gold), new(), fixture.Store.Revision));
        Assert.False(wagon.Exists);

        fixture.DestroyStack(gold);
        InventoryStackId retained = fixture.AddGold(42, 40);
        wagon.TransferToWagon(new(new InventoryItemId("gold-piece"), 40, Stack: retained), new(), fixture.Store.Revision);
        DaggerfallWagonSave saved = wagon.Capture()!;
        DurableIdentityState identities = fixture.Identities.CaptureState();

        using Fixture restoredFixture = new(identities);
        DaggerfallWagonStorage restored = restoredFixture.CreateWagonStorage();
        restored.Restore(saved);

        Assert.Equal(saved.Id, restored.Id);
        Assert.Equal(40UL, Assert.Single(restored.Read()!.Stacks).Quantity);
        Assert.Equal(DaggerfallItemOwner.Wagon(saved.Id), restoredFixture.Instances.RequireStack(
            DaggerfallItemOwner.Wagon(saved.Id), Assert.Single(restored.Read()!.Stacks).Id).Owner);
    }

    [Fact]
    public void Wagon_unique_transfer_and_save_use_durable_item_identity_when_runtime_id_differs()
    {
        using Fixture fixture = new();
        fixture.AddCart(50);
        fixture.AddUnique(51, "iron-dagger");
        DaggerfallWagonStorage wagon = fixture.CreateWagonStorage();
        Rusty.Engine.Mechanics.UniqueInventoryItem playerItem = fixture.ReadPlayer().UniqueItems.Single(item => item.Definition.Value == "iron-dagger");

        Assert.NotEqual(51UL, playerItem.Entity.Value);
        wagon.TransferToWagon(new(new InventoryItemId("iron-dagger"), 1, UniqueEntityId: playerItem.Entity.Value),
            new(), fixture.Store.Revision);

        Assert.Equal(DaggerfallItemOwner.Wagon(100), fixture.Instances.RequireUnique(51).Owner);
        DaggerfallUniqueSave saved = Assert.Single(wagon.Capture()!.Inventory.UniqueItems);
        Assert.Equal(51UL, saved.EntityId);
        DaggerfallWagonSave wagonSave = wagon.Capture()!;
        DurableIdentityState identitySave = fixture.Identities.CaptureState();
        using Fixture reloadedFixture = new(identitySave);
        DaggerfallWagonStorage reloadedWagon = reloadedFixture.CreateWagonStorage();
        reloadedWagon.Restore(wagonSave);
        Rusty.Engine.Mechanics.UniqueInventoryItem restoredItem = Assert.Single(reloadedWagon.Read()!.UniqueItems);
        Assert.Equal(51UL, reloadedFixture.Entities.IdentityOf(restoredItem.Entity).Value);
        Assert.Equal(DaggerfallItemOwner.Wagon(100), reloadedFixture.Instances.RequireUnique(51).Owner);

        Rusty.Engine.Mechanics.UniqueInventoryItem wagonItem = Assert.Single(wagon.Read()!.UniqueItems);
        wagon.TransferFromWagon([new(new InventoryItemId("iron-dagger"), 1, UniqueEntityId: wagonItem.Entity.Value)],
            new(), fixture.Store.Revision);
        Assert.Equal(DaggerfallItemOwner.Player, fixture.Instances.RequireUnique(51).Owner);
    }

    [Fact]
    public void Transport_projection_is_semantic_and_contains_wagon_access_state()
    {
        using Fixture fixture = new();
        fixture.AddCart(43);
        DaggerfallWagonStorage wagon = fixture.CreateWagonStorage();

        DaggerfallTransportPresentation projection = DaggerfallTransportProjection.Read(new(DaggerfallTuning.Defaults.Transport), fixture.ReadPlayer(), new(), false, wagon);

        Assert.Equal(DaggerfallTransportMode.Foot, projection.Mode);
        Assert.Equal("horse", projection.Options.Single(option => option.Mode == DaggerfallTransportMode.Horse).Id);
        Assert.True(projection.Options.Single(option => option.Mode == DaggerfallTransportMode.Cart).Available);
        Assert.True(projection.Wagon.Accessible);
        Assert.Equal(300_000, projection.Wagon.CapacityClassicUnits);
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly DaggerfallDefinitions Definitions;
        internal readonly EntityDirectory Entities = new();
        internal readonly InventoryStore Store = new();
        internal readonly EntityId Player;
        internal readonly DaggerfallContainers Containers;
        internal readonly MechanicsInventoryCoordinator Inventory;
        internal readonly DaggerfallItemInstances Instances = new();
        internal readonly DurableIdentityAllocator Identities;
        private readonly IReadOnlyDictionary<InventoryItemId, ItemDefinition> _items;

        internal Fixture(DurableIdentityState? restoredIdentities = null)
        {
            Definitions = TestPayload.Definitions;
            _items = Definitions.Items.Values.Concat(Definitions.TemplateItems.Values)
                .ToDictionary(item => new InventoryItemId(item.Id.Value), DaggerfallActorFactory.ToManagedItem);
            Player = Entities.Create(new DurableIdentityReference(DurableIdentityKind.Actor, 1), new EntityTypeId("test.player"));
            Store.RegisterInventory(new InventoryState(Player));
            InventoryComponent component = new(Store, Player);
            Entities.Store.Add(Player, component);
            Inventory = new(component, Entities, _items);
            Containers = new(Store, Entities, _items, Instances);
            Identities = restoredIdentities is null
                ? new DurableIdentityAllocator(DurableIdentityKind.Container, 100)
                : DurableIdentityAllocator.Restore(restoredIdentities);
        }

        internal InventoryView ReadPlayer() => Containers.Read(Player);

        internal void AddHorse(ulong id) => AddUnique(id, DaggerfallTransportPolicy.HorseItemId);
        internal void AddCart(ulong id) => AddUnique(id, DaggerfallTransportPolicy.CartItemId);
        internal void AddUnique(ulong id, string definition) => AddUniqueItem(id, definition);

        internal InventoryStackId AddGold(ulong ordinal, ulong quantity)
        {
            InventoryStackId stack = InventoryStackId.Parse($"fixture.gold.{ordinal}");
            Inventory.Grant(new(new InventoryItemId("gold-piece"), stack, quantity));
            Instances.RegisterDefaultStack(DaggerfallItemOwner.Player, new InventoryStack(stack, ItemDefinitionId.Parse("gold-piece"), quantity),
                Definitions.RequireItem(new DaggerfallItemId("gold-piece")));
            return stack;
        }

        internal void DestroyUnique(ulong id) => Store.DestroyUnique(Entities.Resolve(new DurableIdentityReference(DurableIdentityKind.Item, id)));

        internal void DestroyStack(InventoryStackId stack) => Store.Consume(Player, stack, Store.Read(Player).Stacks.Single(value => value.Id == stack).Quantity);

        internal DaggerfallWagonStorage CreateWagonStorage() => new(Containers, Definitions, Player, Identities, DaggerfallTuning.Defaults.Transport, QuestItemDropsFake.Exits(Instances));

        private void AddUniqueItem(ulong id, string definition)
        {
            Containers.Add(Player, [new(DaggerfallItemInstanceMetadata.Default(Definitions.RequireItem(new DaggerfallItemId(definition)), DaggerfallItemOwner.Player),
                new DurableIdentityReference(DurableIdentityKind.Item, id))]);
        }

        public void Dispose() => Entities.Dispose();
    }
}
