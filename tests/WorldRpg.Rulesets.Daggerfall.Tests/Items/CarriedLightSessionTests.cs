using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>A carried light in play: through the pack's own actions, over the site's lights, and across a save.</summary>
public sealed class CarriedLightSessionTests
{
    [Fact]
    public void Using_a_torch_from_the_pack_lights_the_world_around_the_player_and_moves_with_them_until_doused()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        DurableIdentityReference torch = Add(f, 247);
        int before = f.Appearance.LightRequests.Count;

        Use(f, torch);

        Assert.Equal("You light the torch.", f.Message);
        LightRequest light = Assert.Single(f.Appearance.LightRequests.Skip(before));
        Assert.Equal(14f, light.Descriptor.Range);
        Assert.Equal(LightShadowIntent.Requested, light.Descriptor.ShadowIntent);
        Vector3 held = light.Descriptor.Position - f.Session.State.PlayerControl.Position!.Value.ToVector();
        Assert.True(new Vector2(held.X, held.Z).Length() < .25f);

        f.Session.State.PlayerControl.MoveTo(new Vector3(3, 2, 0));
        f.Update();
        Vector3 moved = f.Appearance.LightUpdates.Last(update => update.Replacement.LogicalId == light.LogicalId).Replacement.Descriptor.Position;
        Assert.InRange(moved.X - light.Descriptor.Position.X, 2.5f, 3.5f);

        int disposed = f.Appearance.DisposedLights;
        Use(f, torch);
        Assert.Equal("You douse the torch.", f.Message);
        Assert.Equal(disposed + 1, f.Appearance.DisposedLights);
    }

    [Fact]
    public void A_lit_light_burns_down_in_play_and_not_while_time_passes_at_rest()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        DurableIdentityReference torch = Add(f, 247);
        Use(f, torch);
        f.Session.AdvanceElapsedTime(3600);
        Assert.Equal(50, f.Session.State.ItemInstances.RequireUnique(torch.Value).CurrentCondition);

        f.Session.CarriedLight.Burn(20 * 49);
        Assert.Equal(1, f.Session.State.ItemInstances.RequireUnique(torch.Value).CurrentCondition);
        f.Session.CarriedLight.Burn(20);
        Assert.False(f.Session.State.ItemInstances.ContainsUnique(torch.Value));
        Assert.Contains("Your torch flickers and dies.", f.Session.Presentation.Messages);
        int disposed = f.Appearance.DisposedLights;
        f.Update();
        Assert.Equal(disposed + 1, f.Appearance.DisposedLights);
    }

    [Fact]
    public void Which_light_burns_is_saved_and_shines_again_on_loading()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        DurableIdentityReference torch = Add(f, 247), lantern = Add(f, 248);
        Use(f, torch);
        Use(f, lantern);

        using DaggerfallSession restored = f.Restore();

        Assert.True(restored.CarriedLight.Burning);
        Assert.True(restored.State.ItemInstances.RequireUnique(lantern.Value).Lit);
        Assert.False(restored.State.ItemInstances.RequireUnique(torch.Value).Lit);
        Assert.Equal(16f, restored.CarriedLight.Flame(Vector3.Zero, 0)!.Value.Range);
    }

    [Fact]
    public void Dropping_the_lit_light_puts_it_out_and_it_lies_there_unlit()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        DurableIdentityReference candle = Add(f, 253);
        Use(f, candle);
        int disposed = f.Appearance.DisposedLights;

        f.Submit(new { action = "inventory-drop", revision = f.Engine.PublishedNested("inventory", "revision"), item = Key(f, candle), amount = 1 });

        Assert.Equal("ground", f.Session.State.ItemInstances.RequireUnique(candle.Value).Owner.Scope);
        Assert.False(f.Session.State.ItemInstances.RequireUnique(candle.Value).Lit);
        Assert.False(f.Session.CarriedLight.Burning);
        Assert.True(f.Appearance.DisposedLights > disposed);
        using DaggerfallSession restored = f.Restore();
        Assert.False(restored.CarriedLight.Burning);
    }

    private static DurableIdentityReference Add(SanguineRoseSessionTests.Fixture f, int template)
    {
        DaggerfallItemFactory factory = new(TestPayload.Definitions, f.Engine.Context.Random);
        DurableIdentityReference identity = f.Session.UniqueItemAllocator.AllocateReference();
        DaggerfallItemTemplateDefinition definition = TestPayload.Definitions.RequireItem(new DaggerfallItemId($"template-{template}")).Template!;
        factory.Materialize(factory.Create(new(definition.Groups[0], $"carried-light.{template}", DaggerfallItemOwner.Player, TemplateIndex: template)),
            f.Session.State.Inventory, f.Session.State.ItemInstances, unique: identity);
        f.Update();
        return identity;
    }

    private static string Key(SanguineRoseSessionTests.Fixture f, DurableIdentityReference item) =>
        $"unique:{f.Session.State.Inventory.Entities.Resolve(item).Value}";

    private static void Use(SanguineRoseSessionTests.Fixture f, DurableIdentityReference item) =>
        f.Submit(new { action = "inventory-use", revision = f.Engine.PublishedNested("inventory", "revision"), item = Key(f, item) });
}
