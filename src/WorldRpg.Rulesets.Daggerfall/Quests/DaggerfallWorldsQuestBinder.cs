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
    void OnWaitTriggered(Quest quest, WorldsQuestWaitSpec wait, IReadOnlyList<WorldsQuestConditionSpec> matchedConditions) { }
    void ExecuteAction(Quest quest, string stepName, WorldsQuestActionSpec action);

    bool ReadGlobal(string globalName) => false;
    void WriteGlobal(string globalName, bool value) { }
    bool KnowsDone(string asker, Quest quest) => false;
    void OnQuestEnded(Quest quest, string endName) { }
}

/// <summary>
/// Compiles and statically validates declarative <c>worlds-quest.v1</c> documents (<see cref="DaggerfallWorldsQuestDocument"/>)
/// into live <see cref="QuestKind"/> definitions wired to <see cref="IDaggerfallWorldsQuestActions"/>, using all
/// <c>RustyWorlds.Questing</c> primitives (<c>Closes</c>, <c>Stops</c>, <c>Repeats</c>, <c>Retriggers</c>,
/// <c>Facts</c>, <c>LimitCounts</c>, <c>QuestPart</c>, and <c>QuestLoss</c>).
/// </summary>
internal static class DaggerfallWorldsQuestBinder
{
    /// <summary>Loads all <c>worlds-quest.v1</c> JSON documents from a directory.</summary>
    internal static IReadOnlyList<DaggerfallWorldsQuestDocument> LoadDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
            return [];

        List<DaggerfallWorldsQuestDocument> docs = [];
        foreach (string path in Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            DaggerfallWorldsQuestDocument doc = JsonSerializer.Deserialize(
                File.ReadAllBytes(path),
                DaggerfallWorldsQuestJson.Default.DaggerfallWorldsQuestDocument)
                ?? throw new InvalidDataException($"Worlds quest file '{path}' deserialized to null.");
            docs.Add(doc);
        }
        return docs;
    }

    /// <summary>Validates schema invariants (including <c>Closes</c>, <c>Stops</c>, step-logic refs, reminders, globals, and events) for one document.</summary>
    internal static IReadOnlyList<string> Validate(DaggerfallWorldsQuestDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        List<string> faults = [];
        if (doc.Format != DaggerfallWorldsQuestDocument.CurrentFormat)
            faults.Add($"'{doc.Name}' has unsupported format '{doc.Format}'.");
        if (string.IsNullOrWhiteSpace(doc.Name) || string.IsNullOrWhiteSpace(doc.SourceFile))
            faults.Add("Quest document is missing Name or SourceFile.");

        HashSet<string> waitNames = new(doc.Waits.Select(w => w.Name), StringComparer.Ordinal);
        HashSet<string> limitNames = new(doc.Limits.Select(l => l.Name), StringComparer.Ordinal);
        HashSet<string> allSteps = new(waitNames.Concat(limitNames), StringComparer.Ordinal);
        HashSet<string> partNames = new(doc.Parts.Select(p => p.Name), StringComparer.Ordinal);

        foreach (WorldsQuestWaitSpec w in doc.Waits)
        {
            foreach (string on in w.On)
                if (!DaggerfallWorldsQuestEvents.All.Contains(on))
                    faults.Add($"'{doc.Name}' wait '{w.Name}' listens on unknown event '{on}'.");
            foreach (string c in w.Closes ?? [])
                if (!waitNames.Contains(c))
                    faults.Add($"'{doc.Name}' wait '{w.Name}' closes unknown wait '{c}'.");
            foreach (string s in w.Stops ?? [])
                if (!limitNames.Contains(s))
                    faults.Add($"'{doc.Name}' wait '{w.Name}' stops unknown limit '{s}'.");
            bool hasConditions = w.When.Count > 0 || (w.AnyOf is { Count: > 0 });
            if (w.Repeats && !hasConditions)
                faults.Add($"'{doc.Name}' wait '{w.Name}' has Repeats=true with empty When/AnyOf.");
            if (w.Ends is not null && ((w.Closes?.Count ?? 0) + (w.Stops?.Count ?? 0) > 0))
                faults.Add($"'{doc.Name}' terminal wait '{w.Name}' redundantly sets closes/stops.");
            ValidateConjunction(doc.Name, w.Name, w.When, allSteps, faults);
            if (w.AnyOf is { Count: > 0 })
            {
                foreach (IReadOnlyList<WorldsQuestConditionSpec> branch in w.AnyOf)
                {
                    if (branch.Count == 0)
                        faults.Add($"'{doc.Name}' wait '{w.Name}' has an empty AnyOf branch.");
                    else
                        ValidateConjunction(doc.Name, w.Name, branch, allSteps, faults);
                }
            }
        }
        foreach (WorldsQuestLimitSpec l in doc.Limits)
        {
            if (string.IsNullOrWhiteSpace(l.Why))
                faults.Add($"'{doc.Name}' limit '{l.Name}' is missing a player-facing Why explanation.");
            foreach (string c in l.Closes ?? [])
                if (!waitNames.Contains(c))
                    faults.Add($"'{doc.Name}' limit '{l.Name}' closes unknown wait '{c}'.");
            foreach (string s in l.Stops ?? [])
                if (!limitNames.Contains(s))
                    faults.Add($"'{doc.Name}' limit '{l.Name}' stops unknown limit '{s}'.");
        }
        foreach (WorldsQuestReminderSpec r in doc.Reminders)
        {
            if (!partNames.Contains(r.Npc))
                faults.Add($"'{doc.Name}' reminder references undeclared NPC part '{r.Npc}'.");
            foreach (WorldsQuestLogicTerm term in r.When)
                if (!allSteps.Contains(term.Step))
                    faults.Add($"'{doc.Name}' reminder for '{r.Npc}' references unknown step '{term.Step}'.");
        }
        foreach (WorldsQuestGlobalLinkSpec g in doc.Globals)
        {
            if (!waitNames.Contains(g.WaitName))
                faults.Add($"'{doc.Name}' global '{g.GlobalName}' links to unknown wait '{g.WaitName}'.");
        }
        return faults;
    }

    /// <summary>Validates one document with both schema checks and <see cref="QuestKind.Check"/>.</summary>
    internal static IReadOnlyList<string> ValidateAndCheck(DaggerfallWorldsQuestDocument doc)
    {
        List<string> faults = [.. Validate(doc)];
        faults.AddRange(QuestKind.Check([BuildCheckableQuestKind(doc)], DaggerfallWorldsQuestEvents.All));
        return faults;
    }

    /// <summary>Builds a static-checkable <see cref="QuestKind"/> with no world side effects.</summary>
    internal static QuestKind BuildCheckableQuestKind(DaggerfallWorldsQuestDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        Wait[] waits = [.. doc.Waits.Select(w => new Wait(w.Name, _ => true, w.Actions is { Count: > 0 } ? _ => { } : null)
        {
            AtFirst = w.AtFirst,
            On = w.On,
            Repeats = w.Repeats,
            Retriggers = w.Retriggers,
            Opens = w.Opens ?? [],
            Closes = w.Closes ?? [],
            Starts = w.Starts ?? [],
            Stops = w.Stops ?? [],
            Holds = w.Holds ?? [],
            Lets = w.Lets ?? [],
            Ends = w.Ends,
            Needs = w.Needs,
        })];

        Limit[] limits = [.. doc.Limits.Select(l => new Limit(l.Name, q => q.Began + Math.Max(1, l.MaximumSeconds / 60d), l.Why)
        {
            Counts = l.Counts == "play-seconds" ? LimitCounts.PlaySeconds : LimitCounts.Hours,
            Ends = l.Ends,
            Opens = l.Opens ?? [],
            Closes = l.Closes ?? [],
            Starts = l.Starts ?? [],
            Stops = l.Stops ?? [],
            Then = l.Actions is { Count: > 0 } ? _ => { } : null,
        })];

        QuestPart[] parts = [.. doc.Parts.Select(p => new QuestPart(p.Name, _ => [p.Name], null)
        {
            AtFirst = p.AtFirst,
            Shared = p.Shared,
            MayLack = p.MayLack,
            On = p.On,
            IsLost = p.CanBeLost ? (_, _) => false : null,
        })];

        return new QuestKind(doc.Name, doc.Ends, waits)
        {
            Limits = limits,
            Parts = parts,
            Nothing = doc.NothingEnd,
        };
    }

    /// <summary>Runs both <see cref="Validate"/> and <see cref="QuestKind.Check"/> across a full collection of documents.</summary>
    internal static IReadOnlyList<string> CheckAll(IEnumerable<DaggerfallWorldsQuestDocument> documents)
    {
        List<DaggerfallWorldsQuestDocument> list = [.. documents];
        List<string> faults = [];
        foreach (DaggerfallWorldsQuestDocument doc in list)
            faults.AddRange(Validate(doc));
        QuestKind[] kinds = [.. list.Select(BuildCheckableQuestKind)];
        faults.AddRange(QuestKind.Check(kinds, DaggerfallWorldsQuestEvents.All));
        return faults;
    }

    /// <summary>Builds a live <see cref="QuestKind"/> bound to <paramref name="actions"/>.</summary>
    internal static QuestKind Bind(DaggerfallWorldsQuestDocument doc, IDaggerfallWorldsQuestActions actions)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(actions);

        Dictionary<string, WorldsQuestGlobalLinkSpec> globalsByWait = doc.Globals
            .GroupBy(g => g.WaitName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        Wait[] waits =
        [
            .. doc.Waits.Select(w => BuildWait(w, globalsByWait, actions)),
            new Wait("__external_end", q => q.Fact("__end") is not null)
            {
                AtFirst = true,
                On = [DaggerfallWorldsQuestEvents.WorldStateChanged],
                Ends = doc.Ends.Count > 0 ? doc.Ends[0] : DaggerfallWorldsQuestEnds.CameToNothing,
            },
        ];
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

    private static void ValidateConjunction(
        string questName,
        string waitName,
        IReadOnlyList<WorldsQuestConditionSpec> conjunction,
        HashSet<string> allSteps,
        List<string> faults)
    {
        int logicCount = 0;
        int factCount = 0;
        int worldCount = 0;
        foreach (WorldsQuestConditionSpec cond in conjunction)
        {
            if (cond.Kind == "step-logic")
            {
                logicCount++;
                if (cond.Terms is { } terms)
                {
                    foreach (WorldsQuestLogicTerm term in terms)
                        if (!allSteps.Contains(term.Step))
                            faults.Add($"'{questName}' wait '{waitName}' step-logic references unknown step '{term.Step}'.");
                }
            }
            else if (cond.Kind == "fact-equals")
            {
                factCount++;
            }
            else
            {
                worldCount++;
            }
        }
        if (logicCount > 1 || factCount > 1 || worldCount > 1)
            faults.Add($"'{questName}' wait '{waitName}' conjunction combines multiple triggers ({logicCount} step-logic, {factCount} fact-equals, {worldCount} world); encode alternatives explicitly in AnyOf.");
    }

    private static Wait BuildWait(
        WorldsQuestWaitSpec spec,
        IReadOnlyDictionary<string, WorldsQuestGlobalLinkSpec> globalsByWait,
        IDaggerfallWorldsQuestActions actions)
    {
        globalsByWait.TryGetValue(spec.Name, out WorldsQuestGlobalLinkSpec? globalLink);
        Dictionary<string, IReadOnlyList<WorldsQuestConditionSpec>> matchedByQuest = new(StringComparer.Ordinal);

        bool EvaluateConjunction(Quest quest, IReadOnlyList<WorldsQuestConditionSpec> conjunction)
        {
            // Evaluate pure logical and fact predicates first so stateful/click conditions
            // (e.g. gold-spend clicks) only run once logical prerequisites already hold.
            foreach (WorldsQuestConditionSpec cond in conjunction)
            {
                if (cond.Kind == "fact-equals")
                {
                    if (cond.FactKey is not { } key || !string.Equals(quest.Fact(key), cond.FactValue, StringComparison.Ordinal))
                        return false;
                }
                else if (cond.Kind == "step-logic")
                {
                    if (cond.Terms is not null && !EvaluateLogicTerms(quest, cond.Terms, globalsByWait, actions))
                        return false;
                }
            }
            foreach (WorldsQuestConditionSpec cond in conjunction)
            {
                if (cond.Kind is "step-logic" or "fact-equals") continue;
                if (!actions.EvaluateCondition(quest, spec, cond)) return false;
            }
            return true;
        }

        bool IsSo(Quest quest)
        {
            bool hasAnyOf = spec.AnyOf is { Count: > 0 };
            if (spec.When.Count == 0 && !hasAnyOf)
                return globalLink is null || actions.ReadGlobal(globalLink.GlobalName);

            if (spec.When.Count > 0 && !EvaluateConjunction(quest, spec.When))
                return false;

            if (hasAnyOf)
            {
                foreach (IReadOnlyList<WorldsQuestConditionSpec> branch in spec.AnyOf!)
                {
                    if (EvaluateConjunction(quest, branch))
                    {
                        matchedByQuest[quest.Name] = spec.When.Count == 0 ? branch : [.. spec.When, .. branch];
                        return true;
                    }
                }
                return false;
            }

            matchedByQuest[quest.Name] = spec.When;
            return true;
        }

        Action<Quest>? then = quest =>
        {
            IReadOnlyList<WorldsQuestConditionSpec> matched = matchedByQuest.Remove(quest.Name, out IReadOnlyList<WorldsQuestConditionSpec>? recorded)
                ? recorded
                : spec.When;
            actions.OnWaitTriggered(quest, spec, matched);
            if (globalLink is not null)
                actions.WriteGlobal(globalLink.GlobalName, true);
            if (spec.Actions is { Count: > 0 })
                ExecuteActions(quest, spec.Name, spec.Actions, actions);
            if (spec.Ends is { } endName)
                actions.OnQuestEnded(quest, endName);
        };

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
