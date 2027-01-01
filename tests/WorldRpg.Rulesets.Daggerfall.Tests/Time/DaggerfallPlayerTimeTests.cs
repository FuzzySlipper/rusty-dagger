using RustyWorlds.Time;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Player time's owner on its own, backed by Rusty Worlds <see cref="PlayTime"/>: action-driven play holds the world
/// while nothing needs time, runs it while play moves or acts or a presentation plays, holds behind screens even when
/// action-driven play is off, and keeps a world action asked for between steps.
/// </summary>
public sealed class DaggerfallPlayerTimeTests
{
    [Fact]
    public void Action_driven_play_holds_an_idle_world_and_runs_it_while_the_player_moves_or_acts()
    {
        GameplayTimeFake engine = new();
        DaggerfallPlayerTime time = new(engine);
        bool moving = false, acting = false;
        time.Play.Takes("movement", () => moving, canAct: true);
        time.Play.Takes("action", () => acting);

        Assert.True(time.Update(actionDriven: true));
        Assert.True(time.Held);
        Assert.False(time.Update(actionDriven: true));
        moving = true;
        Assert.True(time.Update(actionDriven: true));
        Assert.False(time.Held);
        moving = false;
        acting = true;
        Assert.False(time.Update(actionDriven: true));
        Assert.Equal(new[] { 0d, 1d }, engine.Rates);
    }

    [Fact]
    public void A_presentation_runs_the_world_though_play_is_closed_and_ordinary_play_never_holds_it()
    {
        GameplayTimeFake engine = new();
        DaggerfallPlayerTime time = new(engine);
        bool presentation = true, playing = false, moving = true, acting = true;
        double speed = 1d;
        time.Play.Holds("not playing", () => !playing && !presentation);
        time.Play.Takes("presentation", () => presentation);
        time.Play.Takes("movement", () => moving, canAct: true);
        time.Play.Takes("action", () => acting);
        time.Play.Changes("strike feel", () => speed);

        _ = time.Update(actionDriven: true);
        Assert.False(time.Held);
        presentation = false;
        _ = time.Update(actionDriven: true);
        Assert.True(time.Held);
        playing = true;
        moving = false;
        acting = false;
        speed = .25d;
        Assert.True(time.Update(actionDriven: false));
        Assert.False(time.Held);
        Assert.Equal(new[] { 1d, 0d, .25 }, engine.Rates);
    }

    [Fact]
    public void A_world_action_asked_for_between_steps_waits_until_cleared()
    {
        DaggerfallPlayerTime time = new(new GameplayTimeFake());

        time.RequestWorldAction();
        Assert.True(time.WorldActionPending);
        time.ClearWorldAction();
        Assert.False(time.WorldActionPending);
    }
}
