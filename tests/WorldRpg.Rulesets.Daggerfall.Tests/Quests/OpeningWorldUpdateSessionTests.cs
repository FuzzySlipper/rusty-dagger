using System.Text.Json.Nodes;
using Rusty.Engine;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A new game whose opening quest updates the world as it starts: the start place is built with the variant the quest's
/// startup actually selects, as the quest runner runs it, so an update a false condition or a waiting prompt holds back
/// leaves the place, and the save, at its base.
/// </summary>
public sealed class OpeningWorldUpdateSessionTests
{
    private static readonly DaggerfallSiteId Charing = new(17, 4);
    private static readonly DaggerfallWorldProfileKey Exterior = DaggerfallWorldProfileIds.Exterior(Charing);
    private const string Update = "worldupdate location at 4 in region 17 variant closed";

    private static readonly SharedFixture<AssembledWorld> Shared = new(() =>
    {
        JsonArray records = TestPayload.QuestRecords();
        records.Add(JsonNode.Parse("""
            {"format":"worlds-quest.v1","name":"GATED","displayName":"GATED","sourceFile":"GATED.txt","ends":["completed"],"nothingEnd":"completed","parts":[],"limits":[],
             "waits":[
               {"name":"enabled","atFirst":true,"on":["fact-changed"],"repeats":false,"retriggers":false,"when":[{"kind":"fact-equals","factKey":"never","factValue":"1"}],"actions":[]},
               {"name":"begin","atFirst":true,"on":["step-came"],"repeats":false,"retriggers":false,"when":[{"kind":"step-logic","terms":[{"op":"when","step":"enabled"}]}],"ends":"completed",
                "actions":[{"kind":"world-update","worldUpdate":{"kind":"location","region":17,"location":4,"variant":"closed"}}]}
             ],"reminders":[],"globals":[],"messages":[{"id":10,"lines":["Close the market?"]}]}
            """)!);
        records.Add(JsonNode.Parse("""
            {"format":"worlds-quest.v1","name":"ASKED","displayName":"ASKED","sourceFile":"ASKED.txt","ends":["completed"],"nothingEnd":"completed","parts":[],"limits":[],
             "waits":[
               {"name":"begin","atFirst":true,"on":[],"repeats":false,"retriggers":false,"when":[],"opens":["yes","no"],"actions":[{"kind":"prompt","targets":["yes","no"],"messageId":10}]},
               {"name":"yes","atFirst":false,"on":["prompt-answered"],"repeats":false,"retriggers":false,"when":[{"kind":"fact-equals","factKey":"prompt:begin","factValue":"yes"}],"ends":"completed",
                "actions":[{"kind":"world-update","worldUpdate":{"kind":"location","region":17,"location":4,"variant":"closed"}}]},
               {"name":"no","atFirst":false,"on":["prompt-answered"],"repeats":false,"retriggers":false,"when":[{"kind":"fact-equals","factKey":"prompt:begin","factValue":"no"}],"ends":"completed","actions":[]}
             ],"reminders":[],"globals":[],"messages":[{"id":10,"lines":["Close the market?"]}]}
            """)!);
        return new AssembledWorld(TestPayload.WithQuests(records));
    });

    [Theory]
    [InlineData("GATED.txt")]
    [InlineData("ASKED.txt")]
    public void An_opening_world_update_the_quest_does_not_reach_leaves_the_start_place_and_the_save_at_base(string quest)
    {
        DaggerfallSession game = NewGame(Shared.Value, quest);
        Assert.Same(Shared.Value.Profiles.Require(Exterior), game.Sites.Projection.Inputs);
        Advance(game);
        Assert.Empty(DaggerfallSavePayload.Read(game.CaptureSave()).WorldVariants);
        Assert.Same(Shared.Value.Profiles.Require(Exterior), game.Sites.Projection.Inputs);
    }

    [Fact]
    public void An_opening_world_update_the_quest_takes_as_it_starts_is_built_into_the_start_place()
    {
        DaggerfallSession game = NewGame(Shared.Value, "MKTCLOSE.txt");
        DaggerfallSiteProfile built = game.Sites.Projection.Inputs;
        Assert.NotSame(Shared.Value.Profiles.Require(Exterior), built);
        Assert.Contains(built.Geometry.Meshes, mesh => mesh.ModelId == "41239");
        Advance(game);
        Assert.Equal(new DaggerfallWorldVariantSave(Charing.Region, Charing.Index, "closed"),
            Assert.Single(DaggerfallSavePayload.Read(game.CaptureSave()).WorldVariants));
        Assert.Same(built, game.Sites.Projection.Inputs);
    }

    private static void Advance(DaggerfallSession game) => game.Update(new ProductUpdate(OuterUpdate(1), []));

    /// <summary>A quick-started new game in Charing's market lane whose one opening quest is <paramref name="quest"/>.</summary>
    private static DaggerfallSession NewGame(AssembledWorld world, string quest)
    {
        DaggerfallSiteProfile exterior = world.Profiles.Require(Exterior);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        PopulateContent(content, Assembly.Value.Assemble(Exterior, "closed"));
        foreach (DaggerfallSiteProfile near in world.NearbyExteriors(Charing)) AssembledWorldRun.Admit(content, near);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), PerceptionFake.Create().Service);
        DaggerfallSessionComposition composition = new(world.Definitions, exterior, DaggerfallTuning.Defaults, world.Identity)
        {
            Profiles = world.Profiles,
            Blocks = world.Blocks,
            StartPose = new("start", new WorldPoint(312.4F, 0F, -362.8F), 1.5708F, 0F),
            NewGameQuests = [quest],
            QuestAdmission = new(DaggerfallQuestContent.Admit(world.Definitions.QuestSources, DaggerfallWorldsQuestBinder.ValidateAndCheck).Receipts),
        };
        using DaggerfallSession title = DaggerfallSession.StartNew(engine.Context, composition);
        NewGameSessionTests.Commit(title);
        return Assert.IsType<DaggerfallSession>(title.CreateNewGame());
    }
}
