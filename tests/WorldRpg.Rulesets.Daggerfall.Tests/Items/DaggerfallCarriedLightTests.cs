using System.Numerics;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>The carried light's own rules, without a session: lighting, dousing, burning down, refuelling and going out as it leaves the pack.</summary>
public sealed class DaggerfallCarriedLightTests
{
    private const string Torch = "template-247", Lantern = "template-248", Oil = "template-252", Candle = "template-253", HolyCandle = "template-269";
    private static readonly DaggerfallCarriedLightTuning Tuning = DaggerfallCarriedLightTuning.Default;

    [Theory]
    [InlineData(Torch, "torch")]
    [InlineData(Lantern, "lantern")]
    [InlineData(Candle, "candle")]
    [InlineData(HolyCandle, "holy candle")]
    public void Using_a_light_lights_it_and_using_it_again_douses_it(string item, string name)
    {
        using Fixture f = new();
        f.Add(101, item, 16);

        Assert.True(f.Uses.CanUse(item, f.Instances.RequireUnique(101)));
        Assert.Equal((true, $"You light the {name}."), f.Use(101));
        Assert.True(f.Light.Burning);
        Assert.True(f.Instances.RequireUnique(101).Lit);

        Assert.Equal((true, $"You douse the {name}."), f.Use(101));
        Assert.False(f.Light.Burning);
        Assert.Null(f.Light.Flame(Vector3.Zero, 0));
    }

    [Fact]
    public void Lighting_one_puts_out_the_other_and_each_reaches_as_far_as_its_template_says()
    {
        using Fixture f = new();
        f.Add(101, Torch, 50);
        f.Add(102, Candle, 16);

        f.Use(101);
        Assert.Equal(14f, f.Light.Flame(Vector3.Zero, 0)!.Value.Range);
        f.Use(102);

        Assert.False(f.Instances.RequireUnique(101).Lit);
        Assert.True(f.Instances.RequireUnique(102).Lit);
        Assert.Equal(8f, f.Light.Flame(Vector3.Zero, 0)!.Value.Range);
    }

    [Fact]
    public void A_torch_burns_a_unit_each_twenty_seconds_lit_gutters_at_the_end_and_is_gone()
    {
        using Fixture f = new();
        f.Add(101, Torch, 4);
        f.Light.Burn(1000);
        Assert.Equal(4, f.Instances.RequireUnique(101).CurrentCondition);

        f.Use(101);
        f.Light.Burn(19);
        Assert.Equal(4, f.Instances.RequireUnique(101).CurrentCondition);
        f.Light.Burn(1);
        Assert.Equal(3, f.Instances.RequireUnique(101).CurrentCondition);
        DaggerfallCarriedFlame steady = f.Light.Flame(Vector3.Zero, 0)!.Value;
        f.Light.Burn(20);
        DaggerfallCarriedFlame guttering = f.Light.Flame(Vector3.Zero, 0)!.Value;
        Assert.True(guttering.Intensity < steady.Intensity);
        Assert.NotNull(guttering.Flicker);
        Assert.Empty(f.Reports);

        f.Light.Burn(40);
        Assert.Equal(["Your torch flickers and dies."], f.Reports);
        Assert.False(f.Light.Burning);
        Assert.False(f.Instances.ContainsUnique(101));
        Assert.Empty(f.Inventory.Read().UniqueItems);
    }

    [Fact]
    public void An_empty_lantern_stays_dark_until_oil_refills_it()
    {
        using Fixture f = new();
        f.Add(101, Lantern, 100, condition: 1);
        InventoryStackId oil = f.AddOil(units: 25);
        f.Use(101);
        f.Light.Burn(20);

        Assert.Equal(["Your lantern flickers and dies."], f.Reports);
        Assert.False(f.Light.Burning);
        Assert.Equal((false, "Your lantern has no fuel left."), f.Use(101));

        Assert.True(f.Uses.Use($"stack:{oil.Value}", f.Inventory.Read().StoreRevision).Applied);
        Assert.Equal(25, f.Instances.RequireUnique(101).CurrentCondition);
        Assert.Equal((true, "You light the lantern."), f.Use(101));
    }

    [Fact]
    public void Oil_fills_the_lit_lantern_before_another_and_passes_over_a_full_one()
    {
        using Fixture f = new();
        f.Add(101, Lantern, 100);
        f.Add(102, Lantern, 100, condition: 10);
        f.Add(103, Lantern, 100, condition: 10);
        InventoryStackId oil = f.AddOil(units: 25);
        f.Use(103);

        Assert.True(f.Uses.Use($"stack:{oil.Value}", f.Inventory.Read().StoreRevision).Applied);

        Assert.Equal((100, 10, 35), (f.Instances.RequireUnique(101).CurrentCondition, f.Instances.RequireUnique(102).CurrentCondition,
            f.Instances.RequireUnique(103).CurrentCondition));
        Assert.True(f.Light.Burning);
    }

    [Fact]
    public void A_light_that_leaves_the_pack_goes_out_and_comes_back_unlit()
    {
        using Fixture f = new();
        f.Add(101, Torch, 50);
        f.Use(101);

        f.Instances.MoveUnique(101, DaggerfallItemOwner.Wagon(7));
        Assert.False(f.Light.Burning);
        f.Instances.MoveUnique(101, DaggerfallItemOwner.Player);
        Assert.False(f.Light.Burning);
    }

    [Fact]
    public void The_flame_is_held_within_the_body_at_the_left_side_wherever_the_player_faces()
    {
        using Fixture f = new();
        f.Add(101, Torch, 50);
        f.Use(101);
        // Yaw 0 faces -Z, so the left hand is toward -X; a quarter turn right faces +X with the left toward -Z.
        Vector3 north = f.Light.Flame(Vector3.Zero, 0)!.Value.Position;
        Vector3 east = f.Light.Flame(Vector3.Zero, MathF.PI / 2)!.Value.Position;
        Assert.True(north.X < 0 && north.Z < 0);
        Assert.True(east.X > 0 && east.Z < 0);
        Assert.True(new Vector2(north.X, north.Z).Length() < DaggerfallTuning.Defaults.Spatial.CharacterController!.Radius);
    }

    [Fact]
    public void The_open_air_takes_its_own_brightness_and_falloff()
    {
        using Fixture f = new();
        f.Add(101, Torch, 50);
        f.Use(101);
        DaggerfallCarriedFlame inside = f.Light.Flame(Vector3.Zero, 0)!.Value;
        DaggerfallCarriedFlame outside = f.Light.Flame(Vector3.Zero, 0, outside: true)!.Value;
        Assert.Equal((Tuning.Intensity, Tuning.Decay), (inside.Intensity, inside.Decay));
        Assert.Equal((Tuning.OutdoorIntensity, Tuning.OutdoorDecay), (outside.Intensity, outside.Decay));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly EntityDirectory entities = new();
        private readonly MechanicsEquipmentCoordinator equipment;
        internal DaggerfallItemInstances Instances { get; } = new();
        internal MechanicsInventoryCoordinator Inventory { get; }
        internal DaggerfallCarriedLight Light { get; }
        internal DaggerfallInventoryUseService Uses { get; }
        internal List<string> Reports { get; } = [];

        internal Fixture()
        {
            DaggerfallDefinitions definitions = TestPayload.Definitions;
            var items = definitions.Items.Values.Concat(definitions.TemplateItems.Values)
                .ToDictionary(item => new InventoryItemId(item.Id.Value), DaggerfallActorFactory.ToManagedItem);
            var slots = definitions.EquipmentSlots.Values.ToDictionary(slot => new WorldRpg.Kit.Inventory.EquipmentSlotId(slot.Id.Value), DaggerfallActorFactory.ToManagedSlot);
            InventoryStore store = new();
            EntityId owner = entities.Create(new(DurableIdentityKind.Actor, 1), new("test.player"));
            store.RegisterInventory(new InventoryState(owner));
            store.RegisterEquipment(new EquipmentState(owner));
            InventoryComponent inventory = new(store, owner);
            EquipmentComponent worn = new(store, owner);
            entities.Store.Add(owner, inventory);
            entities.Store.Add(owner, worn);
            Inventory = new(inventory, entities, items);
            equipment = new(inventory, worn, entities, items, slots);
            DaggerfallItemConditionService condition = new(definitions, Instances, new DaggerfallEquipmentMoves(Inventory, equipment, definitions, itemInstances: Instances));
            Light = new(definitions, Instances, condition, entities, Tuning, id =>
            {
                DurableIdentityReference identity = new(DurableIdentityKind.Item, id);
                EntityId entity = entities.Resolve(identity);
                _ = Inventory.Destroy(new(entity.Value, new InventoryItemId(Instances.RequireUnique(id).ItemId)));
                Instances.RemoveUnique(id);
                entities.Destroy(identity);
            }, Reports.Add);
            Uses = new(Inventory, definitions, Instances, new DaggerfallUniqueItemAllocator(1_000),
                _ => throw new InvalidOperationException("A light reveals no location."), condition, carriedLight: Light);
        }

        internal void Add(ulong durable, string item, int maximum, int? condition = null)
        {
            _ = equipment.Materialize(new DurableIdentityReference(DurableIdentityKind.Item, durable), new InventoryItemId(item));
            Instances.RegisterUnique(durable, Metadata(item) with { CurrentCondition = condition ?? maximum, MaximumCondition = maximum });
        }

        internal InventoryStackId AddOil(int units)
        {
            InventoryStackId oil = InventoryStackId.Parse("carried-light.oil");
            Inventory.Grant(new InventoryGrant(new InventoryItemId(Oil), oil, 1));
            Instances.RegisterStack(DaggerfallItemOwner.Player, oil, Metadata(Oil) with { CurrentCondition = units, MaximumCondition = units });
            return oil;
        }

        internal (bool, string) Use(ulong durable)
        {
            DaggerfallInventoryUseResult result = Uses.Use($"unique:{entities.Resolve(new(DurableIdentityKind.Item, durable)).Value}", Inventory.Read().StoreRevision);
            return (result.Applied, result.Message);
        }

        private static DaggerfallItemInstanceMetadata Metadata(string item) =>
            DaggerfallItemInstanceMetadata.Default(TestPayload.Definitions.RequireItem(new DaggerfallItemId(item)), DaggerfallItemOwner.Player);

        public void Dispose() => entities.Dispose();
    }
}
