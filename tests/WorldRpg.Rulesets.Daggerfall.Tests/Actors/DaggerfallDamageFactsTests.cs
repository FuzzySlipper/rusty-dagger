using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>The facts a spell's harm becomes, built over a plain actor store with no session.</summary>
public sealed class DaggerfallDamageFactsTests
{
    private static readonly TrackId Fatigue = TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value);
    private static readonly TrackId Magicka = TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value);

    /// <summary>Den #11469: a splat body falls away from where its killer stood, so the fall follows the killing blow.</summary>
    [Fact]
    public void A_killing_blow_comes_from_where_its_killer_stood_the_player_or_another_actor_and_from_nowhere_for_its_own_death()
    {
        using ActorsState actors = TestSessions.ActorsAt(new WorldPoint(4f, 0f, 2f));
        PlayerControlState player = new(new WorldPoint(-3f, 0f, 5f), 0f, 0f);
        ActorDiedFact By(long killer) => new(41, killer, DaggerfallDamageCause.PhysicalAttack, 9, 9, 1, 1);

        Assert.Equal(new System.Numerics.Vector3(-3f, 0f, 5f), DaggerfallDamageFacts.KillerStood(By(DaggerfallActorIdentity.PlayerEntityId), actors, player));
        Assert.Equal(new System.Numerics.Vector3(4f, 0f, 2f), DaggerfallDamageFacts.KillerStood(By(12), actors, player));
        // A quest's or a developer's kill is the body's own; a killer gone from the site leaves no way either.
        Assert.Null(DaggerfallDamageFacts.KillerStood(By(41), actors, player));
        Assert.Null(DaggerfallDamageFacts.KillerStood(By(999), actors, player));
        Assert.Null(DaggerfallDamageFacts.KillerStood(By(DaggerfallActorIdentity.PlayerEntityId), actors, new PlayerControlState(null, 0f, 0f)));
    }

    [Fact]
    public void A_track_loss_is_fatigues_own_fact_for_fatigue_and_spell_points_for_any_other_track()
    {
        using ActorsState actors = new();
        (ActorState caster, ActorState target) = Pair(actors);
        FactBuffer<IProductFact> facts = new();

        DaggerfallDamageFacts.AppendTrackLoss(facts, new(caster.Actor, target.Actor, Fatigue, 6, 5d), 3, 4);
        DaggerfallDamageFacts.AppendTrackLoss(facts, new(caster.Actor, target.Actor, Magicka, 2, 2d), 3, 4);

        List<IProductFact> delivered = [];
        facts.Deliver(delivered.Add);
        Assert.Equal([new FatigueAppliedFact(300, 301, 6, 5d, 3, 4), new SpellPointsAppliedFact(300, 301, 2, 2d, 3, 4)], delivered);
    }

    [Fact]
    public void A_transfer_reports_its_track_loss_before_the_transfer_itself()
    {
        using ActorsState actors = new();
        (ActorState caster, ActorState target) = Pair(actors);
        FactBuffer<IProductFact> facts = new();
        DaggerfallSpellTrackResult loss = new(caster.Actor, target.Actor, Fatigue, 6, 5d);

        DaggerfallDamageFacts.AppendTransfer(facts, new(caster.Actor, target.Actor, Fatigue, 6, null, loss, 5d), 3, 4);

        List<IProductFact> delivered = [];
        facts.Deliver(delivered.Add);
        Assert.Equal(2, delivered.Count);
        Assert.Equal(new FatigueAppliedFact(300, 301, 6, 5d, 3, 4), delivered[0]);
        VitalTransferredFact transfer = Assert.IsType<VitalTransferredFact>(delivered[1]);
        Assert.Equal((300L, 301L, Fatigue.Value, 6, 5d, 5d, false), (transfer.CasterId, transfer.TargetId, transfer.Track,
            transfer.AdmittedAmount, transfer.ActualLoss, transfer.ActualRecovery, transfer.TargetDefeated));
    }

    private static (ActorState Caster, ActorState Target) Pair(ActorsState actors)
    {
        ActorState Create(long id) => actors.CreateActor(id, new EntityTypeId("rat"), TestSessions.HealthyMechanics(),
            new ActorPose(new WorldPoint(0f, 0f, 0f), 0f), "health");
        return (Create(300), Create(301));
    }
}
