using System.Globalization;
using System.Text.RegularExpressions;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace Daggerfall.Source.Tool.QuestConversion;

internal static partial class LegacyQuestTaskCompiler
{
    private static readonly Regex ReservePlace = Header(@"^create\s+npc\s+at\s+(?<place>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex PlaceActor = Header(@"^place\s+(?<kind>foe|npc)\s+(?<symbol>[a-zA-Z0-9_.-]+)\s+at\s+(?<place>[a-zA-Z0-9_.-]+)(?:\s+marker\s+(?<marker>\d+))?$");
    private static readonly Regex PlaceItem = Header(@"^place\s+item\s+(?<symbol>[a-zA-Z0-9_.-]+)\s+at\s+(?<place>[a-zA-Z0-9_.-]+)(?:\s+(?:(?<markerKind>marker|questmarker)\s+(?<marker>\d+)|(?<any>anymarker)))?$");
    private static readonly Regex GetItem = Header(@"^get\s+item\s+(?<symbol>[a-zA-Z0-9_.-]+)(?:\s+from\s+[a-zA-Z0-9_.-]+)?(?:\s+saying\s+(?<message>\d+))?$");
    private static readonly Regex TakeItem = Header(@"^take\s+(?<symbol>[a-zA-Z0-9_.-]+)\s+from\s+pc(?:\s+saying\s+(?<message>\d+))?$");
    private static readonly Regex HaveItem = Header(@"^have\s+(?<symbol>[a-zA-Z0-9_.-]+)\s+set\s+(?<task>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex Permanent = Header(@"^make\s+(?<symbol>[a-zA-Z0-9_.-]+)\s+permanent$");
    private static readonly Regex StandardHeader = Header("^(?<symbol>[a-zA-Z0-9_.]+)\\s+task:$");
    private static readonly Regex VariableHeader = Header("^variable\\s+(?<symbol>[a-zA-Z0-9_.]+)$");
    private static readonly Regex PersistHeader = Header("^until\\s+(?<symbol>[a-zA-Z0-9_.]+)\\s+performed:$");
    private static readonly Regex GlobalHeader = Header("^(?<global>[a-zA-Z0-9_.]+)\\s+(?<symbol>[a-zA-Z0-9_.]+)$");
    private static readonly Regex Start = Header("^(?:start\\s+task|setvar)\\s+(?<symbol>[a-zA-Z0-9_.]+)$");
    private static readonly Regex InjuredFoe = Header(@"^injured\s+(?<symbol>[a-zA-Z0-9_.-]+)(?:\s+saying\s+(?<message>\d+))?$");
    private static readonly Regex KilledFoe = Header(@"^killed\s+(?:(?<count>\d+)\s+)?(?<symbol>[a-zA-Z0-9_.-]+)(?:\s+saying\s+(?<message>\d+))?$");
    // `dismiss foe` is WorldRpg's: it retires the foe's live actors as `remove foe` does, but leaves the foe free to be
    // created again, as an apparition that fades at dawn and returns the next night.
    private static readonly Regex CommandFoe = Header(@"^(?<verb>kill|remove|dismiss)\s+foe\s+(?<symbol>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex Questor = Header("^(?<verb>add|drop)\\s+(?<symbol>[a-zA-Z0-9_.-]+)\\s+as\\s+questor$");
    private static readonly Regex Face = Header("^(?<verb>add|drop)\\s+(?<foe>foe\\s+)?(?<symbol>[a-zA-Z0-9_.-]+)\\s+face(?:\\s+saying\\s+(?<message>[0-9]+))?$");
    private static readonly Regex Mute = Header("^mute\\s+npc\\s+(?<symbol>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex Clear = Header("^clear\\s+(?<symbols>[a-zA-Z0-9_.]+(?:\\s+[a-zA-Z0-9_.]+)*)$");
    private static readonly Regex Unset = Header("^unset\\s+(?<symbols>[a-zA-Z0-9_.]+(?:\\s+[a-zA-Z0-9_.]+)*)$");
    private static readonly Regex End = Header("^end\\s+quest(?:\\s+saying\\s+(?<message>\\d+))?$");
    private static readonly Regex PickOneOf = Header("^pick\\s+one\\s+of\\s+(?<targets>[a-zA-Z0-9_.]+(?:\\s+[a-zA-Z0-9_.]+)+)$");
    private static readonly Regex RunQuest = Header("^run\\s+quest\\s+(?<quest>[a-zA-Z0-9_.]+)\\s+then\\s+(?<success>[a-zA-Z0-9_.]+)\\s+or\\s+(?<failure>[a-zA-Z0-9_.]+)$");
    private static readonly Regex StartQuest = Header("^start\\s+quest\\s+(?:(?<first>\\d+)\\s+(?<second>\\d+)|(?<quest>[a-zA-Z0-9_.]+))$");
    private static readonly Regex LevelCompleted = Header("^level\\s+(?<minimum>\\d+)\\s+completed$");
    private static readonly Regex WhenAttributeLevel = Header("^when\\s+attribute\\s+(?<attribute>\\w+)\\s+is\\s+at\\s+least\\s+(?<minimum>\\d+)$");
    private static readonly Regex WhenSkillLevel = Header("^when\\s+skill\\s+(?<skill>\\w+)\\s+is\\s+at\\s+least\\s+(?<minimum>\\d+)$");
    private static readonly Regex TrainPc = Header("^train\\s+pc\\s+(?<skill>\\w+)$");
    private static readonly Regex Journal = Header("^log\\s+(?<message>\\d+)\\s+(?:step\\s+)?(?<step>\\d+)$");
    private static readonly Regex JournalNote = Header(@"^journal\s+note\s+(?<message>\d+)$");
    private static readonly Regex Say = Header(@"^say\s+(?<message>[a-zA-Z0-9_.]+)$");
    private static readonly Regex RemoveJournal = Header("^remove\\s+log\\s+step\\s+(?<step>\\d+)$");
    private static readonly Regex Rumor = Header("^rumor\\s+mill\\s+(?<message>\\d+)$");
    private static string ButtonLabel(int id) => id switch
    {
        0 => "Accept", 1 => "Reject", 2 => "Cancel", 3 => "Yes", 4 => "No", 5 => "OK", 6 => "Male", 7 => "Female",
        8 => "Add", 9 => "Delete", 10 => "Edit", 11 => "Counter", 12 => "12 months", 13 => "36 months", 14 => "Copy",
        15 => "Guilty", 16 => "Not guilty", 17 => "Debate", 18 => "Lie", 19 => "Anchor", 20 => "Teleport",
        _ => throw new ArgumentException($"Quest prompt button {id} requires its source label."),
    };
    private static readonly Regex PromptMulti = Header(@"^promptmulti\s+(?<message>\d+)(?<options>(?:\s+\d+(?::[a-zA-Z0-9]+)?\s+[a-zA-Z0-9_.]+){2,4})$");
    private static readonly Regex PromptOption = Header(@"(?<id>\d+)(?::(?<label>[a-zA-Z0-9]+))?\s+(?<target>[a-zA-Z0-9_.]+)");
    private static readonly Regex Prompt = Header("^prompt\\s+(?<message>[a-zA-Z0-9.]+)\\s+yes\\s+(?<yes>[a-zA-Z0-9_.]+)\\s+no\\s+(?<no>[a-zA-Z0-9_.]+)$");
    private static readonly Regex Timer = Header("^(?<start>start)\\s+timer\\s+(?<symbol>[a-zA-Z0-9_.-]+)$|^stop\\s+timer\\s+(?<stop>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex Daily = Header("^daily\\s+from\\s+(?<fromHour>\\d+):(?<fromMinute>\\d+)\\s+to\\s+(?<toHour>\\d+):(?<toMinute>\\d+)$");
    private static readonly Regex WhenTerm = new("(?<operator>when not|when|and not|and|or not|or)\\s+(?<symbol>[a-zA-Z0-9_.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static LegacyQuestTaskProgram Compile(LegacyQuestRecord source)
    {
        ArgumentNullException.ThrowIfNull(source);
        List<LegacyQuestTaskDefinition> tasks = [];
        foreach (LegacyQuestBlock block in source.Blocks)
        {
            if (block.Lines.Count == 0 || !IsTaskBlock(block.Kind)) continue;
            tasks.Add(CompileBlock(block, source.SourceFile));
        }

        HashSet<string> symbols = new(StringComparer.Ordinal);
        foreach (LegacyQuestTaskDefinition task in tasks)
            if (!symbols.Add(task.Symbol)) throw new ArgumentException($"Quest source '{source.SourceFile}' declares task '{task.Symbol}' more than once.");
        return new(tasks);
    }

    /// <summary>Assesses executable task bodies using the same compiler and operation kinds the runner advances.</summary>
    internal static IReadOnlyList<DaggerfallQuestDiagnosticDefinition> Assess(LegacyQuestRecord source)
    {
        try
        {
            LegacyQuestTaskProgram program = Compile(source);
            return [.. program.Tasks.SelectMany(task => task.Operations)
                .Where(operation => operation.Kind == LegacyQuestTaskOperationKind.Unsupported)
                .Select(operation => new DaggerfallQuestDiagnosticDefinition(operation.SourceLine, operation.Source, "No current quest task runner operation supports this action."))];
        }
        catch (ArgumentException exception)
        {
            return [new DaggerfallQuestDiagnosticDefinition(1, source.SourceFile, exception.Message)];
        }
    }

    private static bool IsTaskBlock(string kind) => kind.Equals("headless", StringComparison.OrdinalIgnoreCase)
        || kind.Equals("task", StringComparison.OrdinalIgnoreCase)
        || kind.Equals("variable", StringComparison.OrdinalIgnoreCase)
        || kind.Equals("global", StringComparison.OrdinalIgnoreCase);

    // The product explicitly excludes these two unknown classic commands. Preserve them in source and
    // publication diagnostics; do not manufacture a successful runner operation for it.
    internal static bool IsExcludedSourceAction(string sourceFile, string line) =>
        (sourceFile, line.Trim()) is ("S0000007.txt", "location _tavern_ 100 27000") or ("B0B71Y03.txt", "_0x3c_ 19");

    private static LegacyQuestTaskDefinition CompileBlock(LegacyQuestBlock block, string sourceFile)
    {
        string header = Trim(block.Lines[0]);
        LegacyQuestTaskKind kind;
        string symbol;
        string? target = null;
        string? global = null;
        int start;
        if (block.Kind.Equals("headless", StringComparison.OrdinalIgnoreCase))
        {
            kind = LegacyQuestTaskKind.Headless;
            symbol = $"headless.{block.FirstLine}";
            start = 0;
        }
        else if (PersistHeader.Match(header) is { Success: true } persist)
        {
            kind = LegacyQuestTaskKind.PersistUntil;
            symbol = $"persist.{block.FirstLine}";
            target = Canonical(persist.Groups["symbol"].Value);
            start = 1;
        }
        else if (block.Kind.Equals("variable", StringComparison.OrdinalIgnoreCase) && VariableHeader.Match(header) is { Success: true } variable)
        {
            kind = LegacyQuestTaskKind.Variable;
            symbol = Canonical(variable.Groups["symbol"].Value);
            start = 1;
        }
        else if (block.Kind.Equals("global", StringComparison.OrdinalIgnoreCase) && GlobalHeader.Match(header) is { Success: true } globalHeader)
        {
            kind = LegacyQuestTaskKind.Global;
            global = globalHeader.Groups["global"].Value;
            symbol = Canonical(globalHeader.Groups["symbol"].Value);
            start = 1;
        }
        else if (StandardHeader.Match(header) is { Success: true } standard)
        {
            kind = LegacyQuestTaskKind.Standard;
            symbol = Canonical(standard.Groups["symbol"].Value);
            start = 1;
        }
        else
        {
            throw new ArgumentException($"Quest task block at source line {block.FirstLine} has an unsupported header '{header}'.");
        }

        List<LegacyQuestTaskOperation> operations = [];
        for (int offset = start; offset < block.Lines.Count; offset++)
        {
            string line = Trim(block.Lines[offset]);
            if (line.Length == 0) continue;
            if (IsExcludedSourceAction(sourceFile, line)) continue;
            operations.Add(CompileOperation(line, checked(block.FirstLine + offset)));
        }
        return new(symbol, kind, target, global, operations);
    }

    private static LegacyQuestTaskOperation CompileOperation(string line, int sourceLine)
    {
        if (CompileSocial(line, sourceLine) is { } social) return social;
        if (CompileDialogueLink(line, sourceLine) is { } dialogue) return dialogue;
        if (CompileWorldAction(line, sourceLine) is { } worldAction) return worldAction;
        if (CompileItemInteraction(line, sourceLine) is { } interaction) return interaction;
        if (CompileReward(line, sourceLine) is { } reward) return reward;
        if (CompileFoeRelations(line, sourceLine) is { } relation) return relation;
        if (CompileSpawning(line, sourceLine) is { } spawning) return spawning;
        if (CompileNpcLifecycle(line, sourceLine) is { } npcLifecycle) return npcLifecycle;
        if (CompileActorClick(line, sourceLine) is { } click) return click;
        if (CompileWorldTrigger(line, sourceLine) is { } worldTrigger) return worldTrigger;
        if (ReservePlace.Match(line) is { Success: true } reserve)
            return new(LegacyQuestTaskOperationKind.ReservePlace, sourceLine, line, [Canonical(reserve.Groups["place"].Value)], [], null);
        foreach (var pattern in new[] { PlaceActor, PlaceItem })
            if (pattern.Match(line) is { Success: true } placement)
            {
                var kind = pattern == PlaceItem ? LegacyQuestTaskOperationKind.PlaceItem
                    : placement.Groups["kind"].Value.Equals("foe", StringComparison.OrdinalIgnoreCase) ? LegacyQuestTaskOperationKind.PlaceFoe : LegacyQuestTaskOperationKind.PlaceNpc;
                int? marker = placement.Groups["marker"].Success ? Step(placement.Groups["marker"].Value, sourceLine) : null;
                var preference = placement.Groups["any"].Success ? DaggerfallQuestMarkerPreference.Any
                    : placement.Groups["markerKind"].Value.Equals("questmarker", StringComparison.OrdinalIgnoreCase) ? DaggerfallQuestMarkerPreference.QuestSpawn : DaggerfallQuestMarkerPreference.Default;
                return new(kind, sourceLine, line, [Canonical(placement.Groups["symbol"].Value), Canonical(placement.Groups["place"].Value)], [], null,
                    MarkerIndex: marker, MarkerPreference: preference);
            }
        foreach (var (pattern, kind) in new[] { (GetItem, LegacyQuestTaskOperationKind.GetItem), (TakeItem, LegacyQuestTaskOperationKind.TakeItem), (Permanent, LegacyQuestTaskOperationKind.MakePermanent) })
            if (pattern.Match(line) is { Success: true } item)
                return new(kind, sourceLine, line, [Canonical(item.Groups["symbol"].Value)], [], item.Groups["message"].Success ? Message(item.Groups["message"].Value) : null);
        if (CommandFoe.Match(line) is { Success: true } commandFoe)
            return new(commandFoe.Groups["verb"].Value.ToLowerInvariant() switch
                {
                    "kill" => LegacyQuestTaskOperationKind.KillFoe,
                    "remove" => LegacyQuestTaskOperationKind.RemoveFoe,
                    _ => LegacyQuestTaskOperationKind.DismissFoe,
                },
                sourceLine, line, [Canonical(commandFoe.Groups["symbol"].Value)], [], null);
        if (InjuredFoe.Match(line) is { Success: true } injuredFoe)
            return new(LegacyQuestTaskOperationKind.InjuredFoe, sourceLine, line, [Canonical(injuredFoe.Groups["symbol"].Value)], [], injuredFoe.Groups["message"].Success ? Message(injuredFoe.Groups["message"].Value) : null);
        if (KilledFoe.Match(line) is { Success: true } killedFoe && (!killedFoe.Groups["message"].Success || killedFoe.Groups["count"].Success))
            return new(LegacyQuestTaskOperationKind.KilledFoe, sourceLine, line, [Canonical(killedFoe.Groups["symbol"].Value)], [], killedFoe.Groups["message"].Success ? Message(killedFoe.Groups["message"].Value) : null,
                Step: killedFoe.Groups["count"].Success ? Math.Max(1, Step(killedFoe.Groups["count"].Value, sourceLine)) : 1);
        if (Questor.Match(line) is { Success: true } questor)
            return new(questor.Groups["verb"].Value.Equals("add", StringComparison.OrdinalIgnoreCase) ? LegacyQuestTaskOperationKind.AddQuestor : LegacyQuestTaskOperationKind.DropQuestor,
                sourceLine, line, [Canonical(questor.Groups["symbol"].Value)], [], null);
        if (Face.Match(line) is { Success: true } face && (face.Groups["verb"].Value.Equals("add", StringComparison.OrdinalIgnoreCase) || !face.Groups["message"].Success))
            return new(face.Groups["verb"].Value.Equals("add", StringComparison.OrdinalIgnoreCase) ? LegacyQuestTaskOperationKind.AddFace : LegacyQuestTaskOperationKind.DropFace,
                sourceLine, line, [Canonical(face.Groups["symbol"].Value), face.Groups["foe"].Success ? "foe" : "person"], [], face.Groups["message"].Success ? Message(face.Groups["message"].Value) : null);
        if (Mute.Match(line) is { Success: true } mute)
            return new(LegacyQuestTaskOperationKind.MuteNpc, sourceLine, line, [Canonical(mute.Groups["symbol"].Value)], [], null);
        if (HaveItem.Match(line) is { Success: true } have)
            return new(LegacyQuestTaskOperationKind.HaveItem, sourceLine, line, [Canonical(have.Groups["symbol"].Value), Canonical(have.Groups["task"].Value)], [], null);
        if (LevelCompleted.Match(line) is { Success: true } level)
            return new(LegacyQuestTaskOperationKind.LevelCompleted, sourceLine, line, [level.Groups["minimum"].Value], [], null);
        if (WhenAttributeLevel.Match(line) is { Success: true } attribute)
            return new(LegacyQuestTaskOperationKind.WhenAttributeLevel, sourceLine, line, [attribute.Groups["attribute"].Value, attribute.Groups["minimum"].Value], [], null);
        if (WhenSkillLevel.Match(line) is { Success: true } skill)
            return new(LegacyQuestTaskOperationKind.WhenSkillLevel, sourceLine, line, [skill.Groups["skill"].Value, skill.Groups["minimum"].Value], [], null);
        if (TryCompileWhen(line, sourceLine, out LegacyQuestTaskOperation? condition)) return condition!;
        if (Start.Match(line) is { Success: true } start)
            return new(LegacyQuestTaskOperationKind.Start, sourceLine, line, [Canonical(start.Groups["symbol"].Value)], [], null);
        if (Clear.Match(line) is { Success: true } clear)
            return new(LegacyQuestTaskOperationKind.Clear, sourceLine, line, Symbols(clear.Groups["symbols"].Value), [], null);
        if (Unset.Match(line) is { Success: true } unset)
            return new(LegacyQuestTaskOperationKind.Unset, sourceLine, line, Symbols(unset.Groups["symbols"].Value), [], null);
        if (Timer.Match(line) is { Success: true } timer)
            return new(timer.Groups["start"].Success ? LegacyQuestTaskOperationKind.StartClock : LegacyQuestTaskOperationKind.StopClock, sourceLine, line, [Canonical(timer.Groups["start"].Success ? timer.Groups["symbol"].Value : timer.Groups["stop"].Value)], [], null);
        if (Daily.Match(line) is { Success: true } daily)
            return new(LegacyQuestTaskOperationKind.DailyFrom, sourceLine, line,
                [DailyMinute(daily.Groups["fromHour"].Value, daily.Groups["fromMinute"].Value, sourceLine).ToString(System.Globalization.CultureInfo.InvariantCulture),
                 DailyMinute(daily.Groups["toHour"].Value, daily.Groups["toMinute"].Value, sourceLine).ToString(System.Globalization.CultureInfo.InvariantCulture)], [], null);
        if (Journal.Match(line) is { Success: true } journal)
            return new(LegacyQuestTaskOperationKind.Journal, sourceLine, line, [], [], Message(journal.Groups["message"].Value), Step(journal.Groups["step"].Value, sourceLine));
        if (RemoveJournal.Match(line) is { Success: true } removeJournal)
            return new(LegacyQuestTaskOperationKind.RemoveJournal, sourceLine, line, [], [], null, Step(removeJournal.Groups["step"].Value, sourceLine));
        if (JournalNote.Match(line) is { Success: true } note)
            return new(LegacyQuestTaskOperationKind.JournalNote, sourceLine, line, [], [], Message(note.Groups["message"].Value));
        if (Say.Match(line) is { Success: true } say)
        {
            string token = say.Groups["message"].Value;
            int? message = int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int parsed) ? Message(token) : null;
            return new(LegacyQuestTaskOperationKind.Say, sourceLine, line, [], [], message, MessageAlias: message is null ? token : null);
        }
        if (Rumor.Match(line) is { Success: true } rumor)
            return new(LegacyQuestTaskOperationKind.Rumor, sourceLine, line, [], [], Message(rumor.Groups["message"].Value));
        if (PickOneOf.Match(line) is { Success: true } pick)
            return new(LegacyQuestTaskOperationKind.PickOneOf, sourceLine, line, Symbols(pick.Groups["targets"].Value), [], null);
        if (RunQuest.Match(line) is { Success: true } run)
            return new(LegacyQuestTaskOperationKind.RunQuest, sourceLine, line,
                [run.Groups["quest"].Value, Canonical(run.Groups["success"].Value), Canonical(run.Groups["failure"].Value)], [], null);
        if (line.Equals("cure vampirism", StringComparison.OrdinalIgnoreCase))
            return new(LegacyQuestTaskOperationKind.CureVampirism, sourceLine, line, [], [], null);
        if (line.Equals("cure lycanthropy", StringComparison.OrdinalIgnoreCase))
            return new(LegacyQuestTaskOperationKind.CureLycanthropy, sourceLine, line, [], [], null);
        if (Regex.Match(line, @"^make\s+pc\s+ill\s+with\s+([a-zA-Z0-9_.']+)(?:\s+saying\s+(\d+))?$", RegexOptions.IgnoreCase) is { Success: true } disease)
            return new(LegacyQuestTaskOperationKind.MakePcDiseased, sourceLine, line, [disease.Groups[1].Value], [],
                disease.Groups[2].Success ? Step(disease.Groups[2].Value, sourceLine) : null);
        if (Regex.Match(line, @"^cure\s+([a-zA-Z0-9_.']+)$", RegexOptions.IgnoreCase) is { Success: true } cure)
            return new(LegacyQuestTaskOperationKind.CurePcDisease, sourceLine, line, [cure.Groups[1].Value], [], null);
        if (CompileMagic(line, sourceLine) is { } magic) return magic;
        if (CompileEnvironment(line, sourceLine) is { } environment) return environment;
        if (StartQuest.Match(line) is { Success: true } startQuest)
        {
            string target = startQuest.Groups["quest"].Success
                ? startQuest.Groups["quest"].Value
                : $"S{int.Parse(startQuest.Groups["first"].Value, System.Globalization.CultureInfo.InvariantCulture):0000000}";
            return new(LegacyQuestTaskOperationKind.StartQuest, sourceLine, line, [target], [], null);
        }
        if (TrainPc.Match(line) is { Success: true } train)
            return new(LegacyQuestTaskOperationKind.TrainPc, sourceLine, line, [train.Groups["skill"].Value], [], null);
        if (PromptMulti.Match(line) is { Success: true } multi)
        {
            DaggerfallQuestPromptOption[] options = [.. PromptOption.Matches(multi.Groups["options"].Value).Select(match =>
            {
                int id = int.Parse(match.Groups["id"].Value, System.Globalization.CultureInfo.InvariantCulture);
                string label = id <= 20 ? ButtonLabel(id) : match.Groups["label"].Success ? match.Groups["label"].Value : ButtonLabel(id);
                return new DaggerfallQuestPromptOption(id, label, Canonical(match.Groups["target"].Value));
            })];
            if (options.Select(option => option.Id).Distinct().Count() != options.Length)
                throw new ArgumentException($"Quest prompt at line {sourceLine} repeats a choice id.");
            return new(LegacyQuestTaskOperationKind.Prompt, sourceLine, line, options.Select(option => option.Target).ToArray(), [],
                Message(multi.Groups["message"].Value), PromptOptions: options);
        }
        if (Prompt.Match(line) is { Success: true } prompt)
        {
            string token = prompt.Groups["message"].Value;
            int? message = int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int parsed) && parsed > 0 ? parsed : null;
            return new(LegacyQuestTaskOperationKind.Prompt, sourceLine, line,
                [Canonical(prompt.Groups["yes"].Value), Canonical(prompt.Groups["no"].Value)], [], message, null, message is null ? token : null);
        }
        if (End.Match(line) is { Success: true } end)
        {
            int? message = end.Groups["message"].Success ? int.Parse(end.Groups["message"].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
            return new(LegacyQuestTaskOperationKind.End, sourceLine, line, [], [], message == 0 ? null : message);
        }
        return new(LegacyQuestTaskOperationKind.Unsupported, sourceLine, line, [], [], null);
    }

    private static bool TryCompileWhen(string line, int sourceLine, out LegacyQuestTaskOperation? operation)
    {
        MatchCollection matches = WhenTerm.Matches(line);
        bool hasUnexpectedText = matches.Count == 0 || matches[0].Index != 0 || matches[^1].Index + matches[^1].Length != line.Length;
        for (int index = 1; !hasUnexpectedText && index < matches.Count; index++)
        {
            int gapStart = matches[index - 1].Index + matches[index - 1].Length;
            hasUnexpectedText = !string.IsNullOrWhiteSpace(line[gapStart..matches[index].Index]);
        }
        if (hasUnexpectedText)
        {
            operation = null;
            return false;
        }
        if (!matches[0].Groups["operator"].Value.StartsWith("when", StringComparison.OrdinalIgnoreCase))
        {
            operation = null;
            return false;
        }
        LegacyQuestTaskCondition[] conditions = [.. matches.Select(match => new LegacyQuestTaskCondition(ParseOperator(match.Groups["operator"].Value), Canonical(match.Groups["symbol"].Value)))];
        operation = new(LegacyQuestTaskOperationKind.When, sourceLine, line, [], conditions, null);
        return true;
    }

    private static LegacyQuestTaskConditionOperator ParseOperator(string value) => value.ToLowerInvariant() switch
    {
        "when" => LegacyQuestTaskConditionOperator.When,
        "when not" => LegacyQuestTaskConditionOperator.WhenNot,
        "and" => LegacyQuestTaskConditionOperator.And,
        "and not" => LegacyQuestTaskConditionOperator.AndNot,
        "or" => LegacyQuestTaskConditionOperator.Or,
        "or not" => LegacyQuestTaskConditionOperator.OrNot,
        _ => throw new ArgumentException($"Quest task condition names unsupported operator '{value}'."),
    };

    private static string[] Symbols(string value) => [.. value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Canonical)];
    private static int DailyMinute(string hourText, string minuteText, int sourceLine)
    {
        int hour = int.Parse(hourText, System.Globalization.CultureInfo.InvariantCulture);
        int minute = int.Parse(minuteText, System.Globalization.CultureInfo.InvariantCulture);
        if (hour >= WorldRpg.Rulesets.Daggerfall.World.DaggerfallCalendar.HoursPerDay || minute >= WorldRpg.Rulesets.Daggerfall.World.DaggerfallCalendar.MinutesPerHour)
            throw new ArgumentException($"Quest daily window at source line {sourceLine} has an invalid hour or minute.");
        return (hour * WorldRpg.Rulesets.Daggerfall.World.DaggerfallCalendar.MinutesPerHour) + minute;
    }
    private static int Message(string value) => int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int message) && message > 0
        ? message : throw new ArgumentException($"Quest message at source line has invalid id '{value}'.");
    private static int Step(string value, int sourceLine) => int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int step) && step >= 0
        ? step : throw new ArgumentException($"Quest journal operation at source line {sourceLine} has invalid step '{value}'.");
    private static string Canonical(string value) => DaggerfallQuestInstanceSave.Canonical(value, "quest task");
    private static string Trim(string value) => value.Trim();
    private static Regex Header(string expression) => new(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

/// <summary>Runs only the retained source-order task transitions over one mutable active quest instance.</summary>
