using Rusty.Engine;
using WorldRpg.Host;
using WorldRpg.Kit;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A save loaded from the menu of a running game in a town: the Host retires that game's session for the restored one,
/// which alone is updated and spoken to from then on, whatever becomes of its arrival.
/// </summary>
public sealed class InGameLoadTests
{
    [Fact]
    public void A_save_loaded_into_a_running_town_game_plays_on_its_own_store_and_hears_of_its_own_refused_ground()
    {
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateStreamedContent(content, [exterior]);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), PerceptionFake.Create().Service,
            persistence: new InMemoryPersistenceService());
        ProductInputConfiguration input = new(default, default, ReadOnlyMemory<ProductInputDescriptor>.Empty, ReadOnlyMemory<ProductInputMapping>.Empty);
        using WorldRpgProduct product = new(new ProductCreateContext(engine.Context, FullContent(TestData.RepositoryRoot), input),
            new TestDaggerfallRuleset(), new GameBundleId("daggerfall.town-start"));
        ulong step = 0;
        void Update(params ProductInputEvent[] events) => product.Update(new ProductUpdate(OuterUpdate(++step), events));
        product.Start();
        Update(Ui("""{"action":"character-quick-start","name":"","race":"breton","gender":"male","faceIndex":0,"reflexes":2,"career":"class16"}"""));
        FinishLoading(product, step);

        // The game that saves wears an item that sharpens its hearing.
        DaggerfallSession saved = RunningSession(product);
        DaggerfallItemDefinition blade = TestPayload.Definitions.RequireItem(new DaggerfallItemId("template-121-daedric"));
        var identity = saved.UniqueItemAllocator.AllocateReference();
        var item = saved.State.Equipment.Materialize(identity, new InventoryItemId(blade.Id.Value));
        saved.State.ItemInstances.RegisterDefaultUnique(identity.Value, blade, DaggerfallItemOwner.Player);
        Assert.Equal(DaggerfallItemConditionOutcome.Enchanted, saved.ItemEnchanting.Enchant(item, "enchantment.13.0").Outcome);
        Assert.Equal(EquipmentMoveOutcome.Applied, saved.EquipmentMoves.MoveToSlot(item, new EquipmentSlotId("right-hand")).Outcome);
        Update(Ui("""{"action":"save-game"}"""));
        Assert.Equal("Quick saved.", engine.PublishedField("lastOutcome"));

        // Quick load: the restored game runs on, its held enchantments read from its own equipment and store.
        Update(Ui("""{"action":"load-game"}"""));
        FinishLoading(product, step);
        DaggerfallSession loaded = RunningSession(product);
        Assert.NotSame(saved, loaded);
        Assert.Throws<ObjectDisposedException>(() => saved.State.Actors.Entities.Store.IsAlive(default));
        for (int update = 0; update < 60; update++) Update();
        Assert.Same(loaded, RunningSession(product));
        Assert.True(loaded.State.HeldEnchantments.Talents.AcuteHearing);
        loaded.EquipmentMoves.UnequipHands();
        Update();
        Assert.False(loaded.State.HeldEnchantments.Talents.AcuteHearing);

        // A load whose ground the Engine refuses: the restored game is told and holds its world, where the retired one
        // was, and it plays once the ground is taken.
        spatial.HeightfieldColliderRefusedTiles = 1;
        Update(Ui("""{"action":"load-slot","key":"quick"}"""));
        FinishLoading(product, step);
        DaggerfallSession held = RunningSession(product);
        Assert.NotSame(loaded, held);
        Assert.Contains("the Engine refused its collision", engine.PublishedField("lastOutcome"));
        int steps = spatial.StepCalls;
        for (int update = 0; update < 5; update++) Update();
        Assert.Equal(steps, spatial.StepCalls);
        spatial.HeightfieldColliderRefusedTiles = 0;
        for (int update = 0; update < 5; update++) Update();
        Assert.True(spatial.StepCalls > steps);
        Assert.True(held.State.HeldEnchantments.Talents.AcuteHearing);
    }
}
