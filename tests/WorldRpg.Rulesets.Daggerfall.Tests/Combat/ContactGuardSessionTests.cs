using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using System.Text;
using System.Text.Json.Nodes;
using RustyWorlds.Actors;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>The active block through the live session: time admission, the swing lifetime and deferred acts.</summary>
public sealed class ContactGuardSessionTests
{
    private static readonly ProductInputEvent HoldBlock = Down("block");
    private static readonly ProductInputEvent ReleaseBlock = Up("block");

    // How many steps a guard takes until it stops a blow, and until it is down again after a tap.
    private static int UntilItCounts => (int)Math.Ceiling(Numbers.Rises * Numbers.CountsFrom * 60d);
    private static int TapLasts => (int)Math.Ceiling((Numbers.Least + Numbers.Falls) * 60d) + 1;
    private static DaggerfallGuardTuning Numbers => DaggerfallTuning.Defaults.Contact.Guard;

    [Fact]
    public void A_held_guard_costs_nothing_at_first_and_its_whole_cost_once_it_is_tired()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        double full = f.Stamina;

        f.Step(HoldBlock);
        for (int step = 1; step < (int)(Numbers.Grace * 60d); step++) f.Step();
        Assert.Equal(full, f.Stamina, 6);

        for (int step = 0; step < (int)(Numbers.Grows * 60d) + 1; step++) f.Step();
        double tired = f.Stamina;
        for (int step = 0; step < 60; step++) f.Step();
        Assert.Equal(Numbers.Holds, tired - f.Stamina, 2);
    }

    /// <summary>A guard held for ever breaks once, and comes up again by itself when there is breath enough, with the key still down.</summary>
    [Fact]
    public void A_guard_held_until_the_stamina_is_gone_breaks_says_so_and_comes_up_again_by_itself_once_there_is_enough()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Step(HoldBlock);
        int step = 0;
        for (; step < 3600 && f.Session.PlayerGuardRaised; step++) f.Step();
        Assert.InRange(step / 60d, 5d, 40d);
        Assert.Equal(0d, f.Stamina, 3);
        Assert.Equal("Your guard breaks", f.Session.Presentation.LastOutcome);
        Assert.Equal(new DaggerfallInputRefusal("Block", false, "out of stamina"), f.Session.InputRefusals.Latest);

        for (step = 0; step < 1200 && !f.Session.PlayerGuardRaised; step++) f.Step();
        Assert.True(f.Session.PlayerGuardRaised, "the held key raised no guard after the break");
        Assert.InRange(f.Stamina, Numbers.Again, Numbers.Again + 1d);
    }

    [Fact]
    public void Holding_block_while_action_driven_time_is_idle_runs_time_to_raise_the_guard_and_settle_its_release()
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
        f.Observe();
        Assert.False(f.Session.PlayerTimeHeld);

        f.Observe(ReleaseBlock);
        // Released before its least, the guard stays up for the rest of it, and time runs until it is all the way down.
        int steps = 0;
        for (; f.Session.Guard.Height > 0F && steps < TapLasts; steps++)
        {
            Assert.False(f.Session.PlayerTimeHeld);
            f.Step();
        }
        Assert.InRange(steps, TapLasts - 3, TapLasts);
        Assert.Equal(0F, f.Session.Guard.Height);
        f.Observe();
        Assert.True(f.Session.PlayerTimeHeld);
    }

    [Fact]
    public void A_swing_takes_the_arms_from_a_held_guard_at_once_and_the_guard_comes_back_in_its_recovery_and_ends_it()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(HoldBlock);
        for (int step = 0; step < 30; step++) f.Step();
        Assert.Equal(1F, f.Session.Guard.Height);

        f.Observe(AttackTap);
        f.Step();
        Assert.NotNull(f.Session.State.Actors.Player.Actor.Get<AttackState>().Pending);
        Assert.Equal((false, 0F), (f.Session.PlayerGuardRaised, f.Session.Guard.Height));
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
        f.Step();
        Assert.Equal("recovery", f.Session.PlayerAttack.Clock.Read().Phase);

        f.Step(HoldBlock);

        Assert.True(f.Session.PlayerGuardRaised);
        Assert.Null(f.Session.PlayerAttack.Clock.Current);
    }

    [Fact]
    public void A_guard_pressed_early_in_a_swings_wind_up_breaks_the_swing_off_which_strikes_nothing_and_has_been_paid()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        double full = f.Stamina;
        f.Observe(AttackTap);
        f.Step();
        Assert.NotNull(f.Session.State.Actors.Player.Actor.Get<AttackState>().Pending);

        f.Step(HoldBlock);

        Assert.True(f.Session.PlayerGuardRaised);
        Assert.Null(f.Session.PlayerAttack.Clock.Current);
        Assert.Null(f.Session.State.Actors.Player.Actor.Get<AttackState>().Pending);
        Assert.True(f.Stamina < full);
        for (int step = 0; step < 120; step++) f.Step();
        Assert.True(f.Session.PlayerGuardRaised);
    }

    [Fact]
    public void A_guard_pressed_while_a_power_attack_is_drawn_calls_it_off_and_the_button_still_down_begins_no_other()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(AttackTap[0]);
        for (int step = 0; step < 120 && f.Session.PlayerAttack.Clock.Read().Phase != "holding"; step++) f.Step();
        Assert.Equal("holding", f.Session.PlayerAttack.Clock.Read().Phase);

        f.Step(HoldBlock);
        for (int step = 0; step < 120; step++)
        {
            Assert.True(f.Session.PlayerGuardRaised);
            Assert.Null(f.Session.PlayerAttack.Clock.Current);
            f.Step();
        }

        // Let go and pressed again under the held guard, it strikes.
        f.Observe(AttackTap[1]);
        f.Observe(AttackTap);
        f.Step();
        Assert.NotNull(f.Session.PlayerAttack.Clock.Current);
        Assert.False(f.Session.PlayerGuardRaised);
    }

    [Fact]
    public void A_guard_pressed_past_the_point_of_no_return_waits_for_the_blow_and_comes_before_a_blow_that_waits_too()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Observe(AttackTap);
        f.PastTheReturn();
        f.Observe(AttackTap);
        f.Step(HoldBlock);
        Assert.False(f.Session.PlayerGuardRaised);
        string swing = f.Session.PlayerAttack.Clock.Current!;

        for (int step = 0; step < 120 && !f.Session.PlayerGuardRaised; step++)
        {
            Assert.Equal(swing, f.Session.PlayerAttack.Clock.Current);
            f.Step();
        }

        Assert.True(f.Session.PlayerGuardRaised);
        Assert.Null(f.Session.PlayerAttack.Clock.Current);
        for (int step = 0; step < 60; step++) f.Step();
        Assert.Null(f.Session.PlayerAttack.Clock.Current);
    }

    /// <summary>What a save keeps of the guard: not that it was up, since the keys that held it aren't kept, but how tired it was and that it broke.</summary>
    [Fact]
    public void A_save_with_the_guard_up_loads_with_it_where_it_was_and_it_comes_down_since_the_key_is_forgotten()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Step(HoldBlock);
        for (int step = 0; step < 3; step++) f.Step();
        GuardState rising = f.Session.Guard.Capture();
        Assert.Equal(GuardIs.Rising, rising.Does);
        Assert.InRange(rising.Height, .1F, .9F);
        using (DaggerfallSession loaded = f.Load()) Assert.Equal(Unheld(rising), loaded.Guard.Capture());

        for (int step = 0; step < 90; step++) f.Step();
        GuardState up = f.Session.Guard.Capture();
        Assert.Equal((GuardIs.Up, 1F, false), (up.Does, up.Height, up.Out));
        Assert.InRange(up.Tires, 1.4F, 1.7F);
        using (DaggerfallSession loaded = f.Load())
        {
            Assert.Equal(Unheld(up), loaded.Guard.Capture());
            f.Step(loaded);
            Assert.InRange(loaded.Guard.Height, .5F, .99F);
            for (int step = 0; step < 30; step++) f.Step(loaded);
            Assert.Equal((GuardIs.Down, 0F), (loaded.Guard.Read().Does, loaded.Guard.Height));
        }

        // A save from before the guard was kept loads with a fresh one.
        JsonObject earlier = JsonNode.Parse(f.Session.CaptureSave().Bytes.Span)!.AsObject();
        Assert.True(earlier.Remove("Guard"));
        using (DaggerfallSession loaded = f.Load(new(f.Session.CaptureSave().Ruleset, Encoding.UTF8.GetBytes(earlier.ToJsonString()))))
            Assert.Equal(Unheld(new Guard().State), loaded.Guard.Capture());

        for (int step = 0; step < 3600 && f.Session.PlayerGuardRaised; step++) f.Step();
        using DaggerfallSession broken = f.Load();
        Assert.True(broken.Guard.Capture().Out);
        Assert.False(broken.Guard.Read().Counts);
    }

    /// <summary>Loading is no way round the time a guard must have been down before one is perfect.</summary>
    [Theory]
    [InlineData(5, false)]
    [InlineData(60, true)]
    public void A_guard_lowered_just_before_a_save_is_no_fresher_after_loading(int stepsDown, bool perfect)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        f.Step(HoldBlock);
        for (int step = 0; step < 30; step++) f.Step();
        f.Step(ReleaseBlock);
        for (int step = 0; step < stepsDown; step++) f.Step();
        using DaggerfallSession loaded = f.Load();
        loaded.State.WeaponDrawn = true;
        f.Step(loaded, HoldBlock);
        for (int step = 0; step < 30 && !loaded.Guard.Read().Counts; step++) f.Step(loaded);
        DaggerfallGuardAnswer? answer = loaded.Guard.Meets(Vector3.Zero, Vector3.UnitZ, new(0F, 0F, 2F), DaggerfallHarmChannels.Edged, shot: false, weapon: true);
        Assert.Equal((GuardMet.Stopped, perfect), (answer!.Value.Met, answer.Value.Perfect));
    }

    // What a save keeps of a guard: all but what the keys asked for.
    private static GuardState Unheld(GuardState guard)
    {
        Guard kept = new() { State = guard };
        kept.Drops();
        return kept.State;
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
    public void A_tap_while_a_blow_falls_raises_the_guard_once_it_has_and_cuts_its_recovery(string device, bool releasedInOneUpdate)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(f, device);
        f.Observe(AttackTap);
        f.PastTheReturn();

        if (releasedInOneUpdate) f.Step(down, up);
        else
        {
            f.Step(down);
            f.Step(up);
        }
        Assert.False(f.Session.PlayerGuardRaised);
        int lifts = f.Appearance.ViewportRequests.Count;

        for (int step = 0; step < 120 && !f.Session.PlayerGuardRaised; step++) f.Step();

        Assert.True(f.Session.PlayerGuardRaised, "the tap in the swing never raised the guard");
        Assert.Null(f.Session.PlayerAttack.Clock.Current);
        f.ShowsAWholeShortGuard();
        Assert.True(f.Appearance.ViewportRequests.Count > lifts, "the weapon never lifted into its guard");
    }

    /// <summary>Patch, 2026-12-04: a press always shows a guard, a hold lasts until the key comes up, and every device does the same.</summary>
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
            Assert.Equal(step + 2 >= UntilItCounts, f.Session.Guard.Read().Counts);
        }

        f.Step(up);
        Assert.False(f.Session.PlayerGuardRaised);
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void A_tap_shows_a_whole_short_guard_even_inside_one_update(string device)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(f, device);

        f.Step(down, up);
        f.ShowsAWholeShortGuard();
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void Taps_in_quick_succession_each_raise_the_guard(string device)
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.WeaponDrawn = true;
        var (down, up) = Edges(f, device);

        for (int tap = 0; tap < 3; tap++)
        {
            f.Step(down);
            Assert.True(f.Session.PlayerGuardRaised, $"tap {tap + 1} raised nothing");
            f.Step(up);
            for (int step = 0; step < TapLasts; step++) f.Step();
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
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_guard_raised_halfway_through_an_enemys_wind_up_stops_its_blow_when_it_lands_whatever_the_dice_say(bool guards)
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
        // The player looks at whoever strikes.
        Vector3 toward = session.State.Actors.Get(HoldActor(1)).Position.ToVector() - session.State.PlayerControl.Position!.Value.ToVector();
        session.State.PlayerControl.YawRadians = MathF.Atan2(toward.X, -toward.Z);
        Assert.NotNull(session.State.Actors.Get(HoldActor(1)).Attack.Pending);
        for (ulong step = 2; step < WindUpEnd(1, rhythm); step++)
        {
            session.Update(new ProductUpdate(OuterUpdate(step), guards && step == raised ? [HoldBlock] : []));
            Assert.Equal(guards && step >= raised, session.PlayerGuardRaised);
            Assert.NotNull(session.State.Actors.Get(HoldActor(1)).Attack.Pending);
        }
        Assert.Equal(before, health.Current);

        session.Update(new ProductUpdate(OuterUpdate(WindUpEnd(1, rhythm)), []));
        Assert.Equal(guards, session.Presentation.LastOutcome.StartsWith("You block", StringComparison.Ordinal) || session.Presentation.LastOutcome.Contains("through your guard", StringComparison.Ordinal));
        Assert.Equal(guards, session.PlayerGuardRaised);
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
    public void A_winded_player_can_still_raise_a_guard()
    {
        using DaggerfallSession session = FreshSession();
        session.State.WeaponDrawn = true;
        Track stamina = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Stamina.Value));
        stamina.SetCurrent(DaggerfallAttackTuning.Default.Combatant.WindedStamina);

        session.Update(new ProductUpdate(OuterUpdate(1), [HoldBlock]));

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
        // Runs the swing in progress on until a guard no longer breaks it off.
        internal void PastTheReturn()
        {
            for (int step = 0; step < 60 && (Session.PlayerAttack.Clock.Current is null || Session.PlayerAttack.Clock.Hands(Numbers.CommitsAt) != GuardHands.Taken); step++) Step();
            Assert.Equal("wind-up", Session.PlayerAttack.Clock.Read().Phase);
        }
        // From the step a tapped guard begins to rise: it comes all the way up, stops blows for a while, and is down in time.
        internal void ShowsAWholeShortGuard()
        {
            int counts = 0;
            float highest = 0F;
            for (int step = 0; step < TapLasts; step++)
            {
                if (Session.Guard.Read().Counts) counts++;
                highest = MathF.Max(highest, Session.Guard.Height);
                Step();
            }
            Assert.Equal((1F, 0F), (highest, Session.Guard.Height));
            Assert.InRange(counts, 10, 20);
        }
        internal DaggerfallSession Load(RulesetSavePayload? saved = null)
        {
            saved ??= Session.CaptureSave();
            return DaggerfallSession.Restore(Engine.Context, new(TestPayload.Definitions, ReadInputs(TestData.RepositoryRoot), DaggerfallTuning.Defaults), saved);
        }
        internal double Stamina => Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("stamina")).Current;
        internal void Observe(params ProductInputEvent[] input) => Session.Update(new ProductUpdate(
            new ProductUpdateFacts(ProductLifecycleState.Running, 1, 1, 1, _step, 60, 0, 0, 1d / 60d,
                true, Engine.GameplayTime.Read().Rate, 0, .02), input));
        internal void Step(params ProductInputEvent[] input) => Step(Session, input);
        internal void Step(DaggerfallSession session, params ProductInputEvent[] input) => session.Update(new ProductUpdate(OuterUpdate(_step++), input));
        public void Dispose() => Session.Dispose();
    }
}
