using System.Numerics;
using Rusty.Engine;
using WorldRpg.Host;
using WorldRpg.Kit;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The developer town-start bundle begins an ordinary quick-started game in Charing's streets in the
/// morning, with gold for its services, and the general store's shopkeeper is reached through its door.
/// </summary>
public sealed class TownStartBundleTests
{
    private const string Bundle = "daggerfall.town-start";
    private static readonly DaggerfallSiteBuildingId GeneralStore = new(2, 1, 0); // GENRAL01

    [Fact]
    public void Begin_alone_starts_a_town_game_with_a_quick_started_character_and_no_opening_cinematics()
    {
        string root = TestData.RepositoryRoot;
        ProductContent full = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        foreach (DaggerfallSiteProfile near in new AssembledWorld().NearbyExteriors(exterior.Site!.Value)) AssembledWorldRun.Admit(content, near);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), PerceptionFake.Create().Service);
        ProductInputConfiguration input = new(default, default, ReadOnlyMemory<ProductInputDescriptor>.Empty, ReadOnlyMemory<ProductInputMapping>.Empty);
        TestDaggerfallRuleset ruleset = new(videosEnabled: true);
        using WorldRpgProduct product = new(new ProductCreateContext(engine.Context, full, input), ruleset, new GameBundleId(Bundle));
        product.Start();

        product.Update(new ProductUpdate(OuterUpdate(1), [Ui("""{"action":"begin"}""")]));
        FinishLoading(product, 1);

        Assert.Equal(ProductMode.Playing, product.Mode);
        DaggerfallSession game = RunningSession(product);
        Assert.Equal(exterior.ProfileKey, game.Sites.ActiveProfile);
        Assert.False(string.IsNullOrWhiteSpace(game.State.Character.Capture().Name));
        Assert.True(game.State.Currency.Read().Gold >= 5000UL);

        // The title session's end leaves the sky a game that starts outdoors has already put up.
        Assert.True(engine.BackdropLinked);
        Assert.True(engine.Clouds.Last().Coverage > 0);
    }

    [Fact]
    public void A_quick_started_town_game_begins_in_charing_and_walks_into_an_open_shop_with_a_merchant()
    {
        string root = TestData.RepositoryRoot;
        ProductContent full = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteProfile store = Assembled(DaggerfallWorldProfileIds.Interior(Charing, new(2, 1, 0)));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        PopulateContent(content, store);
        // The town's exterior streams the assembled exteriors around it.
        foreach (DaggerfallSiteProfile near in new AssembledWorld().NearbyExteriors(exterior.Site!.Value)) AssembledWorldRun.Admit(content, near);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        PerceptionFake perception = PerceptionFake.Create();
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service);
        ProductInputConfiguration input = new(default, default, ReadOnlyMemory<ProductInputDescriptor>.Empty, ReadOnlyMemory<ProductInputMapping>.Empty);
        TestDaggerfallRuleset ruleset = new(videosEnabled: false);
        using WorldRpgProduct product = new(new ProductCreateContext(engine.Context, full, input), ruleset, new GameBundleId(Bundle));
        product.Start();
        Assert.Equal(Bundle, engine.PublishedNested("bundles", "current"));

        product.Update(new ProductUpdate(OuterUpdate(1), [Ui("""{"action":"character-quick-start","name":"","race":"breton","gender":"male","faceIndex":0,"reflexes":2,"career":"class16"}""")]));
        FinishLoading(product, 1);
        DaggerfallSession game = RunningSession(product);
        Assert.NotEqual(ProductMode.Title, product.Mode);
        Assert.Equal(exterior.ProfileKey, game.Sites.ActiveProfile);
        Assert.Equal(new DaggerfallSiteId(17, 4), game.Site.ActiveSite!.Id);
        // The start pack's gold, plus whatever the quick-started background grants.
        Assert.True(game.State.Currency.Read().Gold >= 5000UL, $"{game.State.Currency.Read().Gold} gold");
        Assert.Empty(game.State.Quests.All);
        Assert.Equal(9, DaggerfallSavePayload.Read(game.CaptureSave()).Calendar.Hour);

        // The sheet explains its values: an attribute in the donor's own words, resolved for this player.
        product.Update(new ProductUpdate(OuterUpdate(2), []));
        Dictionary<string, object?> sheet = Assert.IsType<Dictionary<string, object?>>(Assert.IsType<Dictionary<string, object?>>(engine.Published())["character"]);
        Dictionary<string, object?> strength = Assert.IsType<object[]>(sheet["attributes"]).Cast<Dictionary<string, object?>>().Single(stat => (string)stat["id"]! == "strength");
        string description = Assert.IsType<string>(strength["description"]);
        Assert.StartsWith("Strength governs encumbrance", description, StringComparison.Ordinal);
        Assert.DoesNotContain("%", description, StringComparison.Ordinal);
        // Every attribute explains itself, Reflexes included, which has no classic text record.
        Assert.All(Assert.IsType<object[]>(sheet["attributes"]).Cast<Dictionary<string, object?>>(), stat => Assert.IsType<string>(stat["description"]));
        Assert.All(Assert.IsType<object[]>(sheet["resources"]).Cast<Dictionary<string, object?>>(), resource => Assert.IsType<string>(resource["description"]));

        // The town's "Where is" directory lists its shops, guilds, temples and taverns under their kinds, as the
        // donor's does, and leaves out its walls and houses: Charing has many wall segments, none of them a topic.
        IReadOnlyList<DaggerfallDialogueTopicOption> directory = game.DialogueDirections.Directory();
        DaggerfallDialogueTopicOption[] buildings = [.. directory.Where(topic => topic.Id.StartsWith("direction:building:", StringComparison.Ordinal))];
        Assert.NotEmpty(buildings);
        Assert.DoesNotContain(buildings, topic => topic.Label.Contains("City Wall", StringComparison.Ordinal));
        Assert.All(buildings, topic => Assert.Contains(topic.Category, DaggerfallDialogueTopicGroups.BuildingCategories.Values.Select(category => category.Label)));
        Assert.Contains(buildings, topic => topic.Category == "General stores");
        Assert.All(directory.Except(buildings), topic => Assert.NotNull(topic.Category));

        // Facing the store's door with only it seen, an ordinary interaction enters during opening hours.
        DaggerfallDoorView door = game.Sites.Projection.Doors.Read(exterior.Doors.First(value => value.ExteriorBuilding == GeneralStore).Id);
        game.State.PlayerControl.MoveTo(door.Pose.Translation + Vector3.UnitZ);
        game.State.PlayerControl.YawRadians = 0;
        game.State.PlayerControl.PitchRadians = 0;
        perception.Responder = request => Receipt([.. request.Targets.Span.ToArray().Select(target => new PerceptionPair(1, target.Entity, 1, 1,
            target.Entity == door.Entity.Value ? PerceptionPairKind.Visible : PerceptionPairKind.Occluded, 1))]);
        spatial.FloorHit = request => request.Direction.Y < -.5 ? default : new SpatialHit
        {
            Present = true, Kind = SpatialHitKind.Entity, Entity = door.Entity.Value, Point = door.Pose.Translation, Distance = 1,
        };
        game.Update(new ProductUpdate(OuterUpdate(2), [.. Tap("interact")]));
        Assert.True(game.ActivationPanel.View.Applied, game.ActivationPanel.View.Message);
        var greeting = game.DungeonText.Projection!;
        game.Update(new ProductUpdate(OuterUpdate(3), [Ui(System.Text.Json.JsonSerializer.Serialize(new
            { action = "dungeon-text-close", item = greeting.ActionId, revision = greeting.Revision.ToString() }))]));
        // The door swings before the loading screen covers it.
        ulong step = 4;
        for (; step < 64 && product.Loading is null; step++) product.Update(new ProductUpdate(OuterUpdate(step), []));
        FinishLoading(product, step);
        Assert.Equal(DaggerfallWorldProfileIds.Interior(exterior.ProfileKey.Site, GeneralStore), game.Sites.ActiveProfile);
        Assert.Empty(game.State.Crime.Incidents);

        // Inside the store the directory still answers, pointing from the store's door to each building.
        DaggerfallDialogueTopicOption armorer = game.DialogueDirections.Directory().First(topic => topic.Category == "Armorers");
        DaggerfallDialogueDestination answer = Assert.IsType<DaggerfallDialogueDestination>(game.DialogueDirections.Resolve(armorer.Id));
        Assert.Contains(answer.Hint, new[] { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" });

        DaggerfallNpc merchant = Assert.Single(game.State.Npcs.All,
            npc => npc.Kind == DaggerfallNpcKind.Static && npc.Profile == game.Sites.ActiveProfile && npc.Services.Contains("shop"));
        Assert.Equal(DaggerfallServiceDenial.None, game.State.Services.ProviderAvailable(new(merchant.DurableId, merchant.Site, "shop")));
    }

    /// <summary>
    /// The developer wilderness start begins the same quick-started game at noon outside a lone dungeon in the
    /// Daggerfall region's woodland, so nature and terrain can be looked at without character creation or a journey.
    /// </summary>
    [Fact]
    public void Begin_alone_starts_a_wilderness_game_at_noon_outside_the_hawkston_cemetery()
    {
        string root = TestData.RepositoryRoot;
        ProductContent full = FullContent(root);
        DaggerfallSiteProfile exterior = Assembled(DaggerfallWorldProfileIds.Exterior(HawkstonCemetery));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, exterior);
        foreach (DaggerfallSiteProfile near in new AssembledWorld().NearbyExteriors(exterior.Site!.Value)) AssembledWorldRun.Admit(content, near);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), PerceptionFake.Create().Service);
        ProductInputConfiguration input = new(default, default, ReadOnlyMemory<ProductInputDescriptor>.Empty, ReadOnlyMemory<ProductInputMapping>.Empty);
        TestDaggerfallRuleset ruleset = new(videosEnabled: true);
        using WorldRpgProduct product = new(new ProductCreateContext(engine.Context, full, input), ruleset, new GameBundleId("daggerfall.wild-start"));
        product.Start();

        product.Update(new ProductUpdate(OuterUpdate(1), [Ui("""{"action":"begin"}""")]));
        FinishLoading(product, 1);

        Assert.Equal(ProductMode.Playing, product.Mode);
        DaggerfallSession game = RunningSession(product);
        Assert.Equal(exterior.ProfileKey, game.Sites.ActiveProfile);
        Assert.Empty(game.State.Quests.All);
        Assert.Equal(12, DaggerfallSavePayload.Read(game.CaptureSave()).Calendar.Hour);

        product.Update(new ProductUpdate(OuterUpdate(2), [Ui("""{"action":"map-open","open":true}""")]));
        // The cemetery is a site with an exterior, so its map is the site's own.
        Assert.Equal("city", engine.PublishedNested("map", "kind"));
    }
}
