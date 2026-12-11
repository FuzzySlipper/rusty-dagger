using System.Text.Json.Nodes;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Den #11224: an actor's look is an art record named in content, on its template or spec, one for every gender or one
/// per gender. A spec inherits its template's look unless it names its own. Content says nothing of how a look draws.
/// </summary>
public sealed class ActorLookContentTests
{
    [Fact]
    public void The_orc_sellsword_looks_like_the_orc_and_the_barbarian_by_gender_and_specs_without_a_look_have_none()
    {
        DaggerfallActorCatalog catalog = TestPayload.Definitions.ActorCatalog;
        DaggerfallActorLook look = Assert.IsType<DaggerfallActorLook>(catalog.Specs["hire-orc-sellsword"].Look);
        Assert.Equal(("npc-503", "npc-469", (string?)null), (look.For("male"), look.For("Female"), look.For("unspecified")));
        Assert.Null(catalog.Specs["town-fighters-guild-member"].Look);
        Assert.Same(look, TestPayload.Definitions.RequireActor(new DaggerfallActorId("hire-orc-sellsword")).Look);
        Assert.Contains("npc-503", catalog.Looks);
    }

    /// <summary>Den #11231: every hire draws as a splat character of its role; a missing role takes the nearest for now.</summary>
    [Theory]
    [InlineData("hire-road-guard", "npc-470", "npc-469")]
    [InlineData("hire-mercenary", "npc-462", "npc-463")]
    [InlineData("hire-orc-sellsword", "npc-503", "npc-469")]
    [InlineData("hire-knight-retainer", "npc-470", "npc-469")]
    [InlineData("hire-battle-mage", "npc-472", "npc-471")]
    public void Every_hire_looks_like_a_splat_character_by_gender(string spec, string male, string female)
    {
        DaggerfallActorLook look = Assert.IsType<DaggerfallActorLook>(TestPayload.Definitions.ActorCatalog.Specs[spec].Look);
        Assert.Equal((male, female), (look.For("male"), look.For("female")));
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(TestContentFiles.Read(Path.Combine(TestData.RepositoryRoot, "content",
            "worldrpg/packs/daggerfall.art-replacements/payload.json")), "daggerfall.art-replacements");
        Assert.True(art.Depicts(male) && art.Depicts(female));
    }

    [Fact]
    public void A_cast_individual_names_its_own_look()
    {
        DaggerfallActorLook look = Assert.IsType<DaggerfallActorLook>(TestPayload.Definitions.ActorCatalog.Specs.Values
            .First(spec => spec.Family == ActorSpawnerFamily.Cast && spec.Look is not null).Look);
        Assert.NotNull(look.Every);
        Assert.Contains(TestPayload.Definitions.ActorCatalog.ProjectCastIndividuals().Values, cast => cast.Look == look.Every);
    }

    [Fact]
    public void A_templates_look_reaches_its_specs_unless_they_name_their_own()
    {
        JsonObject sections = TestPayload.Sections("actorTemplateClasses");
        Template(sections, "actorTemplateClasses", "warrior")["look"] = "npc-470";
        DaggerfallDefinitions definitions = DaggerfallBaseContent.Read(TestPayload.Splice(sections));

        DaggerfallActorLook inherited = Assert.IsType<DaggerfallActorLook>(definitions.ActorCatalog.Specs["town-fighters-guild-member"].Look);
        Assert.Same(definitions.ActorCatalog.Templates["warrior"].Look, inherited);
        Assert.Equal(("npc-470", "npc-470"), (inherited.For("male"), inherited.For("female")));
        Assert.Equal("npc-469", definitions.ActorCatalog.Specs["hire-road-guard"].Look!.For("female"));
    }

    [Theory]
    [InlineData("{\"kind\":\"mobile\"}", "names unknown gender 'kind'")]
    [InlineData("{\"elder\":\"npc-381\"}", "names unknown gender 'elder'")]
    [InlineData("{\"male\":\"\"}", "must name an art record id")]
    [InlineData("{}", "names no art record")]
    [InlineData("143", "look' must be")]
    public void A_look_that_names_no_art_record_is_refused_as_it_loads(string look, string refusal)
    {
        JsonObject sections = TestPayload.Sections("actorSpecsPartyHire");
        Spec(sections, "actorSpecsPartyHire", "hire-road-guard")["look"] = JsonNode.Parse(look);
        DaggerfallContentException refused = Assert.Throws<DaggerfallContentException>(() => DaggerfallBaseContent.Read(TestPayload.Splice(sections)));
        Assert.Contains(refused.Diagnostics, diagnostic => diagnostic.Contains("hire-road-guard", StringComparison.Ordinal)
            && diagnostic.Contains(refusal, StringComparison.Ordinal));
    }

    [Fact]
    public void Two_cast_individuals_cannot_both_look_like_one_record()
    {
        JsonObject sections = TestPayload.Sections("actorSpecsCast");
        JsonObject[] cast = [.. sections["actorSpecsCast"]!["specs"]!.AsArray().Select(spec => spec!.AsObject()).Where(spec => spec["look"] is not null).Take(2)];
        cast[1]["look"] = cast[0]["look"]!.DeepClone();
        DaggerfallContentException refused = Assert.Throws<DaggerfallContentException>(() => DaggerfallBaseContent.Read(TestPayload.Splice(sections)));
        Assert.Contains(refused.Diagnostics, diagnostic => diagnostic.Contains("already the look of", StringComparison.Ordinal));
    }

    private static JsonObject Template(JsonObject sections, string section, string id) =>
        sections[section]!["templates"]!.AsArray().First(entry => entry!["id"]!.GetValue<string>() == id)!.AsObject();

    private static JsonObject Spec(JsonObject sections, string section, string id) =>
        sections[section]!["specs"]!.AsArray().First(entry => entry!["id"]!.GetValue<string>() == id)!.AsObject();
}
