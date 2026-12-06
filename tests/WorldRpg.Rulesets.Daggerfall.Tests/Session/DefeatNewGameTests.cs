using Rusty.Engine;
using WorldRpg.Host;
using WorldRpg.Kit;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// New game on the death screen starts the game the player is in again, driven through the Host product: the combat
/// start goes straight into another fight and the classic game opens character creation, neither stopping at the title.
/// </summary>
public sealed class DefeatNewGameTests
{
    [Fact]
    public void New_game_after_a_death_in_the_combat_start_starts_another_combat_start()
    {
        using Run run = new(videosEnabled: true);
        run.Product.Update(new ProductUpdate(OuterUpdate(1), [Ui("""{"action":"bundle-select","key":"daggerfall.combat-start"}"""), Ui("""{"action":"begin"}""")]));
        FinishLoading(run.Product, 1);
        DaggerfallSession fallen = RunningSession(run.Product);
        Assert.Equal(DaggerfallWorldProfileIds.Dungeon(PrivateersHold), fallen.Sites.ActiveProfile);

        run.Product.MarkDead();
        // New game waits for the fade to black: chosen over the fall, it is not taken.
        run.Product.Update(new ProductUpdate(OuterUpdate(2), [Ui("""{"action":"death-new-game"}""")]));
        Assert.Null(run.Product.Loading);
        Assert.InRange(fallen.DeathView.Fade, 0d, .05d);
        FinishDeathFade(run.Product, 2);
        run.Product.Update(new ProductUpdate(OuterUpdate(2), [Ui("""{"action":"death-new-game"}""")]));
        Assert.Equal("Starting a new game", run.Product.Loading?.Title);
        FinishLoading(run.Product, 2);

        Assert.Equal(ProductMode.Playing, run.Product.Mode);
        DaggerfallSession game = RunningSession(run.Product);
        Assert.NotSame(fallen, game);
        Assert.Equal(DaggerfallWorldProfileIds.Dungeon(PrivateersHold), game.Sites.ActiveProfile);
        Assert.Equal("class16", game.State.Character.Capture().CareerId);
        Assert.True(game.State.WeaponDrawn);
    }

    [Fact]
    public void New_game_after_a_death_in_the_classic_game_opens_character_creation()
    {
        // Without the opening's videos the new game goes straight into play.
        using Run run = new(videosEnabled: false);
        run.Product.Update(new ProductUpdate(OuterUpdate(1), [Ui("""{"action":"character-begin"}""")]));
        run.Product.Update(new ProductUpdate(OuterUpdate(2), [Ui("""{"action":"character-quick-start","name":"","race":"breton","gender":"male","faceIndex":0,"reflexes":2,"career":"class16"}""")]));
        FinishLoading(run.Product, 2);
        DaggerfallSession fallen = RunningSession(run.Product);
        Assert.Equal(ProductMode.Playing, run.Product.Mode);

        run.Product.MarkDead();
        FinishDeathFade(run.Product, 3);
        run.Product.Update(new ProductUpdate(OuterUpdate(3), [Ui("""{"action":"death-new-game"}""")]));
        FinishLoading(run.Product, 3);

        // A new classic game begins with a character, so the fresh title opens its creation rather than waiting for Begin.
        DaggerfallSession title = RunningSession(run.Product);
        Assert.NotSame(fallen, title);
        Assert.Equal(ProductMode.Title, run.Product.Mode);
        Assert.NotNull(title.State.Character.Pending);
    }

    /// <summary>The Host product over the committed bundles, at the classic title.</summary>
    private sealed class Run : IDisposable
    {
        internal Run(bool videosEnabled)
        {
            string root = TestData.RepositoryRoot;
            DaggerfallSiteProfile inputs = ReadInputs(root);
            List<string> releases = [];
            ContentFake content = new(releases);
            PopulateContent(content, inputs);
            SpatialFake spatial = SpatialFake.Create(inputs.Geometry.Spatial[0].Sha256, releases);
            EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), PerceptionFake.Create().Service);
            ProductInputConfiguration input = new(default, default, ReadOnlyMemory<ProductInputDescriptor>.Empty, ReadOnlyMemory<ProductInputMapping>.Empty);
            Product = new(new ProductCreateContext(engine.Context, FullContent(root), input), new TestDaggerfallRuleset(videosEnabled),
                new GameBundleId("daggerfall.classic"));
            Product.Start();
        }

        internal WorldRpgProduct Product { get; }

        public void Dispose() => Product.Dispose();
    }
}
