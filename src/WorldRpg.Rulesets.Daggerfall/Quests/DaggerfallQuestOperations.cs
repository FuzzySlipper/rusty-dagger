using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Domain action and condition kinds dispatched by Daggerfall's Rusty Worlds quest binders.</summary>
internal enum DaggerfallQuestTaskOperationKind
{
    ChangeRepute, LegalRepute, ReputeExceeds, WhenRepute, SetCrime, DeposeOffice, DeclareRegency, RestoreOffice,
    AddDialog, DialogLink, DroppedAt, RevealPlace, TeleportPlace, WorldUpdate, ClickedItem, TotingItem, ItemUsed,
    GiveItem, PayMoney, GivePc, FoeTeam, FoeInfighting, FoeRestraint, Enemies, CreateFoe, SpawnCityGuards,
    CreateNpc, HideNpc, RestoreNpc, DestroyNpc, WhenNpcAvailable, ClickedNpc, ClickedFoe, PcAt, PcAtAny,
    WhenPcEnters, WhenPcExits, DailyFrom, LevelCompleted, WhenAttributeLevel, WhenSkillLevel,
    Journal, RemoveJournal, JournalNote, Say, Rumor, Prompt, PickOneOf, RunQuest, StartQuest,
    CureLycanthropy, CureVampirism, MakePcDiseased, CurePcDisease, CastSpellDo, CastEffectDo, CastSpellOnFoe,
    Climate, Season, Weather, PlaySound, PlaySong, PlayVideo, TrainPc, GetItem, HaveItem, TakeItem,
    MakePermanent, ReservePlace, PlaceFoe, PlaceItem, PlaceNpc, AddQuestor, DropQuestor, AddFace, DropFace,
    MuteNpc, InjuredFoe, KilledFoe, KillFoe, RemoveFoe, DismissFoe,
    NotifyExpired, NotifyStepCame, SetGlobal, IfHaveItem,
}

/// <summary>One typed world operation converted from a <c>worlds-quest.v1</c> action or condition record.</summary>
internal sealed record DaggerfallQuestTaskOperation(
    DaggerfallQuestTaskOperationKind Kind,
    int SourceLine,
    string Source,
    string[] Targets,
    int? MessageId,
    int? Step = null,
    string? MessageAlias = null,
    DaggerfallQuestPromptOption[]? PromptOptions = null,
    int? MarkerIndex = null,
    DaggerfallQuestMarkerPreference MarkerPreference = DaggerfallQuestMarkerPreference.Default,
    DaggerfallQuestFoeSpawn? FoeSpawn = null,
    DaggerfallQuestWorldUpdate? WorldUpdate = null);

/// <summary>Durable per-step receipt for stateful world actions (spawners, sounds, reward delivery, item transfer, cast watchers).</summary>
internal sealed record DaggerfallQuestTaskOperationState(string? PickedTarget = null, string? ChildInstanceId = null)
{
    public long? ObservedCastSequence { get; init; }
    public int? FoeSpellIndex { get; init; }
    public DaggerfallQuestSoundState? Sound { get; init; }
    public bool ItemDropped { get; init; }
    public DaggerfallQuestItemTransfer? ItemTransfer { get; init; }
    public string? PaymentBranch { get; init; }
    public DaggerfallQuestRewardState? Reward { get; init; }
    public DaggerfallQuestGuardSpawnState? GuardSpawn { get; init; }
    public DaggerfallQuestFoeSpawnState? FoeSpawn { get; init; }
    public DaggerfallQuestNpcAvailability? NpcAvailability { get; init; }
    public DaggerfallQuestLocationTransition? Location { get; init; }
    public string? UnavailableReason { get; init; }

    internal DaggerfallQuestTaskOperationState Copy() => this with
    {
        GuardSpawn = GuardSpawn?.Copy(),
        ItemTransfer = ItemTransfer?.Copy(),
    };
}

/// <summary>Named receipt entry persisted inside <see cref="DaggerfallQuestInstanceSave"/>.</summary>
internal sealed record DaggerfallQuestReceiptEntry(string Key, DaggerfallQuestTaskOperationState State);

/// <summary>Single-slot mutable receipt handle passed to existing stateful quest domain binders.</summary>
internal sealed class DaggerfallQuestReceiptHolder
{
    internal DaggerfallQuestReceiptHolder(string symbol, DaggerfallQuestTaskOperationState state)
    {
        Symbol = symbol;
        OperationState = [state];
    }

    internal string Symbol { get; }
    internal DaggerfallQuestTaskOperationState[] OperationState { get; }
    internal DaggerfallQuestTaskOperationState Current => OperationState[0];
}

/// <summary>Maps declarative <c>worlds-quest.v1</c> action and condition records to <see cref="DaggerfallQuestTaskOperation"/>.</summary>
internal static class DaggerfallWorldsQuestOps
{
    internal static DaggerfallQuestTaskOperation FromAction(WorldsQuestActionSpec action, int ordinal)
    {
        DaggerfallQuestTaskOperationKind kind = ParseKind(action.Kind);
        DaggerfallQuestPromptOption[]? promptOptions = action.PromptOptions is { Count: > 0 }
            ? [.. action.PromptOptions.Select(o => new DaggerfallQuestPromptOption(o.Id, o.Label, o.Target))]
            : null;
        DaggerfallQuestMarkerPreference pref = action.MarkerPreference switch
        {
            "any" => DaggerfallQuestMarkerPreference.Any,
            "quest-spawn" => DaggerfallQuestMarkerPreference.QuestSpawn,
            _ => DaggerfallQuestMarkerPreference.Default,
        };
        DaggerfallQuestFoeSpawn? spawn = action.FoeSpawn is { } s
            ? new DaggerfallQuestFoeSpawn(s.IntervalSeconds, s.MaximumGroups, s.Chance, s.Send)
            : null;
        DaggerfallQuestWorldUpdate? wu = action.WorldUpdate is { } w
            ? new DaggerfallQuestWorldUpdate(w.Kind, w.Region, w.Location, w.LocationName, w.Variant)
            : null;
        return new DaggerfallQuestTaskOperation(
            Kind: kind,
            SourceLine: ordinal + 1,
            Source: action.Kind,
            Targets: action.Targets is { Count: > 0 } ? [.. action.Targets] : [],
            MessageId: action.MessageId,
            Step: action.Step,
            MessageAlias: action.MessageAlias,
            PromptOptions: promptOptions,
            MarkerIndex: action.MarkerIndex,
            MarkerPreference: pref,
            FoeSpawn: spawn,
            WorldUpdate: wu);
    }

    internal static DaggerfallQuestTaskOperation FromCondition(WorldsQuestConditionSpec condition, int ordinal)
    {
        DaggerfallQuestTaskOperationKind kind = condition.Kind switch
        {
            "clicked-npc" => DaggerfallQuestTaskOperationKind.ClickedNpc,
            "clicked-foe" => DaggerfallQuestTaskOperationKind.ClickedFoe,
            "clicked-item" => DaggerfallQuestTaskOperationKind.ClickedItem,
            "toting-item-clicked-npc" => DaggerfallQuestTaskOperationKind.TotingItem,
            "dropped-at" => DaggerfallQuestTaskOperationKind.DroppedAt,
            "injured-foe" => DaggerfallQuestTaskOperationKind.InjuredFoe,
            "killed-foe" => DaggerfallQuestTaskOperationKind.KilledFoe,
            "daily-from" => DaggerfallQuestTaskOperationKind.DailyFrom,
            "level-completed" => DaggerfallQuestTaskOperationKind.LevelCompleted,
            "attribute-at-least" => DaggerfallQuestTaskOperationKind.WhenAttributeLevel,
            "skill-at-least" => DaggerfallQuestTaskOperationKind.WhenSkillLevel,
            "when-repute" => DaggerfallQuestTaskOperationKind.WhenRepute,
            "repute-exceeds" => DaggerfallQuestTaskOperationKind.ReputeExceeds,
            "npc-available" => DaggerfallQuestTaskOperationKind.WhenNpcAvailable,
            "pc-enters" => DaggerfallQuestTaskOperationKind.WhenPcEnters,
            "pc-exits" => DaggerfallQuestTaskOperationKind.WhenPcExits,
            "pc-at" => DaggerfallQuestTaskOperationKind.PcAt,
            "pc-at-any" => DaggerfallQuestTaskOperationKind.PcAtAny,
            "have-item" => DaggerfallQuestTaskOperationKind.HaveItem,
            "item-used" => DaggerfallQuestTaskOperationKind.ItemUsed,
            "cast-spell-do" => DaggerfallQuestTaskOperationKind.CastSpellDo,
            "cast-effect-do" => DaggerfallQuestTaskOperationKind.CastEffectDo,
            "climate" => DaggerfallQuestTaskOperationKind.Climate,
            "season" => DaggerfallQuestTaskOperationKind.Season,
            "weather" => DaggerfallQuestTaskOperationKind.Weather,
            _ => throw new ArgumentException($"Unsupported worlds-quest.v1 condition kind '{condition.Kind}'."),
        };

        string[] targets = condition.Targets is { Count: > 0 }
            ? [.. condition.Targets]
            : condition.Symbol is not null
                ? [condition.Symbol]
                : [];
        int? step = condition.Count;
        if (kind == DaggerfallQuestTaskOperationKind.DailyFrom)
            targets = [
                (condition.MinMinute ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                (condition.MaxMinute ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ];
        else if (kind == DaggerfallQuestTaskOperationKind.LevelCompleted && condition.Count is int minLevel)
            targets = [minLevel.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        else if (kind is DaggerfallQuestTaskOperationKind.WhenAttributeLevel or DaggerfallQuestTaskOperationKind.WhenSkillLevel
            && condition.Symbol is not null && condition.Count is int minStat)
            targets = [condition.Symbol, minStat.ToString(System.Globalization.CultureInfo.InvariantCulture)];

        return new DaggerfallQuestTaskOperation(
            Kind: kind,
            SourceLine: ordinal + 1,
            Source: condition.Kind,
            Targets: targets,
            MessageId: condition.MessageId,
            Step: step);
    }

    private static DaggerfallQuestTaskOperationKind ParseKind(string kebab) => kebab switch
    {
        "change-repute" => DaggerfallQuestTaskOperationKind.ChangeRepute,
        "legal-repute" => DaggerfallQuestTaskOperationKind.LegalRepute,
        "repute-exceeds" => DaggerfallQuestTaskOperationKind.ReputeExceeds,
        "when-repute" => DaggerfallQuestTaskOperationKind.WhenRepute,
        "set-crime" => DaggerfallQuestTaskOperationKind.SetCrime,
        "depose-office" => DaggerfallQuestTaskOperationKind.DeposeOffice,
        "declare-regency" => DaggerfallQuestTaskOperationKind.DeclareRegency,
        "restore-office" => DaggerfallQuestTaskOperationKind.RestoreOffice,
        "add-dialog" => DaggerfallQuestTaskOperationKind.AddDialog,
        "dialog-link" => DaggerfallQuestTaskOperationKind.DialogLink,
        "dropped-at" => DaggerfallQuestTaskOperationKind.DroppedAt,
        "reveal-place" => DaggerfallQuestTaskOperationKind.RevealPlace,
        "teleport-place" => DaggerfallQuestTaskOperationKind.TeleportPlace,
        "world-update" => DaggerfallQuestTaskOperationKind.WorldUpdate,
        "clicked-item" => DaggerfallQuestTaskOperationKind.ClickedItem,
        "toting-item" => DaggerfallQuestTaskOperationKind.TotingItem,
        "item-used" => DaggerfallQuestTaskOperationKind.ItemUsed,
        "give-item" => DaggerfallQuestTaskOperationKind.GiveItem,
        "pay-money" => DaggerfallQuestTaskOperationKind.PayMoney,
        "give-pc" => DaggerfallQuestTaskOperationKind.GivePc,
        "foe-team" => DaggerfallQuestTaskOperationKind.FoeTeam,
        "foe-infighting" => DaggerfallQuestTaskOperationKind.FoeInfighting,
        "foe-restraint" => DaggerfallQuestTaskOperationKind.FoeRestraint,
        "enemies" => DaggerfallQuestTaskOperationKind.Enemies,
        "create-foe" => DaggerfallQuestTaskOperationKind.CreateFoe,
        "spawn-city-guards" => DaggerfallQuestTaskOperationKind.SpawnCityGuards,
        "create-npc" => DaggerfallQuestTaskOperationKind.CreateNpc,
        "hide-npc" => DaggerfallQuestTaskOperationKind.HideNpc,
        "restore-npc" => DaggerfallQuestTaskOperationKind.RestoreNpc,
        "destroy-npc" => DaggerfallQuestTaskOperationKind.DestroyNpc,
        "when-npc-available" => DaggerfallQuestTaskOperationKind.WhenNpcAvailable,
        "clicked-npc" => DaggerfallQuestTaskOperationKind.ClickedNpc,
        "clicked-foe" => DaggerfallQuestTaskOperationKind.ClickedFoe,
        "pc-at" => DaggerfallQuestTaskOperationKind.PcAt,
        "pc-at-any" => DaggerfallQuestTaskOperationKind.PcAtAny,
        "when-pc-enters" => DaggerfallQuestTaskOperationKind.WhenPcEnters,
        "when-pc-exits" => DaggerfallQuestTaskOperationKind.WhenPcExits,
        "daily-from" => DaggerfallQuestTaskOperationKind.DailyFrom,
        "level-completed" => DaggerfallQuestTaskOperationKind.LevelCompleted,
        "when-attribute-level" => DaggerfallQuestTaskOperationKind.WhenAttributeLevel,
        "when-skill-level" => DaggerfallQuestTaskOperationKind.WhenSkillLevel,
        "journal" => DaggerfallQuestTaskOperationKind.Journal,
        "remove-journal" => DaggerfallQuestTaskOperationKind.RemoveJournal,
        "journal-note" => DaggerfallQuestTaskOperationKind.JournalNote,
        "say" => DaggerfallQuestTaskOperationKind.Say,
        "rumor" => DaggerfallQuestTaskOperationKind.Rumor,
        "prompt" => DaggerfallQuestTaskOperationKind.Prompt,
        "pick-one-of" => DaggerfallQuestTaskOperationKind.PickOneOf,
        "run-quest" => DaggerfallQuestTaskOperationKind.RunQuest,
        "start-quest" => DaggerfallQuestTaskOperationKind.StartQuest,
        "cure-lycanthropy" => DaggerfallQuestTaskOperationKind.CureLycanthropy,
        "cure-vampirism" => DaggerfallQuestTaskOperationKind.CureVampirism,
        "make-pc-diseased" => DaggerfallQuestTaskOperationKind.MakePcDiseased,
        "cure-pc-disease" => DaggerfallQuestTaskOperationKind.CurePcDisease,
        "cast-spell-do" => DaggerfallQuestTaskOperationKind.CastSpellDo,
        "cast-effect-do" => DaggerfallQuestTaskOperationKind.CastEffectDo,
        "cast-spell-on-foe" => DaggerfallQuestTaskOperationKind.CastSpellOnFoe,
        "climate" => DaggerfallQuestTaskOperationKind.Climate,
        "season" => DaggerfallQuestTaskOperationKind.Season,
        "weather" => DaggerfallQuestTaskOperationKind.Weather,
        "play-sound" => DaggerfallQuestTaskOperationKind.PlaySound,
        "play-song" => DaggerfallQuestTaskOperationKind.PlaySong,
        "play-video" => DaggerfallQuestTaskOperationKind.PlayVideo,
        "train-pc" => DaggerfallQuestTaskOperationKind.TrainPc,
        "get-item" => DaggerfallQuestTaskOperationKind.GetItem,
        "have-item" => DaggerfallQuestTaskOperationKind.HaveItem,
        "take-item" => DaggerfallQuestTaskOperationKind.TakeItem,
        "make-permanent" => DaggerfallQuestTaskOperationKind.MakePermanent,
        "reserve-place" => DaggerfallQuestTaskOperationKind.ReservePlace,
        "place-foe" => DaggerfallQuestTaskOperationKind.PlaceFoe,
        "place-item" => DaggerfallQuestTaskOperationKind.PlaceItem,
        "place-npc" => DaggerfallQuestTaskOperationKind.PlaceNpc,
        "add-questor" => DaggerfallQuestTaskOperationKind.AddQuestor,
        "drop-questor" => DaggerfallQuestTaskOperationKind.DropQuestor,
        "add-face" => DaggerfallQuestTaskOperationKind.AddFace,
        "drop-face" => DaggerfallQuestTaskOperationKind.DropFace,
        "mute-npc" => DaggerfallQuestTaskOperationKind.MuteNpc,
        "injured-foe" => DaggerfallQuestTaskOperationKind.InjuredFoe,
        "killed-foe" => DaggerfallQuestTaskOperationKind.KilledFoe,
        "kill-foe" => DaggerfallQuestTaskOperationKind.KillFoe,
        "remove-foe" => DaggerfallQuestTaskOperationKind.RemoveFoe,
        "dismiss-foe" => DaggerfallQuestTaskOperationKind.DismissFoe,
        "notify-expired" => DaggerfallQuestTaskOperationKind.NotifyExpired,
        "notify-step-came" => DaggerfallQuestTaskOperationKind.NotifyStepCame,
        "set-global" => DaggerfallQuestTaskOperationKind.SetGlobal,
        "if-have-item" => DaggerfallQuestTaskOperationKind.IfHaveItem,
        _ => throw new ArgumentException($"Unsupported worlds-quest.v1 action kind '{kebab}'."),
    };
}
