using WorldRpg.Kit.Actors;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>An actor's activity: the rest it holds, the one-shots that return to it by their own length, and death.</summary>
public sealed class ActorActivityTests
{
    [Fact]
    public void A_one_shot_returns_to_the_rest_once_its_steps_have_passed()
    {
        ActorActivityComponent activity = new();
        activity.Rest(ActorActivityKind.Move, 1, 10);
        activity.Start(ActorActivityKind.Strike, 1, 12, 3, variant: 2);

        ActorActivity strike = activity.At(1, 12);
        Assert.Equal((ActorActivityKind.Strike, 2), (strike.Kind, strike.Variant));
        Assert.Equal(strike, activity.At(1, 14));
        Assert.Equal(ActorActivityKind.Move, activity.At(1, 15).Kind);
        // Another generation's one-shot is over too.
        Assert.Equal(ActorActivityKind.Move, activity.At(2, 13).Kind);
    }

    /// <summary>Den #12934: what tells one blow from the next counts blows alone, so the rests between them don't make every blow look the same.</summary>
    [Fact]
    public void Blows_are_counted_apart_from_the_rests_and_other_one_shots_between_them()
    {
        ActorActivityComponent activity = new();
        List<uint> blows = [];
        for (ulong step = 0; step < 40; step += 10)
        {
            activity.Start(ActorActivityKind.Strike, 1, step, 3);
            blows.Add(activity.At(1, step).Blow);
            activity.Rest(ActorActivityKind.Move, 1, step + 4);
            activity.Rest(ActorActivityKind.Idle, 1, step + 5);
            activity.Start(ActorActivityKind.Flinch, 1, step + 6, 2);
            Assert.Equal(0u, activity.At(1, step + 6).Blow);
        }
        Assert.Equal([1u, 2u, 3u, 4u], blows);
    }

    /// <summary>A flyer lands into its perch and takes off back to moving (#11353): the perch is a rest, landing and take-off one-shots.</summary>
    [Fact]
    public void A_flyer_perches_as_a_rest_and_lands_and_takes_off_as_one_shots()
    {
        ActorActivityComponent activity = new();
        activity.Rest(ActorActivityKind.Perch, 1, 10);
        activity.Start(ActorActivityKind.Land, 1, 10, 4);
        Assert.Equal(ActorActivityKind.Land, activity.At(1, 13).Kind);
        Assert.Equal(ActorActivityKind.Perch, activity.At(1, 14).Kind);

        activity.Rest(ActorActivityKind.Move, 1, 20);
        activity.Start(ActorActivityKind.TakeOff, 1, 20, 3);
        Assert.Equal(ActorActivityKind.TakeOff, activity.At(1, 22).Kind);
        Assert.Equal(ActorActivityKind.Move, activity.At(1, 23).Kind);
        Assert.Throws<ArgumentOutOfRangeException>(() => activity.Rest(ActorActivityKind.Land, 1, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => activity.Start(ActorActivityKind.Perch, 1, 30, 2));
    }

    [Fact]
    public void Each_start_is_a_new_sequence_but_the_same_one_shot_on_one_step_only_lengthens()
    {
        ActorActivityComponent activity = new();
        activity.Start(ActorActivityKind.Flinch, 1, 5, 2);
        uint first = activity.At(1, 5).Sequence;
        activity.Start(ActorActivityKind.Flinch, 1, 5, 6);
        Assert.Equal((first, 6UL), (activity.At(1, 5).Sequence, activity.At(1, 5).Steps));

        activity.Start(ActorActivityKind.Flinch, 1, 7, 2);
        Assert.NotEqual(first, activity.At(1, 7).Sequence);
    }

    [Fact]
    public void A_changed_rest_is_a_new_sequence_and_an_unchanged_one_is_not()
    {
        ActorActivityComponent activity = new();
        Assert.Equal(ActorActivityKind.Idle, activity.At(1, 0).Kind);
        activity.Rest(ActorActivityKind.Move, 1, 1);
        uint moving = activity.At(1, 1).Sequence;
        activity.Rest(ActorActivityKind.Move, 1, 2);
        Assert.Equal(moving, activity.At(1, 2).Sequence);
        activity.Rest(ActorActivityKind.Idle, 1, 3);
        Assert.NotEqual(moving, activity.At(1, 3).Sequence);
        Assert.Throws<ArgumentOutOfRangeException>(() => activity.Rest(ActorActivityKind.Strike, 1, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => activity.Start(ActorActivityKind.Move, 1, 4, 1));
    }

    [Fact]
    public void Death_ends_the_one_shot_and_holds_against_anything_after()
    {
        ActorActivityComponent activity = new();
        activity.Start(ActorActivityKind.Strike, 1, 1, 30);
        activity.Die(1, 2);
        activity.Rest(ActorActivityKind.Move, 1, 3);
        activity.Start(ActorActivityKind.Flinch, 1, 3, 5);
        Assert.Equal(ActorActivityKind.Dead, activity.At(1, 3).Kind);
    }
}
