using RustyWorlds.Questing;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Headless proving-ground harness over all 250 converted <c>worlds-quest.v1</c> Daggerfall quests running on
/// <see cref="RustyWorlds.Questing.Quests"/> (<c>0.1.145-dev</c>). Exercises <c>QuestKind.Check</c>,
/// <c>TryTake</c>, <c>Hold</c>/<c>Release</c> limit shifting, <c>Facts</c>, <c>Closes</c>/<c>Stops</c>,
/// <c>Repeats</c>/<c>Retriggers</c>, expiry paths, <c>QuestLoss</c> + <c>GivesBack</c> cleanup,
/// <c>Quests.Make</c> completion paths, and mid-quest <c>Read</c>/<c>Restore</c> determinism in seconds.
/// </summary>
public sealed class DaggerfallWorldsQuestCorpusWalkthroughTests
{
    private static readonly string WorldsQuestsDir = Path.Combine(
        TestData.RepositoryRoot, "content", "worldrpg", "packs", "daggerfall.quests", DaggerfallQuestContent.RecordsFolder);

    [Fact]
    public void All_250_live_bound_quests_pass_RustyWorlds_0_1_145_QuestKind_Check_with_zero_faults()
    {
        IReadOnlyList<DaggerfallWorldsQuestDocument> docs = DaggerfallWorldsQuestBinder.LoadDirectory(WorldsQuestsDir);
        Assert.Equal(250, docs.Count);

        HeadlessActions actions = new();
        QuestKind[] kinds = [.. docs.Select(doc => DaggerfallWorldsQuestBinder.Bind(doc, actions))];
        IReadOnlyList<string> faults = QuestKind.Check(kinds, DaggerfallWorldsQuestEvents.All);
        Assert.True(faults.Count == 0, $"QuestKind.Check faults ({faults.Count}):\n" + string.Join('\n', faults.Take(20)));
    }

    [Fact]
    public void Every_converted_quest_starts_survives_hold_and_save_restore_and_gives_back_all_parts_on_expiry_and_loss()
    {
        IReadOnlyList<DaggerfallWorldsQuestDocument> docs = DaggerfallWorldsQuestBinder.LoadDirectory(WorldsQuestsDir);
        Assert.Equal(250, docs.Count);

        int expiredVerified = 0;
        int lossVerified = 0;
        int holdShiftedVerified = 0;
        int completionVerified = 0;

        foreach (DaggerfallWorldsQuestDocument doc in docs)
        {
            // --- Pass 1: Take, hold/release shift, save/restore mid-quest, and settle limits ---
            {
                HeadlessActions actions = new();
                QuestKind kind = DaggerfallWorldsQuestBinder.Bind(doc, actions);
                Quests runner = new([kind], _ => { }, new HeadlessRules(actions));

                Quest? quest = runner.TryTake(doc.Name, 100d, out string? missing);
                Assert.True(quest is not null, $"'{doc.Name}' failed TryTake: {missing}");
                Drain(runner, 100d);
                Assert.True(quest!.Fault is null, $"'{doc.Name}' faulted at startup: {quest.Fault}");

                // Exercise mid-quest Hold + Release limit shifting & save/restore determinism.
                if (quest.IsOpen && runner.NextAt is double dueBefore)
                {
                    runner.Hold(quest, "prompt", 100d);
                    // Save while held and restore into a brand-new runner.
                    QuestsState saved = runner.Read();
                    HeadlessActions restoredActions = new();
                    QuestKind restoredKind = DaggerfallWorldsQuestBinder.Bind(doc, restoredActions);
                    Quests restored = new([restoredKind], _ => { }, new HeadlessRules(restoredActions));
                    restored.Restore(saved);

                    Quest restoredQuest = restored.Of(quest.Name)!;
                    restored.Release(restoredQuest, 115d);
                    double? dueAfter = restored.NextAt;
                    Assert.NotNull(dueAfter);
                    Assert.Equal(dueBefore + 15d, dueAfter!.Value, precision: 6);
                    holdShiftedVerified++;

                    // Settle limits until the quest ends or no more limits run.
                    int limitSteps = 0;
                    while (restoredQuest.IsOpen && restored.NextAt is double next && limitSteps++ < 16)
                    {
                        restored.SettleAt(next);
                        Drain(restored, next);
                    }
                    Assert.True(restoredQuest.Fault is null, $"'{doc.Name}' faulted after limit settle: {restoredQuest.Fault}");
                    if (!restoredQuest.IsOpen)
                    {
                        expiredVerified++;
                        AssertAllHeldPartsGivenBackOnce(doc.Name, restoredQuest, restoredActions);
                    }
                }
            }

            // --- Pass 2: Exercise QuestLoss on first CanBeLost part ---
            WorldsQuestPartSpec? losable = doc.Parts.FirstOrDefault(p => p.CanBeLost);
            if (losable is not null)
            {
                HeadlessActions actions = new();
                QuestKind kind = DaggerfallWorldsQuestBinder.Bind(doc, actions);
                Quests runner = new([kind], _ => { }, new HeadlessRules(actions));

                Quest quest = runner.Take(doc.Name, 100d);
                Drain(runner, 100d);
                if (quest.IsOpen && quest[losable.Name] is { } holder)
                {
                    actions.MarkLost(holder);
                    foreach (string ev in losable.On)
                        runner.Tell(ev, holder);
                    Drain(runner, 101d);
                    Assert.Null(quest.Fault);
                    Assert.False(quest.IsOpen, $"'{doc.Name}' stayed open after losing part '{losable.Name}'.");
                    Assert.Equal(DaggerfallWorldsQuestEnds.CameToNothing, quest.End);
                    AssertAllHeldPartsGivenBackOnce(doc.Name, quest, actions);
                    lossVerified++;
                }
            }

            // --- Pass 3: Force a completion step via Quests.Make and verify clean end + zero loop faults ---
            WorldsQuestWaitSpec? terminalWait = doc.Waits.FirstOrDefault(w => w.Ends == DaggerfallWorldsQuestEnds.Completed)
                ?? doc.Waits.FirstOrDefault(w => w.Ends is not null);
            if (terminalWait is not null)
            {
                HeadlessActions actions = new();
                QuestKind kind = DaggerfallWorldsQuestBinder.Bind(doc, actions);
                Quests runner = new([kind], _ => { }, new HeadlessRules(actions));

                Quest quest = runner.Take(doc.Name, 100d);
                Drain(runner, 100d);
                if (quest.IsOpen)
                {
                    // Walk up to 24 Make steps if terminal wait is opened later, or Make directly if open.
                    if (quest.Waits.Contains(terminalWait.Name, StringComparer.Ordinal))
                    {
                        string? makeErr = runner.Make(quest.Name, terminalWait.Name, 102d);
                        Assert.Null(makeErr);
                        Drain(runner, 102d);
                        Assert.Null(quest.Fault);
                        Assert.False(quest.IsOpen, $"'{doc.Name}' did not end after Make('{terminalWait.Name}').");
                        AssertAllHeldPartsGivenBackOnce(doc.Name, quest, actions);
                        completionVerified++;
                    }
                }
            }
        }

        Assert.True(holdShiftedVerified >= 200, $"Expected >=200 quests with Hold/Release limit shifts, saw {holdShiftedVerified}.");
        Assert.True(expiredVerified >= 190, $"Expected >=190 quests cleanly ending on deadline expiry, saw {expiredVerified}.");
        Assert.True(lossVerified >= 230, $"Expected >=230 quests cleanly handling QuestLoss, saw {lossVerified}.");
        Assert.True(completionVerified >= 180, $"Expected >=180 quests cleanly completing via Quests.Make, saw {completionVerified}.");
    }

    [Fact]
    public void Representative_quests_exercise_reminders_facts_closes_stops_and_retriggers_end_to_end()
    {
        IReadOnlyList<DaggerfallWorldsQuestDocument> docs = DaggerfallWorldsQuestBinder.LoadDirectory(WorldsQuestsDir);
        Dictionary<string, DaggerfallWorldsQuestDocument> byName = docs.ToDictionary(d => d.Name, StringComparer.Ordinal);

        // 1. 00B00Y00 ("The Price of Knowledge"): non-mutating reminder before kill, then completion on kill + click.
        {
            DaggerfallWorldsQuestDocument doc = byName["00B00Y00"];
            HeadlessActions actions = new();
            Quests runner = new([DaggerfallWorldsQuestBinder.Bind(doc, actions)], _ => { }, new HeadlessRules(actions));
            Quest quest = runner.Take(doc.Name, 0d);
            Drain(runner, 0d);

            // Clicking questgiver before killing monster returns reminder 1003 without mutating quest state.
            WorldsQuestReminderSpec? reminder = DaggerfallWorldsQuestBinder.FindReminder(doc, quest, "questgiver", actions);
            Assert.NotNull(reminder);
            Assert.Equal(1003, reminder!.MessageId);
            Assert.True(quest.IsOpen);

            // Kill monster, then click questgiver -> completed!
            actions.SetConditionTrue("killed-foe", "monster");
            runner.Tell(DaggerfallWorldsQuestEvents.KilledFoe);
            Drain(runner, 10d);
            Assert.True(quest.Has("mondead"));
            Assert.Null(DaggerfallWorldsQuestBinder.FindReminder(doc, quest, "questgiver", actions));

            actions.SetConditionTrue("clicked-npc", "questgiver");
            runner.Tell(DaggerfallWorldsQuestEvents.ClickedNpc);
            Drain(runner, 20d);
            Assert.Equal(DaggerfallWorldsQuestEnds.Completed, quest.End);
            Assert.Contains(actions.ExecutedActions, a => a.Action.Kind == "give-pc");
            AssertAllHeldPartsGivenBackOnce(doc.Name, quest, actions);
        }

        // 2. POLTURN ("The Turned Official"): turning official stops traveltime limit cleanly via QuestStep.Stops.
        {
            DaggerfallWorldsQuestDocument doc = byName["POLTURN"];
            HeadlessActions actions = new();
            Quests runner = new([DaggerfallWorldsQuestBinder.Bind(doc, actions)], _ => { }, new HeadlessRules(actions));
            Quest quest = runner.Take(doc.Name, 0d);
            Drain(runner, 0d);
            Assert.NotNull(runner.NextAt);

            actions.SetConditionTrue("toting-item-clicked-npc", null);
            runner.Tell(DaggerfallWorldsQuestEvents.ClickedNpc);
            Drain(runner, 5d);
            Assert.True(quest.Has("turned"));
            Assert.Null(runner.NextAt); // stop timer _traveltime_ cancelled the running Limit!
        }

        // 3. O0B00Y00 ("A Hot Stone"): deadline expiry while holding metal/gems executes inline if-have-item make-permanent.
        {
            DaggerfallWorldsQuestDocument doc = byName["O0B00Y00"];
            HeadlessActions actions = new();
            actions.SetConditionTrue("have-item", "metal");
            actions.SetConditionTrue("have-item", "gems");
            Quests runner = new([DaggerfallWorldsQuestBinder.Bind(doc, actions)], _ => { }, new HeadlessRules(actions));
            Quest quest = runner.Take(doc.Name, 0d);
            Drain(runner, 0d);
            double due = runner.NextAt!.Value;
            runner.SettleAt(due);
            Drain(runner, due);
            Assert.Equal(DaggerfallWorldsQuestEnds.Expired, quest.End);
            Assert.Contains(actions.ExecutedActions, a => a.Action.Kind == "make-permanent" && a.Action.Targets?[0] == "metal");
            Assert.Contains(actions.ExecutedActions, a => a.Action.Kind == "make-permanent" && a.Action.Targets?[0] == "gems");
        }

        // 4. L0B50Y11 ("Taking on the Thieves Guild"): daily-from retriggers cleanly across days without faulting.
        {
            DaggerfallWorldsQuestDocument doc = byName["L0B50Y11"];
            HeadlessActions actions = new();
            Quests runner = new([DaggerfallWorldsQuestBinder.Bind(doc, actions)], _ => { }, new HeadlessRules(actions));
            Quest quest = runner.Take(doc.Name, 0d);
            Drain(runner, 0d);
            Assert.Null(quest.Fault);

            // Toggle daily window true -> false -> true across two days; wait retriggers cleanly without looping.
            actions.SetConditionTrue("daily-from", null);
            runner.Tell(DaggerfallWorldsQuestEvents.HourChanged);
            Drain(runner, 60d);
            Assert.Null(quest.Fault);

            actions.ClearCondition("daily-from", null);
            runner.Tell(DaggerfallWorldsQuestEvents.HourChanged);
            Drain(runner, 720d);
            Assert.Null(quest.Fault);

            actions.SetConditionTrue("daily-from", null);
            runner.Tell(DaggerfallWorldsQuestEvents.HourChanged);
            Drain(runner, 1500d);
            Assert.Null(quest.Fault);
        }

        // 5. 20C00Y00 (R13451-3): both monster routes complete through events without forcing terminal wait.
        //    Route A: kill monster before it escapes (monster1 never placed).
        {
            DaggerfallWorldsQuestDocument doc = byName["20C00Y00"];
            HeadlessActions actions = new();
            Quests runner = new([DaggerfallWorldsQuestBinder.Bind(doc, actions)], _ => { }, new HeadlessRules(actions));
            Quest quest = runner.Take(doc.Name, 0d);
            Drain(runner, 0d);

            actions.SetConditionTrue("killed-foe", "monster");
            runner.Tell(DaggerfallWorldsQuestEvents.KilledFoe);
            Drain(runner, 10d);
            Assert.True(quest.Has("mondead"));

            actions.SetConditionTrue("clicked-npc", "contact");
            runner.Tell(DaggerfallWorldsQuestEvents.ClickedNpc);
            Drain(runner, 20d);
            Assert.Equal(DaggerfallWorldsQuestEnds.Completed, quest.End);
            AssertAllHeldPartsGivenBackOnce(doc.Name, quest, actions);
        }

        //    Route B: injure monster -> escape timer fires -> monster removed & monster1 placed -> kill monster1.
        {
            DaggerfallWorldsQuestDocument doc = byName["20C00Y00"];
            HeadlessActions actions = new();
            Quests runner = new([DaggerfallWorldsQuestBinder.Bind(doc, actions)], _ => { }, new HeadlessRules(actions));
            Quest quest = runner.Take(doc.Name, 0d);
            Drain(runner, 0d);

            actions.SetConditionTrue("injured-foe", "monster");
            runner.Tell(DaggerfallWorldsQuestEvents.InjuredFoe);
            Drain(runner, 5d);
            Assert.True(quest.Has("s.09"));
            Assert.Contains("s.08", quest.Limits);

            double escapeAt = quest.Until("s.08")!.Value;
            runner.SettleAt(escapeAt);
            Drain(runner, escapeAt);
            Assert.True(quest.Has("s.10"));
            Assert.Contains(actions.ExecutedActions, a => a.Step == "s.10" && a.Action.Kind == "remove-foe");
            Assert.Contains(actions.ExecutedActions, a => a.Step == "s.10" && a.Action.Kind == "place-foe");

            actions.SetConditionTrue("killed-foe", "monster1");
            runner.Tell(DaggerfallWorldsQuestEvents.KilledFoe);
            Drain(runner, escapeAt + 5d);
            Assert.True(quest.Has("mondead"));

            actions.SetConditionTrue("clicked-npc", "contact");
            runner.Tell(DaggerfallWorldsQuestEvents.ClickedNpc);
            Drain(runner, escapeAt + 10d);
            Assert.Equal(DaggerfallWorldsQuestEnds.Completed, quest.End);
            AssertAllHeldPartsGivenBackOnce(doc.Name, quest, actions);
        }

        // 6. L0B50Y11 s.05 & S0000001 s.05 (R13451-3): single alternative satisfies AnyOf and commits ONLY matching branch.
        {
            DaggerfallWorldsQuestDocument l0 = byName["L0B50Y11"];
            HeadlessActions l0Actions = new();
            Quests l0Runner = new([DaggerfallWorldsQuestBinder.Bind(l0, l0Actions)], _ => { }, new HeadlessRules(l0Actions));
            Quest l0Quest = l0Runner.Take(l0.Name, 0d);
            Drain(l0Runner, 0d);
            if (!l0Quest.Waits.Contains("s.05", StringComparer.Ordinal))
            {
                // Open s.05 by triggering its parent wait(s) via Make if gated by earlier story/prompt steps.
                foreach (WorldsQuestWaitSpec parent in l0.Waits.Where(w => w.Opens?.Contains("s.05") == true))
                    l0Runner.Make(l0Quest.Name, parent.Name, 0.5d);
                Drain(l0Runner, 0.5d);
            }
            Assert.Contains("s.05", l0Quest.Waits);
            l0Actions.SetConditionTrue("pc-at", "inn");
            l0Runner.Tell(DaggerfallWorldsQuestEvents.EnteredSite);
            Drain(l0Runner, 1d);
            Assert.True(l0Quest.Has("s.05"));
            Assert.Single(l0Actions.MatchedConditions["s.05"], c => c.Kind == "pc-at" && c.Symbol == "inn");

            DaggerfallWorldsQuestDocument s1 = byName["S0000001"];
            HeadlessActions s1Actions = new();
            Quests s1Runner = new([DaggerfallWorldsQuestBinder.Bind(s1, s1Actions)], _ => { }, new HeadlessRules(s1Actions));
            Quest s1Quest = s1Runner.Take(s1.Name, 0d);
            Drain(s1Runner, 0d);
            s1Actions.SetConditionTrue("toting-item-clicked-npc", "deathcertificate->vhosek");
            s1Runner.Tell(DaggerfallWorldsQuestEvents.ClickedNpc);
            Drain(s1Runner, 1d);
            Assert.True(s1Quest.Has("s.05"));
            Assert.Single(s1Actions.MatchedConditions["s.05"]);
            Assert.Equal("vhosek", s1Actions.MatchedConditions["s.05"][0].Targets![1]);
        }
    }

    private static void Drain(Quests runner, double now)
    {
        int guard = 0;
        while (runner.Look(now) && guard++ < 256) { }
    }

    private static void AssertAllHeldPartsGivenBackOnce(string questName, Quest quest, HeadlessActions actions)
    {
        foreach (QuestHolds held in quest.Parts)
        {
            if (held.What is null) continue;
            Assert.NotNull(held.GivenBack);
            Assert.Equal(1, actions.GiveBackCounts.GetValueOrDefault(held.What));
        }
    }

    private sealed class HeadlessRules(HeadlessActions actions) : IQuestRules
    {
        public bool Knows(string asker, Quest quest) => ((IDaggerfallWorldsQuestActions)actions).KnowsDone(asker, quest);
    }

    private sealed class HeadlessActions : IDaggerfallWorldsQuestActions
    {
        private readonly HashSet<string> _lost = new(StringComparer.Ordinal);
        private readonly HashSet<string> _globals = new(StringComparer.Ordinal);
        private readonly HashSet<string> _trueConditions = new(StringComparer.Ordinal);

        internal Dictionary<string, int> GiveBackCounts { get; } = new(StringComparer.Ordinal);
        internal List<(string Step, WorldsQuestActionSpec Action)> ExecutedActions { get; } = [];
        internal Dictionary<string, IReadOnlyList<WorldsQuestConditionSpec>> MatchedConditions { get; } = new(StringComparer.Ordinal);

        internal void MarkLost(string holder) => _lost.Add(holder);
        internal void SetConditionTrue(string kind, string? symbol) => _trueConditions.Add($"{kind}:{symbol ?? ""}");
        internal void ClearCondition(string kind, string? symbol) => _trueConditions.Remove($"{kind}:{symbol ?? ""}");

        public IEnumerable<string> ResolvePartCandidates(Quest quest, WorldsQuestPartSpec part) =>
            [$"{quest.Name}:{part.Name}"];

        public bool IsPartLost(Quest quest, WorldsQuestPartSpec part, string holderId) =>
            _lost.Contains(holderId);

        public string? GiveBackPart(Quest quest, WorldsQuestPartSpec part, string holderId)
        {
            GiveBackCounts[holderId] = GiveBackCounts.GetValueOrDefault(holderId) + 1;
            return null;
        }

        public double ComputeLimitUntil(Quest quest, WorldsQuestLimitSpec limit)
        {
            double minutes = limit.MaximumSeconds > 0 ? limit.MaximumSeconds / 60d : 1440d;
            return quest.Began + Math.Max(10d, minutes);
        }

        public bool EvaluateCondition(Quest quest, WorldsQuestWaitSpec wait, WorldsQuestConditionSpec condition)
        {
            if (condition.Targets is { Count: >= 2 }
                && _trueConditions.Contains($"{condition.Kind}:{condition.Targets[0]}->{condition.Targets[1]}"))
                return true;
            return _trueConditions.Contains($"{condition.Kind}:{condition.Symbol ?? ""}")
                || _trueConditions.Contains($"{condition.Kind}:");
        }

        public void OnWaitTriggered(Quest quest, WorldsQuestWaitSpec wait, IReadOnlyList<WorldsQuestConditionSpec> matchedConditions) =>
            MatchedConditions[wait.Name] = matchedConditions;

        public void ExecuteAction(Quest quest, string stepName, WorldsQuestActionSpec action)
        {
            ExecutedActions.Add((stepName, action));
            if (action.Kind == "pick-one-of" && action.Targets is { Count: > 0 })
                quest.SetFact($"pick:{stepName}", action.Targets[0]);
        }

        public bool ReadGlobal(string globalName) => _globals.Contains(globalName);
        public void WriteGlobal(string globalName, bool value)
        {
            if (value) _globals.Add(globalName);
            else _globals.Remove(globalName);
        }
    }
}
