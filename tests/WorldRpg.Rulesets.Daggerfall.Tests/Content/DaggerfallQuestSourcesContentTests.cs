using System.Text.Json.Nodes;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The native <c>worlds-quest.v1</c> quest records the classic quests pack carries, as the ruleset reads them:
/// every published/active quest resolves cleanly with its parts, limits, waits, and messages, and malformed records are refused.
/// </summary>
public sealed class DaggerfallQuestSourcesContentTests
{
    [Fact]
    public void Resolves_compiled_worlds_quests()
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;

        Assert.Equal(250, definitions.QuestSources.Quests.Count);
        Assert.Equal(250, definitions.QuestSources.Quests.Values.Count(quest => quest.Disposition == DaggerfallQuestDisposition.Compiled));

        DaggerfallQuestSourceDefinition quest = definitions.QuestSources.Resolve("00B00Y00.txt");
        Assert.Equal(DaggerfallQuestDisposition.Compiled, quest.Disposition);
        Assert.NotEmpty(quest.Messages);
        Assert.NotEmpty(quest.Worlds.Waits);
        Assert.NotEmpty(quest.Worlds.Limits);
        Assert.NotEmpty(quest.Worlds.Parts);
        Assert.Empty(quest.Diagnostics);
    }

    [Fact]
    public void Tables_keep_every_slot_and_alias()
    {
        DaggerfallQuestTables tables = TestPayload.Definitions.QuestSources.Tables;
        Assert.Equal(66, tables.Globals.Rows.Count);
        Assert.Equal(Enumerable.Range(0, 64), tables.Globals.Rows.Select(row => row.Id).Distinct().Order());
        Assert.Equal(5, tables.Globals.Lookup["Unused1"]);
        Assert.Equal(5, tables.Globals.Lookup["TookTheCure"]);
        Assert.Equal(10, tables.Globals.Lookup["Unused2"]);
        Assert.Equal(10, tables.Globals.Lookup["OpenedShapeshifters"]);
        Assert.Equal(17, tables.StaticMessages.Rows.Count);
        Assert.Equal(new[] { 0 }.Concat(Enumerable.Range(1000, 11)).Append(1045), tables.StaticMessages.Rows.Select(row => row.Id).Distinct().Order());
        Assert.Equal(new[] { "RumorsPostfailure", "RumorsPostFailure" }, tables.StaticMessages.Rows.Where(row => row.Id == 1006).Select(row => row.Name));
        Assert.Equal(1006, tables.StaticMessages.Lookup["rumorspostfailure"]);
    }

    [Fact]
    public void An_edited_record_declares_what_its_part_says()
    {
        JsonArray records = TestPayload.QuestRecords();
        JsonNode curevam = records.Single(record => record!["sourceFile"]!.GetValue<string>() == "$CUREVAM.txt")!;
        JsonNode foe = curevam["parts"]!.AsArray().Single(part => part!["name"]!.GetValue<string>() == "bloodfather")!;
        foe["foe"]!["count"] = 2;

        DaggerfallQuestResourceDefinition declared = TestPayload.WithQuests(records).QuestSources.Resources
            .Single(resource => resource.SourceFile == "$CUREVAM.txt" && resource.CanonicalId == "bloodfather");

        Assert.Equal(2, declared.Foe!.Count);
        Assert.Equal("ancient_vampire", declared.TargetCanonicalId);
        Assert.Equal(1, TestPayload.Definitions.QuestSources.Resources
            .Single(resource => resource.SourceFile == "$CUREVAM.txt" && resource.CanonicalId == "bloodfather").Foe!.Count);
    }

    [Fact]
    public void A_malformed_or_duplicate_quest_record_is_refused()
    {
        JsonArray misspelt = TestPayload.QuestRecords();
        misspelt.Add(JsonNode.Parse("""{"format":"wrong","name":"flawed","sourceFile":"flawed.txt","ends":[],"nothingEnd":"","parts":[],"limits":[],"waits":[],"reminders":[],"globals":[],"messages":[]}"""));
        DaggerfallContentException unknown = Assert.Throws<DaggerfallContentException>(() => TestPayload.WithQuests(misspelt));
        Assert.Contains(unknown.Diagnostics, diagnostic => diagnostic.Contains("unsupported format", StringComparison.OrdinalIgnoreCase) || diagnostic.Contains("malformed", StringComparison.OrdinalIgnoreCase));

        JsonArray twice = TestPayload.QuestRecords();
        twice.Add(twice[0]!.DeepClone());
        Assert.Contains(Assert.Throws<DaggerfallContentException>(() => TestPayload.WithQuests(twice)).Diagnostics,
            diagnostic => diagnostic.Contains("a quest has one record", StringComparison.Ordinal));
    }
}
