using System.Numerics;
using System.Reflection;
using Rusty.Engine;
using RustyWorlds.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>The weight of a fight on screen, built without the session.</summary>
public sealed class DaggerfallStrikeFeelTests
{
    private const double Step = 1d / 60d;
    private const long Enemy = 2;
    private static readonly DaggerfallAttackTuning Tuning = DaggerfallAttackTuning.Default;

    private class CameraView : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(ICameraViewService.CreateCamera) => new Camera(new CameraHandle(1), () => { }),
            _ => null,
        };
    }

    // A player at the origin looking along -Z, with a long blade unless the test hands them another weapon.
    private sealed class Fight : IDisposable
    {
        internal double Rate = 1d;
        internal double Motion = 1d;
        internal string Skill = DaggerfallSkills.LongBlade;
        internal Vector3? Attacker = -Vector3.UnitZ;
        internal FirstPersonCameraSystem Camera { get; }
        internal DaggerfallStrikeFeel Feel { get; }

        internal Fight()
        {
            PlayerControlState player = new(new WorldPoint(0f, 0f, 0f), 0f, 0f);
            Camera = new(DispatchProxy.Create<ICameraViewService, CameraView>(), player, DaggerfallTuning.Defaults.Camera);
            Feel = new(Tuning, Camera, player, () => Rate, () => (Skill, null), _ => Attacker, () => Motion);
        }

        internal void Begin(string attack) => Feel.Begin(new PlayerAttackMotionFact(attack, attack switch
        {
            DaggerfallAttackIds.PowerHold => null,
            DaggerfallAttackIds.ShotDraw => new(Tuning.Shot.Draw, 0d, 0d),
            DaggerfallAttackIds.Shot => Tuning.Shot.Release,
            _ => Tuning.Timing(attack, Skill),
        }, 1, 1));
        internal void Land(string attack, DaggerfallStrikeLevel level = DaggerfallStrikeLevel.Flinch) => Feel.Landed(new ActorStruckFact(Enemy, new(level, 0d, 0d), attack, 1, 1));

        internal ViewLean Run(double seconds)
        {
            for (int step = 0; step < (int)Math.Round(seconds / Step); step++) Feel.Step(Step);
            return Camera.Lean;
        }

        internal int CaughtSteps()
        {
            int caught = 0;
            while (Feel.HitStopped) { Assert.Equal(Tuning.Feel.HitStopRate, Feel.TimeRate); Feel.Step(Step); caught++; }
            Assert.Equal(1d, Feel.TimeRate);
            return caught;
        }

        public void Dispose() => Camera.Dispose();
    }

    [Fact]
    public void The_view_leans_against_a_cut_as_it_winds_up_goes_with_it_and_comes_back()
    {
        using Fight fight = new();
        DaggerfallAttackTiming timing = Tuning.Timing("fastA", fight.Skill)!.Value;

        // The first cut goes right to left.
        fight.Begin("fastA");
        ViewLean wound = fight.Run(timing.Windup);
        Assert.True(wound is { RollDegrees: > .5d, YawDegrees: > 0d });
        ViewLean cut = fight.Run(timing.Commit);
        Assert.True(cut is { RollDegrees: < -1.5d, YawDegrees: < 0d });
        ViewLean back = fight.Run(timing.Recovery);
        Assert.InRange(Math.Abs(back.RollDegrees), 0d, .05d);

        // The next comes back the other way.
        fight.Begin("fastB");
        Assert.True(fight.Run(timing.Windup).RollDegrees < 0d);
        Assert.True(fight.Run(timing.Commit).RollDegrees > 0d);
    }

    [Fact]
    public void A_downward_cut_nods_the_view_and_a_held_charge_stays_wound()
    {
        using Fight fight = new();
        fight.Begin(DaggerfallAttackIds.PowerIn);
        ViewLean charged = fight.Run(Tuning.For(fight.Skill).PowerCharge);
        Assert.True(charged.PitchDegrees > .3d);
        fight.Begin(DaggerfallAttackIds.PowerHold);
        Assert.Equal(charged, fight.Run(2d));

        fight.Begin(DaggerfallAttackIds.PowerOut);
        DaggerfallAttackTiming release = Tuning.For(fight.Skill).PowerRelease;
        ViewLean struck = fight.Run(release.Windup + release.Commit);
        Assert.True(struck.PitchDegrees < -1d);
        Assert.True(Math.Abs(struck.RollDegrees) < -struck.PitchDegrees);
    }

    [Fact]
    public void A_heavier_weapon_and_a_power_attack_move_the_view_more_and_catch_longer()
    {
        double Lean(string skill)
        {
            using Fight fight = new() { Skill = skill };
            fight.Begin("fastA");
            DaggerfallAttackTiming timing = Tuning.Timing("fastA", skill)!.Value;
            return Math.Abs(fight.Run(timing.Windup + timing.Commit).RollDegrees);
        }
        Assert.True(Lean(DaggerfallSkills.HandToHand) < Lean(DaggerfallSkills.LongBlade));
        Assert.True(Lean(DaggerfallSkills.LongBlade) < Lean(DaggerfallSkills.BluntWeapon));

        int Caught(string skill, string attack)
        {
            using Fight fight = new() { Skill = skill };
            fight.Begin(attack);
            fight.Land(attack);
            return fight.CaughtSteps();
        }
        Assert.Equal(1, Caught(DaggerfallSkills.ShortBlade, "fastA"));
        Assert.Equal(2, Caught(DaggerfallSkills.BluntWeapon, "fastA"));
        Assert.Equal(3, Caught(DaggerfallSkills.BluntWeapon, DaggerfallAttackIds.PowerOut));
    }

    [Fact]
    public void A_landed_blow_stops_the_swing_a_felling_one_carries_on_and_a_turned_one_is_thrown_back()
    {
        ViewLean After(Action<Fight> meets, out Vector3 arms)
        {
            using Fight fight = new();
            DaggerfallAttackTiming timing = Tuning.Timing("fastA", fight.Skill)!.Value;
            fight.Begin("fastA");
            fight.Run(timing.Windup + timing.Commit / 2d);
            meets(fight);
            fight.Feel.Step(Step);
            arms = fight.Feel.Arms;
            return fight.Run(.25d);
        }
        ViewLean missed = After(_ => { }, out Vector3 free);
        ViewLean held = After(fight => fight.Land("fastA"), out Vector3 caught);
        ViewLean felled = After(fight => fight.Land("fastA", DaggerfallStrikeLevel.Knockdown), out _);
        _ = After(fight => fight.Feel.Turned(), out Vector3 thrown);

        Assert.True(Math.Abs(held.RollDegrees) < Math.Abs(felled.RollDegrees));
        Assert.True(Math.Abs(felled.RollDegrees) < Math.Abs(missed.RollDegrees));
        Assert.Equal(Vector3.Zero, free);
        // The cut goes left, so what stops it leaves the arms to its right; a turned one also comes back at the player.
        Assert.True(caught.X > 0f && thrown.X > 2f * caught.X && thrown.Z > caught.Z);
    }

    [Theory]
    [InlineData("fastA")]
    [InlineData("fastB")]
    [InlineData(DaggerfallAttackIds.PowerOut)]
    public void A_blow_that_meets_its_target_anywhere_in_the_cut_moves_the_view_nearly_as_far_as_a_miss_and_never_further(string attack)
    {
        DaggerfallAttackTiming timing = Tuning.Timing(attack, DaggerfallSkills.BluntWeapon)!.Value;
        double Main(ViewLean lean) => attack == DaggerfallAttackIds.PowerOut ? lean.PitchDegrees : lean.RollDegrees;
        // How far the view goes past level along the cut and against it, from the step the blow meets its target.
        (double Along, double Against) Peaks(double share, Action<Fight>? meets)
        {
            using Fight fight = new() { Skill = DaggerfallSkills.BluntWeapon };
            fight.Begin(attack);
            fight.Run(timing.Windup + timing.Commit * share);
            meets?.Invoke(fight);
            double along = 0d, against = 0d;
            int sign = attack == "fastB" ? 1 : -1;
            for (double at = 0d; at < timing.Commit + timing.Recovery; at += Step)
            {
                double lean = Main(fight.Run(Step)) * sign;
                along = Math.Max(along, lean);
                against = Math.Max(against, -lean);
            }
            return (along, against);
        }
        double missed = Peaks(0d, null).Along;
        foreach (double share in (double[])[0d, .25d, .5d, .75d, 1d])
        {
            Assert.InRange(Peaks(share, fight => fight.Land(attack)).Along, missed * .65d, missed * .95d);
            Assert.InRange(Peaks(share, fight => fight.Land(attack, DaggerfallStrikeLevel.Knockdown)).Along, missed * .65d, missed);
            Assert.InRange(Peaks(share, fight => fight.Feel.Turned()).Against, missed * .65d, missed * .95d);
        }
        Assert.True(Tuning.Feel.LandedCarry < Tuning.Feel.StaggerCarry && Tuning.Feel.StaggerCarry < Tuning.Feel.KnockdownCarry);
    }

    [Fact]
    public void A_blow_taken_knocks_the_view_away_from_its_side_and_a_guard_that_stops_it_takes_most_of_it()
    {
        ViewLean Taken(Vector3? from, bool guarding, double lost, out Vector3 arms, bool perfect = false)
        {
            using Fight fight = new() { Attacker = from };
            if (guarding) fight.Feel.Guarded(Enemy, new(GuardMet.Stopped, 1d, false, perfect, false));
            else fight.Feel.Taken(Enemy, lost, 100d);
            fight.Feel.Step(Step);
            arms = fight.Feel.Arms;
            return fight.Camera.Lean;
        }
        ViewLean ahead = Taken(-Vector3.UnitZ, false, 20d, out _);
        Assert.True(ahead.PitchDegrees > 1d);
        Assert.Equal(0d, ahead.RollDegrees, 6);
        Assert.True(Taken(Vector3.UnitX, false, 20d, out _) is { RollDegrees: < -1d, YawDegrees: < 0d });
        Assert.True(Taken(-Vector3.UnitX, false, 20d, out _) is { RollDegrees: > 1d, YawDegrees: > 0d });
        Assert.True(Taken(Vector3.UnitZ, false, 20d, out _).PitchDegrees < -1d);
        Assert.True(Taken(-Vector3.UnitZ, false, 2d, out Vector3 grazed).PitchDegrees < ahead.PitchDegrees);
        Assert.True(Taken(-Vector3.UnitZ, true, 20d, out Vector3 blocked).PitchDegrees < ahead.PitchDegrees);
        Assert.True(blocked.Z > grazed.Z);
        _ = Taken(-Vector3.UnitZ, true, 0d, out Vector3 perfect, perfect: true);
        Assert.True(perfect.Z < 0f, "a perfect guard goes to meet the blow");
        using (Fight broken = new())
        {
            broken.Feel.GuardBroke();
            broken.Feel.Step(Step);
            Assert.True(broken.Feel.Arms.Y < -MathF.Abs(blocked.Y));
        }
        Assert.Equal(ahead, Taken(null, false, 20d, out _));
    }

    [Fact]
    public void A_bow_draws_level_an_arrow_that_lands_moves_no_one_and_every_other_motion_is_felt()
    {
        using Fight fight = new() { Skill = DaggerfallSkills.Archery };
        fight.Begin(DaggerfallAttackIds.ShotDraw);
        Assert.Equal(default, fight.Run(Tuning.Shot.Draw));
        fight.Begin(DaggerfallAttackIds.PowerHold);
        Assert.Equal(default, fight.Run(.5d));
        fight.Begin(DaggerfallAttackIds.Shot);
        Assert.True(fight.Run(Tuning.Shot.Release.Windup + Tuning.Shot.Release.Commit).PitchDegrees > 0d);
        fight.Feel.Rest();
        fight.Run(2d);
        ViewLean still = fight.Camera.Lean;
        fight.Land(DaggerfallAttackIds.Shot);
        Assert.True(fight.Feel.HitStopped);
        Assert.InRange(Math.Abs(fight.Run(Step).PitchDegrees), 0d, Math.Abs(still.PitchDegrees));

        foreach (string attack in (string[])["fastA", "fastB", "fastC", "fastD", DaggerfallAttackIds.PowerOut, DaggerfallAttackIds.Kick, DaggerfallAttackIds.Cast])
        {
            using Fight bare = new() { Skill = DaggerfallSkills.HandToHand };
            bare.Begin(attack);
            DaggerfallAttackTiming timing = Tuning.Timing(attack, bare.Skill)!.Value;
            Assert.NotEqual(default, bare.Run(timing.Windup + timing.Commit));
        }
    }

    [Fact]
    public void With_camera_motion_at_none_nothing_moves_the_view_and_the_catch_and_the_arms_remain()
    {
        using Fight fight = new() { Motion = 0d };
        fight.Begin("fastA");
        for (int step = 0; step < 60; step++)
        {
            if (step == 24) fight.Land("fastA");
            if (step == 24) Assert.True(fight.Feel.HitStopped);
            if (step == 30) fight.Feel.Turned();
            if (step == 40) fight.Feel.Taken(Enemy, 50d, 100d);
            fight.Feel.Step(Step);
            Assert.True(fight.Camera.Lean is { PitchDegrees: 0d, YawDegrees: 0d, RollDegrees: 0d });
        }
        Assert.NotEqual(Vector3.Zero, fight.Feel.Arms);
    }

    [Fact]
    public void A_world_another_owner_slowed_is_left_alone()
    {
        using Fight fight = new() { Rate = .5d };
        fight.Begin("fastA");
        fight.Land("fastA");
        Assert.False(fight.Feel.HitStopped);
    }
}
