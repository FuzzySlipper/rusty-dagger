using RustyWorlds.Questing;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace Daggerfall.Source.Tool.QuestConversion;

/// <summary>Audit counts recorded while converting one classic quest into <c>worlds-quest.v1</c>.</summary>
internal sealed record DaggerfallWorldsQuestConversionAudit(
    string Name,
    string SourceFile,
    int RemindersExtracted,
    int UnusedClocksPruned,
    int DeadWaitsPruned,
    int EndSplitsApplied,
    int SilentTimersExplained);

/// <summary>Result of converting one classic quest record into native <c>worlds-quest.v1</c>.</summary>
internal sealed record DaggerfallWorldsQuestConversionResult(
    DaggerfallWorldsQuestDocument Document,
    DaggerfallWorldsQuestConversionAudit Audit);

/// <summary>
/// Deterministically converts compiled classic Daggerfall quest definitions into native <c>worlds-quest.v1</c>
/// declarative documents, validates every graph invariant, and builds real <see cref="QuestKind"/> instances for
/// static checking via <see cref="QuestKind.Check"/>.
/// </summary>
internal static class OfflineWorldsQuestConverter
{
    private const string BeginWaitName = "begin";

    private sealed class WaitDraft(string name)
    {
        internal string Name { get; } = name;
        internal bool AtFirst { get; set; }
        internal bool Repeats { get; set; }
        internal bool Retriggers { get; set; }
        internal bool IsBranchOnly { get; set; }
        internal bool HasConditionTrigger { get; set; }
        internal bool HostsNestedTrigger { get; set; }
        internal bool IsVariableOnly { get; set; }
        internal bool IsGlobalLinked { get; set; }
        internal bool IsPersistUntil { get; set; }
        internal string? PersistUntilTarget { get; set; }
        internal HashSet<string> On { get; } = new(StringComparer.Ordinal);
        internal List<WorldsQuestConditionSpec> Conditions { get; } = [];
        internal List<string> Opens { get; } = [];
        internal List<string> Closes { get; } = [];
        internal List<string> Starts { get; } = [];
        internal List<string> Stops { get; } = [];
        internal List<string> Holds { get; } = [];
        internal List<string> Lets { get; } = [];
        internal string? Ends { get; set; }
        internal List<WorldsQuestActionSpec> Actions { get; } = [];
        internal string Needs { get; set; } = "";
    }

    private sealed class LimitDraft(LegacyQuestClockDefinition clock)
    {
        internal LegacyQuestClockDefinition Clock { get; } = clock;
        internal string Name => Clock.Symbol;
        internal string Why { get; set; } = "";
        internal string? Ends { get; set; }
        internal List<string> Opens { get; } = [];
        internal List<string> Closes { get; } = [];
        internal List<string> Starts { get; } = [];
        internal List<string> Stops { get; } = [];
        internal List<WorldsQuestActionSpec> Actions { get; } = [];
        internal List<(string ItemSymbol, string TargetWait)> DeferredHaveItems { get; } = [];
    }

    internal static DaggerfallWorldsQuestConversionResult Convert(LegacyQuestRecord source)
    {
        ArgumentNullException.ThrowIfNull(source);
        LegacyQuestTaskProgram program = LegacyQuestTaskCompiler.Compile(source);
        LegacyQuestClockDefinition[] clocks = LegacyQuestClockCompiler.Compile(source);
        (IReadOnlyList<DaggerfallQuestResourceDefinition> resources, _) = LegacyQuestResourceDeclarations.Read([source]);

        HashSet<string> clockNames = new(clocks.Select(c => c.Symbol), StringComparer.Ordinal);
        Dictionary<string, LimitDraft> limits = clocks.ToDictionary(c => c.Symbol, c => new LimitDraft(c), StringComparer.Ordinal);
        Dictionary<string, WaitDraft> waits = new(StringComparer.Ordinal);
        List<WorldsQuestReminderSpec> reminders = [];
        List<WorldsQuestGlobalLinkSpec> globals = [];

        // Track destroyed NPCs and non-reward-only items so CanBeLost is accurate.
        HashSet<string> destroyedPersons = new(StringComparer.Ordinal);
        HashSet<string> placedOrGivenItems = new(StringComparer.Ordinal);
        foreach (LegacyQuestTaskDefinition task in program.Tasks)
        foreach (LegacyQuestTaskOperation op in task.Operations)
        {
            if (op.Kind == LegacyQuestTaskOperationKind.DestroyNpc && op.Targets.Length > 0)
                destroyedPersons.Add(op.Targets[0]);
            if (op.Kind is LegacyQuestTaskOperationKind.PlaceItem or LegacyQuestTaskOperationKind.GetItem
                or LegacyQuestTaskOperationKind.GiveItem or LegacyQuestTaskOperationKind.TotingItem
                or LegacyQuestTaskOperationKind.HaveItem or LegacyQuestTaskOperationKind.ClickedItem
                or LegacyQuestTaskOperationKind.ItemUsed or LegacyQuestTaskOperationKind.DroppedAt
                or LegacyQuestTaskOperationKind.TakeItem && op.Targets.Length > 0)
                placedOrGivenItems.Add(op.Targets[0]);
        }

        // Build Parts from declared Person/Place/Item/Foe resources.
        List<WorldsQuestPartSpec> parts = [];
        foreach (DaggerfallQuestResourceDefinition res in resources)
        {
            bool shared = res.Kind switch
            {
                "place" => res.PlaceKind is "permanent" or "randomPermanent",
                "person" => res.Person is { Named: not null } or { Office: not null }
                    || string.Equals(res.Person?.Group, "Questor", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            bool isRewardGold = res.Kind == "item"
                && string.Equals(res.TargetCanonicalId, "gold", StringComparison.OrdinalIgnoreCase)
                && !placedOrGivenItems.Contains(res.CanonicalId);
            bool canBeLost = (res.Kind == "person" && !destroyedPersons.Contains(res.CanonicalId))
                || (res.Kind == "item" && !isRewardGold);
            IReadOnlyList<string> on = canBeLost
                ? (res.Kind == "person" ? [DaggerfallWorldsQuestEvents.ActorDied] : [DaggerfallWorldsQuestEvents.ItemLost])
                : [];
            parts.Add(new WorldsQuestPartSpec(
                Name: res.CanonicalId,
                Kind: res.Kind,
                AtFirst: true,
                Shared: shared,
                MayLack: false,
                CanBeLost: canBeLost,
                On: on,
                SourceSpelling: res.SourceSpelling,
                Target: res.TargetCanonicalId,
                PlaceScope: res.PlaceKind,
                Parameters: res.Parameters.Count > 0 ? res.Parameters : null,
                Foe: res.Foe,
                Item: res.Item,
                Person: res.Person,
                Sites: res.Sites is { Count: > 0 } ? res.Sites : null));
        }

        // Identify pure single-NPC click latch tasks (for _clearclick_ elimination).
        Dictionary<string, string> pureNpcClickTasks = new(StringComparer.Ordinal);
        foreach (LegacyQuestTaskDefinition task in program.Tasks)
        {
            if (task.Kind == LegacyQuestTaskKind.Standard
                && !clockNames.Contains(task.Symbol)
                && task.Operations.Count == 1
                && task.Operations[0] is { Kind: LegacyQuestTaskOperationKind.ClickedNpc, Targets.Length: 1, MessageId: null })
            {
                pureNpcClickTasks[task.Symbol] = task.Operations[0].Targets[0];
            }
        }

        // Track every task symbol referenced by any other task (so we never eliminate a _clearclick_ task another task observes).
        HashSet<string> referencedByOtherTask = new(StringComparer.Ordinal);
        foreach (LegacyQuestTaskDefinition task in program.Tasks)
        {
            if (task.PersistUntilTarget is { } pt && pt != task.Symbol)
                referencedByOtherTask.Add(pt);
            foreach (LegacyQuestTaskOperation op in task.Operations)
            {
                foreach (LegacyQuestTaskCondition cond in op.Conditions)
                    if (cond.Symbol != task.Symbol) referencedByOtherTask.Add(cond.Symbol);
                foreach (string target in op.Targets)
                    if (target != task.Symbol) referencedByOtherTask.Add(target);
            }
        }

        // Detect _clearclick_ reminder tasks.
        HashSet<string> eliminatedReminderTasks = new(StringComparer.Ordinal);
        Dictionary<string, string> clickLatchReplacedByReminder = new(StringComparer.Ordinal);
        foreach (LegacyQuestTaskDefinition task in program.Tasks)
        {
            if (task.Kind != LegacyQuestTaskKind.Standard || clockNames.Contains(task.Symbol))
                continue;
            if (referencedByOtherTask.Contains(task.Symbol))
                continue;
            LegacyQuestTaskOperation? whenOp = task.Operations.FirstOrDefault(o => o.Kind == LegacyQuestTaskOperationKind.When);
            LegacyQuestTaskOperation[] clearOps = [.. task.Operations.Where(o => o.Kind == LegacyQuestTaskOperationKind.Clear)];
            if (whenOp is null || clearOps.Length == 0) continue;
            bool onlyWhenClearSay = task.Operations.All(o => o.Kind is LegacyQuestTaskOperationKind.When
                or LegacyQuestTaskOperationKind.Clear or LegacyQuestTaskOperationKind.Say);
            if (!onlyWhenClearSay) continue;
            HashSet<string> cleared = new(clearOps.SelectMany(o => o.Targets), StringComparer.Ordinal);
            string? clickTask = whenOp.Conditions
                .Where(c => c.Operator is LegacyQuestTaskConditionOperator.When or LegacyQuestTaskConditionOperator.And)
                .Select(c => c.Symbol)
                .FirstOrDefault(sym => pureNpcClickTasks.ContainsKey(sym) && cleared.Contains(sym));
            if (clickTask is null) continue;
            if (!cleared.All(sym => sym == clickTask || sym == task.Symbol)) continue;

            List<WorldsQuestLogicTerm> guardTerms = [];
            foreach (LegacyQuestTaskCondition c in whenOp.Conditions)
            {
                if (c.Symbol == clickTask) continue;
                guardTerms.Add(new WorldsQuestLogicTerm(NormalizeGuardOp(c.Operator, guardTerms.Count == 0), c.Symbol));
            }
            LegacyQuestTaskOperation? sayOp = task.Operations.FirstOrDefault(o => o.Kind == LegacyQuestTaskOperationKind.Say);
            reminders.Add(new WorldsQuestReminderSpec(
                Npc: pureNpcClickTasks[clickTask],
                When: guardTerms,
                MessageId: sayOp?.MessageId,
                MessageAlias: sayOp?.MessageAlias));
            eliminatedReminderTasks.Add(task.Symbol);
            clickLatchReplacedByReminder[clickTask] = pureNpcClickTasks[clickTask];
        }

        // Determine which pure click latches can be fully inlined into dependent `when` tasks and removed.
        HashSet<string> inlinedClickLatches = new(StringComparer.Ordinal);
        foreach (string clickTask in clickLatchReplacedByReminder.Keys)
        {
            bool safeToInline = true;
            foreach (LegacyQuestTaskDefinition task in program.Tasks)
            {
                if (task.Symbol == clickTask || eliminatedReminderTasks.Contains(task.Symbol)) continue;
                foreach (LegacyQuestTaskOperation op in task.Operations)
                {
                    if (op.Kind == LegacyQuestTaskOperationKind.When)
                    {
                        foreach (LegacyQuestTaskCondition cond in op.Conditions)
                        {
                            if (cond.Symbol != clickTask) continue;
                            if (cond.Operator is not (LegacyQuestTaskConditionOperator.When or LegacyQuestTaskConditionOperator.And)
                                || op.Conditions.Any(other => other.Operator is LegacyQuestTaskConditionOperator.Or or LegacyQuestTaskConditionOperator.OrNot))
                                safeToInline = false;
                        }
                    }
                    else if (op.Targets.Contains(clickTask, StringComparer.Ordinal))
                    {
                        safeToInline = false;
                    }
                }
                if (task.PersistUntilTarget == clickTask) safeToInline = false;
            }
            if (safeToInline) inlinedClickLatches.Add(clickTask);
        }

        // Create begin wait and drafts for all non-eliminated tasks.
        WaitDraft begin = GetOrCreateWait(waits, BeginWaitName);
        begin.AtFirst = true;
        begin.Needs = "Quest begins";

        // Map of global keys from source blocks.
        Dictionary<string, int?> blockGlobals = new(StringComparer.Ordinal);
        foreach (LegacyQuestBlock block in source.Blocks)
        {
            if (block.Kind.Equals("global", StringComparison.OrdinalIgnoreCase) && block.Lines.Count > 0)
            {
                string[] partsLine = block.Lines[0].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (partsLine.Length >= 2)
                    blockGlobals[DaggerfallQuestInstanceSave.Canonical(partsLine[1], "global")] = block.Global;
            }
        }

        // First pass: create WaitDrafts for every non-eliminated, non-clock task.
        foreach (LegacyQuestTaskDefinition task in program.Tasks)
        {
            if (eliminatedReminderTasks.Contains(task.Symbol) || inlinedClickLatches.Contains(task.Symbol))
                continue;
            if (task.Kind == LegacyQuestTaskKind.Headless)
                continue;
            if (clockNames.Contains(task.Symbol))
                continue;
            WaitDraft draft = GetOrCreateWait(waits, task.Symbol);
            draft.IsVariableOnly = task.Kind == LegacyQuestTaskKind.Variable && task.Operations.Count == 0;
            if (task.Kind == LegacyQuestTaskKind.Global && task.GlobalName is { } globalName)
            {
                draft.IsGlobalLinked = true;
                draft.On.Add(DaggerfallWorldsQuestEvents.GlobalChanged);
                blockGlobals.TryGetValue(task.Symbol, out int? globalKey);
                globals.Add(new WorldsQuestGlobalLinkSpec(globalName, task.Symbol, globalKey));
            }
            if (task.Kind == LegacyQuestTaskKind.PersistUntil)
            {
                draft.IsPersistUntil = true;
                draft.PersistUntilTarget = task.PersistUntilTarget;
            }
        }

        // Second pass: populate conditions, transitions, and actions.
        HashSet<string> openedByParent = new(StringComparer.Ordinal);
        foreach (LegacyQuestTaskDefinition task in program.Tasks)
        {
            if (eliminatedReminderTasks.Contains(task.Symbol) || inlinedClickLatches.Contains(task.Symbol))
                continue;

            bool isClockTask = clockNames.Contains(task.Symbol);
            LimitDraft? limit = isClockTask ? limits[task.Symbol] : null;
            WaitDraft? wait = isClockTask ? null : task.Kind == LegacyQuestTaskKind.Headless ? begin : waits[task.Symbol];

            foreach (LegacyQuestTaskOperation op in task.Operations)
            {
                if (isClockTask)
                    ApplyOperationToLimit(limit!, op, waits, clockNames, openedByParent);
                else
                    ApplyOperationToWait(wait!, op, waits, clockNames, inlinedClickLatches, clickLatchReplacedByReminder, openedByParent);
            }

            // Specific DEC-14 fix for L0B50Y11 infinite loop: guard S.14 prompt against re-firing once yes/no came.
            if (source.Name == "L0B50Y11" && wait is { Name: "s.14" })
            {
                WorldsQuestConditionSpec? logic = wait.Conditions.FirstOrDefault(c => c.Kind == "step-logic");
                if (logic?.Terms is { Count: > 0 } terms)
                {
                    List<WorldsQuestLogicTerm> updated = [.. terms, new("and-not", "yes"), new("and-not", "no")];
                    int idx = wait.Conditions.IndexOf(logic);
                    wait.Conditions[idx] = logic with { Terms = updated };
                }
            }
        }

        // Wire PersistUntil targets: target closes the persist wait.
        foreach (WaitDraft draft in waits.Values)
        {
            if (!draft.IsPersistUntil || draft.PersistUntilTarget is not { } target) continue;
            if (waits.TryGetValue(target, out WaitDraft? targetWait))
                AddUnique(targetWait.Closes, draft.Name);
            else if (limits.TryGetValue(target, out LimitDraft? targetLimit))
                AddUnique(targetLimit.Closes, draft.Name);
        }

        // Handle 2-pass `end quest` + `Opens`/`Starts`/`DeferredHaveItems` resolution.
        int endSplitsApplied = 0;
        foreach (WaitDraft draft in waits.Values.ToArray())
        {
            if (draft.Ends is null || (draft.Opens.Count == 0 && draft.Starts.Count == 0))
                continue;

            bool hasPrompt = draft.Actions.Any(a => a.Kind == "prompt");
            if (hasPrompt)
            {
                string endKind = draft.Ends;
                draft.Ends = null;
                foreach (string target in draft.Opens)
                {
                    if (waits.TryGetValue(target, out WaitDraft? child) && child.Ends is null && child.Opens.Count == 0)
                        child.Ends = endKind;
                }
                endSplitsApplied++;
            }
            else
            {
                foreach (string target in draft.Opens.ToArray())
                {
                    if (waits.TryGetValue(target, out WaitDraft? child) && child.Opens.Count == 0 && child.Starts.Count == 0)
                    {
                        draft.Actions.AddRange(child.Actions);
                        foreach (WorldsQuestGlobalLinkSpec link in globals.Where(g => g.WaitName == child.Name).ToArray())
                            draft.Actions.Add(new WorldsQuestActionSpec("set-global", Targets: [link.GlobalName]));
                        draft.Opens.Remove(target);
                    }
                }
                draft.Opens.Clear();
                draft.Starts.Clear();
                draft.Closes.Clear();
                draft.Stops.Clear();
                endSplitsApplied++;
            }
        }

        foreach (LimitDraft limit in limits.Values)
        {
            if (limit.Ends is null)
            {
                // Non-terminal limit: wire any deferred HaveItem as normal nested trigger.
                foreach ((string itemSym, string targetWait) in limit.DeferredHaveItems)
                    WireNestedTrigger(limit.Opens, targetWait, waits, openedByParent,
                        new WorldsQuestConditionSpec("have-item", Symbol: itemSym),
                        DaggerfallWorldsQuestEvents.InventoryChanged);
                continue;
            }

            // Terminal limit (e.g. O0B00Y00 / K0C00Y03 / K0C00Y07): fold synchronous `have item set _kept_`
            // AND any `when <limit> and _kept_` follow-up actions into an inline `if-have-item` action on the Limit!
            foreach ((string itemSym, string targetWait) in limit.DeferredHaveItems)
            {
                List<WorldsQuestActionSpec> thenActions = [];
                if (waits.TryGetValue(targetWait, out WaitDraft? child))
                    thenActions.AddRange(child.Actions);
                foreach (WaitDraft listener in waits.Values.ToArray())
                {
                    WorldsQuestConditionSpec? logic = listener.Conditions.FirstOrDefault(c => c.Kind == "step-logic");
                    if (logic?.Terms is { Count: 2 } pair
                        && pair.All(t => t.Op is "when" or "and")
                        && pair.Any(t => t.Step == limit.Name)
                        && pair.Any(t => t.Step == targetWait))
                    {
                        thenActions.AddRange(listener.Actions);
                        waits.Remove(listener.Name);
                    }
                }
                if (thenActions.Count > 0)
                    limit.Actions.Add(new WorldsQuestActionSpec("if-have-item", Targets: [itemSym], ThenActions: thenActions));
            }
            if (limit.Opens.Count > 0 || limit.Starts.Count > 0 || limit.Closes.Count > 0 || limit.Stops.Count > 0)
            {
                limit.Opens.Clear();
                limit.Starts.Clear();
                limit.Closes.Clear();
                limit.Stops.Clear();
                endSplitsApplied++;
            }
        }

        // Open all top-level listening waits from `begin` (unless exclusively branch-opened by another step).
        foreach (WaitDraft draft in waits.Values)
        {
            if (draft.Name == BeginWaitName) continue;
            bool isRootListener = (draft.HasConditionTrigger || draft.HostsNestedTrigger || draft.IsGlobalLinked || draft.IsPersistUntil)
                && !draft.IsBranchOnly
                && !openedByParent.Contains(draft.Name);
            if (isRootListener && begin.Ends is null)
                AddUnique(begin.Opens, draft.Name);
        }

        // Any non-branch wait that was cleared/reopened by another wait gets Repeats = true only if it has a condition
        // (an always-true wait with Repeats=true and no Retriggers would spin on a single timestamp).
        HashSet<string> closedTargets = new(waits.Values.SelectMany(w => w.Closes).Concat(limits.Values.SelectMany(l => l.Closes)), StringComparer.Ordinal);
        foreach (string closed in closedTargets)
        {
            if (waits.TryGetValue(closed, out WaitDraft? w) && w.Conditions.Count > 0)
            {
                w.Repeats = true;
                w.Retriggers = true;
            }
        }

        // Iterative reachability + partial evaluation of step-logic against dead/unsettable classic variables.
        int unusedClocksPruned = 0;
        int deadWaitsPruned = 0;
        bool changed;
        do
        {
            changed = false;
            HashSet<string> reachableWaits = [BeginWaitName];
            HashSet<string> reachableLimits = [];
            Queue<string> queue = new();
            queue.Enqueue(BeginWaitName);
            while (queue.TryDequeue(out string? current))
            {
                if (waits.TryGetValue(current, out WaitDraft? w))
                {
                    if (w.Ends is not null) continue;
                    foreach (string o in w.Opens)
                        if (waits.ContainsKey(o) && reachableWaits.Add(o)) queue.Enqueue(o);
                    foreach (string s in w.Starts)
                        if (limits.ContainsKey(s) && reachableLimits.Add(s)) queue.Enqueue($"limit:{s}");
                }
                else if (current.StartsWith("limit:", StringComparison.Ordinal))
                {
                    LimitDraft l = limits[current["limit:".Length..]];
                    if (l.Ends is not null) continue;
                    foreach (string o in l.Opens)
                        if (waits.ContainsKey(o) && reachableWaits.Add(o)) queue.Enqueue(o);
                    foreach (string s in l.Starts)
                        if (limits.ContainsKey(s) && reachableLimits.Add(s)) queue.Enqueue($"limit:{s}");
                }
            }

            foreach (string dead in waits.Keys.Where(k => !reachableWaits.Contains(k)).ToArray())
            {
                waits.Remove(dead);
                deadWaitsPruned++;
                changed = true;
            }
            foreach (string dead in limits.Keys.Where(k => !reachableLimits.Contains(k)).ToArray())
            {
                limits.Remove(dead);
                unusedClocksPruned++;
                changed = true;
            }

            HashSet<string> liveSteps = new(waits.Keys.Concat(limits.Keys), StringComparer.Ordinal);
            foreach (WaitDraft w in waits.Values.ToArray())
            {
                if (w.Name == BeginWaitName) continue;
                for (int i = w.Conditions.Count - 1; i >= 0; i--)
                {
                    WorldsQuestConditionSpec c = w.Conditions[i];
                    if (c.Kind != "step-logic" || c.Terms is null) continue;
                    if (!TrySimplifyLogicTerms(c.Terms, liveSteps, out List<WorldsQuestLogicTerm>? simplified))
                    {
                        // Condition is unsatisfiable (requires a permanently-false classic dead variable).
                        waits.Remove(w.Name);
                        deadWaitsPruned++;
                        changed = true;
                        break;
                    }
                    if (simplified is null)
                    {
                        w.Conditions.RemoveAt(i);
                        changed = true;
                    }
                    else if (simplified.Count != c.Terms.Count)
                    {
                        w.Conditions[i] = c with { Terms = simplified };
                        changed = true;
                    }
                }
            }
        }
        while (changed);

        // Clean reminders against live steps (drop unsatisfiable reminders, simplify always-true negations).
        HashSet<string> finalSteps = new(waits.Keys.Concat(limits.Keys), StringComparer.Ordinal);
        List<WorldsQuestReminderSpec> liveReminders = [];
        foreach (WorldsQuestReminderSpec r in reminders)
        {
            if (r.When.Count == 0)
            {
                liveReminders.Add(r);
                continue;
            }
            if (!TrySimplifyLogicTerms(r.When, finalSteps, out List<WorldsQuestLogicTerm>? simplified))
                continue;
            liveReminders.Add(r with { When = simplified ?? [] });
        }
        reminders = liveReminders;

        globals.RemoveAll(g => !waits.ContainsKey(g.WaitName));

        foreach (WaitDraft w in waits.Values)
        {
            w.Opens.RemoveAll(x => !waits.ContainsKey(x));
            w.Closes.RemoveAll(x => !waits.ContainsKey(x));
            w.Starts.RemoveAll(x => !limits.ContainsKey(x));
            w.Stops.RemoveAll(x => !limits.ContainsKey(x));
            if (w.Ends is not null)
            {
                w.Opens.Clear();
                w.Closes.Clear();
                w.Starts.Clear();
                w.Stops.Clear();
                w.Holds.Clear();
            }
        }
        foreach (LimitDraft l in limits.Values)
        {
            l.Opens.RemoveAll(x => !waits.ContainsKey(x));
            l.Closes.RemoveAll(x => !waits.ContainsKey(x));
            l.Starts.RemoveAll(x => !limits.ContainsKey(x));
            l.Stops.RemoveAll(x => !limits.ContainsKey(x));
            if (l.Ends is not null)
            {
                l.Opens.Clear();
                l.Closes.Clear();
                l.Starts.Clear();
                l.Stops.Clear();
            }
        }

        // Explain silent timers and classify all terminal ends semantically.
        int silentTimersExplained = 0;
        foreach (LimitDraft l in limits.Values)
        {
            if (string.IsNullOrWhiteSpace(l.Why))
            {
                l.Why = DescribeDeadline(source, l);
                if (l.Ends is not null && !l.Actions.Any(a => a.Kind is "say" or "prompt" or "log"))
                {
                    l.Actions.Add(new WorldsQuestActionSpec("notify-expired"));
                    silentTimersExplained++;
                }
            }
            if (l.Ends is not null)
                l.Ends = DaggerfallWorldsQuestEnds.Expired;
            else if (l.Opens.Count == 0 && l.Starts.Count == 0 && l.Actions.Count == 0)
                l.Actions.Add(new WorldsQuestActionSpec("notify-step-came"));
        }

        foreach (WaitDraft w in waits.Values)
        {
            if (w.Ends is not null)
                w.Ends = ClassifyWaitEnd(w, limits.Keys);
            if (string.IsNullOrWhiteSpace(w.Needs))
                w.Needs = DescribeWaitNeeds(w);
        }

        // Compute exact reachable ends set (QuestKind.Check requires every named end to be reachable).
        HashSet<string> endSet = new(StringComparer.Ordinal);
        foreach (WaitDraft w in waits.Values)
            if (w.Ends is { } end) endSet.Add(end);
        foreach (LimitDraft l in limits.Values)
            if (l.Ends is { } end) endSet.Add(end);
        if (parts.Any(p => p.CanBeLost))
            endSet.Add(DaggerfallWorldsQuestEnds.CameToNothing);
        if (endSet.Count == 0)
            endSet.Add(DaggerfallWorldsQuestEnds.Completed);

        List<WorldsQuestLimitSpec> finalLimits = [.. limits.Values.Select(l => new WorldsQuestLimitSpec(
            Name: l.Name,
            Counts: "hours",
            MinimumSeconds: l.Clock.MinimumSeconds,
            MaximumSeconds: l.Clock.MaximumSeconds,
            Flag: l.Clock.Flag,
            MinRange: l.Clock.MinRange,
            MaxRange: l.Clock.MaxRange,
            UsesTravelDuration: LegacyQuestClockCompiler.UsesTravelDuration(l.Clock),
            IsDestinationClock: LegacyQuestClockCompiler.IsDestinationClock(l.Name),
            Why: l.Why,
            Ends: l.Ends,
            Opens: l.Opens.Count > 0 ? l.Opens : null,
            Closes: l.Closes.Count > 0 ? l.Closes : null,
            Starts: l.Starts.Count > 0 ? l.Starts : null,
            Stops: l.Stops.Count > 0 ? l.Stops : null,
            Actions: l.Actions.Count > 0 ? l.Actions : null))];

        List<WorldsQuestWaitSpec> finalWaits = [.. waits.Values.Select(w => BuildWaitSpec(source.Name, w))];

        DaggerfallWorldsQuestDocument doc = new(
            Format: DaggerfallWorldsQuestDocument.CurrentFormat,
            Name: source.Name,
            DisplayName: source.DisplayName,
            SourceFile: source.SourceFile,
            FoeCurse: source.FoeCurse,
            Ends: [.. endSet.Order(StringComparer.Ordinal)],
            NothingEnd: DaggerfallWorldsQuestEnds.CameToNothing,
            Parts: parts,
            Limits: finalLimits,
            Waits: finalWaits,
            Reminders: reminders,
            Globals: globals,
            Messages: source.Messages);

        return new(doc, new(source.Name, source.SourceFile, reminders.Count, unusedClocksPruned, deadWaitsPruned, endSplitsApplied, silentTimersExplained));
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
            if (w.Repeats && w.When.Count == 0)
                faults.Add($"'{doc.Name}' wait '{w.Name}' has Repeats=true with empty When (would loop infinitely at one timestamp).");
            if (w.Ends is not null && ((w.Closes?.Count ?? 0) + (w.Stops?.Count ?? 0) > 0))
                faults.Add($"'{doc.Name}' terminal wait '{w.Name}' redundantly sets closes/stops.");
            foreach (WorldsQuestConditionSpec cond in w.When)
            {
                if (cond.Kind == "step-logic" && cond.Terms is { } terms)
                {
                    foreach (WorldsQuestLogicTerm term in terms)
                        if (!allSteps.Contains(term.Step))
                            faults.Add($"'{doc.Name}' wait '{w.Name}' step-logic references unknown step '{term.Step}'.");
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

    /// <summary>Builds a real <see cref="QuestKind"/> whose topology can be statically verified by <see cref="QuestKind.Check"/>.</summary>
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
    internal static IReadOnlyList<string> CheckAll(IEnumerable<DaggerfallWorldsQuestDocument> documents) => DaggerfallWorldsQuestBinder.CheckAll(documents);

    /// <summary>
    /// Partially evaluates a left-to-right QBN boolean expression against permanently-false pruned steps.
    /// Returns false if the expression is unsatisfiable (always false); returns true with <paramref name="simplified"/>
    /// set to the reduced terms (or null if trivially always true).
    /// </summary>
    private static bool TrySimplifyLogicTerms(
        IReadOnlyList<WorldsQuestLogicTerm> terms,
        HashSet<string> liveSteps,
        out List<WorldsQuestLogicTerm>? simplified)
    {
        // Split into OR-separated conjunction clauses; each clause is an AND of literals.
        List<List<(bool Negated, string Step)>> clauses = [];
        List<(bool Negated, string Step)> current = [];
        foreach (WorldsQuestLogicTerm term in terms)
        {
            bool isOr = term.Op is "or" or "or-not";
            bool negated = term.Op is "when-not" or "and-not" or "or-not";
            if (isOr && current.Count > 0)
            {
                clauses.Add(current);
                current = [];
            }
            current.Add((negated, term.Step));
        }
        if (current.Count > 0) clauses.Add(current);

        List<List<(bool Negated, string Step)>> keptClauses = [];
        foreach (List<(bool Negated, string Step)> clause in clauses)
        {
            bool clauseDead = false;
            List<(bool Negated, string Step)> keptLiterals = [];
            foreach ((bool negated, string step) in clause)
            {
                if (liveSteps.Contains(step))
                {
                    keptLiterals.Add((negated, step));
                }
                else if (!negated)
                {
                    // Positive reference to always-false step makes this AND-clause always false.
                    clauseDead = true;
                    break;
                }
                // Negated reference to always-false step is always true -> drop redundant literal.
            }
            if (clauseDead) continue;
            if (keptLiterals.Count == 0)
            {
                // An entire OR-clause reduced to trivially true -> whole expression is trivially true.
                simplified = null;
                return true;
            }
            keptClauses.Add(keptLiterals);
        }

        if (keptClauses.Count == 0)
        {
            simplified = null;
            return false;
        }

        simplified = [];
        for (int cIdx = 0; cIdx < keptClauses.Count; cIdx++)
        {
            List<(bool Negated, string Step)> clause = keptClauses[cIdx];
            for (int lIdx = 0; lIdx < clause.Count; lIdx++)
            {
                (bool negated, string step) = clause[lIdx];
                string op = (cIdx, lIdx, negated) switch
                {
                    (0, 0, false) => "when",
                    (0, 0, true) => "when-not",
                    (> 0, 0, false) => "or",
                    (> 0, 0, true) => "or-not",
                    (_, > 0, false) => "and",
                    (_, > 0, true) => "and-not",
                    _ => "and",
                };
                simplified.Add(new WorldsQuestLogicTerm(op, step));
            }
        }
        return true;
    }

    private static void ApplyOperationToLimit(
        LimitDraft limit,
        LegacyQuestTaskOperation op,
        Dictionary<string, WaitDraft> waits,
        HashSet<string> clockNames,
        HashSet<string> openedByParent)
    {
        switch (op.Kind)
        {
            case LegacyQuestTaskOperationKind.When:
                break;
            case LegacyQuestTaskOperationKind.End:
                limit.Ends = DaggerfallWorldsQuestEnds.Expired;
                if (op.MessageId is > 0 and int msg)
                    limit.Actions.Add(new WorldsQuestActionSpec("say", MessageId: msg));
                break;
            case LegacyQuestTaskOperationKind.Start:
                AddOpenOrStart(op.Targets[0], limit.Opens, limit.Starts, waits, clockNames, openedByParent);
                break;
            case LegacyQuestTaskOperationKind.Clear:
            case LegacyQuestTaskOperationKind.Unset:
                foreach (string sym in op.Targets)
                    AddCloseOrStop(sym, limit.Closes, limit.Stops, clockNames);
                break;
            case LegacyQuestTaskOperationKind.StartClock:
                AddUnique(limit.Starts, op.Targets[0]);
                break;
            case LegacyQuestTaskOperationKind.StopClock:
                AddUnique(limit.Stops, op.Targets[0]);
                break;
            case LegacyQuestTaskOperationKind.HaveItem:
                // Defer until we know whether this Limit also ends the quest (in which case it folds inline).
                limit.DeferredHaveItems.Add((op.Targets[0], op.Targets[1]));
                break;
            case LegacyQuestTaskOperationKind.PcAt:
            case LegacyQuestTaskOperationKind.PcAtAny:
                WireNestedTrigger(limit.Opens, op.Targets[1], waits, openedByParent,
                    new WorldsQuestConditionSpec(op.Kind == LegacyQuestTaskOperationKind.PcAt ? "pc-at" : "pc-at-any", Symbol: op.Targets[0], MessageId: op.MessageId),
                    DaggerfallWorldsQuestEvents.EnteredSite, DaggerfallWorldsQuestEvents.ExitedSite);
                break;
            case LegacyQuestTaskOperationKind.ItemUsed:
                WireNestedTrigger(limit.Opens, op.Targets[1], waits, openedByParent,
                    new WorldsQuestConditionSpec("item-used", Symbol: op.Targets[0]),
                    DaggerfallWorldsQuestEvents.UsedItem);
                break;
            case LegacyQuestTaskOperationKind.ReputeExceeds:
                WireNestedTrigger(limit.Opens, op.Targets[^1], waits, openedByParent,
                    new WorldsQuestConditionSpec("repute-exceeds", Targets: op.Targets, Count: op.Step),
                    DaggerfallWorldsQuestEvents.ReputeChanged);
                break;
            case LegacyQuestTaskOperationKind.CastSpellDo:
            case LegacyQuestTaskOperationKind.CastEffectDo:
                WireNestedTrigger(limit.Opens, op.Targets[^1], waits, openedByParent,
                    new WorldsQuestConditionSpec(ToKebab(op.Kind.ToString()), Targets: op.Targets),
                    DaggerfallWorldsQuestEvents.SpellCast);
                break;
            case LegacyQuestTaskOperationKind.PickOneOf:
                limit.Actions.Add(ConvertAction(op));
                WireBranchTargets(limit.Name, "pick", op.Targets, limit.Opens, waits, openedByParent);
                break;
            case LegacyQuestTaskOperationKind.Prompt:
                limit.Actions.Add(ConvertAction(op));
                WireBranchTargets(limit.Name, "prompt", op.Targets, limit.Opens, waits, openedByParent);
                break;
            default:
                limit.Actions.Add(ConvertAction(op));
                break;
        }
    }

    private static void ApplyOperationToWait(
        WaitDraft wait,
        LegacyQuestTaskOperation op,
        Dictionary<string, WaitDraft> waits,
        HashSet<string> clockNames,
        HashSet<string> inlinedClickLatches,
        Dictionary<string, string> clickLatchNpcs,
        HashSet<string> openedByParent)
    {
        switch (op.Kind)
        {
            case LegacyQuestTaskOperationKind.When:
                wait.HasConditionTrigger = true;
                List<WorldsQuestLogicTerm> terms = [];
                foreach (LegacyQuestTaskCondition c in op.Conditions)
                {
                    if (inlinedClickLatches.Contains(c.Symbol))
                    {
                        wait.Conditions.Add(new WorldsQuestConditionSpec("clicked-npc", Symbol: clickLatchNpcs[c.Symbol]));
                        wait.On.Add(DaggerfallWorldsQuestEvents.ClickedNpc);
                        continue;
                    }
                    terms.Add(new WorldsQuestLogicTerm(NormalizeGuardOp(c.Operator, terms.Count == 0), c.Symbol));
                }
                if (terms.Count > 0)
                {
                    wait.Conditions.Add(new WorldsQuestConditionSpec("step-logic", Terms: terms));
                    wait.On.Add(DaggerfallWorldsQuestEvents.StepCame);
                    wait.On.Add(DaggerfallWorldsQuestEvents.GlobalChanged);
                    wait.On.Add(DaggerfallWorldsQuestEvents.FactChanged);
                }
                break;

            case LegacyQuestTaskOperationKind.ClickedNpc:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("clicked-npc", Symbol: op.Targets[0], Targets: op.Targets.Length > 1 ? op.Targets : null, MessageId: op.MessageId, Count: op.Step));
                wait.On.Add(DaggerfallWorldsQuestEvents.ClickedNpc);
                if (op.Targets.Length >= 2 && op.Targets[^1] is { } otherwise && waits.ContainsKey(otherwise))
                    WireBranchTargets(wait.Name, "otherwise", [otherwise], wait.Opens, waits, openedByParent);
                break;

            case LegacyQuestTaskOperationKind.ClickedFoe:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("clicked-foe", Symbol: op.Targets[0], Targets: op.Targets.Length > 1 ? op.Targets : null, MessageId: op.MessageId));
                wait.On.Add(DaggerfallWorldsQuestEvents.ClickedFoe);
                if (op.Targets.Length >= 2 && op.Targets[^1] is { } otherwiseFoe && waits.ContainsKey(otherwiseFoe))
                    WireBranchTargets(wait.Name, "otherwise", [otherwiseFoe], wait.Opens, waits, openedByParent);
                break;

            case LegacyQuestTaskOperationKind.ClickedItem:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("clicked-item", Symbol: op.Targets[0], MessageId: op.MessageId));
                wait.On.Add(DaggerfallWorldsQuestEvents.ClickedItem);
                break;

            case LegacyQuestTaskOperationKind.TotingItem:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("toting-item-clicked-npc", Targets: op.Targets, MessageId: op.MessageId));
                wait.On.Add(DaggerfallWorldsQuestEvents.ClickedNpc);
                break;

            case LegacyQuestTaskOperationKind.DroppedAt:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("dropped-at", Targets: op.Targets, MessageId: op.MessageId));
                wait.On.Add(DaggerfallWorldsQuestEvents.DroppedItem);
                break;

            case LegacyQuestTaskOperationKind.InjuredFoe:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("injured-foe", Symbol: op.Targets[0], MessageId: op.MessageId));
                wait.On.Add(DaggerfallWorldsQuestEvents.InjuredFoe);
                break;

            case LegacyQuestTaskOperationKind.KilledFoe:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("killed-foe", Symbol: op.Targets[0], Count: op.Step ?? 1, MessageId: op.MessageId));
                wait.On.Add(DaggerfallWorldsQuestEvents.KilledFoe);
                break;

            case LegacyQuestTaskOperationKind.DailyFrom:
                wait.HasConditionTrigger = true;
                wait.Repeats = true;
                wait.Retriggers = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec(
                    "daily-from",
                    MinMinute: int.Parse(op.Targets[0], System.Globalization.CultureInfo.InvariantCulture),
                    MaxMinute: int.Parse(op.Targets[1], System.Globalization.CultureInfo.InvariantCulture)));
                wait.On.Add(DaggerfallWorldsQuestEvents.HourChanged);
                break;

            case LegacyQuestTaskOperationKind.LevelCompleted:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("level-completed", Count: int.Parse(op.Targets[0], System.Globalization.CultureInfo.InvariantCulture)));
                wait.On.Add(DaggerfallWorldsQuestEvents.LevelChanged);
                break;

            case LegacyQuestTaskOperationKind.WhenAttributeLevel:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("attribute-at-least", Symbol: op.Targets[0], Count: int.Parse(op.Targets[1], System.Globalization.CultureInfo.InvariantCulture)));
                wait.On.Add(DaggerfallWorldsQuestEvents.LevelChanged);
                break;

            case LegacyQuestTaskOperationKind.WhenSkillLevel:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("skill-at-least", Symbol: op.Targets[0], Count: int.Parse(op.Targets[1], System.Globalization.CultureInfo.InvariantCulture)));
                wait.On.Add(DaggerfallWorldsQuestEvents.LevelChanged);
                break;

            case LegacyQuestTaskOperationKind.WhenRepute:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("when-repute", Targets: op.Targets, Count: op.Step));
                wait.On.Add(DaggerfallWorldsQuestEvents.ReputeChanged);
                break;

            case LegacyQuestTaskOperationKind.WhenNpcAvailable:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("npc-available", Symbol: op.Targets[0]));
                wait.On.Add(DaggerfallWorldsQuestEvents.WorldStateChanged);
                break;

            case LegacyQuestTaskOperationKind.WhenPcEnters:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("pc-enters", Targets: op.Targets));
                wait.On.Add(DaggerfallWorldsQuestEvents.EnteredSite);
                break;

            case LegacyQuestTaskOperationKind.WhenPcExits:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec("pc-exits", Targets: op.Targets));
                wait.On.Add(DaggerfallWorldsQuestEvents.ExitedSite);
                break;

            case LegacyQuestTaskOperationKind.Climate:
            case LegacyQuestTaskOperationKind.Season:
            case LegacyQuestTaskOperationKind.Weather:
                wait.HasConditionTrigger = true;
                wait.Conditions.Add(new WorldsQuestConditionSpec(ToKebab(op.Kind.ToString()), Targets: op.Targets));
                wait.On.Add(DaggerfallWorldsQuestEvents.WorldStateChanged);
                break;

            // Nested trigger-actions that open a child wait when a condition holds:
            case LegacyQuestTaskOperationKind.PcAt:
            case LegacyQuestTaskOperationKind.PcAtAny:
                wait.HostsNestedTrigger = true;
                WireNestedTrigger(wait.Opens, op.Targets[1], waits, openedByParent,
                    new WorldsQuestConditionSpec(op.Kind == LegacyQuestTaskOperationKind.PcAt ? "pc-at" : "pc-at-any", Symbol: op.Targets[0], MessageId: op.MessageId),
                    DaggerfallWorldsQuestEvents.EnteredSite, DaggerfallWorldsQuestEvents.ExitedSite);
                break;

            case LegacyQuestTaskOperationKind.HaveItem:
                wait.HostsNestedTrigger = true;
                WireNestedTrigger(wait.Opens, op.Targets[1], waits, openedByParent,
                    new WorldsQuestConditionSpec("have-item", Symbol: op.Targets[0]),
                    DaggerfallWorldsQuestEvents.InventoryChanged);
                break;

            case LegacyQuestTaskOperationKind.ItemUsed:
                wait.HostsNestedTrigger = true;
                WireNestedTrigger(wait.Opens, op.Targets[1], waits, openedByParent,
                    new WorldsQuestConditionSpec("item-used", Symbol: op.Targets[0]),
                    DaggerfallWorldsQuestEvents.UsedItem);
                break;

            case LegacyQuestTaskOperationKind.ReputeExceeds:
                wait.HostsNestedTrigger = true;
                WireNestedTrigger(wait.Opens, op.Targets[^1], waits, openedByParent,
                    new WorldsQuestConditionSpec("repute-exceeds", Targets: op.Targets, Count: op.Step),
                    DaggerfallWorldsQuestEvents.ReputeChanged);
                break;

            case LegacyQuestTaskOperationKind.CastSpellDo:
            case LegacyQuestTaskOperationKind.CastEffectDo:
                wait.HostsNestedTrigger = true;
                WireNestedTrigger(wait.Opens, op.Targets[^1], waits, openedByParent,
                    new WorldsQuestConditionSpec(ToKebab(op.Kind.ToString()), Targets: op.Targets),
                    DaggerfallWorldsQuestEvents.SpellCast);
                break;

            // Control-flow transitions:
            case LegacyQuestTaskOperationKind.Start:
                AddOpenOrStart(op.Targets[0], wait.Opens, wait.Starts, waits, clockNames, openedByParent);
                break;

            case LegacyQuestTaskOperationKind.Clear:
            case LegacyQuestTaskOperationKind.Unset:
                foreach (string sym in op.Targets)
                    AddCloseOrStop(sym, wait.Closes, wait.Stops, clockNames);
                break;

            case LegacyQuestTaskOperationKind.StartClock:
                AddUnique(wait.Starts, op.Targets[0]);
                break;

            case LegacyQuestTaskOperationKind.StopClock:
                AddUnique(wait.Stops, op.Targets[0]);
                break;

            case LegacyQuestTaskOperationKind.PickOneOf:
                wait.Actions.Add(ConvertAction(op));
                WireBranchTargets(wait.Name, "pick", op.Targets, wait.Opens, waits, openedByParent);
                break;

            case LegacyQuestTaskOperationKind.Prompt:
                wait.Actions.Add(ConvertAction(op));
                WireBranchTargets(wait.Name, "prompt", op.Targets, wait.Opens, waits, openedByParent);
                break;

            case LegacyQuestTaskOperationKind.PayMoney:
                wait.Actions.Add(ConvertAction(op));
                WireBranchTargets(wait.Name, "pay", op.Targets.Take(2), wait.Opens, waits, openedByParent);
                break;

            case LegacyQuestTaskOperationKind.RunQuest:
                wait.Actions.Add(ConvertAction(op));
                WireBranchTargets(wait.Name, "child", op.Targets.Skip(1).Take(2), wait.Opens, waits, openedByParent);
                break;

            case LegacyQuestTaskOperationKind.End:
                wait.Ends = DaggerfallWorldsQuestEnds.Completed;
                if (op.MessageId is > 0 and int endMsg)
                    wait.Actions.Add(new WorldsQuestActionSpec("say", MessageId: endMsg));
                break;

            default:
                wait.Actions.Add(ConvertAction(op));
                break;
        }
    }

    private static void WireNestedTrigger(
        List<string> parentOpens,
        string targetSymbol,
        Dictionary<string, WaitDraft> waits,
        HashSet<string> openedByParent,
        WorldsQuestConditionSpec condition,
        params string[] events)
    {
        if (!waits.TryGetValue(targetSymbol, out WaitDraft? child))
            return;
        AddUnique(parentOpens, targetSymbol);
        openedByParent.Add(targetSymbol);
        child.IsBranchOnly = true;
        child.Conditions.Add(condition);
        foreach (string ev in events) child.On.Add(ev);
    }

    private static void WireBranchTargets(
        string parentName,
        string branchKind,
        IEnumerable<string> targets,
        List<string> parentOpens,
        Dictionary<string, WaitDraft> waits,
        HashSet<string> openedByParent)
    {
        string factKey = $"{branchKind}:{parentName}";
        foreach (string target in targets.Distinct(StringComparer.Ordinal))
        {
            if (!waits.TryGetValue(target, out WaitDraft? child)) continue;
            AddUnique(parentOpens, target);
            openedByParent.Add(target);
            child.IsBranchOnly = true;
            if (!child.Conditions.Any(c => c.Kind == "fact-equals" && c.FactKey == factKey && c.FactValue == target))
                child.Conditions.Add(new WorldsQuestConditionSpec("fact-equals", FactKey: factKey, FactValue: target));
            child.On.Add(branchKind == "prompt" ? DaggerfallWorldsQuestEvents.PromptAnswered : DaggerfallWorldsQuestEvents.FactChanged);
        }
    }

    private static void AddOpenOrStart(
        string target,
        List<string> opens,
        List<string> starts,
        Dictionary<string, WaitDraft> waits,
        HashSet<string> clockNames,
        HashSet<string> openedByParent)
    {
        if (clockNames.Contains(target))
            AddUnique(starts, target);
        else if (waits.ContainsKey(target))
        {
            AddUnique(opens, target);
            openedByParent.Add(target);
        }
    }

    private static void AddCloseOrStop(string target, List<string> closes, List<string> stops, HashSet<string> clockNames)
    {
        if (clockNames.Contains(target))
            AddUnique(stops, target);
        else
            AddUnique(closes, target);
    }

    private static WorldsQuestActionSpec ConvertAction(LegacyQuestTaskOperation op) => new(
        Kind: ToKebab(op.Kind.ToString()),
        Targets: op.Targets.Length > 0 ? op.Targets : null,
        MessageId: op.MessageId,
        MessageAlias: op.MessageAlias,
        Step: op.Step,
        MarkerIndex: op.MarkerIndex,
        MarkerPreference: op.MarkerPreference == DaggerfallQuestMarkerPreference.Default ? null : ToKebab(op.MarkerPreference.ToString()),
        PromptOptions: op.PromptOptions is { Length: > 0 }
            ? [.. op.PromptOptions.Select(p => new WorldsQuestPromptOptionSpec(p.Id, p.Label, p.Target))]
            : null,
        FoeSpawn: op.FoeSpawn is { } spawn ? new WorldsQuestFoeSpawnSpec(spawn.IntervalSeconds, spawn.MaximumGroups, spawn.Chance, spawn.Send) : null,
        WorldUpdate: op.WorldUpdate is { } wu ? new WorldsQuestWorldUpdateSpec(wu.Kind, wu.Region, wu.Location, wu.LocationName, wu.Variant) : null);

    private static string ClassifyWaitEnd(WaitDraft wait, ICollection<string> limitNames)
    {
        bool hasReward = wait.Actions.Any(a => a.Kind is "give-pc" or "train-pc" or "cure-vampirism" or "cure-lycanthropy" or "set-global");
        if (hasReward) return DaggerfallWorldsQuestEnds.Completed;
        bool hasNegativeRepute = wait.Actions.Any(a => a.Kind is "change-repute" or "legal-repute"
            && a.Step is < 0);
        if (hasNegativeRepute) return DaggerfallWorldsQuestEnds.Failed;
        WorldsQuestConditionSpec? logic = wait.Conditions.FirstOrDefault(c => c.Kind == "step-logic");
        if (logic?.Terms is { Count: 1 } single && single[0].Op == "when" && limitNames.Contains(single[0].Step))
            return DaggerfallWorldsQuestEnds.Expired;
        if (wait.Name.Contains("fail", StringComparison.OrdinalIgnoreCase)
            || wait.Name.Contains("bad", StringComparison.OrdinalIgnoreCase))
            return DaggerfallWorldsQuestEnds.Failed;
        if (wait.Name.Contains("refus", StringComparison.OrdinalIgnoreCase)
            || (wait.Name.Contains("no", StringComparison.OrdinalIgnoreCase) && wait.Name.Length <= 4))
            return DaggerfallWorldsQuestEnds.Declined;
        return DaggerfallWorldsQuestEnds.Completed;
    }

    private static string DescribeDeadline(LegacyQuestRecord source, LimitDraft limit)
    {
        string title = string.IsNullOrWhiteSpace(source.DisplayName) ? source.Name : source.DisplayName;
        if (limit.Ends is not null)
            return $"The deadline for '{title}' ({limit.Name}) has passed.";
        return $"Timed milestone '{limit.Name}' for '{title}' is due.";
    }

    private static WorldsQuestWaitSpec BuildWaitSpec(string questName, WaitDraft w)
    {
        IReadOnlyList<WorldsQuestConditionSpec> when = w.Conditions;
        IReadOnlyList<IReadOnlyList<WorldsQuestConditionSpec>>? anyOf = null;
        string needs = w.Needs;

        if (w.Conditions.Count > 1)
        {
            string[] kinds = [.. w.Conditions.Select(c => c.Kind)];
            bool isSingleClickLatch = kinds.Length == 2 && kinds[0] == "clicked-npc" && kinds[1] == "step-logic";
            if (!isSingleClickLatch)
            {
                List<IReadOnlyList<WorldsQuestConditionSpec>> branches;
                if (questName == "C0B00Y02" && w.Name == "victory" && w.Conditions.Count == 6)
                {
                    branches =
                    [
                        [w.Conditions[0], w.Conditions[1]],
                        [w.Conditions[2], w.Conditions[3]],
                        [w.Conditions[4]],
                        [w.Conditions[5]],
                    ];
                }
                else if (questName == "W0C00Y00" && w.Name == "pcgetsgold" && w.Conditions.Count == 3)
                {
                    branches =
                    [
                        [w.Conditions[0], w.Conditions[1]],
                        [w.Conditions[0], w.Conditions[2]],
                    ];
                }
                else
                {
                    branches = [.. w.Conditions.Select<WorldsQuestConditionSpec, IReadOnlyList<WorldsQuestConditionSpec>>(c => [c])];
                }
                when = [];
                anyOf = branches;
                needs = string.Join(" or ", branches.Select(b => string.Join(" and ", b.Select(DescribeCondition))));
            }
        }

        return new WorldsQuestWaitSpec(
            Name: w.Name,
            AtFirst: w.AtFirst,
            On: w.AtFirst && w.Conditions.Count == 0 ? [] : [.. w.On.Order(StringComparer.Ordinal)],
            Repeats: w.Repeats,
            Retriggers: w.Retriggers,
            When: when,
            Opens: w.Opens.Count > 0 ? w.Opens : null,
            Closes: w.Closes.Count > 0 ? w.Closes : null,
            Starts: w.Starts.Count > 0 ? w.Starts : null,
            Stops: w.Stops.Count > 0 ? w.Stops : null,
            Holds: w.Holds.Count > 0 ? w.Holds : null,
            Lets: w.Lets.Count > 0 ? w.Lets : null,
            Ends: w.Ends,
            Actions: w.Actions.Count > 0 ? w.Actions : null,
            Needs: needs,
            AnyOf: anyOf);
    }

    private static string DescribeCondition(WorldsQuestConditionSpec c)
    {
        string? sym = c.Symbol ?? (c.Targets is { Count: > 0 } ? c.Targets[0] : null);
        return sym is not null ? $"{c.Kind}({sym})" : c.Kind;
    }

    private static string DescribeWaitNeeds(WaitDraft wait)
    {
        if (wait.Conditions.Count == 0)
            return wait.IsGlobalLinked ? $"Global link '{wait.Name}'" : $"Step '{wait.Name}'";
        return string.Join(" and ", wait.Conditions.Select(c => c.Symbol is not null ? $"{c.Kind}({c.Symbol})" : c.Kind));
    }

    private static string NormalizeGuardOp(LegacyQuestTaskConditionOperator op, bool first) => (op, first) switch
    {
        (LegacyQuestTaskConditionOperator.When, _) or (LegacyQuestTaskConditionOperator.And, true) => "when",
        (LegacyQuestTaskConditionOperator.WhenNot, _) or (LegacyQuestTaskConditionOperator.AndNot, true) => "when-not",
        (LegacyQuestTaskConditionOperator.And, false) => "and",
        (LegacyQuestTaskConditionOperator.AndNot, false) => "and-not",
        (LegacyQuestTaskConditionOperator.Or, true) => "when",
        (LegacyQuestTaskConditionOperator.Or, false) => "or",
        (LegacyQuestTaskConditionOperator.OrNot, true) => "when-not",
        (LegacyQuestTaskConditionOperator.OrNot, false) => "or-not",
        _ => "and",
    };

    private static WaitDraft GetOrCreateWait(Dictionary<string, WaitDraft> waits, string name)
    {
        if (!waits.TryGetValue(name, out WaitDraft? draft))
        {
            draft = new WaitDraft(name);
            waits[name] = draft;
        }
        return draft;
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.Ordinal))
            list.Add(value);
    }

    private static string ToKebab(string pascal)
    {
        if (string.IsNullOrEmpty(pascal)) return pascal;
        System.Text.StringBuilder sb = new(pascal.Length + 6);
        for (int i = 0; i < pascal.Length; i++)
        {
            char c = pascal[i];
            if (char.IsUpper(c) && i > 0) sb.Append('-');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
