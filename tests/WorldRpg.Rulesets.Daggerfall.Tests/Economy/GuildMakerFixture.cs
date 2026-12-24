using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Guilds;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.World;
using SlotId = WorldRpg.Kit.Inventory.EquipmentSlotId;
using UniqueItem = WorldRpg.Kit.Inventory.UniqueInventoryItem;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The guild makers' inputs built over real Kit inventories, without the session: the player's pack
/// and equipment, a wagon, the item instances, a guild's provider and the paid service transaction.
/// </summary>
internal sealed class GuildMakerFixture : IDisposable
{
    private readonly DaggerfallNpcSite _site = new(0, "Daggerfall", "guild");
    private readonly IRandomService _random = RandomMinimum.Create();

    internal EntityDirectory Entities { get; } = new();
    // A session catalog, so a spell the spellmaker records stays in this fixture.
    internal DaggerfallDefinitions Definitions { get; } = TestPayload.Definitions.ForSession([], DaggerfallSpellConstruction.ValidateDefinition);
    internal DaggerfallItemInstances Instances { get; } = new();
    internal DaggerfallUniqueItemAllocator UniqueItems { get; } = new(5_000);
    internal DaggerfallNpcRegistry Npcs { get; } = new();
    internal DaggerfallSocialState Social { get; }
    internal MechanicsInventoryCoordinator Inventory { get; }
    internal MechanicsEquipmentCoordinator Equipment { get; }
    internal MechanicsInventoryContainerCoordinator Containers { get; }
    internal DaggerfallContainers ItemContainers { get; }
    internal DaggerfallWagonStorage Wagon { get; }
    internal DaggerfallCurrencyService Currency { get; }
    internal DaggerfallServiceTransactions Services { get; }
    internal DaggerfallConcreteGuildServiceRuntime GuildServices { get; }
    internal DaggerfallItemEnchanting Enchanting { get; }
    internal DaggerfallCalendar Calendar { get; set; } = DaggerfallCalendar.Start;
    internal StatsComponent Stats { get; }
    internal EntityId PlayerEntity { get; }
    internal DaggerfallCharacterState Character { get; }

    internal GuildMakerFixture()
    {
        var items = Definitions.Items.Values.Concat(Definitions.TemplateItems.Values)
            .ToDictionary(item => new InventoryItemId(item.Id.Value), DaggerfallActorFactory.ToManagedItem);
        var slots = Definitions.EquipmentSlots.Values.ToDictionary(slot => new SlotId(slot.Id.Value), DaggerfallActorFactory.ToManagedSlot);
        InventoryStore world = new();
        EntityId player = PlayerEntity = Entities.Create(new DurableIdentityReference(DurableIdentityKind.Actor, 1), new EntityTypeId("test.player"));
        world.RegisterInventory(new InventoryState(player, [new InventoryCapacityLimit(DaggerfallEncumbrancePolicy.ClassicWeightMetric, ulong.MaxValue)]));
        world.RegisterEquipment(new EquipmentState(player));
        InventoryComponent pack = new(world, player);
        EquipmentComponent worn = new(world, player);
        Entities.Store.Add(player, pack);
        Entities.Store.Add(player, worn);
        Inventory = new(pack, Entities, items);
        Equipment = new(pack, worn, Entities, items, slots);
        Containers = new(world, Entities, items);
        ItemContainers = new(world, Entities, items, Instances);
        Wagon = new(Containers, Instances, Definitions, player, new DurableIdentityAllocator(DurableIdentityKind.Container, 1),
            DaggerfallTuning.Defaults.Transport, QuestItemDropsFake.Exits(Instances));

        DaggerfallActorDefinition actor = Definitions.RequireActor(new DaggerfallActorId("player"));
        StatsComponent stats = Stats = new DaggerfallMechanicsState().CreateStats(actor,
            DaggerfallPlayerVitals.Initial(actor.Stats, Definitions.Catalogs.RequireCareer("class00")));
        Character = new DaggerfallCharacterState(Definitions, stats, actor);
        Social = new(Definitions.Factions);
        Currency = new(Definitions, Inventory, Instances, new DaggerfallEncumbrancePolicy(Inventory, stats), UniqueItems);
        Services = new(Npcs, Social, Inventory, Instances, Currency, UniqueItems, () => Calendar, () => _site);
        GuildServices = new(new DaggerfallGuildMembershipPolicy(Social, _ => 100, DaggerfallConcreteGuildCatalog.AllMembershipPolicies),
            Npcs, Services.ProviderAvailable);
        DaggerfallEquipmentMoves moves = new(Inventory, Equipment, Definitions, itemInstances: Instances);
        Enchanting = new(Definitions, Instances, moves, new DaggerfallItemConditionService(Definitions, Instances, moves), Inventory, () => new DaggerfallSoulGems(Inventory, Instances, Definitions.Magic, UniqueItems));
    }

    internal DaggerfallItemMaker ItemMaker() => new(Definitions, Npcs, GuildServices, Services, Inventory, Instances, Enchanting,
        new DaggerfallSoulGems(Inventory, Instances, Definitions.Magic, UniqueItems), UniqueItems, () => Calendar);

    internal DaggerfallPotionMaking PotionMaker() => new(Definitions, Npcs, GuildServices, Inventory, Containers, Wagon, Instances,
        _random, () => Calendar);

    internal DaggerfallSpellSales SpellSales(Func<string, int?> castingCost) => new(Definitions, Npcs, GuildServices, Services,
        Character, Inventory, Stats, castingCost, () => Calendar);

    internal DaggerfallSpellMaker SpellMaker(DaggerfallEffectCatalog effects) => new(Definitions, effects, Npcs, GuildServices,
        Services, Character, Inventory, Stats, () => Calendar);

    /// <summary>The merchants' service over this fixture's pack, purse and service transactions, for people at its site.</summary>
    internal DaggerfallMerchantService Merchants()
    {
        DaggerfallRegionalPriceState prices = new(Definitions.Factions, _random, Calendar.DayNumber);
        DaggerfallEquipmentMoves moves = new(Inventory, Equipment, Definitions, itemInstances: Instances);
        Kit.Progression.ProgressionState progression = new();
        return new(Definitions, _random, Npcs, Social, Stats, Character, progression, Inventory, Containers, Instances, UniqueItems,
            new DurableIdentityAllocator(DurableIdentityKind.Container, 100), Currency, Services, GuildServices,
            new DaggerfallTradeQuoteService(Definitions, new DaggerfallItemValuation(Definitions), prices), prices,
            new DaggerfallItemConditionService(Definitions, Instances, moves),
            new DaggerfallSkillUseReactions(progression, Stats, Definitions, () => Character.Career),
            new Crime.DaggerfallCrimeState(null, () => false), QuestItemDropsFake.Exits(Instances), () => Calendar, () => _site);
    }

    /// <summary>One item of <paramref name="template"/> in the pack: the spellbook is 132.</summary>
    internal void Carry(string group, int template, ulong quantity = 1)
    {
        DaggerfallItemFactory factory = new(Definitions, _random);
        string key = $"carried.{template}";
        factory.Materialize(factory.Create(new(group, key, DaggerfallItemOwner.Player, Quantity: quantity, TemplateIndex: template)),
            Inventory, Instances, InventoryStackId.Parse(key), template == 132 ? UniqueItems.AllocateReference() : null);
    }

    /// <summary>A guild member of <paramref name="rank"/> talking to a provider of <paramref name="service"/>.</summary>
    internal DaggerfallServiceProvider Provider(string service, int guild, int providerFaction, int rank)
    {
        Social.JoinGuild(guild, 0);
        for (int step = 0; step < rank; step++) Social.PromoteGuild(guild, 0);
        Npcs.Restore([new DaggerfallNpc(501, DaggerfallNpcKind.Static, "maker." + service, _site,
            new DaggerfallNpcAppearance("Breton", "Male", 0, 0, 0, providerFaction), "maker", ["talk", service],
            DaggerfallNpcPresence.Active, null, null, null)]);
        return new(501, _site, service);
    }

    /// <summary>A person at the fixture's site offering <paramref name="services"/>, outside any guild.</summary>
    internal DaggerfallNpc Person(params string[] services)
    {
        DaggerfallNpc npc = new(501, DaggerfallNpcKind.Static, "person", _site,
            new DaggerfallNpcAppearance("Breton", "Male", 0, 0, 0, 0), "person", ["talk", .. services],
            DaggerfallNpcPresence.Active, null, null, null);
        Npcs.Restore([npc]);
        return npc;
    }

    internal void GrantGold(ulong amount)
    {
        DaggerfallItemFactory factory = new(Definitions, _random);
        factory.Materialize(factory.Create(new("Currency", "maker.gold", DaggerfallItemOwner.Player, Quantity: amount, TemplateIndex: 276)),
            Inventory, Instances, InventoryStackId.Parse("maker.gold"));
    }

    /// <summary>A carried magic item made from the catalog's <paramref name="magicItemKey"/>.</summary>
    internal (UniqueItem Item, ulong Id) MagicItem(string magicItemKey)
    {
        DaggerfallCreatedItem created = new DaggerfallItemFactory(Definitions, _random)
            .Create(new("Magic", "magic." + magicItemKey, DaggerfallItemOwner.Player, MagicItemKey: magicItemKey, Race: "breton", Gender: "male"));
        DurableIdentityReference id = UniqueItems.AllocateReference();
        UniqueItem item = Equipment.Materialize(id, created.Item);
        Instances.RegisterUnique(id.Value, created.Metadata);
        return (item, id.Value);
    }

    internal (UniqueItem Item, ulong Id) Weapon()
    {
        DaggerfallItemDefinition definition = Definitions.RequireItem(new("template-121-daedric"));
        DurableIdentityReference id = UniqueItems.AllocateReference();
        UniqueItem item = Equipment.Materialize(id, new(definition.Id.Value));
        Instances.RegisterDefaultUnique(id.Value, definition, DaggerfallItemOwner.Player);
        return (item, id.Value);
    }

    /// <summary>One ingredient of <paramref name="template"/> in the pack, or in the wagon.</summary>
    internal void Ingredient(int template, bool inWagon = false)
    {
        DaggerfallItemOwner owner = inWagon ? DaggerfallItemOwner.Wagon(Wagon.EnsureCreated().Id) : DaggerfallItemOwner.Player;
        DaggerfallItemTemplateDefinition definition = Definitions.ItemTemplateCatalog.Templates[template];
        string key = $"ingredient.{owner.Scope}.{template}";
        DaggerfallCreatedItem item = new DaggerfallItemFactory(Definitions, _random)
            .Create(new(definition.Groups[0], key, owner, Quantity: 1, TemplateIndex: template));
        InventoryStackId stack = InventoryStackId.Parse(key);
        Containers.Seed(inWagon ? Wagon.Current!.Owner : Inventory.Component.Owner, [new(item.Item, 1, Stack: stack)]);
        Instances.RegisterStack(owner, stack, item.Metadata);
    }

    public void Dispose() => Entities.Dispose();
}
