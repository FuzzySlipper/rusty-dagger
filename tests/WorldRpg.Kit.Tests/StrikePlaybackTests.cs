using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Presentation;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>
/// Den #11473: an enemy strike winds up, holds a tell and releases fast, and its clip is played to those beats, so the
/// clip coils as the wind-up ends and makes contact as the blow lands.
/// </summary>
public sealed class StrikePlaybackTests
{
    private static readonly StrikeBeats Beats = new(.6d, .2d, .1d, .5d);
    // A 2 s clip that coils a fifth of the way in and makes contact at half.
    private static readonly StrikeClip Clip = new(2F, .2F, .5F);

    [Fact]
    public void The_impact_comes_as_the_release_ends_and_the_strike_lasts_through_its_recovery()
    {
        Assert.Equal(.9d, Beats.ImpactSeconds, 9);
        Assert.Equal(1.4d, Beats.Seconds, 9);
        Assert.True(Beats.IsValid);
        Assert.False((Beats with { ReleaseSeconds = 0d }).IsValid);
        Assert.False((Beats with { HoldSeconds = -.1d }).IsValid);

        ActorActivityComponent activity = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => activity.Start(ActorActivityKind.Strike, 1, 10, 9, beats: Beats with { ReleaseSeconds = 0d }));
        activity.Start(ActorActivityKind.Strike, 1, 10, 9, beats: Beats);
        Assert.Equal(Beats, activity.At(1, 10).Beats);
    }

    [Fact]
    public void The_clip_coils_as_the_wind_up_ends_creeps_through_the_hold_and_makes_contact_as_the_blow_lands()
    {
        StrikePlayback playback = new(Beats, Clip);

        Assert.Equal([0, 0, 1, 2, 3, 4], new[] { 0d, .59d, .61d, .81d, .91d, 1.41d }.Select(playback.BeatAt));
        Assert.Equal(0F, playback.ClipAt(0d), 4);
        Assert.Equal(Clip.Coil, playback.ClipAt(.6d), 4);
        Assert.Equal(Clip.Coil + StrikePlayback.HoldCreep, playback.ClipAt(.8d), 4);
        Assert.Equal(Clip.Contact, playback.ClipAt(Beats.ImpactSeconds), 4);
        Assert.Equal(1F, playback.ClipAt(Beats.Seconds + .1d), 4);
        // The wind-up stretches a 0.4 s coil over 0.6 s; the release plays the 0.54 s to contact in 0.1 s.
        Assert.Equal(.4F / .6F, playback.Speed(0), 4);
        Assert.Equal((Clip.Contact - Clip.Coil - StrikePlayback.HoldCreep) * Clip.Seconds / .1F, playback.Speed(2), 4);
        Assert.True(playback.Speed(1) < playback.Speed(0) && playback.Speed(0) < playback.Speed(2));
    }

    [Fact]
    public void A_shaped_strike_plays_on_to_each_beat_and_an_unshaped_one_plays_at_its_own_pace()
    {
        EnemySplatCrowdTests.Recorder engine = EnemySplatCrowdTests.Recorder.Create();
        using EnemySplatCrowd crowd = new(new(() => engine.Service));
        EnemySplatFigure figure = new("npc-466", new Appearance(new AppearanceHandle(1), static () => { }),
            "combat-idle", "run", "attack-sword", "attack-sword-2", "attack-cast", "attack-bow", "hurt", "death", .25F, 1F)
        { AttackStrike = Clip };
        StrikePlayback playback = new(Beats, Clip);
        void Show(ActorActivity activity, float seconds)
        {
            crowd.Advance(seconds);
            crowd.Show(9, 9, figure, activity, defeated: false);
            crowd.Publishing();
            crowd.Settle();
        }
        ActorActivity Strike(uint sequence) => new(ActorActivityKind.Strike, sequence, 1, 0, 0, 0) { Beats = Beats, Blow = sequence };

        Show(new(ActorActivityKind.Idle, 0, 1, 0, 0, 0), 0F);
        Show(Strike(1), 0F);
        Assert.Equal(("attack-sword", playback.Speed(0), 0F), engine.Last);
        Show(Strike(1), .3F);
        Assert.Equal(2, engine.Requests.Count);
        Show(Strike(1), .35F);
        Assert.Equal(("attack-sword", playback.Speed(1), playback.ClipAt(.65d)), engine.Last);
        Show(Strike(1), .2F);
        Assert.Equal(("attack-sword", playback.Speed(2), playback.ClipAt(.85d)), engine.Last);
        Show(Strike(1), .1F);
        Assert.Equal(("attack-sword", playback.Speed(3), playback.ClipAt(.95d)), engine.Last);
        int played = engine.Requests.Count;
        Show(Strike(1), 1F);
        Assert.Equal(played, engine.Requests.Count);

        // The alternate clip has no shape here: it plays as it always has.
        Show(Strike(2), 0F);
        Assert.Equal(("attack-sword-2", 1.85F, 0F), engine.Last);
    }
}
