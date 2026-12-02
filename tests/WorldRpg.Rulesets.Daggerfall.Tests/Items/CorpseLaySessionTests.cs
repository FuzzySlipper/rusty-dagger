using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>How a body drawn as a splat character lay when it came to rest, kept by its corpse through a save and a reload.</summary>
public sealed class CorpseLaySessionTests
{
    [Fact]
    public void A_corpse_keeps_how_its_body_lay_through_a_save_and_a_reload_without_falling_again()
    {
        using ConditionSessionFixture fixture = new();
        DaggerfallSession session = fixture.Session;
        long actorId = session.SpawnActor("encounter-warrior", new ActorPose(new WorldPoint(10, 0, 10), 0f), level: 4);
        session.State.Actors.Get(actorId).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60;
        session.Strike(new ExplicitMeleeRequest(1, actorId, 1, 1, .125));
        Assert.True(session.State.Actors.Get(actorId).IsDefeated);

        // A body that never came to rest as a splat (drawn as its sprite here) saves no lay.
        DaggerfallSavePayload saved = DaggerfallSavePayload.Read(session.CaptureSave());
        DaggerfallCorpseSave corpse = Assert.Single(saved.Corpses, value => value.ActorId == actorId);
        Assert.Null(corpse.Lay);

        // One that did keeps each joint's place in its model, and a reload lays it so and saves it again unchanged.
        DaggerfallCorpseLaySave lay = new(["mixamorig:Hips", "mixamorig:Head"], [0F, .2F, .1F, 0F, 0F, .7071F, .7071F, .1F, .25F, .8F, 0F, 0F, 0F, 1F]);
        DaggerfallSavePayload laid = TestSessions.RoundTrip(saved with
        {
            Corpses = [.. saved.Corpses.Select(value => value.ActorId == actorId ? value with { Lay = lay } : value)],
        });
        using DaggerfallSession restored = fixture.Restore(DaggerfallSavePayload.Encode(laid));
        DaggerfallCorpseLaySave? kept = Assert.Single(DaggerfallSavePayload.Read(restored.CaptureSave()).Corpses, value => value.ActorId == actorId).Lay;
        Assert.NotNull(kept);
        Assert.Equal(lay.Joints, kept.Joints);
        Assert.Equal(lay.Places, kept.Places);
    }

    [Fact]
    public void A_resting_body_rests_again_after_a_reload_holding_the_same_items()
    {
        using ConditionSessionFixture fixture = new();
        DaggerfallSession session = fixture.Session;
        long actorId = session.SpawnActor("encounter-warrior", new ActorPose(new WorldPoint(10, 0, 10), 0f), level: 4);
        session.State.Actors.Get(actorId).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60;
        session.Strike(new ExplicitMeleeRequest(1, actorId, 1, 1, .125));
        DaggerfallSavePayload saved = DaggerfallSavePayload.Read(session.CaptureSave());
        DaggerfallCorpseSave corpse = Assert.Single(saved.Corpses, value => value.ActorId == actorId);
        DaggerfallSavePayload rested = TestSessions.RoundTrip(saved with
        {
            Corpses = [.. saved.Corpses.Select(value => value.ActorId == actorId ? value with { Rested = true } : value)],
        });
        using DaggerfallSession restored = fixture.Restore(DaggerfallSavePayload.Encode(rested));
        Assert.True(restored.State.Actors.Get(actorId).Actor.Has<DaggerfallRestedBody>());
        DaggerfallCorpseSave again = Assert.Single(DaggerfallSavePayload.Read(restored.CaptureSave()).Corpses, value => value.ActorId == actorId);
        Assert.True(again.Rested);
        Assert.Equal(corpse.UniqueItems.Select(item => item.EntityId).Order(), again.UniqueItems.Select(item => item.EntityId).Order());
        Assert.Equal(corpse.ContainerId, again.ContainerId);
    }

    [Fact]
    public void A_lay_whose_places_do_not_match_its_joints_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new DaggerfallCorpseLaySave(["hips"], [0F, 1F, 2F]).Validate());
        Assert.Throws<ArgumentException>(() => new DaggerfallCorpseLaySave(["hips"], [0F, 1F, 2F, 0F, 0F, 0F, float.NaN]).Validate());
        new DaggerfallCorpseLaySave(["hips"], [0F, 1F, 2F, 0F, 0F, 0F, 1F]).Validate();
    }
}
