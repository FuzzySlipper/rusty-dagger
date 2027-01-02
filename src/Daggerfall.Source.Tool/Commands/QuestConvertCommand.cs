using System.Text.Json;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace Daggerfall.Source.Tool.Commands;

/// <summary>
/// Offline converter from classic Daggerfall quest JSONs (<c>quests/*.json</c>) to native Rusty Worlds declarative
/// quest files (<c>worlds-quests/*.json</c>, <c>worlds-quest.v1</c>), verified with <c>RustyWorlds.Questing.QuestKind.Check</c>.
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
            CommandOption.Optional("--out", "SUBDIR"),
            CommandOption.Switch("--dry-run"),
        ],
        Run,
        Program.Tool);

    private static int Run(CommandArguments args)
    {
        string packDir = Path.GetFullPath(args["--pack"]);
        string outSubdir = args.Optional("--out") ?? "worlds-quests";
        bool dryRun = args.Switch("--dry-run");

        string payloadPath = Path.Combine(packDir, "payload.json");
        string questsDir = Path.Combine(packDir, DaggerfallQuestContent.RecordsFolder);
        if (!File.Exists(payloadPath) || !Directory.Exists(questsDir))
        {
            Console.Error.WriteLine($"Quest pack '{packDir}' is missing payload.json or {DaggerfallQuestContent.RecordsFolder}/.");
            return 1;
        }

        List<DaggerfallQuestRecordFile> recordFiles = [];
        foreach (string path in Directory.GetFiles(questsDir, "*.json").Order(StringComparer.Ordinal))
            recordFiles.Add(new(Path.GetRelativePath(packDir, path), File.ReadAllBytes(path)));

        DaggerfallQuestSourceSet sources = DaggerfallQuestContent.Read([
            new DaggerfallQuestPackFiles(Path.GetFileName(packDir), File.ReadAllBytes(payloadPath), recordFiles),
        ]);

        HashSet<string> targetNames = new(
            sources.Corpora.SelectMany(c => c.Categories).SelectMany(cat => cat.Names).Concat(ExtraActiveQuests),
            StringComparer.Ordinal);

        List<(string FileName, DaggerfallWorldsQuestConversionResult Result)> converted = [];
        foreach (DaggerfallQuestSourceDefinition source in sources.Quests.Values
            .Where(q => targetNames.Contains(q.Name) && q.Disposition == DaggerfallQuestDisposition.Compiled)
            .OrderBy(q => q.SourceFile, StringComparer.Ordinal))
        {
            string fileName = source.Name.TrimStart('$') + ".json";
            converted.Add((fileName, DaggerfallWorldsQuestConverter.Convert(source)));
        }

        IReadOnlyList<string> faults = DaggerfallWorldsQuestConverter.CheckAll(converted.Select(c => c.Result.Document));
        int reminders = converted.Sum(c => c.Result.Audit.RemindersExtracted);
        int unusedClocks = converted.Sum(c => c.Result.Audit.UnusedClocksPruned);
        int deadWaits = converted.Sum(c => c.Result.Audit.DeadWaitsPruned);
        int endSplits = converted.Sum(c => c.Result.Audit.EndSplitsApplied);
        int silentTimers = converted.Sum(c => c.Result.Audit.SilentTimersExplained);

        Console.WriteLine($"Converted {converted.Count} quests (skipped {sources.Quests.Count - converted.Count} unpublished/demo fixtures).");
        Console.WriteLine($"  Reminders extracted (eliminated _clearclick_ loops): {reminders}");
        Console.WriteLine($"  Silent expiry timers explained:                      {silentTimers}");
        Console.WriteLine($"  2-pass end splits applied:                           {endSplits}");
        Console.WriteLine($"  Unused clocks pruned:                                {unusedClocks}");
        Console.WriteLine($"  Unreachable dead waits/vars pruned:                  {deadWaits}");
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
            HashSet<string> written = new(StringComparer.Ordinal);
            foreach ((string fileName, DaggerfallWorldsQuestConversionResult result) in converted)
            {
                string outPath = Path.Combine(outDir, fileName);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(result.Document, DaggerfallWorldsQuestJson.Default.DaggerfallWorldsQuestDocument);
                File.WriteAllBytes(outPath, bytes);
                written.Add(fileName);
            }
            foreach (string stale in Directory.GetFiles(outDir, "*.json"))
            {
                if (!written.Contains(Path.GetFileName(stale)))
                    File.Delete(stale);
            }
            Console.WriteLine($"Wrote {written.Count} worlds-quest.v1 files to {outDir}.");
        }
        return 0;
    }
}
