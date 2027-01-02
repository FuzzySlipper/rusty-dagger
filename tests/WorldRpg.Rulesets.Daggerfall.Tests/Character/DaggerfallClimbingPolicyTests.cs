using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using RustyWorlds.Moving;
using RustyWorlds.Walking;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallClimbingPolicyTests
{
    private static readonly BodySize PlayerBody = new(0.35f, 1.8f);

    [Fact]
    public void Worlds_climbing_scans_real_holds_respects_overhangs_and_trains_climbing_skill()
    {
        HoldQueryFake query = new()
        {
            Hold = new ClimbHold(true, new Vector3(0f, -1f, -0.5f), 6f, Grip: 0.8f, TopsOut: true, ClimbStop.None),
        };
        DaggerfallClimbingPolicy policy = new(DaggerfallClimbingTuning.Classic, query);
        StatsComponent stats = Stats(climbing: 40, fatigue: 200);
        DaggerfallLocomotionStep forward = Forward();
        List<DaggerfallSkillUse> uses = [];

        // Brief grounded contact against a wall does not start climbing; sustained push for StartCheckSeconds takes hold.
        DaggerfallClimbStep brief = policy.BeginStep(Vector3.Zero, PlayerBody, -Vector3.UnitZ, forward,
            default(CharacterMotion) with { Grounded = true }, canMove: true, stats, khajiit: false, enhancedClimbing: false, 0.2f);
        Assert.False(brief.Climbing);

        DaggerfallClimbStep start = policy.BeginStep(Vector3.Zero, PlayerBody, -Vector3.UnitZ, forward,
            default(CharacterMotion) with { Grounded = true }, canMove: true, stats, khajiit: false, enhancedClimbing: false,
            DaggerfallClimbingTuning.Classic.StartCheckSeconds);
        Assert.True(start.Climbing);
        Assert.NotNull(start.Movement);
        Assert.Equal(CharacterMovementMode.Climbing, start.Movement!.Value.Mode);

        ClimbStep settled = policy.CompleteStep(start, ClimbReceipt(verticalDisplacement: 0.4f, attached: true), uses.Add);
        Assert.True(settled.Attached);
        Assert.True(settled.Grabbed);
        Assert.True(settled.TopsOut);
        Assert.Single(uses); // initial grab check

        // Idempotent duplicate CompleteStep does not double-record.
        policy.CompleteStep(start, ClimbReceipt(verticalDisplacement: 0.4f, attached: true), uses.Add);
        Assert.Single(uses);

        // Climbing another 1.6 m triggers a distance-based ClimbingCheck and drains ClimbStamina.
        float staminaAfterGrab = policy.Stamina.Current;
        DaggerfallClimbStep climb = policy.BeginStep(new Vector3(0f, 0.4f, 0f), PlayerBody, -Vector3.UnitZ, forward,
            default(CharacterMotion) with { Grounded = false }, canMove: true, stats, khajiit: false, enhancedClimbing: false, 0.5f);
        ClimbStep climbed = policy.CompleteStep(climb, ClimbReceipt(verticalDisplacement: 1.6f, attached: true), uses.Add);
        Assert.True(climbed.Attached);
        Assert.True(policy.Stamina.Current < staminaAfterGrab);
        Assert.Equal(2, uses.Count);

        // Overhang stops the climb cleanly.
        query.Hold = ClimbHold.None(ClimbStop.Overhang);
        DaggerfallClimbStep overhang = policy.BeginStep(new Vector3(0f, 2f, 0f), PlayerBody, -Vector3.UnitZ, forward,
            default(CharacterMotion) with { Grounded = false }, canMove: true, stats, khajiit: false, enhancedClimbing: false, 0.1f);
        Assert.False(overhang.Climbing);
        policy.CompleteStep(overhang, ClimbReceipt(verticalDisplacement: 0f, attached: false), uses.Add);
        Assert.False(policy.IsAttached);
        Assert.Equal(ClimbStop.Overhang, policy.LastStop);
    }

    [Fact]
    public void Climbing_skill_khajiit_claws_and_enhance_climbing_improve_grip_and_stamina_efficiency()
    {
        HoldQueryFake query = new()
        {
            Hold = new ClimbHold(true, new Vector3(0f, -1f, -0.5f), 8f, Grip: 0.7f, TopsOut: false, ClimbStop.None),
        };
        DaggerfallClimbingPolicy novice = new(DaggerfallClimbingTuning.Classic, query);
        DaggerfallClimbingPolicy master = new(DaggerfallClimbingTuning.Classic, query);

        DaggerfallClimbStep noviceStep = novice.BeginStep(Vector3.Zero, PlayerBody, -Vector3.UnitZ, Forward(),
            default(CharacterMotion) with { Grounded = true }, true, Stats(climbing: 5, fatigue: 200), khajiit: false, enhancedClimbing: false,
            DaggerfallClimbingTuning.Classic.StartCheckSeconds);
        novice.CompleteStep(noviceStep, ClimbReceipt(0.5f, attached: true), _ => { });

        DaggerfallClimbStep masterStep = master.BeginStep(Vector3.Zero, PlayerBody, -Vector3.UnitZ, Forward(),
            default(CharacterMotion) with { Grounded = true }, true, Stats(climbing: 70, fatigue: 200), khajiit: true, enhancedClimbing: true,
            DaggerfallClimbingTuning.Classic.StartCheckSeconds);
        master.CompleteStep(masterStep, ClimbReceipt(0.5f, attached: true), _ => { });

        Assert.True(master.EffectiveGrip > novice.EffectiveGrip, "Higher Climbing skill + Khajiit + Enhance Climbing should yield stronger grip.");
        Assert.True(master.Stamina.Current > novice.Stamina.Current, "Higher Climbing skill should drain less climbing stamina.");
        Assert.True(masterStep.Plan.Speed > noviceStep.Plan.Speed, "Enhanced/skilled climber should ascend faster.");
    }

    [Fact]
    public void Exhausting_climb_stamina_releases_the_wall_and_ground_rest_recovers_it()
    {
        HoldQueryFake query = new()
        {
            Hold = new ClimbHold(true, new Vector3(0f, -1f, -0.5f), 10f, Grip: 0.5f, TopsOut: false, ClimbStop.None),
        };
        DaggerfallClimbingPolicy policy = new(DaggerfallClimbingTuning.Classic, query);
        StatsComponent stats = Stats(climbing: 10, fatigue: 200);

        DaggerfallClimbStep first = policy.BeginStep(Vector3.Zero, PlayerBody, -Vector3.UnitZ, Forward(),
            default(CharacterMotion) with { Grounded = true }, true, stats, false, false,
            DaggerfallClimbingTuning.Classic.StartCheckSeconds);
        policy.CompleteStep(first, ClimbReceipt(0.2f, attached: true), _ => { });
        Assert.True(policy.IsAttached);

        // Drain stamina to zero by climbing sustained seconds on a poor hold.
        for (int i = 0; i < 20 && policy.IsAttached; i++)
        {
            DaggerfallClimbStep step = policy.BeginStep(Vector3.Zero, PlayerBody, -Vector3.UnitZ, Forward(),
                default(CharacterMotion) with { Grounded = false }, true, stats, false, false, 1f);
            policy.CompleteStep(step, ClimbReceipt(step.Climbing ? 0.5f : 0f, attached: step.Climbing), _ => { });
        }
        Assert.True(policy.Stamina.Exhausted);
        Assert.False(policy.IsAttached);

        // Resting on ground recovers stamina.
        DaggerfallClimbStep rest = policy.BeginStep(Vector3.Zero, PlayerBody, -Vector3.UnitZ, Forward() with { ForwardIntent = 0f },
            default(CharacterMotion) with { Grounded = true }, true, stats, false, false, 2f);
        policy.CompleteStep(rest, default(CharacterStepReceipt) with { Motion = default(CharacterMotion) with { Grounded = true } }, _ => { });
        Assert.True(policy.Stamina.Current > 0f);
    }

    [Fact]
    public void Rappelling_and_mid_wall_save_restore_preserve_attachment_and_stamina()
    {
        HoldQueryFake query = new()
        {
            Hold = new ClimbHold(true, new Vector3(0f, -1f, 0.5f), 8f, Grip: 0.9f, TopsOut: false, ClimbStop.None),
        };
        DaggerfallClimbingPolicy policy = new(DaggerfallClimbingTuning.Classic, query);
        StatsComponent stats = Stats(climbing: 50, fatigue: 200);
        DaggerfallLocomotionStep back = Forward() with { ForwardIntent = -1f };
        List<DaggerfallSkillUse> uses = [];

        DaggerfallClimbStep rappel = policy.BeginStep(new Vector3(0f, 3f, 0f), PlayerBody, -Vector3.UnitZ, back,
            default(CharacterMotion) with { Grounded = false, ControlledVelocity = new Vector3(0f, -1f, 0f) },
            canMove: true, stats, khajiit: false, enhancedClimbing: false, 0.2f);
        Assert.True(rappel.Climbing);
        Assert.True(rappel.Rappelling);
        policy.CompleteStep(rappel, ClimbReceipt(-0.3f, attached: true), uses.Add);
        Assert.Contains(uses, use => use.Reason == DaggerfallSkillUseReason.Rappelling);

        DaggerfallClimbingSave saved = policy.Capture();
        Assert.True(saved.Attached);
        Assert.True(saved.Rappelling);
        Assert.True(saved.StaminaCurrent < saved.StaminaMaximum);

        DaggerfallClimbingPolicy restored = new(DaggerfallClimbingTuning.Classic, query);
        restored.Restore(saved);
        Assert.True(restored.IsAttached);
        Assert.Equal(saved.StaminaCurrent, restored.Stamina.Current, 4);
    }

    [Fact]
    public void Accepted_climbing_time_still_charges_the_locomotion_fatigue_calendar_owner_once()
    {
        StatsComponent stats = Stats(climbing: 20, fatigue: 200);
        DaggerfallLocomotionPolicy locomotion = new(DaggerfallLocomotionTuning.Classic);
        locomotion.CompleteStep(Forward() with { Climbing = true }, default, ClimbReceipt(0.1f, attached: true), 60d, stats, _ => { });
        locomotion.AdvanceCalendarMinutes(0, 1, stats);
        locomotion.AdvanceCalendarMinutes(1, 2, stats);
        Assert.Equal(167d, stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value)).Current);
    }

    private static DaggerfallLocomotionStep Forward() => new(new CharacterStepControls(ForwardSpeed: 3f),
        Running: false, JumpRequested: false, ForwardIntent: 1f);

    private static CharacterStepReceipt ClimbReceipt(float verticalDisplacement, bool attached) => default(CharacterStepReceipt) with
    {
        Displacement = new Vector3(0f, verticalDisplacement, 0f),
        Motion = default(CharacterMotion) with { Grounded = false },
        Movement = default(CharacterMovementFact) with { ClimbAttached = attached },
    };

    private static StatsComponent Stats(int climbing, int fatigue)
    {
        StatsComponent stats = new();
        stats.AddStat(StatId.Parse(DaggerfallMechanicsIds.Climbing.Value), new Stat(climbing));
        stats.AddStat(StatId.Parse(DaggerfallMechanicsIds.Luck.Value), new Stat(50));
        stats.AddTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value), new Track(200, fatigue));
        return stats;
    }

    private sealed class HoldQueryFake : IClimbHoldQuery
    {
        internal ClimbHold Hold { get; set; } = ClimbHold.None();
        public ClimbHold FindHold(in ClimbQueryContext context) => Hold;
    }
}
