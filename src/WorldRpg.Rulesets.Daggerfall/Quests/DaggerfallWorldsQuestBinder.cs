using System.Text.Json;
using RustyWorlds.Questing;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Port bridging native <c>worlds-quest.v1</c> steps on <see cref="RustyWorlds.Questing.Quests"/> to Daggerfall's
/// authoritative world owners (Places, People, Items, Foes, Messages, Social, Magic, Globals) — or a lightweight
/// headless test harness for fast whole-corpus verification.
/// </summary>
internal interface IDaggerfallWorldsQuestActions
{
    IEnumerable<string> ResolvePartCandidates(Quest quest, WorldsQuestPartSpec part);
    void OnPartHeld(Quest quest, WorldsQuestPartSpec part, string holderId) { }
    bool IsPartLost(Quest quest, WorldsQuestPartSpec part, string holderId) => false;
    string? GiveBackPart(Quest quest, WorldsQuestPartSpec part, string holderId) => null;

    double ComputeLimitUntil(Quest quest, WorldsQuestLimitSpec limit);
    bool EvaluateCondition(Quest quest, WorldsQuestWaitSpec wait, WorldsQuestConditionSpec condition);
    void ExecuteAction(Quest quest, string stepName, WorldsQuestActionSpec action);

    bool ReadGlobal(string globalName) => false;
    void WriteGlobal(string globalName, bool value) { }
    bool KnowsDone(string asker, Quest quest) => false;
    void OnQuestEnded(Quest quest, string endName) { }
}

/// <summary>
/// Compiles declarative <c>worlds-quest.v1</c> documents (<see cref="DaggerfallWorldsQuestDocument"/>) into live
/// <see cref="QuestKind"/> definitions wired to <see cref="IDaggerfallWorldsQuestActions"/>, using all
/// <c>RustyWorlds.Questing</c> primitives (<c>Closes</c>, <c>Stops</c>, <c>Repeats</c>, <c>Retriggers</c>,
/// <c>Facts</c>, <c>LimitCounts</c>, <c>QuestPart</c>, and <c>QuestLoss</c>).
/// </summary>
internal static class DaggerfallWorldsQuestBinder
{
    /// <summary>Loads all <c>worlds-quests/*.json</c> documents from a quests pack directory.</summary>
    internal static IReadOnlyList<DaggerfallWorldsQuestDocument> LoadDirectory(string worldsQuestsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worldsQuestsDirectory);
        if (!Directory.Exists(worldsQuestsDirectory))
            return [];

        List<DaggerfallWorldsQuestDocument> docs = [];
        foreach (string path in Directory.GetFiles(worldsQuestsDirectory, "*.json").Order(StringComparer.Ordinal))
        {
            DaggerfallWorldsQuestDocument doc = JsonSerializer.Deserialize(
                File.ReadAllBytes(path),
                DaggerfallWorldsQuestJson.Default.DaggerfallWorldsQuestDocument)
                ?? throw new InvalidDataException($"Worlds quest file '{path}' deserialized to null.");
            docs.Add(doc);
        }
        return docs;
    }

    /// <summary>Builds a live <see cref="QuestKind"/> bound to <paramref name="actions"/>.</summary>
    internal static QuestKind Bind(DaggerfallWorldsQuestDocument doc, IDaggerfallWorldsQuestActions actions)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(actions);

        Dictionary<string, WorldsQuestGlobalLinkSpec> globalsByWait = doc.Globals
            .GroupBy(g => g.WaitName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        Wait[] waits = [.. doc.Waits.Select(w => BuildWait(w, globalsByWait, actions))];
        Limit[] limits = [.. doc.Limits.Select(l => BuildLimit(l, globalsByWait, actions))];
        QuestPart[] parts = [.. doc.Parts.Select(p => BuildPart(p, actions))];

        return new QuestKind(doc.Name, doc.Ends, waits)
        {
            Limits = limits,
            Parts = parts,
            Nothing = doc.NothingEnd,
        };
    }

    /// <summary>
    /// Evaluates non-mutating NPC click reminders (<see cref="DaggerfallWorldsQuestDocument.Reminders"/>) for
    /// <paramref name="npcPartName"/> on an active quest, returning the first matching reminder or null.
    /// </summary>
    internal static WorldsQuestReminderSpec? FindReminder(
        DaggerfallWorldsQuestDocument doc,
        Quest quest,
        string npcPartName,
        IDaggerfallWorldsQuestActions actions)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(quest);
        if (!quest.IsOpen) return null;

        Dictionary<string, WorldsQuestGlobalLinkSpec> globalsByWait = doc.Globals
            .GroupBy(g => g.WaitName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (WorldsQuestReminderSpec reminder in doc.Reminders)
        {
            if (!string.Equals(reminder.Npc, npcPartName, StringComparison.Ordinal))
                continue;
            if (reminder.When.Count == 0 || EvaluateLogicTerms(quest, reminder.When, globalsByWait, actions))
                return reminder;
        }
        return null;
    }

    /// <summary>Evaluates a <c>step-logic</c> term sequence against <see cref="Quest.Has"/> and linked globals.</summary>
    internal static bool EvaluateLogicTerms(
        Quest quest,
        IReadOnlyList<WorldsQuestLogicTerm> terms,
        IReadOnlyDictionary<string, WorldsQuestGlobalLinkSpec> globalsByWait,
        IDaggerfallWorldsQuestActions actions)
    {
        if (terms.Count == 0) return true;
        bool result = false;
        for (int i = 0; i < terms.Count; i++)
        {
            WorldsQuestLogicTerm term = terms[i];
            bool value = quest.Has(term.Step)
                || (globalsByWait.TryGetValue(term.Step, out WorldsQuestGlobalLinkSpec? link) && actions.ReadGlobal(link.GlobalName));
            bool literal = term.Op is "when-not" or "and-not" or "or-not" ? !value : value;
            result = i == 0 ? literal : term.Op is "or" or "or-not" ? (result || literal) : (result && literal);
        }
        return result;
    }

    private static Wait BuildWait(
        WorldsQuestWaitSpec spec,
        IReadOnlyDictionary<string, WorldsQuestGlobalLinkSpec> globalsByWait,
        IDaggerfallWorldsQuestActions actions)
    {
        globalsByWait.TryGetValue(spec.Name, out WorldsQuestGlobalLinkSpec? globalLink);

        bool IsSo(Quest quest)
        {
            if (spec.When.Count == 0)
                return globalLink is null || actions.ReadGlobal(globalLink.GlobalName);

            foreach (WorldsQuestConditionSpec cond in spec.When)
            {
                bool holds = cond.Kind switch
                {
                    "step-logic" => cond.Terms is null || EvaluateLogicTerms(quest, cond.Terms, globalsByWait, actions),
                    "fact-equals" => cond.FactKey is { } key && string.Equals(quest.Fact(key), cond.FactValue, StringComparison.Ordinal),
                    _ => actions.EvaluateCondition(quest, spec, cond),
                };
                if (!holds) return false;
            }
            return true;
        }

        Action<Quest>? then = spec.Actions is { Count: > 0 } || globalLink is not null || spec.Ends is not null
            ? quest =>
            {
                if (globalLink is not null)
                    actions.WriteGlobal(globalLink.GlobalName, true);
                if (spec.Actions is { Count: > 0 })
                    ExecuteActions(quest, spec.Name, spec.Actions, actions);
                if (spec.Ends is { } endName)
                    actions.OnQuestEnded(quest, endName);
            }
            : null;

        return new Wait(spec.Name, IsSo, then)
        {
            AtFirst = spec.AtFirst,
            On = spec.On,
            Repeats = spec.Repeats,
            Retriggers = spec.Retriggers,
            Opens = spec.Opens ?? [],
            Closes = spec.Closes ?? [],
            Starts = spec.Starts ?? [],
            Stops = spec.Stops ?? [],
            Holds = spec.Holds ?? [],
            Lets = spec.Lets ?? [],
            Ends = spec.Ends,
            Needs = spec.Needs,
        };
    }

    private static Limit BuildLimit(
        WorldsQuestLimitSpec spec,
        IReadOnlyDictionary<string, WorldsQuestGlobalLinkSpec> globalsByWait,
        IDaggerfallWorldsQuestActions actions)
    {
        Action<Quest>? then = spec.Actions is { Count: > 0 } || spec.Ends is not null
            ? quest =>
            {
                if (spec.Actions is { Count: > 0 })
                    ExecuteActions(quest, spec.Name, spec.Actions, actions);
                if (spec.Ends is { } endName)
                    actions.OnQuestEnded(quest, endName);
            }
            : null;

        return new Limit(spec.Name, quest => actions.ComputeLimitUntil(quest, spec), spec.Why)
        {
            Counts = spec.Counts == "play-seconds" ? LimitCounts.PlaySeconds : LimitCounts.Hours,
            Ends = spec.Ends,
            Opens = spec.Opens ?? [],
            Closes = spec.Closes ?? [],
            Starts = spec.Starts ?? [],
            Stops = spec.Stops ?? [],
            Then = then,
        };
    }

    private static QuestPart BuildPart(WorldsQuestPartSpec spec, IDaggerfallWorldsQuestActions actions) =>
        new(
            spec.Name,
            quest => actions.ResolvePartCandidates(quest, spec),
            (quest, holderId) => actions.GiveBackPart(quest, spec, holderId))
        {
            AtFirst = spec.AtFirst,
            Shared = spec.Shared,
            MayLack = spec.MayLack,
            On = spec.On,
            Then = (quest, holderId) => actions.OnPartHeld(quest, spec, holderId),
            IsLost = spec.CanBeLost ? (quest, holderId) => actions.IsPartLost(quest, spec, holderId) : null,
        };

    private static void ExecuteActions(
        Quest quest,
        string stepName,
        IReadOnlyList<WorldsQuestActionSpec> list,
        IDaggerfallWorldsQuestActions actions)
    {
        foreach (WorldsQuestActionSpec action in list)
        {
            if (action.Kind == "set-global" && action.Targets is { Count: > 0 })
            {
                actions.WriteGlobal(action.Targets[0], true);
                continue;
            }
            if (action.Kind == "if-have-item" && action.Targets is { Count: > 0 } && action.ThenActions is { Count: > 0 })
            {
                WorldsQuestWaitSpec syntheticWait = new(stepName, false, [], false, false, []);
                WorldsQuestConditionSpec haveCond = new("have-item", Symbol: action.Targets[0]);
                if (actions.EvaluateCondition(quest, syntheticWait, haveCond))
                    ExecuteActions(quest, stepName, action.ThenActions, actions);
                continue;
            }
            actions.ExecuteAction(quest, stepName, action);
        }
    }
}
