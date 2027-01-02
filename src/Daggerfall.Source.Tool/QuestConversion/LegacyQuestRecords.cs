using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace Daggerfall.Source.Tool.QuestConversion;

internal enum LegacyQuestTaskKind { Headless, Standard, Variable, PersistUntil, Global }
internal enum LegacyQuestTaskOperationKind { ChangeRepute, LegalRepute, ReputeExceeds, WhenRepute, SetCrime, DeposeOffice, DeclareRegency, RestoreOffice, AddDialog, DialogLink, When, DroppedAt, RevealPlace, TeleportPlace, WorldUpdate, ClickedItem, TotingItem, ItemUsed, GiveItem, PayMoney, GivePc, FoeTeam, FoeInfighting, FoeRestraint, Enemies, CreateFoe, SpawnCityGuards, CreateNpc, HideNpc, RestoreNpc, DestroyNpc, WhenNpcAvailable, ClickedNpc, ClickedFoe, PcAt, PcAtAny, WhenPcEnters, WhenPcExits, DailyFrom, LevelCompleted, WhenAttributeLevel, WhenSkillLevel, Start, Clear, Unset, StartClock, StopClock, Journal, RemoveJournal, JournalNote, Say, Rumor, Prompt, PickOneOf, RunQuest, StartQuest, CureLycanthropy, CureVampirism, MakePcDiseased, CurePcDisease, CastSpellDo, CastEffectDo, CastSpellOnFoe, Climate, Season, Weather, PlaySound, PlaySong, PlayVideo, TrainPc, GetItem, HaveItem, TakeItem, MakePermanent, ReservePlace, PlaceFoe, PlaceItem, PlaceNpc, AddQuestor, DropQuestor, AddFace, DropFace, MuteNpc, InjuredFoe, KilledFoe, KillFoe, RemoveFoe, DismissFoe, End, Unsupported }
internal enum LegacyQuestTaskConditionOperator { When, WhenNot, And, AndNot, Or, OrNot }

internal sealed record LegacyQuestTaskCondition(LegacyQuestTaskConditionOperator Operator, string Symbol);
internal sealed record LegacyQuestTaskOperation(LegacyQuestTaskOperationKind Kind, int SourceLine, string Source,
    string[] Targets, LegacyQuestTaskCondition[] Conditions, int? MessageId, int? Step = null, string? MessageAlias = null,
    DaggerfallQuestPromptOption[]? PromptOptions = null, int? MarkerIndex = null,
    DaggerfallQuestMarkerPreference MarkerPreference = DaggerfallQuestMarkerPreference.Default,
    DaggerfallQuestFoeSpawn? FoeSpawn = null, DaggerfallQuestWorldUpdate? WorldUpdate = null);

internal sealed record LegacyQuestTaskDefinition(string Symbol, LegacyQuestTaskKind Kind, string? PersistUntilTarget,
    string? GlobalName, IReadOnlyList<LegacyQuestTaskOperation> Operations);

internal sealed class LegacyQuestTaskProgram(IReadOnlyList<LegacyQuestTaskDefinition> tasks)
{
    internal IReadOnlyList<LegacyQuestTaskDefinition> Tasks { get; } = tasks;
}

internal sealed record LegacyQuestBlock(string Kind, int FirstLine, IReadOnlyList<string> Lines, int? Global = null);

internal sealed record LegacyQuestRecord(
    string Name,
    string DisplayName,
    string SourceFile,
    IReadOnlyList<DaggerfallQuestMessageDefinition> Messages,
    IReadOnlyList<LegacyQuestBlock> Blocks,
    string? FoeCurse = null);

/// <summary>
/// Offline reader for classic Daggerfall quest sources: reads either legacy <c>.QBN</c> block JSON records
/// or raw Daggerfall Unity <c>Assets/StreamingAssets/Quests/*.txt</c> scripts.
/// </summary>
internal static partial class LegacyQuestReader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HashSet<string> ExcludedLines = new(StringComparer.OrdinalIgnoreCase)
    {
        "S0000007.txt:538",
        "B0B71Y03.txt:437",
    };

    [GeneratedRegex(@"^Message:\s*(?<id>\d+)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumericMessageHeader();

    [GeneratedRegex(@"^(?<name>[A-Za-z][A-Za-z0-9_]*):\s*\[(?<id>\d+)\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamedMessageHeader();

    [GeneratedRegex(@"^(?:clock|foe|item|person|place)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResourceOrClockHeader();

    [GeneratedRegex(@"^(?:[A-Za-z0-9_.]+\s+task:|variable\s+[A-Za-z0-9_.]+|until\s+[A-Za-z0-9_.]+\s+performed:)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TaskHeader();

    internal static IReadOnlyList<LegacyQuestRecord> LoadDirectory(
        string sourceDirectory,
        IReadOnlyDictionary<string, int> staticMessages,
        IReadOnlyDictionary<string, int> globals)
    {
        List<LegacyQuestRecord> records = [];
        foreach (string path in Directory.GetFiles(sourceDirectory, "*.json").Order(StringComparer.Ordinal))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!doc.RootElement.TryGetProperty("blocks", out _))
                continue;
            LegacyQuestJsonDto? dto = JsonSerializer.Deserialize<LegacyQuestJsonDto>(doc.RootElement.GetRawText(), JsonOptions);
            if (dto is null || string.IsNullOrWhiteSpace(dto.Name)) continue;
            records.Add(new LegacyQuestRecord(
                dto.Name,
                dto.DisplayName ?? string.Empty,
                dto.SourceFile ?? Path.GetFileNameWithoutExtension(path) + ".txt",
                [.. (dto.Messages ?? []).Select(m => new DaggerfallQuestMessageDefinition(m.Id, m.Lines ?? []))],
                [.. (dto.Blocks ?? []).Select(b => new LegacyQuestBlock(b.Kind ?? "task", b.FirstLine, b.Lines ?? [], b.Global))],
                dto.FoeCurse));
        }
        foreach (string path in Directory.GetFiles(sourceDirectory, "*.txt").Order(StringComparer.Ordinal))
            records.Add(ParseTxt(path, staticMessages, globals));
        return records;
    }

    internal static LegacyQuestRecord ParseTxt(
        string path,
        IReadOnlyDictionary<string, int> staticMessages,
        IReadOnlyDictionary<string, int> globals)
    {
        string sourceFile = Path.GetFileName(path);
        string[] rawLines = File.ReadAllLines(path);
        string name = Path.GetFileNameWithoutExtension(path);
        string displayName = string.Empty;
        List<DaggerfallQuestMessageDefinition> messages = [];
        List<LegacyQuestBlock> blocks = [];

        string section = "header";
        int? currentMsgId = null;
        List<string> currentMsgLines = [];

        string? currentBlockKind = null;
        int currentBlockLine = 0;
        List<string> currentBlockLines = [];

        void FlushMessage()
        {
            if (currentMsgId is not int id) return;
            while (currentMsgLines.Count > 0 && string.IsNullOrWhiteSpace(currentMsgLines[^1]))
                currentMsgLines.RemoveAt(currentMsgLines.Count - 1);
            messages.Add(new DaggerfallQuestMessageDefinition(id, [.. currentMsgLines]));
            currentMsgId = null;
            currentMsgLines.Clear();
        }

        void FlushBlock()
        {
            if (currentBlockKind is null || currentBlockLines.Count == 0)
            {
                currentBlockKind = null;
                currentBlockLines.Clear();
                return;
            }
            blocks.Add(new LegacyQuestBlock(currentBlockKind, currentBlockLine, [.. currentBlockLines]));
            currentBlockKind = null;
            currentBlockLines.Clear();
        }

        for (int i = 0; i < rawLines.Length; i++)
        {
            int lineNo = i + 1;
            string raw = rawLines[i];
            string trimmed = raw.Trim();

            if (section != "qrc")
            {
                if (trimmed.Length == 0)
                {
                    if (section == "qbn") FlushBlock();
                    continue;
                }
                if (trimmed.StartsWith('-')) continue;
                if (ExcludedLines.Contains($"{sourceFile}:{lineNo}")) continue;
            }

            if (trimmed.Equals("QRC:", StringComparison.OrdinalIgnoreCase))
            {
                FlushBlock();
                section = "qrc";
                continue;
            }
            if (trimmed.Equals("QBN:", StringComparison.OrdinalIgnoreCase))
            {
                FlushMessage();
                section = "qbn";
                continue;
            }

            if (section == "header")
            {
                if (trimmed.StartsWith("Quest:", StringComparison.OrdinalIgnoreCase))
                    name = trimmed["Quest:".Length..].Trim();
                else if (trimmed.StartsWith("DisplayName:", StringComparison.OrdinalIgnoreCase))
                    displayName = trimmed["DisplayName:".Length..].Trim();
                continue;
            }

            if (section == "qrc")
            {
                if (NumericMessageHeader().Match(trimmed) is { Success: true } numMatch)
                {
                    FlushMessage();
                    currentMsgId = int.Parse(numMatch.Groups["id"].Value, CultureInfo.InvariantCulture);
                    continue;
                }
                if (NamedMessageHeader().Match(trimmed) is { Success: true } namedMatch)
                {
                    FlushMessage();
                    string headerName = namedMatch.Groups["name"].Value;
                    currentMsgId = staticMessages.TryGetValue(headerName, out int mapped)
                        ? mapped
                        : int.Parse(namedMatch.Groups["id"].Value, CultureInfo.InvariantCulture);
                    continue;
                }
                if (currentMsgId is not null)
                    currentMsgLines.Add(raw.TrimEnd());
                continue;
            }

            // QBN section
            if (ResourceOrClockHeader().IsMatch(trimmed))
            {
                FlushBlock();
                string kind = trimmed.StartsWith("clock", StringComparison.OrdinalIgnoreCase) ? "clock" : "resource";
                blocks.Add(new LegacyQuestBlock(kind, lineNo, [trimmed]));
                continue;
            }
            if (TaskHeader().IsMatch(trimmed))
            {
                FlushBlock();
                if (trimmed.StartsWith("variable ", StringComparison.OrdinalIgnoreCase))
                {
                    blocks.Add(new LegacyQuestBlock("variable", lineNo, [trimmed]));
                    continue;
                }
                currentBlockKind = "task";
                currentBlockLine = lineNo;
                currentBlockLines.Add(trimmed);
                continue;
            }
            if (currentBlockKind is null)
            {
                // Global declaration line (only when first token is a known global variable name)
                string[] parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && globals.TryGetValue(parts[0], out int globalKey) && parts[1].StartsWith('_') && parts[1].EndsWith('_'))
                {
                    blocks.Add(new LegacyQuestBlock("global", lineNo, [trimmed], globalKey));
                    continue;
                }
                currentBlockKind = "headless";
                currentBlockLine = lineNo;
            }
            currentBlockLines.Add(trimmed);
        }

        FlushMessage();
        FlushBlock();
        return new LegacyQuestRecord(name, displayName, sourceFile, messages, blocks);
    }

    private sealed class LegacyQuestJsonDto
    {
        public string? Name { get; set; }
        public string? DisplayName { get; set; }
        public string? SourceFile { get; set; }
        public string? FoeCurse { get; set; }
        public List<LegacyMessageDto>? Messages { get; set; }
        public List<LegacyBlockDto>? Blocks { get; set; }
    }

    private sealed class LegacyMessageDto
    {
        public int Id { get; set; }
        public List<string>? Lines { get; set; }
    }

    private sealed class LegacyBlockDto
    {
        public string? Kind { get; set; }
        public int FirstLine { get; set; }
        public List<string>? Lines { get; set; }
        public int? Global { get; set; }
    }
}
