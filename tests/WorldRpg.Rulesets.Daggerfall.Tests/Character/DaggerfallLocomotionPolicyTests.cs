using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Tests.Shared;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallLocomotionPolicyTests
{
    private readonly PlayerOptionsFake _options = new();
    private readonly PlayerInputSystem _input;

    public DaggerfallLocomotionPolicyTests() => _input = TestSessions.PlayerInput(_options);

    private void Observe(DaggerfallLocomotionPolicy policy, ProductInputEvent[] input)
    {
        _input.Consume(input, 1f / 60f);
        policy.Observe(DaggerfallLocomotionInput.Read(_input));
    }

    private DaggerfallLocomotionStep Step(DaggerfallLocomotionPolicy policy, ProductInputEvent[] input, StatsComponent stats, bool canMove,
        IDaggerfallRide? ride = null, CharacterStance stance = CharacterStance.Standing)
    {
        Observe(policy, input);
        return policy.BeginStep(stats, canMove, ride, stance: stance);
    }

    /// <summary>What a mode change does to the keys and the policy.</summary>
    private void Neutralize(DaggerfallLocomotionPolicy policy)
    {
        _input.Neutralize();
        policy.Neutralize();
    }

    [Theory]
    [InlineData(false, false, 0F)]
    [InlineData(false, true, 0F)]
    [InlineData(true, false, .1F)]
    [InlineData(true, true, .2F)]
    public void Athletic_jump_bonus_reaches_engine_controls_and_reverts_when_the_talent_is_removed(bool career, bool held, float bonus)
    {
        var stats = Stats(speed: 50, running: 40, fatigue: 200);
        var policy = new DaggerfallLocomotionPolicy(DaggerfallLocomotionTuning.Classic);
        policy.SetAthletics(career, held);
        Assert.Equal(4.5F * (1.25F + bonus), policy.BeginStep(stats, true).Controls.JumpSpeed);
        policy.SetAthletics(career, false);
        Assert.Equal(4.5F * (1.25F + (career ? .1F : 0)), policy.BeginStep(stats, true).Controls.JumpSpeed);
    }

    [Fact]
    public void Classic_speed_modes_use_live_speed_running_skill_and_rebound_physical_keys()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        DaggerfallLocomotionStep run = Step(policy, [Key(KeyboardControl.ShiftLeft, InputEdge.Pressed)], stats, canMove: true);
        Assert.True(run.Running);
        Assert.Equal(((50f + 150f) / 39.5f) * (1.35f + (40f / 200f)), run.Controls.ForwardSpeed);

        _ = Step(policy, [Key(KeyboardControl.ShiftLeft, InputEdge.Released), Key(KeyboardControl.ControlLeft, InputEdge.Pressed)], stats, canMove: true);
        DaggerfallLocomotionStep crouch = Step(policy, [], stats, canMove: true, stance: CharacterStance.Crouched);
        Assert.True(crouch.Controls.CrouchRequested);
        Assert.Equal((50f + 50f) / 39.5f, crouch.Controls.ForwardSpeed);
        Assert.Equal(4.5f * (1f + ((50f * .5f) / 100f)) * .8f, crouch.Controls.JumpSpeed);

        _options.Bind("run", KeyboardControl.KeyB);
        DaggerfallLocomotionStep rebound = Step(policy, [Key(KeyboardControl.KeyB, InputEdge.Pressed)], stats, canMove: true);
        Assert.True(rebound.Running);
        Neutralize(policy);
        Assert.False(Step(policy, [], stats, canMove: true).Running);
    }

    /// <summary>
    /// Crouch is a toggle, as the donor's PlayerHeightChanger has it: a press asks for the stance the body is not in, and
    /// a step with no press asks for the one it is in, so a crouch outlasts the key and the next press stands.
    /// </summary>
    [Fact]
    public void A_press_crouches_the_crouch_outlasts_the_key_and_the_next_press_stands()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        Assert.True(Step(policy, Tap(), stats, canMove: true).Controls.CrouchRequested);
        DaggerfallLocomotionStep crouched = Step(policy, [], stats, canMove: true, stance: CharacterStance.Crouched);
        Assert.True(crouched.Controls.CrouchRequested);
        Assert.Equal((50f + 50f) / 39.5f, crouched.Controls.ForwardSpeed);

        Assert.False(Step(policy, [Key(KeyboardControl.ControlLeft, InputEdge.Pressed)], stats, canMove: true,
            stance: CharacterStance.Crouched).Controls.CrouchRequested);
        // The key still held asks nothing more of the body that stood.
        Assert.False(Step(policy, [], stats, canMove: true, stance: CharacterStance.Standing).Controls.CrouchRequested);
    }

    /// <summary>
    /// A stand the Engine refused for want of headroom is not asked again: the body stays crouched until the next press, as
    /// the donor drops a DoStanding that CanStand refuses.
    /// </summary>
    [Fact]
    public void A_refused_stand_is_dropped_and_the_body_stays_crouched_until_the_next_press()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        Assert.False(Step(policy, Tap(), stats, canMove: true, stance: CharacterStance.Crouched).Controls.CrouchRequested);
        Assert.True(Step(policy, [], stats, canMove: true, stance: CharacterStance.Crouched).Controls.CrouchRequested);
        Assert.False(Step(policy, Tap(), stats, canMove: true, stance: CharacterStance.Crouched).Controls.CrouchRequested);
    }

    /// <summary>A press observed between steps is kept for the next one, and one before a focus change is dropped with the keys.</summary>
    [Fact]
    public void A_press_between_steps_toggles_the_next_one_and_a_focus_change_drops_it()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        Observe(policy, Tap());
        Assert.True(policy.HasPendingStanceChange);
        Observe(policy, []);
        Assert.True(Step(policy, [], stats, canMove: true).Controls.CrouchRequested);

        Observe(policy, Tap());
        Neutralize(policy);
        Assert.False(policy.HasPendingStanceChange);
        Assert.True(Step(policy, [], stats, canMove: true, stance: CharacterStance.Crouched).Controls.CrouchRequested);
    }

    /// <summary>
    /// An input clear drops a press waiting for a step, as it drops a pending jump, so a cleared focus or capture neither
    /// wakes time nor turns the stance; a press after the clear in the same batch still counts.
    /// </summary>
    [Fact]
    public void An_input_clear_drops_a_pending_press_but_not_one_after_it()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        Observe(policy, Tap());
        Observe(policy, [Clear()]);
        Assert.False(policy.HasPendingStanceChange);
        Assert.False(Step(policy, [], stats, canMove: true).Controls.CrouchRequested);

        Observe(policy, [Key(KeyboardControl.ControlLeft, InputEdge.Pressed), Clear(), .. Tap()]);
        Assert.True(policy.HasPendingStanceChange);
        Assert.True(Step(policy, [], stats, canMove: true).Controls.CrouchRequested);
    }

    /// <summary>Running keeps a crouch, at the donor's crouched running speed (PlayerSpeedChanger.GetRunSpeed's crouch base).</summary>
    [Fact]
    public void Running_while_crouched_stays_crouched_at_the_crouched_running_speed()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        DaggerfallLocomotionStep run = Step(policy, [Key(KeyboardControl.ShiftLeft, InputEdge.Pressed)], stats, canMove: true,
            stance: CharacterStance.Crouched);

        Assert.True(run.Running);
        Assert.True(run.Controls.CrouchRequested);
        Assert.Equal(((50f + 50f) / 39.5f) * (1.35f + (40f / 200f)), run.Controls.ForwardSpeed);
    }

    /// <summary>A mount drops the crouch, as the donor's mounting stands the rider, and a press while mounted asks nothing.</summary>
    [Fact]
    public void Riding_drops_the_crouch()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        Mount horse = new();

        Assert.False(Step(policy, [], stats, canMove: true, horse, stance: CharacterStance.Crouched).Controls.CrouchRequested);
        Assert.False(Step(policy, Tap(), stats, canMove: true, horse).Controls.CrouchRequested);
    }

    [Fact]
    public void Overweight_input_cannot_request_a_jump_and_an_accepted_airborne_transition_charges_once()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 100);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        Assert.False(Step(policy, [Key(KeyboardControl.Space, InputEdge.Pressed), Key(KeyboardControl.Space, InputEdge.Released)], stats, canMove: false).Controls.JumpPressed);

        DaggerfallLocomotionStep jump = Step(policy, [Key(KeyboardControl.Space, InputEdge.Pressed)], stats, canMove: true);
        CharacterStepReceipt airborne = default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(0f, .1f, 0f),
            Motion = default(CharacterMotion) with { ControlledVelocity = new Vector3(0f, 4f, 0f), Grounded = false },
        };
        List<DaggerfallSkillUse> uses = [];
        policy.CompleteStep(jump, default, airborne, 1d, stats, uses.Add);
        policy.CompleteStep(jump, default, airborne, 1d, stats, uses.Add);

        Assert.Equal(89d, stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
        Assert.Equal(DaggerfallSkillUseReason.Jumping, Assert.Single(uses).Reason);
    }

    [Fact]
    public void A_jump_that_ends_wedged_between_steep_faces_leaves_the_next_one_from_there_to_be_charged_too()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 100);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        DaggerfallLocomotionStep jump = Step(policy, [Key(KeyboardControl.Space, InputEdge.Pressed)], stats, canMove: true);
        CharacterMotion wedged = default(CharacterMotion) with { Wedged = true };
        CharacterStepReceipt airborne = default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(0f, .1f, 0f),
            Motion = default(CharacterMotion) with { ControlledVelocity = new Vector3(0f, 4f, 0f) },
        };
        List<DaggerfallSkillUse> uses = [];
        policy.CompleteStep(jump, default, airborne, 1d, stats, uses.Add);
        Assert.Null(policy.CompleteStep(default, airborne.Motion, default(CharacterStepReceipt) with { Motion = wedged }, 1d, stats, uses.Add));
        policy.CompleteStep(jump, wedged, airborne, 1d, stats, uses.Add);

        Assert.Equal(78d, stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
        Assert.Equal(2, uses.Count);
    }

    [Fact]
    public void A_gallop_tires_the_rider_as_a_run_does_and_trains_no_skill()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 100);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        CharacterStepReceipt moved = default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(.2f, 0f, 0f),
            Motion = default(CharacterMotion) with { Grounded = true },
        };
        List<DaggerfallSkillUse> uses = [];

        policy.CompleteStep(new DaggerfallLocomotionStep(default, false, false, Galloping: true), default, moved, 1d, stats, uses.Add);
        policy.AdvanceCalendarMinutes(0, 1, stats);

        Assert.Empty(uses);
        Assert.Equal(100d - DaggerfallLocomotionTuning.Classic.RunningFatiguePerGameMinute, stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
    }

    [Theory]
    [InlineData(1000, .1, true)]
    [InlineData(100, .1, false)]
    [InlineData(101, 0d, true)]
    public void A_gallop_needs_more_fatigue_than_the_reserve_and_a_minute_of_itself(int fatigue, double reserve, bool expected)
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 1000);
        stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).SetCurrent(fatigue, clamp: true);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        Assert.Equal(expected, policy.CanGallop(stats, reserve));
    }

    [Fact]
    public void Low_or_empty_fatigue_never_refuses_a_run_or_a_jump_and_the_jump_charge_clamps_at_zero()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 0);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);

        DaggerfallLocomotionStep run = Step(policy, [Key(KeyboardControl.ShiftLeft, InputEdge.Pressed)], stats, canMove: true);
        Assert.True(run.Running);
        Neutralize(policy);
        stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).SetCurrent(5);
        DaggerfallLocomotionStep jump = Step(policy, [Key(KeyboardControl.Space, InputEdge.Pressed)], stats, canMove: true);
        Assert.True(jump.Controls.JumpPressed);
        Assert.True(jump.JumpRequested);
        List<DaggerfallSkillUse> uses = [];
        policy.CompleteStep(jump, default, default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(0f, .1f, 0f),
            Motion = default(CharacterMotion) with { ControlledVelocity = new Vector3(0f, 4f, 0f), Grounded = false },
        }, 1d, stats, uses.Add);

        Assert.Equal(0d, stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
        Assert.Equal(DaggerfallSkillUseReason.Jumping, Assert.Single(uses).Reason);
    }

    [Fact]
    public void Running_fatigue_uses_the_calendar_once_per_minute_and_accepted_steps_record_running_without_a_throttle()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        DaggerfallLocomotionStep run = Step(policy, [Key(KeyboardControl.ShiftLeft, InputEdge.Pressed)], stats, canMove: true);
        CharacterStepReceipt moved = default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(.1f, 0f, 0f),
            Motion = default(CharacterMotion) with { Grounded = true },
        };
        List<DaggerfallSkillUse> uses = [];
        policy.CompleteStep(run, default, moved, 1d, stats, uses.Add);
        policy.CompleteStep(run, default, moved, 1d, stats, uses.Add);
        policy.AdvanceCalendarMinutes(100, 101, stats);
        policy.AdvanceCalendarMinutes(101, 102, stats);

        Assert.Equal(101d, stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
        Assert.Equal(2, uses.Count(use => use.Reason == DaggerfallSkillUseReason.Running));
    }

    [Fact]
    public void Movement_fatigue_uses_the_donor_activity_rates_and_scales_idle_loss_with_athleticism()
    {
        static CharacterStepReceipt Moved() => default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(.1f, 0f, 0f),
            Motion = default(CharacterMotion) with { Grounded = true },
        };

        StatsComponent climbingStats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy climbing = new(DaggerfallLocomotionTuning.Classic);
        climbing.CompleteStep(new DaggerfallLocomotionStep(default, false, false, Climbing: true), default, Moved(), 60d, climbingStats, _ => { });
        climbing.AdvanceCalendarMinutes(0, 1, climbingStats);
        Assert.Equal(178d, climbingStats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);

        StatsComponent swimmingStats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy swimming = new(DaggerfallLocomotionTuning.Classic);
        swimming.CompleteStep(default, default, Moved(), 60d, swimmingStats, _ => { }, swimming: true);
        swimming.AdvanceCalendarMinutes(0, 1, swimmingStats);
        Assert.Equal(156d, swimmingStats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);

        StatsComponent idleStats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy idle = new(DaggerfallLocomotionTuning.Classic);
        idle.SetAthletics(careerAdvantage: true, improvedHeldTalent: false);
        idle.AdvanceCalendarMinutes(0, 1, idleStats);
        // (int)(11 * 0.9): the donor scales the default per-minute loss as well.
        Assert.Equal(191d, idleStats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
    }

    public enum Activity { Idle, Run, Climb }

    [Theory]
    [InlineData(Activity.Idle, false, false, 11d)]
    [InlineData(Activity.Idle, true, false, 9d)]
    [InlineData(Activity.Idle, true, true, 8d)]
    [InlineData(Activity.Idle, false, true, 11d)]
    [InlineData(Activity.Run, false, false, 88d)]
    [InlineData(Activity.Run, true, false, 79d)]
    [InlineData(Activity.Run, true, true, 70d)]
    [InlineData(Activity.Run, false, true, 88d)]
    [InlineData(Activity.Climb, false, false, 22d)]
    [InlineData(Activity.Climb, true, false, 19d)]
    [InlineData(Activity.Climb, true, true, 17d)]
    [InlineData(Activity.Climb, false, true, 22d)]
    public void Each_game_minute_pays_the_donor_rate_scaled_by_career_athleticism_and_the_improved_talent_only_with_it(
        Activity activity, bool career, bool improved, double expectedLoss)
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        policy.SetAthletics(career, improved);
        CharacterStepReceipt moved = default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(.1f, 0f, 0f),
            Motion = default(CharacterMotion) with { Grounded = true },
        };
        if (activity != Activity.Idle)
            policy.CompleteStep(new DaggerfallLocomotionStep(default, Running: activity == Activity.Run, JumpRequested: false,
                Climbing: activity == Activity.Climb), default, moved, 60d, stats, _ => { });
        policy.AdvanceCalendarMinutes(0, 1, stats);
        Assert.Equal(expectedLoss, 200d - stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
    }

    [Fact]
    public void Running_in_place_pays_only_the_idle_rate()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        policy.CompleteStep(new DaggerfallLocomotionStep(default, Running: true, JumpRequested: false), default,
            default(CharacterStepReceipt) with { Motion = default(CharacterMotion) with { Grounded = true } }, 60d, stats, _ => { });
        policy.AdvanceCalendarMinutes(0, 1, stats);
        Assert.Equal(189d, stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
    }

    [Theory]
    [InlineData(false, false, 44d)]
    [InlineData(true, false, 39d)]
    [InlineData(false, true, 11d)]
    [InlineData(true, true, 9d)]
    public void A_swimming_minute_pays_the_swimming_rate_only_when_its_roll_fails_and_otherwise_the_idle_rate(
        bool career, bool passed, double expected)
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        policy.SetAthletics(career, false);
        policy.CompleteStep(default, default, default(CharacterStepReceipt) with
        {
            Displacement = new Vector3(.1f, 0f, 0f),
            Motion = default(CharacterMotion) with { Grounded = true },
        }, 60d, stats, _ => { }, swimming: true);
        List<long> asked = [];
        policy.AdvanceCalendarMinutes(40, 41, stats, swimmingFatigueApplies: minute => { asked.Add(minute); return !passed; });

        Assert.Equal(expected, 200d - stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
        Assert.Equal([40L], asked);
    }

    [Fact]
    public void Elapsed_calendar_catch_up_charges_each_covered_minute_and_rest_can_suppress_idle_loss()
    {
        StatsComponent travelStats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy travel = new(DaggerfallLocomotionTuning.Classic);
        travel.AdvanceCalendarMinutes(0, 3, travelStats);
        Assert.Equal(167d, travelStats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);

        StatsComponent restStats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy rest = new(DaggerfallLocomotionTuning.Classic);
        rest.AdvanceCalendarMinutes(0, 3, restStats, includeIdleFatigue: false);
        Assert.Equal(200d, restStats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
    }

    [Fact]
    public void Accepted_airborne_to_grounded_transition_reports_the_engine_peak_once()
    {
        StatsComponent stats = Stats(speed: 50, running: 40, fatigue: 200);
        DaggerfallLocomotionPolicy policy = new(DaggerfallLocomotionTuning.Classic);
        CharacterStepReceipt landing = default(CharacterStepReceipt) with
        {
            Transform = new Transform(new Vector3(0f, 2f, 0f), Quaternion.Identity, Vector3.One),
            Motion = default(CharacterMotion) with { Grounded = true },
        };
        CharacterMotion airborne = default(CharacterMotion) with { Grounded = false, PeakY = 9.4f };

        DaggerfallLanding? accepted = policy.CompleteStep(default, airborne, landing, 1d, stats, _ => { });
        DaggerfallLanding? repeatedGround = policy.CompleteStep(default, landing.Motion, landing, 1d, stats, _ => { });

        Assert.Equal(7.4f, accepted!.Value.Distance, precision: 4);
        Assert.Null(repeatedGround);
    }

    private static StatsComponent Stats(int speed, int running, int fatigue)
    {
        StatsComponent stats = new();
        stats.AddStat(StatId.Parse(DaggerfallMechanicsIds.Speed.Value), new Stat(speed));
        stats.AddStat(StatId.Parse(DaggerfallMechanicsIds.Running.Value), new Stat(running));
        stats.AddStat(StatId.Parse(DaggerfallMechanicsIds.Jumping.Value), new Stat(50));
        stats.AddTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value), new Track(Math.Max(200, fatigue), fatigue));
        return stats;
    }

    /// <summary>The crouch key pressed and let go within one update.</summary>
    private static ProductInputEvent[] Tap() => [Key(KeyboardControl.ControlLeft, InputEdge.Pressed), Key(KeyboardControl.ControlLeft, InputEdge.Released)];

    private static ProductInputEvent Clear() => Key(KeyboardControl.None, InputEdge.None) with { Kind = InputEventKind.Clear };

    private sealed class Mount : IDaggerfallRide
    {
        public bool IsOnFoot => false;
        public bool OnShip => false;
        public double MovementSpeed(double liveSpeed, double classicToEngineRatio) => 1d;
    }

    private static ProductInputEvent Key(KeyboardControl key, InputEdge edge) => new(
        InputEventKind.Key, edge, InputDevice.Keyboard, InputChannel.Button, InputAxis.None, key,
        PointerButton.None, ControllerButton.None, ControllerAxis.None, InputClearReason.None,
        InputValueKind.Digital, edge == InputEdge.Pressed ? InputPhase.Pressed : InputPhase.Released,
        InputProvenance.Physical, default, default, default, 0f, 0f,
        ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty,
        ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
}
