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

    [Fact]
    public void Each_start_is_a_new_sequence_but_the_same_one_shot_on_one_step_only_lengthens()
    {
        ActorActivityComponent activity = new();
        activity.Start(ActorActivityKind.Flinch, 1, 5, 2);
        uint first = activity.At(1, 5).Sequence;
        activity.Start(ActorActivityKind.Flinch, 1, 5, 6);
        Assert.Equal((first, 6UL), (activity.At(1, 5).Sequence, activity.At(1, 5).Steps));
        activity.Extend(ActorActivityKind.Flinch, 1, 5, 9);
        Assert.Equal(9UL, activity.At(1, 5).Steps);

        activity.Start(ActorActivityKind.Flinch, 1, 7, 2);
        Assert.NotEqual(first, activity.At(1, 7).Sequence);
        // Extending a one-shot that didn't begin on that step changes nothing.
        activity.Extend(ActorActivityKind.Flinch, 1, 8, 20);
        Assert.Equal(2UL, activity.At(1, 7).Steps);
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
