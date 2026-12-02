using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A perching flyer (#11353; Patch, 2026-12-02: "Yes, as planned") lands once it has rested with no target in sight for the
/// tuning's time, rests perched, and takes off as soon as it does anything but rest; one that doesn't perch never lands.
/// </summary>
public sealed class DaggerfallFlyerPerchesTests
{
    [Fact]
    public void A_flyer_lands_after_resting_unseen_and_takes_off_to_pursue()
    {
        using ActorsState actors = new();
        ActorState bat = actors.CreateActor(7, new EntityTypeId("giant-bat"), Stats(), new ActorPose(new WorldPoint(0, 1, 0), 0), "health");
        ActorState dragonling = actors.CreateActor(8, new EntityTypeId("dragonling"), Stats(), new ActorPose(new WorldPoint(0, 1, 0), 0), "health");
        DaggerfallFlyerPerches perches = new(id => id == 7, new DaggerfallFlightTuning(8d, .5d, 1d));
        ulong step = 0;
        void Settle(EnemyBehaviorState decided, bool inSight, double seconds = 1d)
        {
            step += (ulong)Math.Round(seconds * 60d);
            perches.Settle(bat, decided, inSight, seconds, 1, step);
            perches.Settle(dragonling, decided, inSight, seconds, 1, step);
        }

        // Resting with its target in sight, or for less than the time, it stays up; an unseen rest starts the count again.
        for (int i = 0; i < 10; i++) Settle(EnemyBehaviorState.Idle, inSight: true);
        for (int i = 0; i < 7; i++) Settle(EnemyBehaviorState.Idle, inSight: false);
        Settle(EnemyBehaviorState.Search, inSight: false);
        for (int i = 0; i < 7; i++) Settle(EnemyBehaviorState.TargetLost, inSight: false);
        Assert.False(perches.Perched(7));

        Settle(EnemyBehaviorState.Idle, inSight: false);
        Assert.True(perches.Perched(7));
        Assert.False(perches.Perched(8));
        Assert.Equal(ActorActivityKind.Land, bat.Activity.At(1, step).Kind);
        Assert.Equal(ActorActivityKind.Perch, bat.Activity.At(1, step + 60).Kind);

        // Its pursuit passing between idle states keeps it perched; seeing its target and chasing launches it.
        Settle(EnemyBehaviorState.TargetLost, inSight: false, seconds: 2d);
        Assert.Equal((true, ActorActivityKind.Perch), (perches.Perched(7), bat.Activity.At(1, step).Kind));
        Settle(EnemyBehaviorState.Chase, inSight: true, seconds: 1d / 60d);
        Assert.False(perches.Perched(7));
        Assert.Equal(ActorActivityKind.TakeOff, bat.Activity.At(1, step).Kind);
        Assert.Equal(ActorActivityKind.Move, bat.Activity.At(1, step + 30).Kind);
    }

    private static StatsComponent Stats()
    {
        StatsComponent stats = new();
        stats.AddTrack(TrackId.Parse("health"), new Track(new Stat(100), 100));
        return stats;
    }
}
