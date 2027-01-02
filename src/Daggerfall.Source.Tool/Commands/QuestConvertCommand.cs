using System.Text.Json;
using Daggerfall.Source.Tool.QuestConversion;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace Daggerfall.Source.Tool.Commands;

/// <summary>
/// Offline converter and validator for Rusty Worlds declarative Daggerfall quests (<c>worlds-quest.v1</c>),
/// verified with <c>RustyWorlds.Questing.QuestKind.Check</c>. Supports converting raw DFU <c>.txt</c> or legacy
/// <c>.QBN</c> block JSON sources (<c>--source DIR</c>) as well as re-validating and deterministically re-emitting
/// an existing <c>worlds-quest.v1</c> pack (<c>--pack PACK_DIR</c>).
/// </summary>
internal static class QuestConvertCommand
{
    private static readonly HashSet<string> ExtraActiveQuests = new(StringComparer.Ordinal)
    {
        "CUSTOM01",
        "MKTCLOSE",
        "POLTURN",
        "POLUNDER",
        "POLWORD",
    };

    internal static ToolCommand Command { get; } = new(
        "quest-convert",
        [
            CommandOption.Required("--pack", "PACK_DIR"),
            CommandOption.Optional("--source", "LEGACY_DIR"),
            CommandOption.Optional("--out", "SUBDIR"),
            CommandOption.Switch("--dry-run"),
        ],
        Run,
        Program.Tool);

    private static int Run(CommandArguments args)
    {
        string packDir = Path.GetFullPath(args["--pack"]);
        string? sourceDir = args.Optional("--source") is { } rawSource ? Path.GetFullPath(rawSource) : null;
        string outSubdir = args.Optional("--out") ?? DaggerfallQuestContent.RecordsFolder;
        bool dryRun = args.Switch("--dry-run");

        string payloadPath = Path.Combine(packDir, "payload.json");
        string questsDir = Path.Combine(packDir, DaggerfallQuestContent.RecordsFolder);
        if (!File.Exists(payloadPath))
        {
            Console.Error.WriteLine($"Quest pack '{packDir}' is missing payload.json.");
            return 1;
        }

        List<DaggerfallQuestRecordFile> packRecords = [];
        if (Directory.Exists(questsDir))
        {
            foreach (string path in Directory.GetFiles(questsDir, "*.json").Order(StringComparer.Ordinal))
                packRecords.Add(new(Path.GetRelativePath(packDir, path), File.ReadAllBytes(path)));
        }

        DaggerfallQuestSourceSet sources = DaggerfallQuestContent.Read([
            new DaggerfallQuestPackFiles(Path.GetFileName(packDir), File.ReadAllBytes(payloadPath), packRecords),
        ]);

        HashSet<string> targetNames = new(
            sources.Corpora.SelectMany(c => c.Categories).SelectMany(cat => cat.Names).Concat(ExtraActiveQuests),
            StringComparer.Ordinal);

        List<(string FileName, DaggerfallWorldsQuestDocument Document)> outputDocs = [];

        if (sourceDir is not null)
        {
            if (!Directory.Exists(sourceDir))
            {
                Console.Error.WriteLine($"Quest source directory '{sourceDir}' does not exist.");
                return 1;
            }
            IReadOnlyList<LegacyQuestRecord> legacyRecords = LegacyQuestReader.LoadDirectory(
                sourceDir, sources.Tables.StaticMessages.Lookup, sources.Tables.Globals.Lookup);
            int reminders = 0, unusedClocks = 0, deadWaits = 0, endSplits = 0, silentTimers = 0;

            foreach (LegacyQuestRecord record in legacyRecords
                .Where(q => targetNames.Contains(q.Name))
                .OrderBy(q => q.SourceFile, StringComparer.Ordinal))
            {
                DaggerfallWorldsQuestConversionResult result = OfflineWorldsQuestConverter.Convert(record);
                reminders += result.Audit.RemindersExtracted;
                unusedClocks += result.Audit.UnusedClocksPruned;
                deadWaits += result.Audit.DeadWaitsPruned;
                endSplits += result.Audit.EndSplitsApplied;
                silentTimers += result.Audit.SilentTimersExplained;
                outputDocs.Add((record.Name.TrimStart('$') + ".json", result.Document));
            }

            Console.WriteLine($"Converted {outputDocs.Count} quests from '{sourceDir}' (skipped {legacyRecords.Count - outputDocs.Count} unpublished/demo fixtures).");
            Console.WriteLine($"  Reminders extracted (eliminated _clearclick_ loops): {reminders}");
            Console.WriteLine($"  Silent expiry timers explained:                      {silentTimers}");
            Console.WriteLine($"  2-pass end splits applied:                           {endSplits}");
            Console.WriteLine($"  Unused clocks pruned:                                {unusedClocks}");
            Console.WriteLine($"  Unreachable dead waits/vars pruned:                  {deadWaits}");
        }
        else
        {
            foreach (DaggerfallQuestSourceDefinition source in sources.Quests.Values
                .Where(q => q.Disposition == DaggerfallQuestDisposition.Compiled)
                .OrderBy(q => q.SourceFile, StringComparer.Ordinal))
            {
                outputDocs.Add((source.Name.TrimStart('$') + ".json", source.Worlds));
            }
            Console.WriteLine($"Validated {outputDocs.Count} worlds-quest.v1 documents from '{questsDir}'.");
        }

        IReadOnlyList<string> faults = OfflineWorldsQuestConverter.CheckAll(outputDocs.Select(entry => entry.Document));
        Console.WriteLine($"  Validation + QuestKind.Check faults:                 {faults.Count}");

        if (faults.Count > 0)
        {
            foreach (string fault in faults.Take(50))
                Console.Error.WriteLine("  FAULT: " + fault);
            if (faults.Count > 50)
                Console.Error.WriteLine($"  ... and {faults.Count - 50} more faults.");
            return 1;
        }

        if (!dryRun)
        {
            string outDir = Path.Combine(packDir, outSubdir);
            Directory.CreateDirectory(outDir);
            foreach ((string fileName, DaggerfallWorldsQuestDocument doc) in outputDocs)
            {
                string outPath = Path.Combine(outDir, fileName);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(doc, DaggerfallWorldsQuestJson.Default.DaggerfallWorldsQuestDocument);
                File.WriteAllBytes(outPath, bytes);
            }
            Console.WriteLine($"Wrote {outputDocs.Count} worlds-quest.v1 files to {outDir}.");
        }
        return 0;
    }
}
