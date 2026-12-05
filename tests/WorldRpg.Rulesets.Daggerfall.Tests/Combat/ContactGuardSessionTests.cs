using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>The active block through the live session: time admission, the swing lifetime and deferred acts.</summary>
public sealed class ContactGuardSessionTests
{
    private static readonly ProductInputEvent HoldBlock = Input(InputEventKind.MappedDigital, InputEdge.Pressed, x: 1, phase: InputPhase.Pressed, intent: "block");
    private static readonly ProductInputEvent ReleaseBlock = Input(InputEventKind.MappedDigital, InputEdge.Released, x: 0, phase: InputPhase.Released, intent: "block");

    [Fact]
    public void A_second_of_guarding_costs_the_tuned_stamina_however_small_each_steps_share()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(HoldBlock);
        for (int step = 0; step < 30 && !f.Session.PlayerGuardRaised; step++) f.Step();
        Assert.True(f.Session.PlayerGuardRaised);
        f.Step();

        double raised = f.Stamina;
        for (int step = 0; step < 60; step++) f.Step();

        Assert.Equal(DaggerfallTuning.Defaults.Contact.GuardStaminaPerSecond, raised - f.Stamina, 3);
    }

    [Fact]
    public void Holding_block_while_action_driven_time_is_idle_runs_time_to_raise_the_guard_spend_stamina_and_settle_its_release()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(Ui("""{"action":"action-driven-time","enabled":true}"""));
        Assert.True(f.Session.PlayerTimeHeld);

        f.Observe(HoldBlock);
        Assert.False(f.Session.PlayerTimeHeld);
        Assert.False(f.Session.PlayerGuardRaised);
        f.Step();
        Assert.True(f.Session.PlayerGuardRaised);

        double raised = f.Stamina;
        f.Step();
        Assert.True(f.Stamina < raised);
        f.Observe();
        Assert.False(f.Session.PlayerTimeHeld);

        f.Observe(ReleaseBlock);
        Assert.True(f.Session.PlayerGuardRaised);
        Assert.False(f.Session.PlayerTimeHeld);
        // Released before its minimum, the guard stays up for the rest of it, and time runs to lower it.
        for (int step = 0; step < 60 && f.Session.PlayerGuardRaised; step++)
        {
            Assert.False(f.Session.PlayerTimeHeld);
            f.Step();
        }
        Assert.False(f.Session.PlayerGuardRaised);
        f.Observe();
        Assert.True(f.Session.PlayerTimeHeld);
    }

    [Fact]
    public void A_swing_keeps_a_held_guard_down_through_its_blow_and_the_guard_cuts_its_recovery()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(HoldBlock);
        f.Step();
        Assert.True(f.Session.PlayerGuardRaised);

        f.Observe(AttackTap);
        f.Step();
        Assert.NotNull(f.Session.State.Actors.Player.Actor.Get<AttackState>().Pending);
        Assert.False(f.Session.PlayerGuardRaised);
        double motion = f.Session.PlayerAttack.Clock.Read().Duration!.Value;

        // Down for the blow, then up as the recovery begins, which it ends rather than waiting it out.
        int steps = 1;
        for (; steps < 120 && f.Session.PlayerAttack.Clock.Current is not null; steps++)
        {
            Assert.False(f.Session.PlayerGuardRaised);
            f.Step();
        }
        Assert.True(f.Session.PlayerGuardRaised);
        Assert.Null(f.Session.State.Actors.Player.Actor.Get<AttackState>().Pending);
        Assert.True(steps / 60d < motion - .05, $"the guard rose {steps} steps in, as late as the {motion:0.00} s motion's end");
    }

    [Fact]
    public void A_guard_pressed_in_a_swings_recovery_rises_on_that_step_and_ends_the_swing()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(AttackTap);
        for (int step = 0; step < 120 && f.Session.PlayerAttack.Clock.Read().Phase != "recovery"; step++) f.Step();
        Assert.Equal("recovery", f.Session.PlayerAttack.Clock.Read().Phase);

        f.Step(HoldBlock);

        Assert.True(f.Session.PlayerGuardRaised);
        Assert.Null(f.Session.PlayerAttack.Clock.Current);
    }

    [Fact]
    public void A_guard_pressed_while_a_swing_winds_up_rises_once_its_blow_resolves()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(AttackTap);
        f.Step(HoldBlock);
        Assert.Equal("wind-up", f.Session.PlayerAttack.Clock.Read().Phase);
        Assert.False(f.Session.PlayerGuardRaised);

        for (int step = 0; step < 120 && !f.Session.PlayerGuardRaised; step++) f.Step();

        Assert.True(f.Session.PlayerGuardRaised);
        Assert.Null(f.Session.State.Actors.Player.Actor.Get<AttackState>().Pending);
    }

    public static TheoryData<string> Devices => ["mapping", "pad"];

    // The guard's down and up edges as each device delivers them: the mouse button and a key both arrive through the
    // block mapping's press and release, and the pad's guard button as its own edges.
    private static (ProductInputEvent Down, ProductInputEvent Up) Edges(string device) => device == "pad"
        ? (PadButton(ControllerButton.Button4, InputEdge.Pressed), PadButton(ControllerButton.Button4, InputEdge.Released))
        : (HoldBlock, ReleaseBlock);

    public static TheoryData<string, bool> DevicesAndReleases => new() { { "mapping", true }, { "mapping", false }, { "pad", true }, { "pad", false } };

    [Theory]
    [MemberData(nameof(DevicesAndReleases))]
    public void A_tap_in_a_swings_wind_up_raises_the_guard_once_its_blow_resolves_and_cuts_its_recovery(string device, bool releasedInOneUpdate)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(device);
        int minimum = (int)Math.Round(DaggerfallTuning.Defaults.Contact.GuardMinimumSeconds * 60d);
        f.Observe(AttackTap);

        if (releasedInOneUpdate) f.Step(down, up);
        else
        {
            f.Step(down);
            f.Step(up);
        }
        Assert.Equal("wind-up", f.Session.PlayerAttack.Clock.Read().Phase);
        Assert.False(f.Session.PlayerGuardRaised);
        int lifts = f.Appearance.ViewportRequests.Count;

        for (int step = 0; step < 120 && !f.Session.PlayerGuardRaised; step++) f.Step();

        Assert.True(f.Session.PlayerGuardRaised, "the tap in the wind-up never raised the guard");
        Assert.Null(f.Session.PlayerAttack.Clock.Current);
        Assert.True(f.Appearance.ViewportRequests.Count > lifts, "the weapon never lifted into its guard");
        for (int step = 0; step < minimum + 2; step++) f.Step();
        Assert.False(f.Session.PlayerGuardRaised);
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void A_held_guard_rises_on_its_press_and_holds_until_its_release(string device)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(device);

        f.Step(down);
        Assert.True(f.Session.PlayerGuardRaised);
        for (int step = 0; step < 180; step++)
        {
            f.Step();
            Assert.True(f.Session.PlayerGuardRaised, $"the guard fell {step + 1} steps into the hold");
        }

        f.Step(up);
        Assert.False(f.Session.PlayerGuardRaised);
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void A_tap_raises_the_guard_for_its_minimum_even_inside_one_update(string device)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(device);
        int minimum = (int)Math.Round(DaggerfallTuning.Defaults.Contact.GuardMinimumSeconds * 60d);

        f.Step(down, up);
        for (int step = 1; step < minimum; step++)
        {
            Assert.True(f.Session.PlayerGuardRaised, $"the tapped guard fell {step} steps in");
            f.Step();
        }
        for (int step = 0; step < 2; step++) f.Step();
        Assert.False(f.Session.PlayerGuardRaised);
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void Taps_in_quick_succession_each_raise_the_guard(string device)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(device);
        int minimum = (int)Math.Round(DaggerfallTuning.Defaults.Contact.GuardMinimumSeconds * 60d);

        for (int tap = 0; tap < 3; tap++)
        {
            f.Step(down);
            Assert.True(f.Session.PlayerGuardRaised, $"tap {tap + 1} raised nothing");
            f.Step(up);
            for (int step = 0; step < minimum + 2; step++) f.Step();
            Assert.False(f.Session.PlayerGuardRaised);
        }
    }

    [Fact]
    public void A_swing_deferred_behind_an_enemy_hit_lowers_the_guard_when_it_is_admitted()
    {
        List<string> releases = [];
        (DaggerfallSession session, AppearanceFake _, _) = VisibleEnemySession(releases);
        using DaggerfallSession disposable = session;
        session.State.WeaponDrawn = true;
        ProductInputEvent block = Input(InputEventKind.DirectDigital, x: 1f, phase: InputPhase.DirectUi, intent: "block");

        // The enemy decides a swing at the player whose frame is not reached; the player's guard rises.
        session.Update(new ProductUpdate(OuterUpdate(1), [block]));
        Assert.True(session.PlayerGuardRaised);

        // The player's swing waits behind that enemy frame, and the clock admits it on the next step.
        session.Update(new ProductUpdate(OuterUpdate(2), AttackTap));
        session.Update(new ProductUpdate(OuterUpdate(3), []));
        Assert.NotNull(session.State.Actors.Player.Actor.Get<AttackState>().Pending);
        Assert.False(session.PlayerGuardRaised);
    }

    [Fact]
    public void A_winded_player_cannot_raise_a_guard()
    {
        using DaggerfallSession session = FreshSession();
        session.State.WeaponDrawn = true;
        Track stamina = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Stamina.Value));
        stamina.SetCurrent(DaggerfallAttackTuning.Default.Combatant.WindedStamina);
        ProductInputEvent block = Input(InputEventKind.DirectDigital, x: 1f, phase: InputPhase.DirectUi, intent: "block");

        session.Update(new ProductUpdate(OuterUpdate(1), [block]));
        Assert.False(session.PlayerGuardRaised);

        stamina.SetCurrent(stamina.MaximumValue);
        session.Update(new ProductUpdate(OuterUpdate(2), [block]));
        Assert.True(session.PlayerGuardRaised);
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly AppearanceFake Appearance;
        internal readonly EngineContextFake Engine;
        internal readonly DaggerfallSession Session;
        private ulong _step = 1;
        internal Fixture()
        {
            var inputs = ReadInputs(TestData.RepositoryRoot);
            List<string> releases = [];
            ContentFake content = new(releases); PopulateContent(content, inputs);
            SpatialFake spatial = SpatialFake.Create(inputs.Geometry.Spatial[0].Sha256, releases);
            Appearance = new(releases);
            Engine = EngineContextFake.Create(content, spatial.Service, Appearance);
            Session = DaggerfallSession.StartNew(Engine.Context, new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults));
        }
        internal double Stamina => Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("stamina")).Current;
        internal void Observe(params ProductInputEvent[] input) => Session.Update(new ProductUpdate(
            new ProductUpdateFacts(ProductLifecycleState.Running, 1, 1, 1, _step, 60, 0, 0, 1d / 60d,
                true, Engine.GameplayTime.Read().Rate, 0, .02), input));
        internal void Step(params ProductInputEvent[] input) => Session.Update(new ProductUpdate(OuterUpdate(_step++), input));
        public void Dispose() => Session.Dispose();
    }
}
