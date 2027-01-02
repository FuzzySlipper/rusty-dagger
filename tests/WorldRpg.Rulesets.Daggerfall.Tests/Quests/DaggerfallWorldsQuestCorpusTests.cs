using System.Text.Json;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Fast corpus static gate for Wave 4d (#13451): verifies every committed native <c>worlds-quest.v1</c> file
/// in <c>content/worldrpg/packs/daggerfall.quests/worlds-quests/</c> deserializes strictly, passes schema
/// validation and <c>RustyWorlds.Questing.QuestKind.Check</c> with zero faults, and stays in sync with the
/// published and active quest corpus.
/// </summary>
public sealed class DaggerfallWorldsQuestCorpusTests
{
    private static readonly string QuestsPackDir = Path.Combine(
        TestData.RepositoryRoot, "content", "worldrpg", "packs", "daggerfall.quests");

    private static readonly string WorldsQuestsDir = Path.Combine(QuestsPackDir, DaggerfallQuestContent.RecordsFolder);

    private static readonly string[] ExtraActiveQuests =
    [
        "CUSTOM01",
        "MKTCLOSE",
        "POLTURN",
        "POLUNDER",
        "POLWORD",
    ];

    [Fact]
    public void Every_converted_worlds_quest_passes_schema_validation_and_QuestKind_Check()
    {
        string[] files = [.. Directory.GetFiles(WorldsQuestsDir, "*.json").Order(StringComparer.Ordinal)];
        Assert.Equal(250, files.Length);

        List<DaggerfallWorldsQuestDocument> docs = new(files.Length);
        foreach (string path in files)
        {
            DaggerfallWorldsQuestDocument? doc = JsonSerializer.Deserialize(
                File.ReadAllBytes(path),
                DaggerfallWorldsQuestJson.Default.DaggerfallWorldsQuestDocument);
            Assert.NotNull(doc);
            Assert.Equal(DaggerfallWorldsQuestDocument.CurrentFormat, doc!.Format);
            docs.Add(doc);
        }

        IReadOnlyList<string> faults = DaggerfallWorldsQuestBinder.CheckAll(docs);
        Assert.True(faults.Count == 0, $"QuestKind.Check / schema faults ({faults.Count}):\n" + string.Join('\n', faults.Take(20)));
    }

    [Fact]
    public void Converted_worlds_quests_cover_every_published_and_active_quest_deterministically()
    {
        string payloadPath = Path.Combine(QuestsPackDir, "payload.json");
        string legacyDir = Path.Combine(QuestsPackDir, DaggerfallQuestContent.RecordsFolder);
        List<DaggerfallQuestRecordFile> records = [.. Directory.GetFiles(legacyDir, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(path => new DaggerfallQuestRecordFile(Path.GetRelativePath(QuestsPackDir, path), File.ReadAllBytes(path)))];

        DaggerfallQuestSourceSet sources = DaggerfallQuestContent.Read([
            new DaggerfallQuestPackFiles("daggerfall.quests", File.ReadAllBytes(payloadPath), records),
        ]);

        HashSet<string> expectedNames = new(
            sources.Corpora.SelectMany(c => c.Categories).SelectMany(cat => cat.Names).Concat(ExtraActiveQuests),
            StringComparer.Ordinal);

        string[] committedFiles = [.. Directory.GetFiles(WorldsQuestsDir, "*.json").Order(StringComparer.Ordinal)];
        Dictionary<string, DaggerfallWorldsQuestDocument> committed = committedFiles
            .Select(path => JsonSerializer.Deserialize(File.ReadAllBytes(path), DaggerfallWorldsQuestJson.Default.DaggerfallWorldsQuestDocument)!)
            .ToDictionary(doc => doc.Name, StringComparer.Ordinal);

        Assert.Equal(expectedNames.Count, committed.Count);
        foreach (string name in expectedNames)
            Assert.True(committed.ContainsKey(name), $"Missing converted worlds-quest.v1 file for '{name}'.");

        // Spot-check key DEC-14 normalizations on representative quests.
        DaggerfallWorldsQuestDocument priceOfKnowledge = committed["00B00Y00"];
        Assert.DoesNotContain(priceOfKnowledge.Waits, w => w.Name == "clearclick");
        Assert.Single(priceOfKnowledge.Reminders);
        Assert.Contains(DaggerfallWorldsQuestEnds.Completed, priceOfKnowledge.Ends);
        Assert.Contains(DaggerfallWorldsQuestEnds.Expired, priceOfKnowledge.Ends);
        Assert.Contains(DaggerfallWorldsQuestEnds.CameToNothing, priceOfKnowledge.Ends);

        // Terminal clock with synchronous `have item` folds inline into `if-have-item` actions.
        DaggerfallWorldsQuestDocument thievesMetal = committed["O0B00Y00"];
        WorldsQuestLimitSpec deadline = Assert.Single(thievesMetal.Limits);
        Assert.Contains(deadline.Actions ?? [], a => a.Kind == "if-have-item" && a.ThenActions is { Count: > 0 });

        // L0B50Y11 infinite loop guard: S.14 prompt waits include `and-not yes` / `and-not no`.
        DaggerfallWorldsQuestDocument l0b50y11 = committed["L0B50Y11"];
        WorldsQuestWaitSpec s14 = Assert.Single(l0b50y11.Waits, w => w.Name == "s.14");
        WorldsQuestConditionSpec logic = Assert.Single(s14.When, c => c.Kind == "step-logic");
        Assert.Contains(logic.Terms ?? [], t => t.Op == "and-not" && t.Step == "yes");
        Assert.Contains(logic.Terms ?? [], t => t.Op == "and-not" && t.Step == "no");
    }
}
