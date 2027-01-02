using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class QuestResourceSelectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_retained_item_and_foe_selects_actual_published_meaning_before_spawn(bool maximum)
    {
        var definitions = TestPayload.Definitions;
        var allocator = Allocator(definitions, maximum);
        var resources = definitions.QuestSources.Resources.Where(value => value.Kind is "item" or "foe").ToArray();
        Assert.Equal(988, resources.Length); // 250 active/published worlds-quest.v1 quests (21 unused __DEMO* fixtures retired).
        foreach (var source in resources)
        {
            var selected = allocator.Allocate("corpus/" + source.SourceFile, 0, source);
            Assert.Equal(DaggerfallQuestResourceBindingKind.Pending, selected.Binding.Kind);
            Assert.Empty(selected.Binding.ActorIds);
            Assert.Empty(selected.Binding.UniqueItemIds);
            Assert.Empty(selected.Binding.Stacks);
            Assert.NotNull(selected.Text);
            if (source.Kind == "item")
            {
                var item = Assert.IsType<DaggerfallCreatedItem>(selected.SelectedItem);
                Assert.True(definitions.TryResolveItem(new(item.Item.Value), out _));
                Assert.Equal(source.CanonicalId, item.Metadata.QuestItemSymbol);
                Assert.True(item.Quantity > 0);
                Assert.Equal(selected.Text!.Name, selected.Text.Details);
                if (item.TemplateIndex == 276)
                    Assert.Equal(item.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), selected.Text.Name);
                // The player is a male Breton: quest clothing keeps its catalog's gender, armor takes the player's, and
                // no other item takes either.
                IReadOnlyList<string> groups = definitions.ItemTemplateCatalog.Templates[item.TemplateIndex].Groups;
                string? gender = groups.Contains("WomensClothing") ? "female" : groups.Contains("MensClothing") || groups.Contains("Armor") ? "male" : null;
                Assert.Equal((gender is null ? null : "breton", gender), (item.Metadata.Race, item.Metadata.Gender));
            }
            else
            {
                var foe = Assert.IsType<DaggerfallQuestFoeSelection>(selected.SelectedFoe);
                var mobile = definitions.QuestSources.Tables.ActorItemTables.Foes.Resolve(source.TargetSourceSpelling!).Id;
                Assert.Equal(mobile, definitions.RequireActor(new(foe.Definition)).MobileId);
                Assert.InRange(foe.Count, 1, 8);
                Assert.Equal(mobile == 43 ? "King Lysandus" : definitions.Text.RequireInternalEntry("enemyNames", mobile < 128 ? mobile : 43 + mobile - 128),
                    selected.Text!.Name);
            }
        }
    }

    [Theory]
    [InlineData("B0B81Y02.txt", "i.06", 54, null)]
    [InlineData("C0B00Y14.txt", "i.00", 262, null)]
    [InlineData("N0B00Y16.txt", "crn", 90, null)]
    [InlineData("R0C11Y28.txt", "i.09", 23, null)]
    [InlineData("S0000501.txt", "reward1", -1, "magic-item.0036")]
    [InlineData("S0000502.txt", "reward", -1, "magic-item.0013")]
    public void Source_subclasses_resolve_to_native_template_or_regular_magic_ordinal(string file, string symbol, int template, string? magic)
    {
        var definitions = TestPayload.Definitions;
        var source = definitions.QuestSources.Resources.Single(value => value.SourceFile == file && value.CanonicalId == symbol);
        var item = Allocator(definitions).Allocate("exact", 0, source).SelectedItem!;
        if (magic is null) Assert.Equal(template, item.TemplateIndex);
        else Assert.Equal(magic, item.Metadata.Enchantment);
    }

    [Fact]
    public void Ordinary_start_retains_selected_items_foes_and_names_in_encoded_save_without_minting_entity_ids()
    {
        JsonArray root = TestPayload.QuestRecords();
        root.Add(JsonNode.Parse("""
            {"format":"worlds-quest.v1","name":"selected","displayName":"","sourceFile":"selected.txt","ends":["completed"],"nothingEnd":"completed",
             "parts":[
               {"name":"reward","kind":"item","atFirst":true,"shared":false,"mayLack":false,"canBeLost":false,"on":[],"sourceSpelling":"_reward_","target":"item","item":{"artifact":false,"class":4,"subclass":3}},
               {"name":"bloodfather","kind":"foe","atFirst":true,"shared":false,"mayLack":false,"canBeLost":false,"on":[],"sourceSpelling":"_bloodfather_","target":"ancient_vampire","foe":{"count":1}}
             ],
             "limits":[],"waits":[{"name":"begin","atFirst":true,"on":[],"repeats":false,"retriggers":false,"when":[],"actions":[]}],"reminders":[],"globals":[],"messages":[]}
            """));
        var definitions = TestPayload.WithQuests(root);
        DaggerfallQuestInstances quests = new(definitions, RandomMinimum.Create());
        quests.BindResourceAllocator(Allocator(definitions));
        var first = quests.Start(new("first", "selected.txt", "selected", DaggerfallQuestLifecycle.Active, null, [], []));
        var second = quests.Start(new("second", "selected.txt", "selected", DaggerfallQuestLifecycle.Active, null, [], []));
        Assert.Equal(2, first.Resources.Length);
        var firstItem = first.Resources.Single(value => value.SelectedItem is not null);
        var secondItem = second.Resources.Single(value => value.SelectedItem is not null);
        Assert.Equal("first", firstItem.SelectedItem!.Metadata.QuestId);
        Assert.Equal("second", secondItem.SelectedItem!.Metadata.QuestId);
        var encoded = JsonSerializer.SerializeToUtf8Bytes(quests.Capture(), DaggerfallSaveJsonContext.Default.DaggerfallQuestInstancesSave);
        DaggerfallQuestInstances restored = new(definitions, RandomMaximum.Create());
        restored.Restore(JsonSerializer.Deserialize(encoded, DaggerfallSaveJsonContext.Default.DaggerfallQuestInstancesSave)!);
        Assert.True(restored.TryGet("first", out var saved));
        foreach (var resource in first.Resources)
        {
            var retained = saved!.Resources.Single(value => value.Symbol == resource.Symbol);
            Assert.Equal(resource.SelectedItem, retained.SelectedItem);
            Assert.Equal(resource.SelectedFoe, retained.SelectedFoe);
            Assert.Equal(resource.Text, retained.Text);
        }
    }

    private static DaggerfallQuestResourceAllocator Allocator(DaggerfallDefinitions definitions, bool maximum = false) =>
        new(definitions, maximum ? RandomMaximum.Create() : RandomMinimum.Create(),
            new(definitions, maximum ? RandomMaximum.Create() : RandomMinimum.Create()),
            new(definitions, maximum ? RandomMaximum.Create() : RandomMinimum.Create()),
            () => new(4, "breton", "male", 17), _ => default, _ => 0,
            item => Presentation.DaggerfallInventoryPresentation.DescribeCreatedItem(definitions, item));

    [Theory]
    [InlineData(5, "Sabretooth Tiger")]
    [InlineData(30, "Ancient Vampire")]
    public void Foe_type_names_use_the_published_localized_enemy_list(int mobile, string name)
    {
        var definitions = TestPayload.Definitions;
        var declaration = definitions.QuestSources.Resources.First(value => value.Kind == "foe"
            && definitions.QuestSources.Tables.ActorItemTables.Foes.Resolve(value.TargetSourceSpelling!).Id == mobile);
        Assert.Equal(name, Allocator(definitions).Allocate("names", 0, declaration).Text!.Name);
    }

    [Fact]
    public void Item_presentation_retains_book_title_and_material_names()
    {
        var definitions = TestPayload.Definitions;
        DaggerfallItemFactory factory = new(definitions, RandomMinimum.Create());
        var weapon = factory.Create(new("Weapons", "names/weapon", DaggerfallItemOwner.Player, TemplateIndex: 113, Material: "steel"));
        Assert.Equal("Steel Dagger", Presentation.DaggerfallInventoryPresentation.DescribeCreatedItem(definitions, weapon));
        var book = factory.Create(new("Books", "names/book", DaggerfallItemOwner.Player, TemplateIndex: 277, BookId: 1));
        Assert.Equal(definitions.Books.Books[1].Title, Presentation.DaggerfallInventoryPresentation.DescribeCreatedItem(definitions, book));
    }
}
