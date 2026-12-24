using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>What Daggerfall adds to Rusty Worlds' containers: holders, new items, item details and who hears of a move.</summary>
public sealed class DaggerfallContainersTests
{
    [Fact]
    public void A_holder_is_a_live_entity_and_gets_one_inventory()
    {
        using ItemHoldersFixture f = new();
        EntityId wagon = f.Container(DaggerfallItemContainers.Wagon, 3);

        Assert.Throws<InvalidOperationException>(() => f.Containers.Register(wagon));
        Assert.Throws<InvalidOperationException>(() => f.Containers.Register(new EntityId(987_654)));
        Assert.True(f.Entities.Store.Has<InventoryComponent>(wagon));
    }

    [Fact]
    public void New_items_that_cannot_all_go_in_leave_nothing_behind()
    {
        using ItemHoldersFixture f = new();
        EntityId wagon = f.Container(DaggerfallItemContainers.Wagon, 3);
        DurableIdentityReference sword = f.UniqueItems.AllocateReference();
        DaggerfallNewItem gold = f.NewGold("gold", 5);

        Assert.Throws<InvalidOperationException>(() => f.Containers.Add(wagon, [f.NewWeapon(sword), gold, gold]));

        Assert.Empty(f.Containers.Read(wagon).Stacks);
        Assert.Empty(f.Containers.Read(wagon).UniqueItems);
        Assert.False(f.Entities.TryResolve(sword, out _));
        Assert.False(f.Instances.ContainsUnique(sword.Value));
        Assert.False(f.Instances.ContainsStack(DaggerfallItemOwner.Wagon(3), gold.Stack!));

        f.Containers.Add(wagon, [f.NewWeapon(sword), gold]);
        Assert.Equal(DaggerfallItemOwner.Wagon(3), f.Instances.RequireUnique(sword.Value).Owner);
        Assert.Equal(DaggerfallItemOwner.Wagon(3), f.Instances.RequireStack(DaggerfallItemOwner.Wagon(3), gold.Stack!).Owner);
    }

    [Fact]
    public void A_move_takes_details_along_and_is_told_once_it_has_happened()
    {
        using ItemHoldersFixture f = new();
        EntityId wagon = f.Container(DaggerfallItemContainers.Wagon, 3);
        DaggerfallItemOwner cart = DaggerfallItemOwner.Wagon(3);
        InventoryStackId gold = f.Gold(DaggerfallItemOwner.Player, f.Player, "gold", 5, "quest.1"), part = InventoryStackId.Parse("part");
        var (weapon, id) = f.Weapon();
        List<string> told = [];
        f.Instances.StackChanged += change =>
        {
            // Everything the edit moved is in place by the time anyone hears of it.
            Assert.Single(f.Containers.Read(wagon).UniqueItems);
            Assert.Equal("quest.1", f.Instances.RequireStack(cart, part).QuestId);
            told.Add($"{change.Source.Value} to {change.Destination!.Value}, {(change.SourceRetired ? "all" : "some")}");
        };
        f.Instances.Transferred += (item, from, to) => told.Add($"{item.ItemId} from {from.Scope} to {to.Scope}");

        using DaggerfallContainerEdit edit = f.Containers.Edit();
        DaggerfallContainer pack = new(f.Player), into = new(wagon);
        edit.MoveStack(pack, into, gold, 2, part);
        edit.MoveStack(pack, into, gold, 3);
        edit.MoveUnique(pack, into, new EntityId(weapon.EntityId));
        Assert.Empty(told);
        Assert.True(edit.Publish());

        string coin = f.Instances.RequireStack(cart, part).ItemId;
        Assert.Equal(["gold to part, all", $"{coin} from player to wagon", "gold to gold, all", $"{coin} from player to wagon",
            "template-121-daedric from player to wagon"], told);
        Assert.False(f.Instances.ContainsStack(DaggerfallItemOwner.Player, gold));
        Assert.Equal([2UL, 3UL], f.Containers.Read(wagon).Stacks.Select(stack => stack.Quantity).Order());
        Assert.Equal(cart, f.Instances.RequireUnique(id).Owner);
    }

    [Fact]
    public void Stacks_join_only_with_the_same_details_and_a_refused_move_changes_nothing()
    {
        using ItemHoldersFixture f = new();
        EntityId wagon = f.Container(DaggerfallItemContainers.Wagon, 3);
        InventoryStackId gold = f.Gold(DaggerfallItemOwner.Player, f.Player, "gold", 5);
        InventoryStackId same = f.Gold(DaggerfallItemOwner.Wagon(3), wagon, "same", 1);
        InventoryStackId stolen = f.Gold(DaggerfallItemOwner.Wagon(3), wagon, "stolen", 1);
        f.Instances.ReplaceStack(DaggerfallItemOwner.Wagon(3), stolen, f.Instances.RequireStack(DaggerfallItemOwner.Wagon(3), stolen) with { Stolen = true });
        f.Gold(DaggerfallItemOwner.Wagon(3), wagon, "gold", 1);
        f.Instances.StackChanged += _ => Assert.Fail("A refused move was told of.");
        ulong revision = f.Store.Revision;

        // Onto a stack with other details, and, with none named, onto its own id, which the wagon already has.
        foreach (InventoryStackId? onto in new[] { stolen, null })
        {
            using DaggerfallContainerEdit edit = f.Containers.Edit();
            Assert.Equal(ContainerStop.Slots, edit.MoveStack(new DaggerfallContainer(f.Player), new DaggerfallContainer(wagon), gold, 2, onto).Stop);
            Assert.False(edit.Publish());
        }
        Assert.Equal(revision, f.Store.Revision);
        Assert.Equal(5UL, Assert.Single(f.Inventory.Read().Stacks).Quantity);

        using DaggerfallContainerEdit joins = f.Containers.Edit();
        Assert.Equal(2UL, joins.MoveStack(new DaggerfallContainer(f.Player), new DaggerfallContainer(wagon), gold, 2, same).Moved);
    }

    [Fact]
    public void A_quest_is_not_told_that_it_moved_its_own_item()
    {
        using ItemHoldersFixture f = new();
        EntityId kept = f.Container(DaggerfallItemContainers.QuestCustody, 9);
        InventoryStackId gold = f.Gold(DaggerfallItemOwner.Player, f.Player, "gold", 5, "quest.1");
        int changed = 0;
        f.Instances.StackChanged += _ => changed++;
        f.Instances.Transferred += (_, _, _) => Assert.Fail("The quest was told of its own move.");

        using DaggerfallContainerEdit edit = f.Containers.Edit(byQuest: true);
        edit.MoveStack(new DaggerfallContainer(f.Player), new DaggerfallContainer(kept), gold, 5);
        Assert.True(edit.Publish());

        // What is bound to the stack still follows it.
        Assert.Equal(1, changed);
        Assert.Equal("quest.1", f.Instances.RequireStack(DaggerfallItemOwner.Quest(9), gold).QuestId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_new_stack_joins_one_that_arrived_in_the_same_edit_only_when_they_are_alike(bool stolen)
    {
        using ItemHoldersFixture f = new();
        EntityId wagon = f.Container(DaggerfallItemContainers.Wagon, 3), ground = f.Container(DaggerfallItemContainers.Ground, 7);
        InventoryStackId gold = f.Gold(DaggerfallItemOwner.Player, f.Player, "gold", 5);
        DaggerfallNewItem more = f.NewGold("gold", 2);
        more = more with { Metadata = more.Metadata with { Stolen = stolen } };

        using (DaggerfallContainerEdit edit = f.Containers.Edit())
        {
            edit.MoveStack(new DaggerfallContainer(f.Player), new DaggerfallContainer(wagon), gold, 5);
            edit.MoveStack(new DaggerfallContainer(wagon), new DaggerfallContainer(ground), gold, 5);
            if (stolen) Assert.Throws<InvalidOperationException>(() => edit.Add(ground, more, join: true));
            else
            {
                edit.Add(ground, more, join: true);
                Assert.True(edit.Publish());
            }
        }

        Assert.Equal(stolen ? 0UL : 7UL, f.Containers.Read(ground).Stacks.SingleOrDefault().Quantity);
        Assert.Equal(stolen ? 5UL : 0UL, f.Inventory.Read().Stacks.SingleOrDefault().Quantity);
    }

    [Fact]
    public void A_retired_holder_reports_the_stacks_that_end_and_not_those_an_unloaded_site_keeps()
    {
        using ItemHoldersFixture f = new();
        List<string> ended = [];
        f.Instances.StackChanged += change => ended.Add($"{change.SourceOwner.Id} {change.Source.Value} {change.Destination is null}");
        foreach (bool ends in new[] { true, false })
        {
            EntityId ground = f.Container(DaggerfallItemContainers.Ground, ends ? 7UL : 8UL);
            DaggerfallItemOwner owner = DaggerfallItemOwnership.Of(f.Entities, ground);
            DurableIdentityReference sword = f.UniqueItems.AllocateReference();
            f.Containers.Add(ground, [f.NewWeapon(sword), f.NewGold("gold", 5)]);

            using DaggerfallContainerEdit edit = f.Containers.Edit();
            Assert.Equal([sword], edit.Retire(new DaggerfallContainer(ground), ends));
            Assert.True(edit.Publish());

            Assert.False(f.Store.TryGetInventory(ground, out _));
            Assert.False(f.Instances.ContainsStack(owner, InventoryStackId.Parse("gold")));
        }
        Assert.Equal(["7 gold True"], ended);
    }

    [Fact]
    public void A_retired_wearer_s_things_come_off_in_the_same_edit()
    {
        using ItemHoldersFixture f = new();
        var (item, id) = f.Weapon();
        Assert.Equal(EquipmentMoveOutcome.Applied, new DaggerfallEquipmentMoves(f.Inventory, f.Equipment, TestPayload.Definitions, itemInstances: f.Instances)
            .MoveToSlot(item, new("right-hand")).Outcome);
        DaggerfallContainer wearer = new(f.Player);

        using (DaggerfallContainerEdit worn = f.Containers.Edit())
        {
            worn.Retire(wearer, ended: true);
            Assert.Equal(ContainerStop.Equipped, worn.Refusal);
            Assert.False(worn.Publish());
        }
        Assert.Single(f.Inventory.Read().UniqueItems);
        Assert.NotEmpty(f.Equipment.Read().Assignments);

        using DaggerfallContainerEdit edit = f.Containers.Edit();
        edit.TakeOffAll(f.Player);
        Assert.Equal(id, Assert.Single(edit.Retire(wearer, ended: true)).Value);
        Assert.True(edit.Publish());
        Assert.False(f.Store.TryGetInventory(f.Player, out _));
        Assert.False(f.Store.TryGetEquipment(f.Player, out _));
    }

    [Fact]
    public void The_pack_takes_what_the_player_can_carry_and_nothing_once_overloaded()
    {
        using ItemHoldersFixture f = new();
        EntityId ground = f.Container(DaggerfallItemContainers.Ground, 7);
        DaggerfallContainer pile = new(ground);
        DaggerfallPack pack = new(f.Player, f.Encumbrance);
        ulong room = (ulong)f.Encumbrance.Read().RemainingClassicUnits;
        InventoryStackId gold = f.Gold(DaggerfallItemOwner.Ground(7), ground, "gold", room + 1), arrows = InventoryStackId.Parse("arrows");
        DaggerfallItemDefinition arrow = TestPayload.Definitions.RequireItem(new("arrow"));
        f.Containers.Add(ground, [new(DaggerfallItemInstanceMetadata.Default(arrow, DaggerfallItemOwner.Ground(7)), arrows, 4)]);
        ContainerStop Take(InventoryStackId stack, ulong quantity, Container into)
        {
            using DaggerfallContainerEdit edit = f.Containers.Edit();
            ContainerStop stop = edit.MoveStack(pile, into, stack, quantity).Stop;
            Assert.Equal(stop == ContainerStop.None, edit.Publish());
            return stop;
        }

        Assert.Equal(ContainerStop.Limit, Take(gold, room + 1, pack));
        Assert.Equal(ContainerStop.None, Take(gold, room, pack));
        // Exactly full, the player still takes what weighs nothing; one coin over, not even that.
        Assert.Equal(ContainerStop.None, Take(arrows, 1, pack));
        using (DaggerfallContainerEdit paid = f.Containers.Edit())
        {
            paid.MoveStack(pile, new DaggerfallContainer(f.Player), gold, 1, gold);
            Assert.True(paid.Publish());
        }
        Assert.Equal(ContainerStop.NotTaken, Take(arrows, 1, pack));
    }
}
