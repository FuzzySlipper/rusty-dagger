using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Testing;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The sea's waves (#10910): the wind they stand to builds and falls with the weather and holds its bearing while the sea
/// is in view; the sea's sheets are cut into tiles near the player, fine where the waves move them; and the water's
/// material hands the sea's shader the wind, the fetch and the reach its mesh moves to.
/// </summary>
public sealed class DaggerfallSeaTests
{
    private static readonly DaggerfallWaterTuning Water = DaggerfallWaterTuning.Default;
    private const double Pixel = DaggerfallExteriorCellResidency.CellSize;

    [Fact]
    public void Waves_stand_to_the_weathers_wind_at_once_then_build_and_fall_over_game_hours()
    {
        DaggerfallSeaWind wind = new(Water);
        wind.Follow(100, .1f, 90);
        Assert.Equal(Water.WindFor(.1f), wind.Now.Speed, 4);

        // A storm comes: after its build time the waves have gone most of the way, not all of it.
        wind.Follow(100 + Water.BuildHours, .9f, 90);
        float gale = Water.WindFor(.9f), calm = Water.WindFor(.1f);
        Assert.Equal(calm + ((gale - calm) * (1 - MathF.Exp(-1))), wind.Now.Speed, 3);

        // A night's rest passes the hours at once; the clock running back passes none.
        wind.Follow(120, .9f, 90);
        Assert.Equal(gale, wind.Now.Speed, 3);
        wind.Follow(110, .1f, 90);
        Assert.Equal(gale, wind.Now.Speed, 3);
    }

    [Fact]
    public void The_waves_bearing_holds_while_the_sea_is_in_view_and_takes_the_wind_up_when_it_is_next_shown()
    {
        DaggerfallSeaWind wind = new(Water);
        // Toward the compass's east is +x; toward its south, +z.
        wind.Follow(0, .5f, 90);
        Assert.Equal(0, wind.Now.Bearing, 4);

        wind.Follow(1, .5f, 180);
        Assert.Equal(0, wind.Now.Bearing, 4);

        wind.Release();
        wind.Follow(2, .5f, 180);
        Assert.Equal(MathF.PI / 2, wind.Now.Bearing, 4);
    }

    [Fact]
    public void A_far_sea_pixel_draws_one_sheet_and_a_near_one_its_tiles_fine_only_within_the_waves_reach()
    {
        DaggerfallHorizon.SeaPiece whole = Assert.Single(DaggerfallHorizon.SeaPieces(-Pixel, Pixel / 2));
        Assert.Null(whole.Tile);

        // The player stands in the pixel's middle: every tile draws, side by side, the ones about the player fine.
        DaggerfallHorizon.SeaPiece[] tiles = [.. DaggerfallHorizon.SeaPieces(Pixel / 2, Pixel / 2)];
        Assert.Equal(64, tiles.Length);
        Assert.Equal(64, tiles.Select(tile => tile.Tile).Distinct().Count());
        Assert.Equal(64, tiles.Select(tile => (tile.Offset.X, tile.Offset.Z)).Distinct().Count());
        Assert.All(tiles, tile => Assert.InRange(tile.Offset.X, 0, (float)(Pixel * 7 / 8) + .01f));
        DaggerfallHorizon.SeaPiece[] fine = [.. tiles.Where(tile => tile.Fine)];
        Assert.InRange(fine.Length, 4, 36);
        Assert.Contains(fine, tile => tile.Offset.X < Pixel / 2 && tile.Offset.X + (Pixel / 8) > Pixel / 2);
        Assert.DoesNotContain(fine, tile => tile.Offset == Vector3.Zero);

        // Just outside the pixel, the tiles toward the player are fine and the rest coarse.
        DaggerfallHorizon.SeaPiece[] beside = [.. DaggerfallHorizon.SeaPieces(-10, Pixel / 2)];
        Assert.Equal(64, beside.Length);
        Assert.Contains(beside, tile => tile.Fine);
        Assert.All(beside.Where(tile => tile.Fine), tile => Assert.True(tile.Offset.X < 225 - 10));
    }

    [Fact]
    public void Every_sea_tile_has_its_own_identity_apart_from_the_sheets_rivers_and_ground_cover()
    {
        HashSet<ulong> ids = [DaggerfallPresentationObjectIds.Sea(3, 4), DaggerfallPresentationObjectIds.River(3, 4), DaggerfallPresentationObjectIds.GroundCover];
        for (int tile = 0; tile < 64; tile++)
        {
            Assert.True(ids.Add(DaggerfallPresentationObjectIds.SeaTile(3, 4, tile, fine: false)));
            Assert.True(ids.Add(DaggerfallPresentationObjectIds.SeaTile(3, 4, tile, fine: true)));
            Assert.True(ids.Add(DaggerfallPresentationObjectIds.SeaTile(-1, 4, tile, fine: true)));
        }
        Assert.All(ids, id => Assert.InRange(id, 1UL, DaggerfallPresentationObjectIds.Maximum));
        Assert.Throws<ArgumentOutOfRangeException>(() => DaggerfallPresentationObjectIds.SeaTile(3, 4, 64, fine: false));
    }

    [Fact]
    public void The_seas_shader_takes_the_wind_and_fetch_and_lets_the_mesh_move_only_where_its_reach_is_given()
    {
        RenderResource shader = Resource(1);
        DaggerfallSeaMaps maps = new(Resource(2), Resource(3));
        DaggerfallSeaWind.Blowing gale = new(MathF.PI / 2, Water.WindFor(.9f));

        MaterialShader near = Water.SeaShader(shader, maps, gale, Water.Fetch.X, 200, new(1, .5f, 0, 0), Vector3.One);
        Assert.Equal(new Vector4(MathF.PI / 2, Water.HighestWaves, gale.Speed, Water.Fetch.X), near.Parameter0);
        Assert.Equal(200, near.Parameter1.W);
        Assert.Equal(new Vector2(1, .5f), new Vector2(near.Parameter2.X, near.Parameter2.Y));
        Assert.True(near.DisplacementBound >= Water.HighestWaves);

        Assert.Equal(new RenderResourceReference(maps.Ripples), near.TextureA);
        Assert.Equal(new RenderResourceReference(maps.Foam), near.TextureB);

        MaterialShader river = Water.SeaShader(shader, maps, gale, Water.Fetch.Y, 0, default, Vector3.One);
        Assert.Equal(0, river.DisplacementBound);
        Assert.Equal(Water.Fetch.Y, river.Parameter0.W);

        // The shader ripples the water in place of the Engine; without it the Engine's own ripples stay.
        Assert.Equal(0, Water.Material(default, Vector3.One, near).NormalScale);
        Assert.Equal(Water.Ripple, Water.Material(default, Vector3.One, null).NormalScale);

        // Classic river fallback drifts downstream along -v and enables optical absorption and refraction (#12716);
        // overland water binds both maps without displacing vertices.
        MaterialRequest classicRiver = Water.Material(default, Vector3.One, null, river: true);
        Assert.Equal(0, classicRiver.Water.FoamScroll.X);
        Assert.True(classicRiver.Water.FoamScroll.Y < 0);
        Assert.Equal(DaggerfallWaterTuning.RiverAbsorptionColor, classicRiver.Water.AbsorptionColor);
        Assert.Equal(Water.DepthMetres, classicRiver.Water.AbsorptionDistance);
        Assert.Equal(DaggerfallWaterTuning.RiverRefraction, classicRiver.Water.Refraction);

        MaterialRequest shaderRiver = Water.Material(default, Vector3.One, river, river: true);
        Assert.Equal(0, shaderRiver.Shader.DisplacementBound);
        Assert.True(shaderRiver.Water.AbsorptionDistance > 0f);
        Assert.True(shaderRiver.Water.Refraction > 0f);

        MaterialRequest flatSheet = Water.Material(default, Vector3.One, null, river: false);
        Assert.Equal(default, flatSheet.Shader);
        Assert.Equal(0, flatSheet.Shader.DisplacementBound);
        Assert.Equal(DaggerfallWaterTuning.SheetAbsorptionColor, flatSheet.Water.AbsorptionColor);
        Assert.Equal(Water.DepthMetres, flatSheet.Water.AbsorptionDistance);
        Assert.Equal(DaggerfallWaterTuning.SheetRefraction, flatSheet.Water.Refraction);

        DaggerfallMapPalette palette = DaggerfallMapPalette.Default;
        MaterialShader overland = Water.OverlandShader(shader, maps, gale, new(.75f, .25f, 0, 0), palette.Shallow, palette.Deep, .0408f);
        Assert.Equal(0, overland.DisplacementBound);
        Assert.Equal(.0408f, overland.Parameter0.Y, 4);
        Assert.Equal(new Vector4(palette.Shallow, .75f), overland.Parameter1);
        Assert.Equal(new Vector4(palette.Deep, .25f), overland.Parameter2);
        Assert.Equal(new RenderResourceReference(maps.Ripples), overland.TextureA);
        Assert.Equal(new RenderResourceReference(maps.Foam), overland.TextureB);
    }

    private static RenderResource Resource(ulong handle) => new(new RenderResourceHandle(handle), () => { });

    [Fact]
    public void The_shipped_tuning_reads_as_the_water_defaults_and_refuses_waves_that_never_build()
    {
        using JsonDocument payload = JsonDocument.Parse(TestContentFiles.ReadText(Path.Combine(TestData.RepositoryRoot, "content/worldrpg/tuning/daggerfall.defaults/payload.json")));
        Assert.Equal(Water, DaggerfallWaterTuning.Read(payload.RootElement.GetProperty("water")));
        Assert.Throws<ArgumentException>(() => (Water with { BuildHours = 0 }).Validate());
        Assert.Throws<ArgumentException>(() => (Water with { Fetch = new(-1, 300) }).Validate());
    }

    [Fact]
    public void Engine_ocean_sets_outer_and_fine_coast_samples_live_waves_and_hides_inland()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        using SpatialSession session = host.Engine.Spatial.CreateSession(new SpatialSessionConfig(1f, 16, VoxelSurfaceMode.GreedyCubes));

        // Sea west of pixel 3, land rising east of it.
        DaggerfallTerrainSet coastal = CoastalTerrain(width: 8, height: 8, seaColumns: 3);
        DaggerfallHorizonGround coastalGround = new(coastal, (_, _) => 231, DaggerfallHorizonTuning.Default, DaggerfallGroundTuning.Default,
            new Dictionary<DaggerfallExteriorCellId, DaggerfallSiteExterior>());
        DaggerfallExteriorWorldOrigin origin = DaggerfallExteriorWorldOrigin.At(new(3, 4));
        double playerX = 3.0 * Pixel, playerZ = 4.0 * Pixel;
        DaggerfallSeaWind.Blowing breeze = new(0f, 8f);

        using (DaggerfallEngineSea sea = new(host.Engine, coastalGround))
        {
            Assert.True(sea.Show(session, origin, playerX, playerZ, breeze, climate: 231));
            Assert.True(sea.IsActive);

            // Offshore point west of pixel 3 is wet sea with full share and surface near OceanMetres.
            Vector3 offshore = new((float)(-1.2 * Pixel), (float)DaggerfallHorizonGround.OceanMetres, 0f);
            OceanSample s0 = Assert.NotNull(sea.Sample(offshore));
            Assert.True(s0.Wet);
            Assert.Equal(1f, s0.Share, 3);
            Assert.InRange(s0.Surface, (float)DaggerfallHorizonGround.OceanMetres - 6f, (float)DaggerfallHorizonGround.OceanMetres + 6f);

            // Advancing time moves the wave surface at the same spot.
            float minSurface = s0.Surface, maxSurface = s0.Surface;
            for (int step = 0; step < 8; step++)
            {
                sea.Passed(0.6f);
                OceanSample next = Assert.NotNull(sea.Sample(offshore));
                minSurface = MathF.Min(minSurface, next.Surface);
                maxSurface = MathF.Max(maxSurface, next.Surface);
            }
            Assert.True(maxSurface - minSurface > 0.01f, $"Expected live wave motion over time, got range {minSurface:F4}..{maxSurface:F4}");

            // Deep inland point east of the coast is dry.
            Vector3 inland = new((float)(3.5 * Pixel), (float)DaggerfallHorizonGround.OceanMetres + 50f, 0f);
            OceanSample dry = Assert.NotNull(sea.Sample(inland));
            Assert.False(dry.Wet);

            // Hiding stops ocean sampling and marks inactive.
            sea.Hide();
            Assert.False(sea.IsActive);
            Assert.Null(sea.Sample(offshore));
        }

        // All-land terrain with no sea anywhere hides the ocean so inland places pay no ocean GPU cost.
        DaggerfallTerrainSet allLand = CoastalTerrain(width: 8, height: 8, seaColumns: 0);
        DaggerfallHorizonGround inlandGround = new(allLand, (_, _) => 231, DaggerfallHorizonTuning.Default, DaggerfallGroundTuning.Default,
            new Dictionary<DaggerfallExteriorCellId, DaggerfallSiteExterior>());
        using DaggerfallEngineSea inlandSea = new(host.Engine, inlandGround);
        Assert.True(inlandSea.Show(session, origin, playerX, playerZ, breeze, climate: 231));
        Assert.False(inlandSea.IsActive);
    }

    [Fact]
    public void Engine_sea_selects_water_look_by_climate_and_falls_back_on_refusal()
    {
        Assert.Equal(OceanWater.Tropical, DaggerfallEngineSea.WaterKind(224));
        Assert.Equal(OceanWater.Tropical, DaggerfallEngineSea.WaterKind(225));
        Assert.Equal(OceanWater.Tropical, DaggerfallEngineSea.WaterKind(228));
        Assert.Equal(OceanWater.Tropical, DaggerfallEngineSea.WaterKind(229));
        Assert.Equal(OceanWater.Temperate, DaggerfallEngineSea.WaterKind(226));
        Assert.Equal(OceanWater.Temperate, DaggerfallEngineSea.WaterKind(231));
        Assert.Equal(OceanWater.Temperate, DaggerfallEngineSea.WaterKind(232));

        EngineContextFake fake = EngineContextFake.Create(new ContentFake([]), SpatialFake.Create([]).Service, new AppearanceFake([]));
        DaggerfallTerrainSet coastal = CoastalTerrain(width: 8, height: 8, seaColumns: 3);
        DaggerfallHorizonGround ground = new(coastal, (_, _) => 231, DaggerfallHorizonTuning.Default, DaggerfallGroundTuning.Default,
            new Dictionary<DaggerfallExteriorCellId, DaggerfallSiteExterior>());
        using SpatialSession session = fake.Context.Spatial.CreateSession(new SpatialSessionConfig(1f, 16, VoxelSurfaceMode.GreedyCubes));
        DaggerfallExteriorWorldOrigin origin = DaggerfallExteriorWorldOrigin.At(new(3, 4));

        using DaggerfallEngineSea sea = new(fake.Context, ground);
        Assert.True(sea.Show(session, origin, 3.0 * Pixel, 4.0 * Pixel, new(0f, 6f), climate: 231));
        Assert.True(sea.IsActive);
        Assert.True(fake.OceanShown);
        Assert.Equal(1, fake.OceanOuterCoastCalls);
        Assert.Equal(1, fake.OceanCoastCalls);

        // Device refusal cleanly hides the ocean and signals caller to fall back to flat sheets.
        fake.OceanRefusal = RendererSettingRefusal.UnsupportedAdapter;
        Assert.False(sea.Show(session, origin, 3.0 * Pixel, 4.0 * Pixel, new(0f, 6f), climate: 231));
        Assert.False(sea.IsActive);
        Assert.False(fake.OceanShown);
    }

    [Fact]
    public void Exterior_sea_volume_blends_surface_to_sampled_ocean_waves_by_sea_share()
    {
        CharacterWaterVolume calm = new(100UL, new Vector3(0f, 0f, 0f), new Vector3(64f, 40.8f, 64f));

        // Full sea share tracks the live wave crest directly.
        OceanSample crest = new(true, true, false, true, Share: 1f, Surface: 42.1f, Bed: 30f, Depth: 12.1f,
            Vector3.UnitY, Vector3.Zero, 1f, 0f, 1d);
        CharacterWaterVolume atCrest = DaggerfallExteriorWorld.ApplyOceanSample(calm, crest);
        Assert.Equal(42.1f, atCrest.Maximum.Y, 4);

        // Partial share at a river mouth blends smoothly between calm and wave height.
        OceanSample mouth = crest with { Share = 0.5f, Surface = 42.0f };
        CharacterWaterVolume blended = DaggerfallExteriorWorld.ApplyOceanSample(calm, mouth);
        Assert.Equal(41.4f, blended.Maximum.Y, 4);

        // Dry or null sample leaves the calm volume untouched.
        Assert.Equal(calm, DaggerfallExteriorWorld.ApplyOceanSample(calm, null));
        Assert.Equal(calm, DaggerfallExteriorWorld.ApplyOceanSample(calm, crest with { Wet = false }));
        Assert.Equal(calm, DaggerfallExteriorWorld.ApplyOceanSample(calm, crest with { Share = 0f }));
    }

    [Fact]
    public void Horizon_flat_sea_fallback_never_displaces_and_rivers_enable_optical_water()
    {
        List<string> releases = [];
        AppearanceFake graphics = new(releases);
        EngineContextFake fake = EngineContextFake.Create(new ContentFake([]), SpatialFake.Create([]).Service, graphics);
        DaggerfallTerrainSet coastal = CoastalTerrain(width: 8, height: 8, seaColumns: 3);
        DaggerfallHorizonGround ground = new(coastal, (_, _) => 231, DaggerfallHorizonTuning.Default, DaggerfallGroundTuning.Default,
            new Dictionary<DaggerfallExteriorCellId, DaggerfallSiteExterior>());
        // Seed _seaPixels via WalkedGrid so ShowSea knows pixels (1,4)/(2,4) hold sea.
        _ = ground.WalkedGrid(1.0 * Pixel, 3.0 * Pixel, 64, 32);

        const string media = "worldrpg/packs/daggerfall.art-replacements/media/";
        ContentSha256 sha = new(1, 2, 3, 4);
        DaggerfallSeaArt seaArt = new(new($"{media}sea/sea.wgsl", sha), new($"{media}sea/ripples.png", sha), new($"{media}sea/foam.png", sha));
        Dictionary<int, float> density = new() { [500] = 1f };
        using DaggerfallHorizon horizon = new(
            fake.Context, ground, DaggerfallHorizonTuning.Default, Water, 6.4f, rivers: null,
            new DaggerfallFloraField(fake.Context, ground, DaggerfallFloraTuning.Default, DaggerfallSpritesTuning.Default, density),
            new DaggerfallFarForest(fake.Context, ground, DaggerfallFloraTuning.Default, DaggerfallSpritesTuning.Default, density),
            seaArt, mapRelief: 4, DaggerfallMapPalette.Default, mapArt: null);

        // No material created by DaggerfallHorizon ever displaces vertices; river & flat sheet water enable absorption & refraction.
        Assert.All(graphics.MaterialRequests.Values, req => Assert.Equal(0f, req.Shader.DisplacementBound));
        MaterialRequest[] waterMaterials = [.. graphics.MaterialRequests.Values.Where(req => req.Water.DepthScale > 0f)];
        Assert.Equal(2, waterMaterials.Length);
        Assert.All(waterMaterials, req =>
        {
            Assert.True(req.Water.AbsorptionDistance > 0f);
            Assert.True(req.Water.Refraction > 0f);
        });
        // Flat sheet material has no displacing vertex shader; river keeps its non-displacing river shader.
        Assert.Contains(waterMaterials, req => req.Shader == default);
        Assert.Contains(waterMaterials, req => req.Shader != default && req.Shader.DisplacementBound == 0f);

        using SpatialSession session = fake.Context.Spatial.CreateSession(new SpatialSessionConfig(1f, 16, VoxelSurfaceMode.GreedyCubes));
        DaggerfallExteriorWorldOrigin origin = DaggerfallExteriorWorldOrigin.At(new(3, 4));
        DaggerfallWeatherConditions weather = new(DaggerfallWeatherKind.Sunny, 0f, 0.3f, 90f, 0f, 0f);
        List<DaggerfallGroundLayers> openedLayers = [];
        DaggerfallGroundLayers Layers(int archive)
        {
            DaggerfallArtSurface[] surfaces = [.. DaggerfallGroundLayers.Records(archive)
                .Select((_, i) => new DaggerfallArtSurface(new($"{media}ground/{archive}/{i}.png", sha), 64, 64))];
            DaggerfallGroundLayers layer = new(fake.Context.AuthoredContent, graphics, fake.Context.Content, archive, surfaces, new(1f, 6.4f, 0f));
            openedLayers.Add(layer);
            return layer;
        }

        // Waves ON: Engine ocean active, seabed keeps real paint, no flat sheets emitted.
        horizon.UseSeaWaves(true);
        horizon.Show(session, origin, Vector3.Zero, winter: false, Vector3.One, Vector4.Zero, weather, 12, seen: true, far: true, Layers, (_, _) => null);
        Assert.True(horizon.EngineSeaActive);
        Assert.True(ground.UseEngineOcean);
        List<AppearanceFact> facts = [];
        horizon.AppendFacts(facts);
        Assert.Empty(facts);

        // Waves OFF: Engine ocean hidden, swimming sampling returns null, level whole sheets emitted with non-displacing material.
        horizon.UseSeaWaves(false);
        horizon.Show(session, origin, Vector3.Zero, winter: false, Vector3.One, Vector4.Zero, weather, 12, seen: true, far: true, Layers, (_, _) => null);
        Assert.False(horizon.EngineSeaActive);
        Assert.False(ground.UseEngineOcean);
        Assert.Null(horizon.SampleSea(Vector3.Zero));
        facts.Clear();
        horizon.AppendFacts(facts);
        Assert.NotEmpty(facts);
        Assert.All(facts, fact => Assert.Equal((float)DaggerfallHorizonGround.OceanMetres, fact.Transform.Translation.Y, 3));
        Assert.Contains(facts, fact => fact.ObjectId == DaggerfallPresentationObjectIds.Sea(2, 4));
        Assert.All(graphics.MaterialUpdates, update => Assert.Equal(0f, update.Replacement.Shader.DisplacementBound));

        // Device OceanRefusal with Waves ON also falls back to flat non-displacing sheets.
        horizon.UseSeaWaves(true);
        fake.OceanRefusal = RendererSettingRefusal.UnsupportedAdapter;
        horizon.Show(session, origin, Vector3.Zero, winter: false, Vector3.One, Vector4.Zero, weather, 12, seen: true, far: true, Layers, (_, _) => null);
        Assert.False(horizon.EngineSeaActive);
        Assert.Null(horizon.SampleSea(Vector3.Zero));
        facts.Clear();
        horizon.AppendFacts(facts);
        Assert.Contains(facts, fact => fact.ObjectId == DaggerfallPresentationObjectIds.Sea(2, 4));

        horizon.ReleaseSea();
        foreach (DaggerfallGroundLayers layer in openedLayers) layer.Dispose();
    }

    private static DaggerfallTerrainSet CoastalTerrain(int width, int height, int seaColumns)
    {
        byte[] heights = new byte[width * height], samples = new byte[width * height * 25];
        for (int cell = 0; cell < heights.Length; cell++)
            heights[cell] = cell % width < seaColumns ? (byte)0 : (byte)(40 + ((cell % width) * 8));
        return new DaggerfallTerrainSet(width, height, heights, () => samples);
    }
}
