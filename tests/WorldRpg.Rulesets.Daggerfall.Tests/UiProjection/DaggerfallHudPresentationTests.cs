using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallHudPresentationTests
{
    [Theory]
    [InlineData("Door", "Open")]
    [InlineData("Corpse", "Search")]
    [InlineData("Item", "Take")]
    [InlineData("Portal", "Go through")]
    [InlineData("Npc", "Talk to")]
    [InlineData("Container", "Open")]
    [InlineData("NoticeBoard", "Read")]
    public void The_prompt_names_what_use_does_to_each_kind(string kind, string action) =>
        Assert.Equal(action, DaggerfallActivationPrompt.Action(Enum.Parse<DaggerfallActivationTargetKind>(kind)));

    [Theory]
    [InlineData(24, false, true)]
    [InlineData(25, false, false)]
    [InlineData(80, true, true)]
    public void An_item_is_marked_badly_worn_below_a_quarter_or_when_broken(int percentage, bool broken, bool low) =>
        Assert.Equal(low, new ItemConditionPresentation(percentage, 100, percentage, broken).Low);

    [Fact]
    public void Distances_read_in_whole_metres()
    {
        Assert.Equal("5 m", DaggerfallHudText.Distance(4.6));
        Assert.Equal("0 m", DaggerfallHudText.Distance(0.2));
        Assert.Equal("Detect enemy", DaggerfallHudText.DetectorLabel("enemy"));
    }

    [Fact]
    public void The_hud_publishes_heading_weapon_state_and_the_device_last_pressed()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        var session = f.Session;
        session.State.WeaponDrawn = true;
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        var hud = Assert.IsType<Dictionary<string, object?>>(f.Engine.Published());
        var view = Assert.IsType<Dictionary<string, object?>>(hud["view"]);
        Assert.Equal(DaggerfallCompass.Word(session.State.PlayerControl.YawRadians), view["heading"]);
        Assert.False(view.ContainsKey("pitchRadians"));
        var weapon = Assert.IsType<Dictionary<string, object?>>(hud["weapon"]);
        Assert.Equal(true, weapon["drawn"]);
        Assert.Equal("Drawn", weapon["state"]);
        Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(weapon["name"])));
        var activation = Assert.IsType<Dictionary<string, object?>>(hud["activation"]);
        Assert.False(activation.ContainsKey("mode"));
        Assert.False(activation.ContainsKey("modes"));
        Assert.Equal("keyboard", hud["inputDevice"]);

        // Sheathing shows on the HUD; a pad press makes it name the pad's bindings, a key press the keyboard's.
        session.State.WeaponDrawn = false;
        session.Update(new ProductUpdate(OuterUpdate(3), [PadButton(ControllerButton.Button10, InputEdge.Pressed)]));
        hud = Assert.IsType<Dictionary<string, object?>>(f.Engine.Published());
        Assert.Equal("Sheathed", Assert.IsType<Dictionary<string, object?>>(hud["weapon"])["state"]);
        Assert.Equal("controller", hud["inputDevice"]);
        session.Update(new ProductUpdate(OuterUpdate(4), [Input(InputEventKind.Key, InputEdge.Pressed, KeyboardControl.KeyQ)]));
        Assert.Equal("keyboard", Assert.IsType<Dictionary<string, object?>>(f.Engine.Published())["inputDevice"]);
        // A stick moved past the deadzone switches to the pad with no button pressed; drift inside it does not.
        string Device() => Assert.IsType<string>(Assert.IsType<Dictionary<string, object?>>(f.Engine.Published())["inputDevice"]);
        session.Update(new ProductUpdate(OuterUpdate(5), [Input(InputEventKind.ControllerAxis, x: .05F) with { ControllerAxis = ControllerAxis.Axis0 }]));
        Assert.Equal("keyboard", Device());
        session.Update(new ProductUpdate(OuterUpdate(6), [Input(InputEventKind.ControllerAxis, x: .8F) with { ControllerAxis = ControllerAxis.Axis0 }]));
        Assert.Equal("controller", Device());
        // Mouse look switches back with no key or button pressed.
        session.Update(new ProductUpdate(OuterUpdate(7), [Input(InputEventKind.PointerDelta, x: 4F, y: 1F)]));
        Assert.Equal("keyboard", Device());
    }
}
