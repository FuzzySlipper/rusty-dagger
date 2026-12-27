using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests.Combat;

/// <summary>
/// Den #11228: an actor's one-shots last their authored length whatever draws it, and an enemy strike's impact keeps
/// the same clock. Den #11473: a melee strike winds up, holds and releases in its body plan's rhythm, and lands as the
/// release ends, whatever its classic frames; a shot comes due at its damage frame.
/// </summary>
public sealed class DaggerfallActorActivitiesTests
{
    private const long Enemy = 11;
    private const double Step = 1d / 60d;
    private static readonly DaggerfallActivityTuning Tuning = DaggerfallActivityTuning.Default;

    private static AttackRequest Swing(ulong step, long target = DaggerfallActorIdentity.PlayerEntityId) => new(Enemy, target, 1, step, Step, true);

    private static NormalizedActorSprite Sprite(int primaryChance = 50, IReadOnlyList<int>? primaryFrames = null, bool includeAlternate = true, IReadOnlyList<int>? rangedFrames = null) =>
        MediaInputs(primaryChance, primaryFrames, includeAlternate, rangedFrames: rangedFrames).ActorSprites[Enemy];

    private static DaggerfallActorActivities Activities(ActorsState actors, Func<long, NormalizedActorSprite?> sprite,
        DaggerfallStrikeRhythm rhythm = DaggerfallStrikeRhythm.Person, IRandomService? random = null) =>
        new(Tuning, actors, random ?? KeyedRandomFake.Create(1).Service, sprite, _ => rhythm);

    private static ulong Steps(double seconds) => (ulong)Math.Ceiling(seconds / Step - 1e-9);

    [Theory]
    [InlineData("Person")]
    [InlineData("Beast")]
    [InlineData("Large")]
    [InlineData("Orc")]
    public void A_strike_keeps_its_rhythms_beats_and_lands_as_its_release_ends(string body)
    {
        DaggerfallStrikeRhythm rhythm = Enum.Parse<DaggerfallStrikeRhythm>(body);
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = Activities(actors, _ => null, rhythm);
        StrikeBeats tuned = Tuning.Strikes.For(rhythm);
        activities.Step(1, 10, Step);

        Assert.Equal(tuned, activities.Strike(Swing(10), ranged: false));

        ActorActivity strike = actors.Get(Enemy).Activity.At(1, 10);
        Assert.Equal((ActorActivityKind.Strike, Steps(tuned.Seconds), tuned), (strike.Kind, strike.Steps, strike.Beats));
        ulong due = 10 + Steps(tuned.ImpactSeconds);
        activities.Step(1, due - 1, Step);
        Assert.Empty(activities.TakeDueImpacts());
        Assert.True(activities.HoldsStrikeAt(DaggerfallActorIdentity.PlayerEntityId));
        activities.Step(1, due, Step);
        AttackImpactNotice impact = Assert.Single(activities.TakeDueImpacts());
        Assert.Equal((Enemy, DaggerfallActorIdentity.PlayerEntityId, 10UL, false), (impact.AttackerId, impact.TargetId, impact.SimulationStep, impact.Expired));
        Assert.False(activities.HoldsStrikeAt(DaggerfallActorIdentity.PlayerEntityId));
    }

    /// <summary>Den #12934: a rhythm tried on a kind of actor times its strikes and the idle after them; the rest keep the tuning's.</summary>
    /// <summary>Den #12934: the orc's blow lands a second after it starts to move, and it idles 1.2 to 2 s after each. The others keep their action's cooldown.</summary>
    [Fact]
    public void The_orc_lands_its_blow_after_a_second_and_idles_after_each()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        double After(int drawn, DaggerfallStrikeRhythm rhythm) =>
            Activities(actors, _ => null, rhythm, KeyedRandomFake.Create(drawn).Service).Cooldown(Swing(10), 1.2d);

        Assert.Equal(1d, Tuning.Strikes.For(DaggerfallStrikeRhythm.Orc).ImpactSeconds, 9);
        Assert.Equal(1.6d + 1.2d, After(0, DaggerfallStrikeRhythm.Orc), 9);
        Assert.Equal(1.6d + 2d, After(1000, DaggerfallStrikeRhythm.Orc), 9);
        foreach (DaggerfallStrikeRhythm other in new[] { DaggerfallStrikeRhythm.Person, DaggerfallStrikeRhythm.Beast, DaggerfallStrikeRhythm.Large })
            Assert.Equal(1.2d, After(500, other));
    }

    [Fact]
    public void A_tried_rhythm_times_its_kinds_strikes_and_the_idle_after_them()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = new(Tuning, actors, KeyedRandomFake.Create(500).Service, _ => null, _ => DaggerfallStrikeRhythm.Person, _ => "orc");
        Assert.Equal(1.2d, activities.Cooldown(Swing(10), 1.2d));
        Assert.True(DaggerfallStrikePace.TryParse("0.6/0.3/0.1/0.5/1-2", out DaggerfallStrikePace tried));

        activities.Tried.Try("rat", tried);
        Assert.Equal(Tuning.Strikes.Person, activities.BeatsOf(Enemy));
        activities.Tried.Try("orc", tried);

        Assert.Equal(new StrikeBeats(.6d, .3d, .1d, .5d), activities.Strike(Swing(10), ranged: false));
        Assert.Equal(1.5d + 1.5d, activities.Cooldown(Swing(10), 1.2d), 9);
        activities.Tried.Try("orc", null);
        Assert.Equal(Tuning.Strikes.Person, activities.BeatsOf(Enemy));
    }

    [Theory]
    [InlineData("0.55/0.25/0.12/0.4/1.2", true)]
    [InlineData("0.55/0.25/0.12/0.4/1.2-2", true)]
    [InlineData("0.55/0.25/0/0.4/1.2", false)]
    [InlineData("0.55/0.25/0.12/0.4", false)]
    [InlineData("0.55/0.25/0.12/0.4/2-1.2", false)]
    [InlineData("0.55/-0.25/0.12/0.4/1.2", false)]
    [InlineData("0.55/0.25/0.12/x/1.2", false)]
    public void A_tried_rhythm_reads_five_beats_in_seconds(string text, bool reads) =>
        Assert.Equal(reads, DaggerfallStrikePace.TryParse(text, out _));

    [Fact]
    public void The_rhythms_wind_up_long_hold_a_tell_and_release_fast_the_larger_the_slower()
    {
        foreach (StrikeBeats beats in new[] { Tuning.Strikes.Person, Tuning.Strikes.Beast, Tuning.Strikes.Large })
            Assert.True(beats.WindUpSeconds > beats.HoldSeconds && beats.HoldSeconds > beats.ReleaseSeconds && beats.ReleaseSeconds > 0d);
        Assert.True(Tuning.Strikes.Beast.ImpactSeconds < Tuning.Strikes.Person.ImpactSeconds);
        Assert.True(Tuning.Strikes.Person.ImpactSeconds < Tuning.Strikes.Large.ImpactSeconds);
    }

    [Fact]
    public void A_classic_swing_keeps_the_rhythm_not_its_damage_frame()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        // Two frames at 10 a second, the damage frame after the first: the frames once timed the blow a tenth of a second in.
        DaggerfallActorActivities activities = Activities(actors, id => id == Enemy ? Sprite(primaryFrames: [0, -1, 1], includeAlternate: false) : null);
        activities.Step(1, 10, Step);
        activities.Strike(Swing(10), ranged: false);

        Assert.Equal(Steps(Tuning.Strikes.Person.Seconds), actors.Get(Enemy).Activity.At(1, 10).Steps);
        activities.Step(1, 16, Step);
        Assert.Empty(activities.TakeDueImpacts());
        activities.Step(1, 10 + Steps(Tuning.Strikes.Person.ImpactSeconds), Step);
        Assert.Single(activities.TakeDueImpacts());
    }

    [Fact]
    public void A_strike_left_over_from_a_passed_generation_is_handed_back_for_execution_to_drop()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = Activities(actors, _ => Sprite(primaryFrames: [0, 0, 0, -1, 1], includeAlternate: false));
        activities.Step(1, 10, Step);
        activities.Strike(Swing(10), ranged: false);

        activities.Step(2, 0, Step);

        Assert.Equal(1UL, Assert.Single(activities.TakeDueImpacts()).Generation);
    }

    [Fact]
    public void The_strike_variant_is_keyed_by_the_decision_and_respects_the_authored_chances()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        KeyedRandomFake random = KeyedRandomFake.Create(40);
        DaggerfallActorActivities favoured = Activities(actors, _ => Sprite(primaryChance: 60), random: random.Service);
        favoured.Step(7, 9, Step);
        favoured.Strike(new AttackRequest(Enemy, 12, 7, 9, Step, true), ranged: false);
        Assert.Equal(1, actors.Get(Enemy).Activity.At(7, 9).Variant);
        KeyedRngRequest draw = Assert.Single(random.Requests);
        Assert.Equal(CombatRandomKey.StrikeVariantScope, draw.Scope);

        DaggerfallActorActivities unfavoured = Activities(actors, _ => Sprite(primaryChance: 20), random: KeyedRandomFake.Create(40).Service);
        unfavoured.Step(7, 10, Step);
        unfavoured.Strike(new AttackRequest(Enemy, 12, 7, 10, Step, true), ranged: false);
        Assert.Equal(0, actors.Get(Enemy).Activity.At(7, 10).Variant);
    }

    [Fact]
    public void A_shot_plays_its_ranged_sequence_without_a_variant_draw()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        KeyedRandomFake random = KeyedRandomFake.Create(40);
        // Nine frames at 10 a second, released after the fifth.
        DaggerfallActorActivities activities = Activities(actors, _ => Sprite(rangedFrames: [3, 2, 0, 0, 0, -1, 1, 1, 2, 3]), random: random.Service);
        activities.Step(1, 10, Step);
        Assert.Null(activities.Strike(Swing(10), ranged: true));

        ActorActivity shot = actors.Get(Enemy).Activity.At(1, 10);
        Assert.Equal((ActorActivityKind.Shoot, 54UL), (shot.Kind, shot.Steps));
        Assert.Empty(random.Requests);
        activities.Step(1, 39, Step);
        Assert.Empty(activities.TakeDueImpacts());
        activities.Step(1, 40, Step);
        Assert.Single(activities.TakeDueImpacts());
    }

    [Fact]
    public void A_flinch_lasts_its_hurt_frames_or_the_hold_of_the_blow_and_a_cast_its_tuned_length()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = Activities(actors, _ => Sprite());
        activities.Step(1, 10, Step);

        // One hurt frame at 10 a second.
        activities.Flinch(Enemy);
        Assert.Equal((ActorActivityKind.Flinch, 6UL), (actors.Get(Enemy).Activity.At(1, 10).Kind, actors.Get(Enemy).Activity.At(1, 10).Steps));
        activities.Hold(Enemy, .5d);
        Assert.Equal(30UL, actors.Get(Enemy).Activity.At(1, 10).Steps);

        activities.Step(1, 50, Step);
        activities.Cast(Enemy);
        Assert.Equal((ActorActivityKind.Cast, 60UL), (actors.Get(Enemy).Activity.At(1, 50).Kind, actors.Get(Enemy).Activity.At(1, 50).Steps));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hit_leaves_a_strike_or_a_shot_in_sight_and_only_a_blow_that_holds_the_body_ends_it(bool ranged)
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = Activities(actors, _ => null);
        ActorActivityComponent activity = actors.Get(Enemy).Activity;
        activities.Step(1, 10, Step);
        activities.Strike(Swing(10), ranged);
        ActorActivity strike = activity.At(1, 10);

        activities.Step(1, 20, Step);
        activities.Flinch(Enemy);
        Assert.Equal(strike, activity.At(1, 20));

        activities.Hold(Enemy, .8d);
        Assert.Equal((ActorActivityKind.Flinch, 20UL, Steps(.8d)), (activity.At(1, 20).Kind, activity.At(1, 20).StartedStep, activity.At(1, 20).Steps));
    }

    [Fact]
    public void Without_hurt_frames_a_flinch_lasts_the_tuned_flinch()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = Activities(actors, _ => null);
        activities.Step(1, 10, Step);

        activities.Flinch(Enemy);

        Assert.Equal(30UL, actors.Get(Enemy).Activity.At(1, 10).Steps);
    }
}
