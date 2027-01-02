using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>
/// Canonical finite vocabulary of <c>RustyWorlds.Questing.Quests.Tell</c> event names emitted by Daggerfall's
/// quest bindings. Every converted <c>worlds-quest.v1</c> wait and part <c>On</c> filter must belong to this set,
/// and <c>QuestKind.Check</c> verifies the whole corpus against it.
/// </summary>
internal static class DaggerfallWorldsQuestEvents
{
    internal const string ClickedNpc = "clicked-npc";
    internal const string ClickedItem = "clicked-item";
    internal const string ClickedFoe = "clicked-foe";
    internal const string UsedItem = "used-item";
    internal const string DroppedItem = "dropped-item";
    internal const string InventoryChanged = "inventory-changed";
    internal const string InjuredFoe = "injured-foe";
    internal const string KilledFoe = "killed-foe";
    internal const string EnteredSite = "entered-site";
    internal const string ExitedSite = "exited-site";
    internal const string PromptAnswered = "prompt-answered";
    internal const string GlobalChanged = "global-changed";
    internal const string ReputeChanged = "repute-changed";
    internal const string LevelChanged = "level-changed";
    internal const string SpellCast = "spell-cast";
    internal const string ChildEnded = "child-ended";
    internal const string ActorDied = "actor-died";
    internal const string ItemLost = "item-lost";
    internal const string HourChanged = "hour-changed";
    internal const string StepCame = "step-came";
    internal const string FactChanged = "fact-changed";
    internal const string WorldStateChanged = "world-state-changed";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        ClickedNpc,
        ClickedItem,
        ClickedFoe,
        UsedItem,
        DroppedItem,
        InventoryChanged,
        InjuredFoe,
        KilledFoe,
        EnteredSite,
        ExitedSite,
        PromptAnswered,
        GlobalChanged,
        ReputeChanged,
        LevelChanged,
        SpellCast,
        ChildEnded,
        ActorDied,
        ItemLost,
        HourChanged,
        StepCame,
        FactChanged,
        WorldStateChanged,
    };
}

/// <summary>Canonical named quest endings across Daggerfall's converted Worlds quest corpus.</summary>
internal static class DaggerfallWorldsQuestEnds
{
    internal const string Completed = "completed";
    internal const string Expired = "expired";
    internal const string Failed = "failed";
    internal const string Declined = "declined";
    internal const string CameToNothing = "came-to-nothing";
}

/// <summary>
/// A native declarative Rusty Worlds quest (<c>worlds-quest.v1</c>) converted from classic Daggerfall quest data.
/// Contains zero <c>.QBN</c> task-loop syntax; compiles directly into <c>RustyWorlds.Questing.QuestKind</c>.
/// </summary>
internal sealed record DaggerfallWorldsQuestDocument(
    string Format,
    string Name,
    string DisplayName,
    string SourceFile,
    string? FoeCurse,
    IReadOnlyList<string> Ends,
    string NothingEnd,
    IReadOnlyList<WorldsQuestPartSpec> Parts,
    IReadOnlyList<WorldsQuestLimitSpec> Limits,
    IReadOnlyList<WorldsQuestWaitSpec> Waits,
    IReadOnlyList<WorldsQuestReminderSpec> Reminders,
    IReadOnlyList<WorldsQuestGlobalLinkSpec> Globals,
    IReadOnlyList<DaggerfallQuestMessageDefinition> Messages)
{
    internal const string CurrentFormat = "worlds-quest.v1";
}

/// <summary>A person, place, item, or foe held by a quest (<c>RustyWorlds.Questing.QuestPart</c>).</summary>
internal sealed record WorldsQuestPartSpec(
    string Name,
    string Kind,
    bool AtFirst,
    bool Shared,
    bool MayLack,
    bool CanBeLost,
    IReadOnlyList<string> On,
    string SourceSpelling,
    string? Target = null,
    string? PlaceScope = null,
    IReadOnlyList<string>? Parameters = null,
    DaggerfallQuestFoeOptions? Foe = null,
    DaggerfallQuestItemOptions? Item = null,
    DaggerfallQuestPersonOptions? Person = null,
    IReadOnlyList<string>? Sites = null);

/// <summary>A quest deadline or timed milestone (<c>RustyWorlds.Questing.Limit</c>).</summary>
internal sealed record WorldsQuestLimitSpec(
    string Name,
    string Counts,
    long MinimumSeconds,
    long MaximumSeconds,
    int Flag,
    int MinRange,
    int MaxRange,
    bool UsesTravelDuration,
    bool IsDestinationClock,
    string Why,
    string? Ends = null,
    IReadOnlyList<string>? Opens = null,
    IReadOnlyList<string>? Closes = null,
    IReadOnlyList<string>? Starts = null,
    IReadOnlyList<string>? Stops = null,
    IReadOnlyList<WorldsQuestActionSpec>? Actions = null);

/// <summary>One step waited for by a quest (<c>RustyWorlds.Questing.Wait</c>).</summary>
internal sealed record WorldsQuestWaitSpec(
    string Name,
    bool AtFirst,
    IReadOnlyList<string> On,
    bool Repeats,
    bool Retriggers,
    IReadOnlyList<WorldsQuestConditionSpec> When,
    IReadOnlyList<string>? Opens = null,
    IReadOnlyList<string>? Closes = null,
    IReadOnlyList<string>? Starts = null,
    IReadOnlyList<string>? Stops = null,
    IReadOnlyList<string>? Holds = null,
    IReadOnlyList<string>? Lets = null,
    string? Ends = null,
    IReadOnlyList<WorldsQuestActionSpec>? Actions = null,
    string Needs = "",
    IReadOnlyList<IReadOnlyList<WorldsQuestConditionSpec>>? AnyOf = null)
{
    /// <summary>Enumerates every condition declared on this wait (all <see cref="When"/> entries followed by each <see cref="AnyOf"/> branch).</summary>
    internal IEnumerable<WorldsQuestConditionSpec> AllConditions()
    {
        foreach (WorldsQuestConditionSpec cond in When)
            yield return cond;
        if (AnyOf is not null)
            foreach (IReadOnlyList<WorldsQuestConditionSpec> branch in AnyOf)
                foreach (WorldsQuestConditionSpec cond in branch)
                    yield return cond;
    }

    /// <summary>Returns the stable flat ordinal of <paramref name="condition"/> across <see cref="When"/> and <see cref="AnyOf"/>.</summary>
    internal int IndexOfCondition(WorldsQuestConditionSpec condition)
    {
        int index = 0;
        foreach (WorldsQuestConditionSpec cond in AllConditions())
        {
            if (ReferenceEquals(cond, condition)) return index;
            index++;
        }
        return 0;
    }
}

/// <summary>A structured condition evaluated by <c>Wait.IsSo</c>.</summary>
internal sealed record WorldsQuestConditionSpec(
    string Kind,
    string? Symbol = null,
    IReadOnlyList<string>? Targets = null,
    IReadOnlyList<WorldsQuestLogicTerm>? Terms = null,
    int? MessageId = null,
    int? Count = null,
    int? MinMinute = null,
    int? MaxMinute = null,
    string? FactKey = null,
    string? FactValue = null);

/// <summary>One boolean term inside a <c>step-logic</c> condition.</summary>
internal sealed record WorldsQuestLogicTerm(string Op, string Step);

/// <summary>One Daggerfall world side-effect executed inside <c>QuestStep.Then</c>.</summary>
internal sealed record WorldsQuestActionSpec(
    string Kind,
    IReadOnlyList<string>? Targets = null,
    int? MessageId = null,
    string? MessageAlias = null,
    int? Step = null,
    int? MarkerIndex = null,
    string? MarkerPreference = null,
    IReadOnlyList<WorldsQuestPromptOptionSpec>? PromptOptions = null,
    WorldsQuestFoeSpawnSpec? FoeSpawn = null,
    WorldsQuestWorldUpdateSpec? WorldUpdate = null,
    IReadOnlyList<WorldsQuestActionSpec>? ThenActions = null);

internal sealed record WorldsQuestPromptOptionSpec(int Id, string Label, string Target);

internal sealed record WorldsQuestFoeSpawnSpec(int IntervalSeconds, int? MaximumGroups, int Chance, bool Send);

internal sealed record WorldsQuestWorldUpdateSpec(string Kind, int? Region, int? Location, string? LocationName, string Variant);

/// <summary>
/// A non-mutating NPC click reminder (replaces classic <c>_clearclick_</c> self-clearing latch loops).
/// Evaluated when the player talks to <paramref name="Npc"/> before the required step(s) have come about.
/// </summary>
internal sealed record WorldsQuestReminderSpec(
    string Npc,
    IReadOnlyList<WorldsQuestLogicTerm> When,
    int? MessageId = null,
    string? MessageAlias = null);

/// <summary>Links a quest step to a Daggerfall cross-quest global variable (<c>DaggerfallVariableStore</c>).</summary>
internal sealed record WorldsQuestGlobalLinkSpec(string GlobalName, string WaitName, int? GlobalKey = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(DaggerfallWorldsQuestDocument))]
internal sealed partial class DaggerfallWorldsQuestJson : JsonSerializerContext;
