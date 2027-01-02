using System.Text.Json.Nodes;
using Rusty.Engine.Mechanics;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A quest action can admit an interval of its own (training, a cure) while an ordinary or elapsed
/// interval is still being delivered. Each minute of the combined time reaches its consumers once.
/// </summary>
public sealed class CalendarIntervalReconciliationTests
{
    [Fact]
    public void Quest_training_inside_ordinary_play_charges_its_source_fatigue_once()
    {
        using var f = new SanguineRoseSessionTests.Fixture(definitions: TrainingDefinitions.Value);
        DaggerfallSession s = f.Session;
        Track fatigue = Fatigue(s);
        double full = fatigue.Maximum.Value;
        Assert.True(full > 11 * 200, $"Fatigue maximum {full} cannot show a doubled training charge.");
        fatigue.SetCurrent(full);
        long minuteBefore = Minute(s);
        long roundsBefore = s.State.Effects.MagicRounds;
        s.State.Quests.Start(new("training", "training.txt", "training", DaggerfallQuestLifecycle.Active, null, [], []));

        f.Update();

        long minutes = Minute(s) - minuteBefore;
        Assert.True(minutes >= 180, $"Training admitted {minutes} minutes.");
        // The source training cost is 180 idle minutes; every other minute of the update is idle.
        Assert.Equal(full - (11d * minutes), fatigue.Current);
        Assert.Equal(minutes, s.State.Effects.MagicRounds - roundsBefore);
    }

    [Fact]
    public void Quest_training_inside_an_elapsed_interval_advances_magic_rounds_once_per_minute()
    {
        using var f = new SanguineRoseSessionTests.Fixture(definitions: TrainingDefinitions.Value);
        DaggerfallSession s = f.Session;
        Track fatigue = Fatigue(s);
        double full = fatigue.Maximum.Value;
        Assert.True(full > 11 * 200, $"Fatigue maximum {full} cannot show a doubled training charge.");
        fatigue.SetCurrent(full);
        long minuteBefore = Minute(s);
        long roundsBefore = s.State.Effects.MagicRounds;
        s.State.Quests.Start(new("training", "training.txt", "training", DaggerfallQuestLifecycle.Active, null, [], []));

        s.AdvanceElapsedTime(60);

        Assert.Equal(minuteBefore + 1 + 180, Minute(s));
        Assert.Equal(181, s.State.Effects.MagicRounds - roundsBefore);
        // One elapsed idle minute plus the training's own 180-minute source cost.
        Assert.Equal(full - (11d * 181), fatigue.Current);
    }

    [Fact]
    public void A_clock_deadline_reached_by_quest_training_runs_its_task_once_after_the_training_pass()
    {
        using var f = new SanguineRoseSessionTests.Fixture(definitions: ClockDefinitions.Value);
        DaggerfallSession s = f.Session;
        s.State.Quests.Start(new("clocked", "clocked-training.txt", "clocked-training", DaggerfallQuestLifecycle.Active, null, [], []));

        f.Update();
        f.Update();

        DaggerfallQuestInstanceSave quest = Assert.Single(s.State.Quests.All);
        var wq = s.State.Quests.WorldsQuests.Of(quest.WorldsQuestName!)!;
        Assert.True(wq.Has("deadline"));
        Assert.True(wq.Has("hit"));
    }

    private static Track Fatigue(DaggerfallSession session) =>
        session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value));

    private static long Minute(DaggerfallSession session)
    {
        DaggerfallCalendarSave date = DaggerfallSavePayload.Read(session.CaptureSave()).Calendar;
        return new DaggerfallCalendar(date.Year, date.Month, date.Day, date.Hour, date.Minute, date.Second)
            .ToAbsoluteSeconds() / DaggerfallCalendar.SecondsPerMinute;
    }

    private static readonly SharedFixture<DaggerfallDefinitions> TrainingDefinitions = new(() =>
    {
        JsonArray root = TestPayload.QuestRecords();
        root.Add(JsonNode.Parse("""
            {"format":"worlds-quest.v1","name":"training","displayName":"Training","sourceFile":"training.txt",
            "ends":["completed"],"nothingEnd":"completed","parts":[],"limits":[],
            "waits":[{"name":"begin","atFirst":true,"on":[],"repeats":false,"retriggers":false,"when":[],"actions":[{"kind":"train-pc","targets":["LongBlade"]}]}],
            "reminders":[],"globals":[],"messages":[]}
            """));
        return TestPayload.WithQuests(root);
    });

    private static readonly SharedFixture<DaggerfallDefinitions> ClockDefinitions = new(() =>
    {
        JsonArray root = TestPayload.QuestRecords();
        root.Add(JsonNode.Parse("""
            {"format":"worlds-quest.v1","name":"clocked-training","displayName":"Clocked training","sourceFile":"clocked-training.txt",
            "ends":["completed"],"nothingEnd":"completed","parts":[],
            "limits":[{"name":"deadline","counts":"hours","minimumSeconds":1800,"maximumSeconds":1800,"flag":0,"minRange":0,"maxRange":0,"usesTravelDuration":false,"isDestinationClock":false,"why":"Deadline.","opens":["hit"],"actions":[{"kind":"notify-step-came"}]}],
            "waits":[
              {"name":"begin","atFirst":true,"on":[],"repeats":false,"retriggers":false,"when":[],"starts":["deadline"],"actions":[{"kind":"train-pc","targets":["LongBlade"]}]},
              {"name":"hit","atFirst":false,"on":["step-came"],"repeats":false,"retriggers":false,"when":[{"kind":"step-logic","terms":[{"op":"when","step":"deadline"}]}],"actions":[]}
            ],
            "reminders":[],"globals":[],"messages":[]}
            """));
        return TestPayload.WithQuests(root);
    });
}
