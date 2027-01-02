using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Heightfields;
using RustyWorlds.Loading;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>
/// The exterior ground, <see cref="DaggerfallHorizonGround"/> as two heightfields. Near ground stands in the world across the
/// walked window, and far ground in the backdrop past it, so the ranges stand where the map has them. The world draws over
/// the backdrop, so inside the window only near ground shows. Near ground stands while the player is outdoors, and far
/// ground too unless they have chosen classic art. Where the art set has the sea's art, the water, the rivers and the far
/// sea draw with its shader: waves the weather's wind raises, its ripples and whitecaps, and the moons' paths, alike, so the
/// far sea moves out to the horizon. Near the player the sea's sheets are cut into tiles, and those within the waves' reach
/// are fine enough for the waves to move.
/// </summary>
internal sealed class DaggerfallHorizon : IDisposable
{
    /// <summary>World metres per backdrop unit: the map fits in a few hundred units.</summary>
    private const float Scale = 1_000;
    /// <summary>How many sampled near tiles are committed an update.</summary>
    private const int CommitsPerUpdate = 64;
    /// <summary>How many far tiles are: every lift step samples hundreds again, and a frame that takes them all at once shows as a hitch.</summary>
    private const int FarCommitsPerUpdate = 16;
    private const double CellSize = DaggerfallExteriorCellResidency.CellSize;
    /// <summary>The sea follows the light in steps this small, too fine to see.</summary>
    private const float TintStep = .01f;
    /// <summary>How many map pixels either side of the player the sea's sheets stand, all of them inside near ground's reach.</summary>
    private const int SheetReach = (int)(DaggerfallHorizonGround.NearReachMetres / CellSize) - 1;
    /// <summary>Past anything near ground's frame can reach.</summary>
    private const double NearEverywhere = 1e7;
    /// <summary>A sea pixel near the player is cut into this many tiles a side, so the art's repeats run on across them as across pixels.</summary>
    private const int TilesPerSide = 8;
    private const double TileMetres = CellSize / TilesPerSide;
    /// <summary>A fine tile's cells a side: about a metre, four vertices to the shortest wave.</summary>
    private const int FineCells = 100;
    /// <summary>How far from the eye the waves move the sea's fine tiles, metres; past it they only tilt the light.</summary>
    private const float WavesReach = 200;
    /// <summary>Tiles within this of the player are fine: the reach, and room for the eye to stand off the player.</summary>
    private const double FineReach = WavesReach + 25;
    /// <summary>The sea's waves follow the wind in steps this small, m/s.</summary>
    private const float WindStep = .1f;

    private readonly IEngineContext _engine;
    private readonly DaggerfallHorizonTuning _tuning;
    private readonly DaggerfallHorizonGround _ground;
    private readonly Material _sea;
    /// <summary>The sea's shader for the sheets, the far sea, the rivers and the travel map, and its maps, where the art set has them.</summary>
    private readonly (RenderResource Near, RenderResource Far, RenderResource River, RenderResource Overland, DaggerfallSeaMaps Maps)? _seaArt;
    private readonly DaggerfallMapPalette _mapPalette;
    private readonly Material _water;
    private readonly Material _river;
    private readonly (MeshResource Mesh, Appearance Look) _sheet, _tile, _fineTile;
    private readonly List<(ulong Id, Vector3 At, Appearance Look)> _sheets = [];
    private readonly DaggerfallSeaShore _shore;
    private readonly DaggerfallEngineSea _engineSea;
    private readonly DaggerfallSeaWind _wind;
    private DaggerfallSeaWind.Blowing _blowing;
    private bool _seaWavesEnabled = true;
    private readonly DaggerfallRiverWater? _rivers;
    private readonly DaggerfallFloraField _flora;
    /// <summary>Forest on the far hills, standing on far ground in the backdrop.</summary>
    private readonly DaggerfallFarForest _farForest;
    private DaggerfallGroundCover? _cover;
    private readonly float _repeatMetres;
    private Func<DaggerfallGroundCover>? _growCover;
    private readonly DaggerfallWaterTuning _waterTuning;
    private readonly Dictionary<int, RenderResource> _waterArt = [];
    private int _waterArchive = -1;
    private Heightfield? _heightfield;
    private HeightfieldStreamer? _streamer;
    private Heightfield? _near;
    private HeightfieldStreamer? _nearStreamer;
    private HeightfieldMaterial[]? _bound;
    /// <summary>The frame far ground's tiles were last focused and sampled for, which a frame moved while it was hidden leaves behind.</summary>
    private DaggerfallHorizonGround.Frame? _farFrame;
    private (int MapX, int MapY) _nearFrame;
    private (SpatialSession Session, int MapX, int MapY)? _link;
    private Vector3 _sky = Vector3.One;
    /// <summary>Each moon slot's lit fraction, which the sea's glints take.</summary>
    private Vector4 _moons;
    private bool _seen = true;
    private double _lift;
    private float _fogDensity;
    private bool _nearSeen;
    private bool _disposed;

    /// <param name="seaArt">The art set's shader and maps for the sea and the rivers, if it has them.</param>
    /// <param name="mapArt">The art set's detail for the travel map's land, if it has it.</param>
    /// <param name="mapRelief">How far the travel map raises land above the sea.</param>
    /// <param name="mapPalette">The colours the travel map's land and water are painted in.</param>
    internal DaggerfallHorizon(IEngineContext engine, DaggerfallHorizonGround ground, DaggerfallHorizonTuning tuning, DaggerfallWaterTuning water, float repeatMetres, DaggerfallTerrainRivers? rivers,
        DaggerfallFloraField flora, DaggerfallFarForest farForest, DaggerfallSeaArt? seaArt, double mapRelief, DaggerfallMapPalette mapPalette,
        DaggerfallTravelMapArt? mapArt, DaggerfallArtFile? mapLandShader = null)
    {
        _flora = flora ?? throw new ArgumentNullException(nameof(flora));
        _farForest = farForest ?? throw new ArgumentNullException(nameof(farForest));
        ArgumentNullException.ThrowIfNull(water);
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _ground = ground ?? throw new ArgumentNullException(nameof(ground));
        _tuning = tuning ?? throw new ArgumentNullException(nameof(tuning));
        _mapPalette = mapPalette ?? throw new ArgumentNullException(nameof(mapPalette));
        _lift = tuning.Lift;
        _fogDensity = tuning.FogDensity;
        _waterTuning = water;
        _wind = new(water);
        _blowing = _wind.Now;
        if (seaArt is not null)
        {
            RenderResource Shader(string keywords) => engine.Graphics.OpenShader(engine.Content, seaArt.Shader.Path, seaArt.Shader.Sha256, keywords);
            RenderResource MapTex(DaggerfallArtFile map) => engine.Graphics.OpenTexture(engine.Content, map.Path, map.Sha256, TextureFilter.Linear, TextureWrap.Repeat,
                space: TextureColorSpace.Linear).Handle;
            _seaArt = (Shader(""), Shader("FAR"), Shader("RIVER"), Shader("OVERLAND"), new(MapTex(seaArt.Ripples), MapTex(seaArt.Foam)));
        }
        Map = new(engine, ground, mapRelief, mapPalette, mapArt, OverlandWater(), mapLandShader);
        _sea = engine.Graphics.CreateMaterial(Sea(Vector3.One));
        _water = engine.Graphics.CreateMaterial(Water(default, river: false));
        _river = engine.Graphics.CreateMaterial(Water(default, river: true));
        _repeatMetres = repeatMetres;
        _sheet = DaggerfallSeaShore.Sheet(engine, _water, CellSize, 1, repeatMetres);
        _tile = DaggerfallSeaShore.Sheet(engine, _water, TileMetres, 1, repeatMetres);
        _fineTile = DaggerfallSeaShore.Sheet(engine, _water, TileMetres, FineCells, repeatMetres);
        _shore = new(engine, ground, _water, repeatMetres);
        _engineSea = new(engine, ground);
        _rivers = rivers is null ? null : new(engine, rivers, _river, repeatMetres);
    }

    /// <summary>
    /// The travel map's land, in the backdrop beside far ground. While it shows, far ground and the far forest leave the
    /// backdrop to it, hidden with their tiles kept, so they stand again at once when it closes.
    /// </summary>
    internal DaggerfallOverlandTerrain Map { get; }

    /// <summary>The clear-weather haze while the horizon stands, or none when the classic fog applies.</summary>
    internal float? FogDensity => _link is null ? null : _fogDensity;

    /// <summary>Stands the ground about a player at <paramref name="local"/> in the exterior frame <paramref name="origin"/>.</summary>
    /// <param name="seen">Whether the weather lets the far ground show. Thick weather closes within a kilometre or so, and
    /// ground that the fog has wholly taken would still stand out as a flat shape of the fog's colour against the sky.</param>
    /// <param name="sky">The sky's light as a share of clear noon's, which the sea takes in its own colours, near and far alike.</param>
    /// <param name="moons">Each moon slot's lit fraction, from 0 new to 1 full, by which the water reflects it.</param>
    /// <param name="weather">The weather where the player stands, whose wind raises the sea's waves.</param>
    /// <param name="gameHours">The game's clock in hours, over which waves build and fall.</param>
    /// <param name="far">Whether far ground and refreshed flora stand at all: classic art shows the painted sky's horizon, and its nature in the donor's places.</param>
    /// <param name="layers">Opens a ground archive's layers.</param>
    /// <param name="flora">What a nature archive's record draws as flora.</param>
    internal void Show(SpatialSession session, DaggerfallExteriorWorldOrigin origin, Vector3 local, bool winter, Vector3 sky, Vector4 moons,
        DaggerfallWeatherConditions weather, double gameHours, bool seen, bool far, Func<int, DaggerfallGroundLayers> layers, Func<int, int, DaggerfallFloraLook?> flora)
    {
        sky = Vector3.Clamp(sky, Vector3.Zero, Vector3.One);
        bool skyMoved = Vector3.Abs(sky - _sky) is { } moved && Math.Max(moved.X, Math.Max(moved.Y, moved.Z)) >= TintStep;
        _wind.Follow(gameHours, weather.Wind, weather.WindDegrees);
        bool windMoved = _wind.Now.Bearing != _blowing.Bearing || Math.Abs(_wind.Now.Speed - _blowing.Speed) >= WindStep;
        if (skyMoved || (_seaArt is not null && (moons != _moons || windMoved)))
        {
            if (skyMoved) _sky = sky;
            if (windMoved)
            {
                _blowing = _wind.Now;
                Map.UpdateWind(_blowing.Bearing, _blowing.Speed);
            }
            _moons = moons;
            _engine.Graphics.UpdateMaterial(new(_sea, Sea(_sky)));
            if (OverlandWater() is { } overland) Map.UpdateWater(overland);
            _waterArchive = -1;
        }

        _bound ??= Bind(layers);
        Vector3 engineLocal = local - origin.Compensation;
        double x = engineLocal.X + (origin.MapPixelX * CellSize), z = engineLocal.Z + (origin.MapPixelY * CellSize);
        // Before any focus moves, so the workers find every location's ground they paint from already read.
        _ground.ReadGroundsAbout(x, z);
        Follow(x, z, winter, far);
        if (Map.Shown)
        {
            _engineSea.Hide();
            HideNear();
            _flora.Hide();
            _cover?.HideTufts();
            HideFar();
            return;
        }
        ShowNear(session, origin, x, z);
        // Flora stands in near ground's frame, on the same walked surface.
        if (far)
        {
            _flora.Show(session, (origin.MapPixelX, origin.MapPixelY), engineLocal, winter, flora);
            if (_growCover is not null) (_cover ??= Grow(_growCover())).Show(session, origin, engineLocal, x, z, winter);
        }
        else
        {
            _flora.Hide();
            _cover?.Hide();
        }
        bool engineSea = far && _seaWavesEnabled && _engineSea.Show(session, origin, x, z, _blowing, _ground.ClimateAt(x, z));
        SetUseEngineOcean(engineSea);
        if (engineSea)
        {
            UpdateWaterMaterial(x, z, winter);
            _sheets.Clear();
            _shore.Begin();
            _shore.End();
        }
        else
        {
            _engineSea.Hide();
            ShowSea(origin, x, z, winter);
        }
        _rivers?.Follow(origin, x, z);
        if (far)
        {
            ShowFar(session, origin, seen);
            if (seen && _farForestOn) _farForest.Show(x, z, winter, flora);
            else _farForest.Hide();
        }
        else HideFar();
    }

    private void ShowFar(SpatialSession session, DaggerfallExteriorWorldOrigin origin, bool seen)
    {
        if (_heightfield is null)
        {
            _heightfield = _engine.Heightfield.Create(new HeightfieldCreateRequest(DaggerfallHorizonGround.TileCells, DaggerfallHorizonGround.Rings,
                _bound!, RenderLayer.Backdrop, Vector3.Zero, 1 / Scale, HeightfieldFocus.At(_ground.Current.CentreX, _ground.Current.CentreZ))
                with { ShadowCasting = ShadowCasting.None });
            _streamer = new HeightfieldStreamer(_engine.Heightfield, _heightfield, _ground, FarCommitsPerUpdate);
            _farFrame = _ground.Current;
        }

        if (_link is not { } link || link.Session != session || link.MapX != origin.MapPixelX || link.MapY != origin.MapPixelY)
        {
            // The ground's (0, 0) is map pixel (0, 0): the frame's own pixel stands at the Engine's origin.
            _engine.CameraView.SetBackdrop(new(default, session, Global(-origin.MapPixelX * CellSize, 0, -origin.MapPixelY * CellSize), Vector3.Zero, Scale));
            _engine.Heightfield.SetVisible(new(_heightfield, true));
            _link = (session, origin.MapPixelX, origin.MapPixelY);
            _seen = true;
        }

        if (seen != _seen)
        {
            _seen = seen;
            _engine.Heightfield.SetVisible(new(_heightfield, seen));
        }

        _streamer!.Update();
    }

    /// <summary>
    /// Binds the far sea and every ground archive's layers, so a vertex can name its climate's. A heightfield's materials are
    /// fixed when it is made, so all of them are bound at once.
    /// </summary>
    private HeightfieldMaterial[] Bind(Func<int, DaggerfallGroundLayers> layers)
    {
        List<HeightfieldMaterial> bound = [new(0, _sea)];
        uint Index(Material material)
        {
            bound.Add(new((uint)bound.Count, material));
            return (uint)bound.Count - 1;
        }

        Dictionary<int, DaggerfallHorizonGround.ArchiveMaterials> archives = [];
        foreach (int archive in DaggerfallExteriorEnvironment.GroundArchives)
        {
            DaggerfallGroundLayers ground = layers(archive);
            uint open = Index(ground.Open);
            _waterArt[archive] = ground.Water;
            archives.Add(archive, new(open, ground.HasLush ? Index(ground.Lush) : open, Index(ground.Town), Index(ground.Shore), ground.NoiseStone, ground.HasLush));
        }

        _ground.Materials = new(0, archives);
        return [.. bound];
    }

    /// <summary>Near ground stands in the world, in the origin's own frame, and draws what the player walks on.</summary>
    private void ShowNear(SpatialSession session, DaggerfallExteriorWorldOrigin origin, double x, double z)
    {
        if (_near is not null && _nearFrame != (origin.MapPixelX, origin.MapPixelY)) DropNear();
        double offsetX = origin.MapPixelX * CellSize, offsetZ = origin.MapPixelY * CellSize;
        if (_near is null)
        {
            _near = _engine.Heightfield.Create(new HeightfieldCreateRequest(DaggerfallHorizonGround.TileCells, DaggerfallHorizonGround.NearRings, _bound!, RenderLayer.Scene,
                Vector3.Zero, 1, HeightfieldFocus.At(x - offsetX, z - offsetZ))
                with { Session = session, Anchor = Global(0, 0, 0), ShadowCasting = ShadowCasting.None });
            _nearStreamer = new HeightfieldStreamer(_engine.Heightfield, _near, new NearGround(_ground, offsetX, offsetZ), CommitsPerUpdate);
            _nearFrame = (origin.MapPixelX, origin.MapPixelY);
            _nearSeen = true;
        }

        if (!_nearSeen)
        {
            _nearSeen = true;
            _engine.Heightfield.SetVisible(new(_near, true));
        }

        _engine.Heightfield.SetFocus(new HeightfieldFocusRequest(_near, HeightfieldFocus.At(x - offsetX, z - offsetZ)));
        _nearStreamer!.Update();
    }

    private sealed class NearGround(DaggerfallHorizonGround ground, double offsetX, double offsetZ) : IHeightfieldSampler
    {
        public void Sample(HeightfieldTileRequest tile, HeightfieldTileSamples samples) => ground.SampleNear(tile, samples, offsetX, offsetZ);
    }

    private void DropNear()
    {
        _nearStreamer?.Dispose(); _nearStreamer = null;
        _near?.Dispose(); _near = null;
    }

    /// <summary>How far the ground around an arrival has come: a loading screen holds until it stands, so nobody watches it stream in.</summary>
    internal LoadingShare GroundProgress()
    {
        if (_near is null || !_nearSeen) return LoadingShare.Over;
        HeightfieldReadout read = _engine.Heightfield.Read(_near);
        return read.Settled ? LoadingShare.Over
            : LoadingShare.Of(read.ResidentTiles / Math.Max(1d, read.ResidentTiles + read.PendingTiles));
    }

    /// <summary>Lets go of the heightfields, whose materials are about to change; the next showing makes them anew.</summary>
    internal void Rebuild()
    {
        Map.Drop();
        HideFar();
        DropNear();
        _flora.Drop();
        _farForest.Drop();
        _cover?.DropTufts();
        _streamer?.Dispose(); _streamer = null;
        _heightfield?.Dispose(); _heightfield = null;
        _bound = null;
        _waterArt.Clear();
        _waterArchive = -1;
        _ground.Current = _ground.Current with { CentreX = double.NaN, CentreZ = double.NaN };
    }

    /// <summary>
    /// The sea past the sheets: it glows its colour, so the world's lights can't take it away from the water it meets, and
    /// the sea's shader ripples it and lays the glints on it as on the sheets.
    /// </summary>
    private MaterialRequest Sea(Vector3 sky) => new MaterialRequest(new Color(0, 0, 0, 1), default(RenderResourceReference), 1, new Color(1, 1, 1, 1),
        SeaColor(sky), 1, false) { Shader = _seaArt is { } art ? SeaShader(art.Far, art.Maps, _waterTuning.Fetch.X, 0) : default };

    /// <summary>The sheets' or the rivers' water over a climate's water art. The rivers' wind blows over a short reach, and never moves their mesh.</summary>
    private MaterialRequest Water(RenderResourceReference art, bool river) => _waterTuning.Material(art, _sky, _seaArt is not { } sea ? null
        : river ? SeaShader(sea.River, sea.Maps, _waterTuning.Fetch.Y, 0) : SeaShader(sea.Near, sea.Maps, _waterTuning.Fetch.X, WavesReach), river);

    private MaterialShader? OverlandWater() => _seaArt is { } sea
        ? _waterTuning.OverlandShader(sea.Overland, sea.Maps, _blowing, _moons, _mapPalette.Shallow, _mapPalette.Deep, (float)(DaggerfallHorizonGround.OceanMetres * DaggerfallOverlandTerrain.Scale))
        : null;

    private MaterialShader SeaShader(RenderResource shader, DaggerfallSeaMaps maps, float fetch, float reach) =>
        _waterTuning.SeaShader(shader, maps, _blowing, fetch, reach, _moons, SeaColor(_sky));

    private Vector3 SeaColor(Vector3 sky) => new Vector3(_tuning.Sea.R, _tuning.Sea.G, _tuning.Sea.B) * sky;

    private void UpdateWaterMaterial(double x, double z, bool winter)
    {
        int archive = _ground.GroundArchive(x, z, winter);
        if (archive == _waterArchive) return;
        _waterArchive = archive;
        _engine.Graphics.UpdateMaterial(new(_water, Water(_waterArt[archive], river: false)));
        _engine.Graphics.UpdateMaterial(new(_river, Water(_waterArt[archive], river: true)));
    }

    private void SetUseEngineOcean(bool active)
    {
        if (_ground.UseEngineOcean == active) return;
        _ground.UseEngineOcean = active;
        if (_near is not null)
            _engine.Heightfield.Invalidate(new HeightfieldInvalidateRequest(_near, -NearEverywhere, -NearEverywhere, NearEverywhere, NearEverywhere));
    }

    /// <summary>Stands a sheet of sea on every map pixel with water in it about the player, so inland nothing draws water at all.</summary>
    private void ShowSea(DaggerfallExteriorWorldOrigin origin, double x, double z, bool winter)
    {
        UpdateWaterMaterial(x, z, winter);

        _sheets.Clear();
        _shore.Begin();
        (int mapX, int mapY) = DaggerfallHorizonGround.MapPixel(x, z);
        for (int y = mapY - SheetReach; y <= mapY + SheetReach; y++)
        for (int column = mapX - SheetReach; column <= mapX + SheetReach; column++)
        {
            if (!_ground.HoldsSea(column, y)) continue;
            // A pixel spans x on from its X and z back from its Y; the sheet's corner is its least x and z.
            double cornerX = column * CellSize, cornerZ = (y - 1) * CellSize;
            Vector3 corner = new((float)((column - origin.MapPixelX) * CellSize), (float)DaggerfallHorizonGround.OceanMetres, (float)((y - 1 - origin.MapPixelY) * CellSize));
            foreach (SeaPiece piece in SeaPieces(x - cornerX, z - cornerZ))
            {
                (ulong id, Appearance look) = piece.Tile is not { } tile ? (DaggerfallPresentationObjectIds.Sea(column, y), _sheet.Look)
                    : (DaggerfallPresentationObjectIds.SeaTile(column, y, tile, piece.Fine), piece.Fine ? _fineTile.Look : _tile.Look);
                // A fine tile over shallows has its own mesh, so the waves die toward the shore.
                if (piece.Fine) look = _shore.Look(id, cornerX + piece.Offset.X, cornerZ + piece.Offset.Z, TileMetres, FineCells) ?? look;
                _sheets.Add((id, corner + piece.Offset + origin.Compensation, look));
            }
        }
        _shore.End();
    }

    /// <summary>One piece of a sea pixel: the whole sheet, or one of its tiles (fine where the waves move it), and where it stands in the pixel.</summary>
    internal readonly record struct SeaPiece(int? Tile, bool Fine, Vector3 Offset);

    /// <summary>
    /// What draws a sea pixel's water for a player at (<paramref name="x"/>, <paramref name="z"/>) metres from its least
    /// corner: the whole sheet, or, while the player is near enough for the waves to move some of it, its tiles, fine
    /// within their reach. Past the reach the waves have stopped moving the water, so a coarse tile meets a fine one flat.
    /// </summary>
    internal static IEnumerable<SeaPiece> SeaPieces(double x, double z)
    {
        if (Distance(x, z, 0, 0, CellSize) >= FineReach)
        {
            yield return new(null, false, Vector3.Zero);
            yield break;
        }

        for (int row = 0; row < TilesPerSide; row++)
        for (int column = 0; column < TilesPerSide; column++)
        {
            double left = column * TileMetres, top = row * TileMetres;
            yield return new((row * TilesPerSide) + column, Distance(x, z, left, top, TileMetres) < FineReach, new((float)left, 0, (float)top));
        }

        // How far a point is from a square, 0 inside it.
        static double Distance(double x, double z, double left, double top, double side) =>
            Math.Sqrt(Math.Pow(Math.Max(0, Math.Max(left - x, x - (left + side))), 2) + Math.Pow(Math.Max(0, Math.Max(top - z, z - (top + side))), 2));
    }

    /// <summary>Adds the sea to the world's snapshot while the ground stands.</summary>
    internal void AppendFacts(List<AppearanceFact> facts)
    {
        foreach ((ulong id, Vector3 at, Appearance look) in _sheets)
            facts.Add(new AppearanceFact(id, false, 0, new Transform(at, Quaternion.Identity, Vector3.One), look, true, RenderLayer.Scene));
        _cover?.AppendFacts(facts);
        _rivers?.AppendFacts(facts);
    }

    /// <summary>Whether river water about the player is still being built.</summary>
    internal bool RiversBuilding => _rivers?.Building == true;

    /// <summary>A snapshot was accepted: river water that left it is let go.</summary>
    internal void CompleteSnapshot()
    {
        _rivers?.CompleteSnapshot();
        _shore.CompleteSnapshot();
        _cover?.CompleteSnapshot();
    }

    /// <summary>The ground cover, once grown outdoors in refreshed art.</summary>
    internal DaggerfallGroundCover? GroundCover => _cover;

    /// <summary>Grows the art set's grass over near ground, made the first time refreshed ground stands outdoors.</summary>
    /// <param name="tufts">The tufts' own field of grass, which the cover owns once grown.</param>
    internal void UseGroundCover(DaggerfallGroundCoverArt art, DaggerfallGroundCoverTuning tuning, IReadOnlyDictionary<int, int> tuftGrounds, DaggerfallFloraField tufts) =>
        _growCover = () => new DaggerfallGroundCover(_engine, _ground, tufts, art, tuning, tuftGrounds, _repeatMetres);

    /// <summary>The player's choice of ground cover, kept for the cover whenever it grows.</summary>
    internal void UseGroundCover(bool enabled, float distance)
    {
        _coverChoice = (enabled, distance);
        _cover?.Use(enabled, distance);
    }

    private (bool Enabled, float Distance) _coverChoice = (true, 1);

    private DaggerfallGroundCover Grow(DaggerfallGroundCover cover)
    {
        cover.Use(_coverChoice.Enabled, _coverChoice.Distance);
        return cover;
    }

    /// <summary>Whether the Engine's ocean waves are enabled by the player's video option (#12716).</summary>
    internal void UseSeaWaves(bool enabled)
    {
        if (_seaWavesEnabled == enabled) return;
        _seaWavesEnabled = enabled;
        if (!enabled)
        {
            _engineSea.Hide();
            SetUseEngineOcean(false);
        }
    }

    /// <summary>Whether the Engine's ocean is currently active and drawn.</summary>
    internal bool EngineSeaActive => _engineSea.IsActive;

    /// <summary>Advances the Engine ocean's step clock used for wave-height swimming samples.</summary>
    internal void AdvanceSea(float seconds) => _engineSea.Passed(seconds);

    /// <summary>Samples the Engine's ocean at an Engine-local scene position for wave-height swimming, or null when inactive.</summary>
    internal OceanSample? SampleSea(Vector3 localPosition) => _engineSea.Sample(localPosition);

    /// <summary>Takes the ground down, keeping its tiles for the next time outdoors.</summary>
    internal void Hide()
    {
        _engineSea.Hide();
        _sheets.Clear();
        _wind.Release();
        _flora.Hide();
        _cover?.Hide();
        _rivers?.Hide();
        HideFar();
        HideNear();
    }

    private void HideNear()
    {
        if (_near is not null && _nearSeen)
        {
            _nearSeen = false;
            _engine.Heightfield.SetVisible(new(_near, false));
        }
    }

    private void HideFar()
    {
        _farForest.Hide();
        if (_link is null) return;
        _engine.CameraView.ClearBackdrop(new(default));
        _engine.Heightfield.SetVisible(new(_heightfield!, false));
        _link = null;
    }

    /// <summary>For tuning by eye: flora at a new density, each climate keeping its share.</summary>
    internal void UseFloraDensity(float density) => _flora.UseDensity(density);

    /// <summary>Grows forest on the far hills, or none, for this run.</summary>
    internal void UseFarForest(bool on) => _farForestOn = on;

    private bool _farForestOn = true;

    /// <summary>Grows trees with meshes as meshes or as their sprites for this run.</summary>
    internal void UseTreeMeshes(bool meshes) => _flora.UseTreeMeshes(meshes);

    /// <summary>Has trees' trunks and rocks stand as bodies near the player, or none, for this run.</summary>
    internal void UseTreeBodies(bool bodies) => _flora.UseBodies(bodies);

    /// <summary>Grows the nature the drawn locations place among the flora, where its record grows as a mesh.</summary>
    internal void PlaceNature(IReadOnlyList<DaggerfallPlacedNature> placed) => _flora.Place(placed);

    /// <summary>Whether flora grows placed nature of a record now, so its location leaves it out.</summary>
    internal bool GrowsPlaced((int Archive, int Record) record) => _flora.GrowsPlaced(record);

    /// <summary>For tuning by eye: a new lift and haze, every tile sampled again.</summary>
    internal void Adjust(double lift, double fogDensity)
    {
        _lift = lift;
        _fogDensity = (float)fogDensity;
    }

    /// <summary>How much higher the ground stands at an offset from a player at <paramref name="local"/>.</summary>
    internal double GroundRise(DaggerfallExteriorWorldOrigin origin, Vector3 local, double east, double south)
    {
        Vector3 engineLocal = local - origin.Compensation;
        double x = engineLocal.X + (origin.MapPixelX * CellSize), z = engineLocal.Z + (origin.MapPixelY * CellSize);
        return _ground.Height(x + east, z + south) - _ground.Height(x, z);
    }

    /// <summary>
    /// The map point of the nearest ground to a player at <paramref name="local"/> that is mostly <paramref name="kind"/>,
    /// within <paramref name="radius"/> metres (<see cref="DaggerfallHorizonGround.Kind"/>).
    /// </summary>
    internal (double X, double Z)? FindGround(DaggerfallExteriorWorldOrigin origin, Vector3 local, string kind, double radius, bool winter)
    {
        (double x, double z) = MapPoint(origin, local);
        return _ground.Find(x, z, kind, radius, winter);
    }

    /// <summary>The map point under <paramref name="local"/> in near ground's frame at <paramref name="origin"/>.</summary>
    internal static (double X, double Z) MapPoint(DaggerfallExteriorWorldOrigin origin, Vector3 local)
    {
        Vector3 engineLocal = local - origin.Compensation;
        return (engineLocal.X + (origin.MapPixelX * CellSize), engineLocal.Z + (origin.MapPixelY * CellSize));
    }

    /// <summary>Where the nearest river lies from a player at <paramref name="local"/>, for finding water by hand.</summary>
    internal string NearestRiver(DaggerfallExteriorWorldOrigin origin, Vector3 local, DaggerfallTerrainSet terrain)
    {
        Vector3 engineLocal = local - origin.Compensation;
        double x = engineLocal.X + (origin.MapPixelX * CellSize) - CellSize, z = engineLocal.Z + (origin.MapPixelY * CellSize);
        return terrain.Rivers?.NearestStation(x, z) is { } river
            ? string.Create(CultureInfo.InvariantCulture, $"River: {river.East:F0} m east, {river.South:F0} m south, surface {river.Surface:F1} m, {river.HalfWidth * 2:F0} m wide; ground there {_ground.Height(x + CellSize + river.East, z + river.South):F1} m, frame {origin.Compensation.Y:F1} m.")
            : "This terrain carries no rivers.";
    }

    /// <summary>How steep the land is at walking scale, on this ground and the classic's, and where it is worst.</summary>
    internal string GroundSurvey(DaggerfallTerrainSet terrain)
    {
        DaggerfallTerrainSet classic = new(terrain.Width, terrain.Height, terrain.Heightmap, terrain.Samples);
        return string.Join(" | ", Survey("relief", terrain, _ground), Survey("classic", classic, new(classic, (_, _) => 231, _tuning, _ground.GroundTuning, new Dictionary<DaggerfallExteriorCellId, DaggerfallSiteExterior>())));
    }

    private static string Survey(string name, DaggerfallTerrainSet terrain, DaggerfallHorizonGround ground)
    {
        const int points = 40_000;
        const double spacing = DaggerfallTerrainSurfaceBuilder.SampleSpacing;
        Random random = new(10_502);
        List<double> slopes = new(points);
        (double Slope, double X, double Z, double Here) worst = default;
        while (slopes.Count < points)
        {
            double x = random.NextDouble() * terrain.Width * CellSize, z = random.NextDouble() * terrain.Height * CellSize;
            double here = ground.Height(x, z);
            if (here <= 42) continue;
            double east = (ground.Height(x + spacing, z) - here) / spacing, south = (ground.Height(x, z + spacing) - here) / spacing;
            double slope = Math.Sqrt((east * east) + (south * south));
            slopes.Add(slope);
            if (slope > worst.Slope) worst = (slope, x, z, here);
        }

        slopes.Sort();
        double Share(double slope) => slopes.Count(value => value > slope) / (double)points;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int cell = 0; cell < 8; cell++) DaggerfallTerrainSurfaceBuilder.Build(terrain, 300 + cell, 200);
        double buildMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds / 8;
        return string.Create(CultureInfo.InvariantCulture,
            $"{name}: rise/run p50 {slopes[points / 2]:F3}, p90 {slopes[points * 9 / 10]:F3}, p99 {slopes[points * 99 / 100]:F3}, over 30 deg {Share(.577):P2}, over 50 deg {Share(1.192):P2}, worst {worst.Slope:F2} at map ({worst.X / CellSize:F1}, {worst.Z / CellSize:F1}) {worst.Here:F0} m; build {buildMs:F1} ms");
    }

    internal string Readout()
    {
        DaggerfallHorizonGround.Frame frame = _ground.Current;
        string state = _link is null ? "hidden" : "shown";
        string tiles = _heightfield is null ? "not built" : Describe(_engine.Heightfield.Read(_heightfield));
        return string.Create(CultureInfo.InvariantCulture,
            $"{state}: lift {frame.Lift:F2} about ({frame.CentreX:F0}, {frame.CentreZ:F0}), haze {_fogDensity:F6}/m; {tiles}; flora: {_flora.Readout()}; far forest: {_farForest.Readout()}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Flora goes before it would be hidden: the Engine applies a field's removal ahead of the call's other changes,
        // so hiding a field and removing it in one call updates a node already gone.
        _flora.Dispose();
        _farForest.Dispose();
        _cover?.DropTufts();
        _engineSea.Dispose();
        Map.Dispose();
        Hide();
        DropNear();
        _streamer?.Dispose();
        _heightfield?.Dispose();
    }

    /// <summary>Lets go of the sea, once a snapshot without it has been accepted and before the water art it wears is released.</summary>
    internal void ReleaseSea()
    {
        _cover?.Dispose();
        _cover = null;
        _rivers?.Release();
        _shore.Release();
        foreach ((MeshResource mesh, Appearance look) in new[] { _sheet, _tile, _fineTile })
        {
            look.Dispose();
            mesh.Dispose();
        }
        _water.Dispose();
        _river.Dispose();
        if (_seaArt is { } art)
            foreach (RenderResource resource in new[] { art.Near, art.Far, art.River, art.Overland, art.Maps.Ripples, art.Maps.Foam }) resource.Dispose();
    }

    /// <summary>
    /// Moves the lift's centre once the player has left it, and the rings with it, in steps small enough that tiles sampled
    /// either side of one barely differ. The frame changes first, so nothing invalidated is sampled by the old one. A move
    /// changes only what lies inside the fade about either centre; a new lift or season changes every tile. Far ground
    /// follows from the frame it was last sampled for, so a frame that moved while it was hidden (a travel under classic art)
    /// moves it the whole way when it shows again, as an ordinary travel does in one step.
    /// </summary>
    private void Follow(double x, double z, bool winter, bool far)
    {
        DaggerfallHorizonGround.Frame frame = _ground.Current;
        bool everywhere = !double.IsFinite(frame.CentreX) || frame.Lift != _lift || frame.Winter != winter;
        bool moved = Math.Max(Math.Abs(x - frame.CentreX), Math.Abs(z - frame.CentreZ)) >= _tuning.FollowMetres;
        if (everywhere || moved)
        {
            _ground.Current = new(x, z, _lift, winter);
            // A season changes near ground too; the lift's centre only moves far ground.
            if (frame.Winter != winter && _near is not null) _engine.Heightfield.Invalidate(new HeightfieldInvalidateRequest(_near, -NearEverywhere, -NearEverywhere, NearEverywhere, NearEverywhere));
        }

        if (_heightfield is null || !far || _farFrame == _ground.Current) return;
        DaggerfallHorizonGround.Frame from = _farFrame!, to = _ground.Current;
        _farFrame = to;
        (x, z) = (to.CentreX, to.CentreZ);
        _engine.Heightfield.SetFocus(new HeightfieldFocusRequest(_heightfield, HeightfieldFocus.At(x, z)));
        bool all = !double.IsFinite(from.CentreX) || from.Lift != to.Lift || from.Winter != to.Winter;
        double reach = all ? DaggerfallHorizonGround.CoarseReachMetres * 2 : _tuning.LiftFullMetres;
        double fromX = double.IsFinite(from.CentreX) ? from.CentreX : x, fromZ = double.IsFinite(from.CentreZ) ? from.CentreZ : z;
        _engine.Heightfield.Invalidate(new HeightfieldInvalidateRequest(_heightfield, Math.Min(x, fromX) - reach, Math.Min(z, fromZ) - reach,
            Math.Max(x, fromX) + reach, Math.Max(z, fromZ) + reach));
        // The far forest stands on far ground's lifted heights, so it is sampled again where they changed.
        _farForest.Invalidate(Math.Min(x, fromX) - reach, Math.Min(z, fromZ) - reach, Math.Max(x, fromX) + reach, Math.Max(z, fromZ) + reach);
    }

    private static string Describe(HeightfieldReadout read) => string.Create(CultureInfo.InvariantCulture,
        $"{read.ResidentTiles} tiles, {read.PendingTiles} pending, {read.SampleBytes / 1_048_576.0:F1} MiB of samples, settled {read.Settled}");

    private static WorldOriginGlobalPosition Global(double x, double y, double z)
    {
        double cellX = Math.Floor(x), cellY = Math.Floor(y), cellZ = Math.Floor(z);
        return new((long)cellX, (long)cellY, (long)cellZ, x - cellX, y - cellY, z - cellZ);
    }
}
