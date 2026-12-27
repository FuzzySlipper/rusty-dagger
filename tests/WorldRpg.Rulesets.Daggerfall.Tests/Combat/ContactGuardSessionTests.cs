using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>The active block through the live session: time admission, the swing lifetime and deferred acts.</summary>
public sealed class ContactGuardSessionTests
{
    private static readonly ProductInputEvent HoldBlock = Down("block");
    private static readonly ProductInputEvent ReleaseBlock = Up("block");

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
        f.Engine.PlayerOptions.Choose("actionDrivenTime", "on");
        f.Observe();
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

    public static TheoryData<string> Devices => ["mouse", "key", "pad"];

    // The guard's down and up as each device delivers them; the key is one the player gave it.
    private static (ProductInputEvent Down, ProductInputEvent Up) Edges(Fixture f, string device)
    {
        if (device == "pad") return (PadButton(ControllerButton.Button4, InputEdge.Pressed), PadButton(ControllerButton.Button4, InputEdge.Released));
        if (device == "mouse") return (HoldBlock, ReleaseBlock);
        f.Engine.PlayerOptions.Bind("block", KeyboardControl.KeyB);
        return (Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.KeyB), Input(InputEventKind.Key, InputEdge.Released, keyboard: KeyboardControl.KeyB));
    }

    public static TheoryData<string, bool> DevicesAndReleases => new() { { "mouse", true }, { "mouse", false }, { "key", true }, { "key", false }, { "pad", true }, { "pad", false } };

    [Theory]
    [MemberData(nameof(DevicesAndReleases))]
    public void A_tap_in_a_swings_wind_up_raises_the_guard_once_its_blow_resolves_and_cuts_its_recovery(string device, bool releasedInOneUpdate)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(f, device);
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
        var (down, up) = Edges(f, device);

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
        var (down, up) = Edges(f, device);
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
        var (down, up) = Edges(f, device);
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

        // The enemy decides a swing at the player whose frame is not reached; the player's guard rises.
        session.Update(new ProductUpdate(OuterUpdate(1), [HoldBlock]));
        Assert.True(session.PlayerGuardRaised);

        // The player's swing waits behind that enemy frame, and the clock admits it on the next step.
        session.Update(new ProductUpdate(OuterUpdate(2), AttackTap));
        session.Update(new ProductUpdate(OuterUpdate(3), []));
        Assert.NotNull(session.State.Actors.Player.Actor.Get<AttackState>().Pending);
        Assert.False(session.PlayerGuardRaised);
    }

    /// <summary>
    /// Den #11473: an enemy's swing winds up and holds its tell before it releases, long enough for a player who sees it
    /// coming to raise a guard halfway through the wind-up: the guard is up when the blow resolves, on the step its
    /// release ends and not before.
    /// </summary>
    [Fact]
    public void A_guard_raised_halfway_through_an_enemys_wind_up_is_up_when_its_blow_lands()
    {
        List<string> releases = [];
        (DaggerfallSession session, AppearanceFake _, _) = VisibleEnemySession(releases);
        using DaggerfallSession disposable = session;
        session.State.WeaponDrawn = true;
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        Track health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
        double before = health.Current;
        DaggerfallStrikeRhythm rhythm = session.DefinitionsByActor[HoldActor(1)].Capabilities.StrikeRhythm;
        StrikeBeats beats = DaggerfallTuning.Defaults.Activity.Strikes.For(rhythm);
        ulong raised = 1 + (ulong)Math.Ceiling(beats.WindUpSeconds / 2d * 60d);

        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Equal(beats, session.State.Actors.Get(HoldActor(1)).Activity.At(1, 1).Beats);
        Assert.NotNull(session.State.Actors.Get(HoldActor(1)).Attack.Pending);
        for (ulong step = 2; step < WindUpEnd(1, rhythm); step++)
        {
            session.Update(new ProductUpdate(OuterUpdate(step), step == raised ? [HoldBlock] : []));
            Assert.Equal(step >= raised, session.PlayerGuardRaised);
            Assert.NotNull(session.State.Actors.Get(HoldActor(1)).Attack.Pending);
        }
        Assert.Equal(before, health.Current);

        session.Update(new ProductUpdate(OuterUpdate(WindUpEnd(1, rhythm)), []));
        Assert.True(session.PlayerGuardRaised);
        Assert.Null(session.State.Actors.Get(HoldActor(1)).Attack.Pending);
    }

    /// <summary>Den #12934: beats a developer tries on a kind of actor time its next blow, and the idle it waits out after it.</summary>
    [Fact]
    public void Beats_tried_on_a_kind_time_its_next_blow_and_the_idle_after_it()
    {
        (DaggerfallSession session, _, _) = VisibleEnemySession([]);
        using DaggerfallSession disposable = session;
        IDeveloperActorCommands commands = session.Commands<IDeveloperActorCommands>();
        ActorState creature = session.State.Actors.Get(HoldActor(1));
        string kind = session.DefinitionsByActor[creature.DurableId].Id.Value;
        Assert.False(commands.StrikeBeats("no-such-actor", "show").Succeeded);
        Assert.False(commands.StrikeBeats(kind, "0.5").Succeeded);
        Assert.True(commands.StrikeBeats(kind, "0.7/0.3/0.2/0.5/1.5").Succeeded);
        Assert.Contains("0.7/0.3/0.2/0.5/1.5", commands.StrikeBeats(creature.DurableId.ToString(CultureInfo.InvariantCulture), "show").Message, StringComparison.Ordinal);

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        ActorActivity strike = creature.Activity.At(1, 1);
        Assert.Equal((102UL, new StrikeBeats(.7d, .3d, .2d, .5d)), (strike.Steps, strike.Beats));
        Assert.Equal(1UL + 192UL, creature.Attack.ReadyAtStep);
        Assert.True(commands.StrikeBeats(kind, "off").Succeeded);
        Assert.DoesNotContain("0.7", commands.StrikeBeats(kind, "show").Message, StringComparison.Ordinal);
    }

    /// <summary>A creature carries a blow through once it has begun it, unless it dies or is thrown off its feet in it (#12878).</summary>
    [Theory]
    [InlineData("nothing", true)]
    [InlineData("thrown", false)]
    [InlineData("killed", false)]
    public void A_creatures_blow_lands_unless_it_is_thrown_or_killed_in_it(string what, bool lands)
    {
        (DaggerfallSession session, _, _) = VisibleEnemySession([]);
        using DaggerfallSession disposable = session;
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        double before = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;
        ActorState creature = session.State.Actors.Get(HoldActor(1));
        ulong due = WindUpEnd(1, session.DefinitionsByActor[creature.DurableId].Capabilities.StrikeRhythm);

        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.NotNull(creature.Attack.Pending);
        for (ulong step = 2; step <= due; step++)
        {
            if (step == 5 && what == "thrown") session.Reactions.Begin(creature.DurableId, Vector3.Zero, 2d, 1F, ActorNavigationMode.Ground);
            if (step == 5 && what == "killed") creature.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0, clamp: true);
            session.Update(new ProductUpdate(OuterUpdate(step), []));
            Assert.Equal(step < due && (lands || step < 5), creature.Attack.Pending is not null);
        }
        Assert.Equal(lands, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current < before);
    }

    [Fact]
    public void A_winded_player_cannot_raise_a_guard()
    {
        using DaggerfallSession session = FreshSession();
        session.State.WeaponDrawn = true;
        Track stamina = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Stamina.Value));
        stamina.SetCurrent(DaggerfallAttackTuning.Default.Combatant.WindedStamina);

        session.Update(new ProductUpdate(OuterUpdate(1), [HoldBlock]));
        Assert.False(session.PlayerGuardRaised);

        stamina.SetCurrent(stamina.MaximumValue);
        session.Update(new ProductUpdate(OuterUpdate(2), []));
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
            SpatialFake spatial = SpatialFake.Create(releases);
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
