using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class AdditionalControlSessionTests
{
    [Theory]
    [InlineData("spell", "spells")]
    [InlineData("rest", "rest")]
    [InlineData("transport", "transport")]
    [InlineData("use-magic-item", "magic-items")]
    public void Mapped_shortcuts_request_the_existing_panels(string intent, string panel)
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        Press(f.Session, intent);
        Assert.Equal(panel, f.Session.LatestPanelRequest!.Panel);
    }

    [Theory]
    [InlineData("logbook")]
    [InlineData("notebook")]
    public void Logbook_and_notebook_shortcuts_open_worlds_journal(string intent)
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        Press(f.Session, intent);
        Assert.True(f.Session.WorldsUi.JournalView.IsOpen);
    }

    [Fact]
    public void The_travel_map_shortcut_opens_the_expedition_map()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        Press(f.Session, "travel-map");
        Assert.True(f.Session.Expedition.Open);
    }

    [Fact]
    public void Number_keys_one_to_four_are_free()
    {
        Assert.DoesNotContain(DaggerfallInput.All, action =>
            action.Key.Keyboard is KeyboardControl.Digit1 or KeyboardControl.Digit2 or KeyboardControl.Digit3 or KeyboardControl.Digit4);
    }

    [Fact]
    public void Quick_save_uses_the_host_request_and_quick_load_asks_the_screen_to_confirm_first()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        Press(f.Session, "quick-save");
        Assert.Equal(SaveSlotOperation.QuickSave, f.Session.TakeSaveSlotRequest()!.Operation);
        Assert.Null(f.Session.TakeSaveSlotRequest());
        // Quick load would discard progress, so the key asks the screen, whose confirm then sends the load.
        Press(f.Session, "quick-load");
        Assert.Null(f.Session.TakeSaveSlotRequest());
        Assert.Equal("quick-load", f.Session.LatestPanelRequest?.Panel);
    }

    [Fact]
    public void Recast_readies_the_last_cast_spell_and_abort_clears_it()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        var session = f.Session;
        var factory = new DaggerfallItemFactory(TestPayload.Definitions, f.Engine.Context.Random);
        factory.Materialize(factory.Create(new("MiscItems", "recast-book", DaggerfallItemOwner.Player, Quantity: 1, TemplateIndex: 132)),
            session.State.Inventory, session.State.ItemInstances, unique: session.UniqueItemAllocator.AllocateReference());
        session.State.Character.LearnSpell("spell.075");
        var magicka = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("magicka"));
        magicka.Maximum.BaseValue = 1000; magicka.SetCurrent(1000);
        Assert.Equal(DaggerfallCastOutcome.Ready, session.SpellRelease.ReadyPlayerSpell("spell.075").Outcome);
        Assert.Equal(DaggerfallCastOutcome.DeliveryCompleted, session.SpellRelease.ReleaseReadySpell(1, Vector3.UnitZ).Outcome);
        magicka.Maximum.BaseValue = 1000; magicka.SetCurrent(1000);
        Press(session, "recast");
        Assert.True(session.Casting.ReadyFor(1)?.SpellKey == "spell.075", session.Presentation.LastOutcome);
        Press(session, "abort-spell");
        Assert.Null(session.Casting.ReadyFor(1));
    }

    [Fact]
    public void The_players_look_options_turn_the_view_from_the_next_update()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        f.Engine.PlayerOptions.Look = f.Engine.PlayerOptions.Look with { MouseSpeed = 2, MouseInverted = true };
        (float yaw, float pitch) = (f.Session.State.PlayerControl.YawRadians, f.Session.State.PlayerControl.PitchRadians);
        f.Session.Update(new ProductUpdate(OuterUpdate(101), [Input(InputEventKind.PointerDelta, x: 10, y: 10)]));
        float turn = DaggerfallTuning.Defaults.PlayerControl.LookSensitivity * 20;
        Assert.Equal(turn, MathF.IEEERemainder(f.Session.State.PlayerControl.YawRadians - yaw, MathF.Tau), 4);
        Assert.Equal(turn, f.Session.State.PlayerControl.PitchRadians - pitch, 4);
    }

    private static void Press(DaggerfallSession session, string action) => session.Update(new ProductUpdate(OuterUpdate(100), Tap(action)));
}
