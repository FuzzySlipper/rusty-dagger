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
/// the same clock: the classic sprite's damage frame where it authors one, at once where it doesn't.
/// </summary>
public sealed class DaggerfallActorActivitiesTests
{
    private const long Enemy = 11;
    private const double Step = 1d / 60d;
    private static readonly DaggerfallActivityTuning Tuning = DaggerfallActivityTuning.Default;

    private static AttackRequest Swing(ulong step, long target = DaggerfallActorIdentity.PlayerEntityId) => new(Enemy, target, 1, step, Step, true);

    private static NormalizedActorSprite Sprite(int primaryChance = 50, IReadOnlyList<int>? primaryFrames = null, bool includeAlternate = true, IReadOnlyList<int>? rangedFrames = null) =>
        MediaInputs(primaryChance, primaryFrames, includeAlternate, rangedFrames: rangedFrames).ActorSprites[Enemy];

    [Fact]
    public void A_strike_without_a_classic_swing_lands_at_once_and_lasts_the_tuned_strike()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = new(Tuning, actors, KeyedRandomFake.Create(1).Service, _ => null);
        activities.Step(1, 10, Step);

        activities.Strike(Swing(10), ranged: false);

        ActorActivity strike = actors.Get(Enemy).Activity.At(1, 10);
        Assert.Equal((ActorActivityKind.Strike, (ulong)Math.Ceiling(Tuning.StrikeSeconds / Step - 1e-9)), (strike.Kind, strike.Steps));
        AttackImpactNotice impact = Assert.Single(activities.TakeDueImpacts());
        Assert.Equal((Enemy, DaggerfallActorIdentity.PlayerEntityId, 10UL, false), (impact.AttackerId, impact.TargetId, impact.SimulationStep, impact.Expired));
        Assert.Empty(activities.TakeDueImpacts());
    }

    [Fact]
    public void A_classic_swing_comes_due_at_its_damage_frame_and_lasts_its_frames_whatever_draws_it()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        // Two frames at 10 a second, the damage frame after the first: due a tenth of a second in, over at a fifth.
        DaggerfallActorActivities activities = new(Tuning, actors, KeyedRandomFake.Create(1).Service,
            id => id == Enemy ? Sprite(primaryFrames: [0, -1, 1], includeAlternate: false) : null);
        activities.Step(1, 10, Step);
        activities.Strike(Swing(10), ranged: false);

        Assert.Equal(12UL, actors.Get(Enemy).Activity.At(1, 10).Steps);
        Assert.True(activities.HoldsStrikeAt(DaggerfallActorIdentity.PlayerEntityId));
        activities.Step(1, 15, Step);
        Assert.Empty(activities.TakeDueImpacts());
        activities.Step(1, 16, Step);
        Assert.Single(activities.TakeDueImpacts());
        Assert.False(activities.HoldsStrikeAt(DaggerfallActorIdentity.PlayerEntityId));
        Assert.Equal(ActorActivityKind.Idle, actors.Get(Enemy).Activity.At(1, 22).Kind);
    }

    [Fact]
    public void A_strike_left_over_from_a_passed_generation_is_handed_back_for_execution_to_drop()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = new(Tuning, actors, KeyedRandomFake.Create(1).Service,
            _ => Sprite(primaryFrames: [0, 0, 0, -1, 1], includeAlternate: false));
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
        DaggerfallActorActivities favoured = new(Tuning, actors, random.Service, _ => Sprite(primaryChance: 60));
        favoured.Step(7, 9, Step);
        favoured.Strike(new AttackRequest(Enemy, 12, 7, 9, Step, true), ranged: false);
        Assert.Equal(1, actors.Get(Enemy).Activity.At(7, 9).Variant);
        KeyedRngRequest draw = Assert.Single(random.Requests);
        Assert.Equal(CombatRandomKey.StrikeVariantScope, draw.Scope);

        DaggerfallActorActivities unfavoured = new(Tuning, actors, KeyedRandomFake.Create(40).Service, _ => Sprite(primaryChance: 20));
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
        DaggerfallActorActivities activities = new(Tuning, actors, random.Service, _ => Sprite(rangedFrames: [3, 2, 0, 0, 0, -1, 1, 1, 2, 3]));
        activities.Step(1, 10, Step);
        activities.Strike(Swing(10), ranged: true);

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
        DaggerfallActorActivities activities = new(Tuning, actors, KeyedRandomFake.Create(1).Service, _ => Sprite());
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

    [Fact]
    public void Without_hurt_frames_a_flinch_lasts_the_tuned_flinch()
    {
        using ActorsState actors = ActorsWithNpc(Enemy, HealthyMechanics(), default);
        DaggerfallActorActivities activities = new(Tuning, actors, KeyedRandomFake.Create(1).Service, _ => null);
        activities.Step(1, 10, Step);

        activities.Flinch(Enemy);

        Assert.Equal(30UL, actors.Get(Enemy).Activity.At(1, 10).Steps);
    }
}
