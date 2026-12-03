using System.Numerics;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A stationed person looks round at the player once, when the player first comes within the tuning's metres (#11345; Patch,
/// 2026-12-03: "On approach"), and not again until the player has gone beyond the re-arm distance; it turns to face the
/// player it notices, and otherwise faces open floor (#11376; Patch, 2026-12-03: "Turn to player on Notice").
/// </summary>
public sealed class DaggerfallStationedNoticeTests
{
    [Fact]
    public void A_stationed_person_looks_round_once_as_the_player_comes_near_and_again_only_after_the_player_has_gone()
    {
        using ActorsState actors = new();
        ActorState underking = actors.CreateActor(7, new EntityTypeId("static-npc"), Stats(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health");
        DaggerfallStationedNotice notice = new(new DaggerfallNoticeTuning(4d, 8d, 2d, 180d));
        ulong step = 0;
        void Step(float metres)
        {
            step++;
            notice.Step(new Vector3(metres, 0, 0), [underking], 1d / 60d, 1, step);
        }

        // Approaching from afar, he rests until the player is within 4 m, then looks round for the tuning's 2 s.
        Step(20F);
        Step(5F);
        Assert.Equal(ActorActivityKind.Idle, underking.Activity.At(1, step).Kind);
        Step(3.5F);
        ulong looked = step;
        Assert.Equal(ActorActivityKind.Notice, underking.Activity.At(1, step).Kind);
        Assert.Equal(ActorActivityKind.Idle, underking.Activity.At(1, looked + 120).Kind);

        // Staying near, or stepping out to 6 m and back, does not start it again.
        for (int i = 0; i < 180; i++) Step(i % 60 < 30 ? 2F : 6F);
        Assert.Equal(ActorActivityKind.Idle, underking.Activity.At(1, step).Kind);

        // Gone beyond 8 m and come back, he looks round again.
        Step(9F);
        Step(3F);
        Assert.Equal(ActorActivityKind.Notice, underking.Activity.At(1, step).Kind);
    }

    [Fact]
    public void One_not_at_rest_does_not_look_round_and_no_player_means_no_notice()
    {
        using ActorsState actors = new();
        ActorState guard = actors.CreateActor(7, new EntityTypeId("static-npc"), Stats(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health");
        DaggerfallStationedNotice notice = new(DaggerfallNoticeTuning.Default);

        notice.Step(null, [guard], 1d / 60d, 1, 1);
        Assert.Equal(ActorActivityKind.Idle, guard.Activity.At(1, 1).Kind);
        guard.Activity.Start(ActorActivityKind.Strike, 1, 2, 30);
        notice.Step(new Vector3(1, 0, 0), [guard], 1d / 60d, 1, 2);
        Assert.Equal(ActorActivityKind.Strike, guard.Activity.At(1, 2).Kind);
    }

    [Fact]
    public void A_stationed_person_faces_open_floor_turns_to_the_player_it_notices_and_back_once_they_have_gone()
    {
        using ActorsState actors = new();
        ActorState keeper = actors.CreateActor(7, new EntityTypeId("static-npc"), Stats(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health");
        // Walls a metre off all round but for open floor to the east (+x, yaw a quarter turn).
        float East(Vector3 from, Vector3 direction, float most) => direction.X > .99F ? most : 1F;
        DaggerfallStationedNotice notice = new(new DaggerfallNoticeTuning(4d, 8d, 2d, 90d), East);
        ulong step = 0;
        void Step(Vector3 player) => notice.Step(player, [keeper], 1d / 60d, 1, ++step);
        float Degrees() => keeper.HeadingYawRadians * 180F / MathF.PI;

        // Placed facing world -z, it faces the open floor as soon as it is seen, the player still far off.
        Step(new Vector3(0, 0, -20));
        Assert.Equal(90F, Degrees(), 2);

        // The player comes within 4 m from the north (-z, yaw 0): it notices and turns to them at 90 degrees a second,
        // a step at a time, reaching them after a second and following them while they stay near.
        Step(new Vector3(0, 0, -3));
        Assert.Equal(ActorActivityKind.Notice, keeper.Activity.At(1, step).Kind);
        Assert.Equal(88.5F, Degrees(), 2);
        for (int i = 0; i < 60; i++) Step(new Vector3(0, 0, -3));
        Assert.Equal(0F, Degrees(), 2);
        for (int i = 0; i < 30; i++) Step(new Vector3(-3, 0, 0));
        Assert.Equal(-45F, Degrees(), 2);

        // Within 8 m it keeps them in view; gone beyond, it turns back to the open floor.
        for (int i = 0; i < 60; i++) Step(new Vector3(-7, 0, 0));
        Assert.Equal(-90F, Degrees(), 2);
        for (int i = 0; i < 120; i++) Step(new Vector3(-12, 0, 0));
        Assert.Equal(90F, Degrees(), 2);
    }

    private static StatsComponent Stats()
    {
        StatsComponent stats = new();
        stats.AddTrack(TrackId.Parse("health"), new Track(new Stat(100), 100));
        return stats;
    }
}
