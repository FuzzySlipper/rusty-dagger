using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.Progression;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using Xunit;
using SlotId = WorldRpg.Kit.Inventory.EquipmentSlotId;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>What a corpse holds, from its actor's death to being filled again, by the corpse owner built without the session.</summary>
public sealed class DaggerfallCorpseContentsTests
{
    private const long Actor = 2_000;

    [Fact]
    public void Death_takes_worn_things_off_and_moves_all_the_actor_had_beside_its_loot()
    {
        using Stage stage = new("thief");
        ulong sword = stage.Wear();
        InventoryStackId purse = stage.Carry("purse", 7);

        stage.Die();

        Assert.True(stage.Corpse.IsInteractable);
        Assert.Empty(stage.Worn);
        Assert.Empty(stage.Containers.Read(stage.ActorEntity).UniqueItems);
        Assert.Empty(stage.Containers.Read(stage.ActorEntity).Stacks);
        Assert.Contains(stage.Contents.UniqueItems, item => stage.Actors.Entities.IdentityOf(item.Entity).Value == sword);
        Assert.Equal(7UL, stage.Contents.Stacks.Single(stack => stack.Id == purse).Quantity);
        Assert.True(stage.Contents.Stacks.Count + stage.Contents.UniqueItems.Count > 2, "The thief's own loot is there as well.");
        Assert.Equal(DaggerfallItemOwner.Corpse(Actor), stage.Instances.RequireUnique(sword).Owner);
        Assert.Equal(DaggerfallItemOwner.Corpse(Actor), stage.Instances.RequireStack(DaggerfallItemOwner.Corpse(Actor), purse).Owner);
    }

    [Fact]
    public void A_death_whose_corpse_cannot_take_everything_leaves_the_actor_wearing_and_carrying_it()
    {
        using Stage stage = new("thief");
        ulong sword = stage.Wear();
        // A stack under the id the corpse's own first loot would get.
        InventoryStackId purse = stage.Carry(DaggerfallInventoryStackIds.ForLoot(Actor, 3, 0).Value, 7);

        Assert.Throws<InvalidOperationException>(stage.Die);

        Assert.Single(stage.Worn);
        Assert.Equal(7UL, Assert.Single(stage.Containers.Read(stage.ActorEntity).Stacks).Quantity);
        Assert.Equal(DaggerfallItemOwner.Actor(Actor), stage.Instances.RequireUnique(sword).Owner);
        Assert.True(stage.Instances.ContainsStack(DaggerfallItemOwner.Actor(Actor), purse));
        Assert.Empty(stage.Contents.Stacks);
        Assert.Empty(stage.Contents.UniqueItems);
    }

    [Fact]
    public void An_emptied_corpse_that_receives_something_is_offered_again_and_a_full_one_keeps_what_it_has()
    {
        using Stage stage = new("rat");
        stage.Die();
        Assert.False(stage.Corpse.IsRegistered);
        EntityId body = stage.Corpse.Owner;
        stage.TakeAll();
        Assert.False(stage.Corpse.IsInteractable);

        stage.Receive("gift", 3);
        Assert.True(stage.Corpse.IsRegistered);
        Assert.True(stage.Corpse.IsInteractable);
        stage.Receive("second", 2);
        Assert.Equal(["gift 3", "second 2"], stage.Held);

        stage.TakeAll();
        Assert.False(stage.Corpse.IsInteractable);
        Assert.True(stage.Corpse.IsRegistered);
        stage.Receive("third", 1);
        Assert.Equal(["third 1"], stage.Held);
        Assert.True(stage.Corpse.IsInteractable);
        Assert.Equal(body, stage.Corpse.Owner);
    }

    [Fact]
    public void A_stack_joins_one_already_in_the_corpse_only_when_it_is_named()
    {
        using Stage stage = new("rat");
        InventoryStackId purse = stage.Carry("purse", 7);
        stage.Die();
        stage.GiveToPlayer("purse", 2);
        DaggerfallContainer pack = new(stage.Actors.Player.Actor.Entity), body = new(stage.Corpse.Owner);

        using (DaggerfallContainerEdit unnamed = stage.Containers.Edit())
        {
            Assert.Equal(ContainerStop.Slots, unnamed.MoveAll(pack, body).Stop);
            Assert.False(unnamed.Publish());
        }
        Assert.Equal(["purse 7"], stage.Held);

        using DaggerfallContainerEdit named = stage.Containers.Edit();
        named.MoveStack(pack, body, purse, 2, onto: purse);
        Assert.True(named.Publish());
        Assert.Equal(["purse 9"], stage.Held);
    }

    [Fact]
    public void A_restored_corpse_holds_what_it_was_saved_with_and_can_be_filled_again()
    {
        DaggerfallCorpseSave saved;
        DurableIdentityReference container;
        using (Stage before = new("rat"))
        {
            before.Wear();
            before.Carry("purse", 7);
            before.Die();
            container = before.Corpse.ContainerIdentity;
            var (stacks, uniqueItems) = DaggerfallInventorySaveBoundary.CaptureContents(before.Contents, DaggerfallItemOwner.Corpse(Actor), before.Instances, before.Actors.Entities);
            saved = new(Actor, container.Value, 3, true, true, stacks, uniqueItems, 0);
        }

        using Stage after = new("rat");
        after.Loot.Restore([saved], new Dictionary<long, DurableIdentityReference> { [Actor] = container });

        Assert.Equal(["purse 7"], after.Held);
        Assert.Equal(Assert.Single(saved.UniqueItems).EntityId, after.Actors.Entities.IdentityOf(Assert.Single(after.Contents.UniqueItems).Entity).Value);
        after.Receive("gift", 1);
        Assert.Equal(["gift 1", "purse 7"], after.Held);
        after.TakeAll();
        Assert.False(after.Corpse.IsInteractable);
    }

    /// <summary>One dead actor of a kind, with a pack and equipment, a player to loot it, and the corpses over them.</summary>
    private sealed class Stage : IDisposable
    {
        private readonly DaggerfallDefinitions _definitions = TestPayload.Definitions;
        private readonly SpatialMovementSystem _spatial;
        private readonly DaggerfallUniqueItemAllocator _uniqueItems = new(5_000);
        private readonly InventoryStore _store = new();
        private readonly MechanicsEquipmentCoordinator _equipment;

        internal Stage(string kind)
        {
            Actors = TestSessions.ActorsWithNpc(Actor, Dead(), new WorldPoint(0f, 0f, 1f));
            var items = _definitions.Items.Values.Concat(_definitions.TemplateItems.Values)
                .ToDictionary(item => new InventoryItemId(item.Id.Value), DaggerfallActorFactory.ToManagedItem);
            var slots = _definitions.EquipmentSlots.Values.ToDictionary(slot => new SlotId(slot.Id.Value), DaggerfallActorFactory.ToManagedSlot);
            ActorState actor = Actors.Get(Actor);
            DaggerfallActorFactory.RegisterActorInventory(actor, _store);
            _equipment = new(actor.Actor.Get<InventoryComponent>(), actor.Actor.Get<EquipmentComponent>(), Actors.Entities, items, slots);
            Containers = new(_store, Actors.Entities, items, Instances);
            Containers.Register(Actors.Player.Actor.Entity);
            List<string> releases = [];
            _spatial = new(SpatialFake.Create(releases).Service, new ContentFake(releases), null, DaggerfallTuning.Defaults.Spatial);
            DaggerfallActorDefinition player = _definitions.RequireActor(new DaggerfallActorId("player"));
            StatsComponent stats = new DaggerfallMechanicsState().CreateStats(player,
                DaggerfallPlayerVitals.Initial(player.Stats, _definitions.Catalogs.RequireCareer(player.Career!)));
            Loot = new(PerceptionFake.Create().Service, _spatial, Containers, Instances, Actors.Player.Actor.Entity, Actors,
                new Dictionary<long, DaggerfallActorDefinition> { [Actor] = _definitions.RequireActor(new DaggerfallActorId(kind)) }, _definitions,
                RandomMinimum.Create(), _uniqueItems, new ProgressionState(), DaggerfallTuning.Defaults.LootInteraction,
                new DaggerfallCharacterState(_definitions, stats, player));
        }

        internal ActorsState Actors { get; }
        internal DaggerfallItemInstances Instances { get; } = new();
        internal DaggerfallContainers Containers { get; }
        internal DaggerfallCorpseLootModule Loot { get; }
        internal EntityId ActorEntity => Actors.Get(Actor).Actor.Entity;
        internal CorpseContainer Corpse => Loot.Corpses[Actor];
        internal InventoryView Contents => Containers.Read(Corpse.Owner);
        internal IEnumerable<string> Held => Contents.Stacks.Select(stack => $"{stack.Id.Value} {stack.Quantity}").Order(StringComparer.Ordinal);
        internal IReadOnlyList<Rusty.Engine.Mechanics.EquipmentAssignment> Worn =>
            _store.TryGetEquipment(ActorEntity, out EquipmentState? worn) ? worn!.Assignments : [];

        internal ulong Wear()
        {
            DurableIdentityReference id = _uniqueItems.AllocateReference();
            Containers.Add(ActorEntity, [new(DaggerfallItemInstanceMetadata.Default(_definitions.RequireItem(new("template-121-daedric")), DaggerfallItemOwner.Actor(Actor)), id)]);
            _equipment.Equip(new(Actors.Entities.Resolve(id).Value, new("template-121-daedric")), [new SlotId("right-hand")]);
            Assert.NotEmpty(Worn);
            return id.Value;
        }

        internal InventoryStackId Carry(string key, ulong quantity) => Give(ActorEntity, key, quantity);

        internal void GiveToPlayer(string key, ulong quantity) => Give(Actors.Player.Actor.Entity, key, quantity);

        internal void Die() => Loot.Create(new ActorDiedFact(Actor, 77, DaggerfallDamageCause.PhysicalAttack, 3, 3d, 2, 3));

        internal void Receive(string key, ulong quantity) => Loot.ReceiveItems(Actor, () => Give(Corpse.Owner, key, quantity));

        /// <summary>Takes the whole corpse at once.</summary>
        internal void TakeAll() => Assert.Equal(CorpseLootCommitResult.Committed,
            Loot.TryCommitLoot(Assert.IsType<PendingCorpseLoot>(Loot.PrepareResolvedLoot(Actor)), new FactBuffer<IProductFact>()));

        public void Dispose()
        {
            _spatial.Dispose();
            Actors.Dispose();
        }

        private InventoryStackId Give(EntityId holder, string key, ulong quantity)
        {
            InventoryStackId stack = InventoryStackId.Parse(key);
            Containers.Add(holder, [new(DaggerfallItemInstanceMetadata.Default(_definitions.RequireItem(new("gold-piece")), DaggerfallItemOwner.Player), stack, quantity)]);
            return stack;
        }

        private static StatsComponent Dead()
        {
            StatsComponent stats = TestSessions.HealthyMechanics();
            stats.GetTrack(TrackId.Parse("health")).SetCurrent(0, clamp: true);
            return stats;
        }
    }
}
