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
/// 2026-12-03: "On approach"), and not again until the player has gone beyond the re-arm distance. It turns to the player only
/// when spoken to, and otherwise keeps its own direction, away from walls (#12803; Patch, 2026-12-25: "they should only snap
/// face when you talk to them and we should just make sure none of them spawn facing a corner or anything").
/// </summary>
public sealed class DaggerfallStationedNoticeTests
{
    [Fact]
    public void A_stationed_person_looks_round_once_as_the_player_comes_near_and_again_only_after_the_player_has_gone()
    {
        using ActorsState actors = new();
        ActorState underking = actors.CreateActor(7, new EntityTypeId("static-npc"), Stats(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health");
        DaggerfallStationedNotice notice = new(Tuning);
        ulong step = 0;
        void Step(float metres)
        {
            step++;
            notice.Step(new Vector3(metres, 0, 0), [underking], null, 1d / 60d, 1, step);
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

        notice.Step(null, [guard], null, 1d / 60d, 1, 1);
        Assert.Equal(ActorActivityKind.Idle, guard.Activity.At(1, 1).Kind);
        guard.Activity.Start(ActorActivityKind.Strike, 1, 2, 30);
        notice.Step(new Vector3(1, 0, 0), [guard], null, 1d / 60d, 1, 2);
        Assert.Equal(ActorActivityKind.Strike, guard.Activity.At(1, 2).Kind);
    }

    [Fact]
    public void The_player_walking_past_and_round_a_stationed_person_does_not_turn_it()
    {
        using ActorsState actors = new();
        ActorState keeper = Keeper(actors);
        DaggerfallStationedNotice notice = new(Tuning, EastOnly);
        ulong step = 0;

        // From afar, up to a metre off, once all the way round and away again: it faces the open floor to the east throughout.
        for (int i = 0; i <= 400; i++)
        {
            float metres = i < 100 ? 12F - (i * .11F) : i > 300 ? 1F + ((i - 300) * .11F) : 1F, angle = MathF.Tau * i / 200F;
            notice.Step(new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * metres, [keeper], null, 1d / 60d, 1, ++step);
            Assert.Equal(90F, Degrees(keeper), 2);
        }
    }

    [Fact]
    public void One_spoken_to_faces_the_player_at_once_while_they_talk_and_turns_back_after()
    {
        using ActorsState actors = new();
        ActorState keeper = Keeper(actors);
        DaggerfallStationedNotice notice = new(Tuning, EastOnly);
        ulong step = 0;
        Vector3 north = new(0, 0, -2);
        void Step(long? talking) => notice.Step(north, [keeper], talking, 1d / 60d, 1, ++step);
        Step(null);
        Assert.Equal(90F, Degrees(keeper), 2);

        // The conversation holds the world, so it faces the player before any step runs, and for as long as they talk.
        notice.SpokenTo(keeper, north);
        Assert.Equal(0F, Degrees(keeper), 2);
        for (int i = 0; i < 300; i++) Step(keeper.DurableId);
        Assert.Equal(0F, Degrees(keeper), 2);

        // Afterwards it stays a second, then turns back at 90 degrees a second, the player still beside it.
        for (int i = 0; i < 60; i++) Step(null);
        Assert.Equal(0F, Degrees(keeper), 2);
        for (int i = 0; i < 30; i++) Step(null);
        Assert.InRange(Degrees(keeper), 42F, 48F);
        for (int i = 0; i < 35; i++) Step(null);
        Assert.Equal(90F, Degrees(keeper), 2);
    }

    [Fact]
    public void One_in_a_corner_faces_the_room_and_not_a_near_thing_between_two_openings()
    {
        using ActorsState actors = new();
        ActorState keeper = Keeper(actors);
        // Walls half a metre to the north (-z) and west (-x) of a room six metres deep: it looks between the two far sides.
        float Room(Vector3 from, Vector3 direction, float most) => MathF.Min(most, MathF.Min(
            direction.Z < -1e-4F ? .5F / -direction.Z : direction.Z > 1e-4F ? 6F / direction.Z : most,
            direction.X < -1e-4F ? .5F / -direction.X : direction.X > 1e-4F ? 6F / direction.X : most));
        new DaggerfallStationedNotice(Tuning, Room).Step(null, [keeper], null, 1d / 60d, 1, 1);
        Assert.Equal(135F, Degrees(keeper), 2);

        // A cupboard in that corner of the room's view, a metre off: it looks past it to one side.
        float Cupboard(Vector3 from, Vector3 direction, float most) =>
            Vector3.Dot(direction, Vector3.Normalize(new Vector3(1, 0, 1))) > .95F ? 1F : Room(from, direction, most);
        new DaggerfallStationedNotice(Tuning, Cupboard).Step(null, [keeper], null, 1d / 60d, 1, 1);
        Assert.InRange(MathF.Abs(Degrees(keeper) - 135F), 40F, 70F);
    }

    [Fact]
    public void One_moved_elsewhere_takes_its_direction_anew()
    {
        using ActorsState actors = new();
        ActorState keeper = Keeper(actors);
        // East of x = 5 the floor is open to the west, and west of it to the east.
        float Open(Vector3 from, Vector3 direction, float most) => (from.X < 5F ? direction.X : -direction.X) > .99F ? most : 1F;
        DaggerfallStationedNotice notice = new(Tuning, Open);
        notice.Step(null, [keeper], null, 1d / 60d, 1, 1);
        Assert.Equal(90F, Degrees(keeper), 2);
        keeper.ApplyPose(new ActorPose(new WorldPoint(9, 0, 0), 0));
        notice.Step(null, [keeper], null, 1d / 60d, 1, 2);
        Assert.Equal(-90F, Degrees(keeper), 2);
    }

    private static DaggerfallNoticeTuning Tuning { get; } = new(4d, 8d, 2d, 1d, 90d);

    // Walls a metre off all round but for open floor to the east (+x, yaw a quarter turn).
    private static float EastOnly(Vector3 from, Vector3 direction, float most) => direction.X > .99F ? most : 1F;

    private static ActorState Keeper(ActorsState actors) =>
        actors.CreateActor(7, new EntityTypeId("static-npc"), Stats(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health");

    private static float Degrees(ActorState actor) => actor.HeadingYawRadians * 180F / MathF.PI;

    private static StatsComponent Stats()
    {
        StatsComponent stats = new();
        stats.AddTrack(TrackId.Parse("health"), new Track(new Stat(100), 100));
        return stats;
    }
}
