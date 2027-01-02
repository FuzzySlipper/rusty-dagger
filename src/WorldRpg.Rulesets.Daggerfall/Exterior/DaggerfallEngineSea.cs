using System.Numerics;
using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>
/// Daggerfall's exterior sea driven by the Engine's <see cref="IOceanService"/> (#12716): waves from wind and swell,
/// breaking foam on the shore, underwater view, and wave-height sampling for swimming. Uses a precomputed continental
/// outer coast (<see cref="IOceanService.SetOuterCoast"/>) with <see cref="OceanCoastBeyond.ClampEdge"/> so open sea
/// reaches the horizon without bleeding into inland valleys, paired with a streaming fine local coast window
/// (<see cref="IOceanService.SetCoast"/>) built from <see cref="DaggerfallHorizonGround.WalkedGrid"/> around the player.
/// Inland locations far from the coast hide the ocean so they pay no GPU ocean cost, and devices that report
/// <see cref="RendererSettingsReadout.OceanRefusal"/> fall back cleanly to flat sea sheets.
/// </summary>
internal sealed class DaggerfallEngineSea : IDisposable
{
    private const ulong SeaSeed = 0x494C_4941_4353_4541UL; // "ILIACSEA"
    private const float SeaDepth = 40f;
    private const double CellSize = DaggerfallExteriorCellResidency.CellSize;
    /// <summary>How many map pixels one continental outer-coast sample spans (~1.64 km).</summary>
    private const int OuterStridePixels = 2;
    private const float OuterSpacing = (float)(CellSize * OuterStridePixels);
    /// <summary>Fine local coast window about the player: 129×129 samples at 16 m spacing (2048 m across).</summary>
    private const float FineSpacing = 16f;
    private const int FineSide = 129;
    private const double FineHalfSpan = (FineSide - 1) * FineSpacing * 0.5;
    private const double FineSnap = 128;
    private const double FineMoveThreshold = 384;
    /// <summary>Waves run up a beach/cliff up to this many metres above calm sea level, and at most this many grid steps inland.</summary>
    private const float BeachRunsUp = 6f;
    private const int BeachSteps = 3;
    private const double RiverSeaLevelMargin = 0.1;
    private const double SeaVisibleRadiusMetres = 24_000;
    private const float ConditionBlendSeconds = 4f;
    private const float WindChangeEpsilon = 0.15f;

    private readonly IEngineContext _engine;
    private readonly DaggerfallHorizonGround _ground;
    private readonly Lazy<OuterCoast> _outer;
    private readonly float[] _fineBed = new float[FineSide * FineSide];
    private readonly float[] _fineShare = new float[FineSide * FineSide];
    private readonly bool[] _fineInland = new bool[FineSide * FineSide];
    private readonly float[] _fineMouth = new float[FineSide * FineSide];
    private readonly int[] _bfsQueue = new int[FineSide * FineSide];
    private readonly Vector3[] _samplePoint = new Vector3[1];

    private Ocean? _ocean;
    private (SpatialSession Session, int MapX, int MapY)? _frame;
    private (double X, double Z)? _fineCentre;
    private DaggerfallSeaWind.Blowing? _appliedWind;
    private OceanWater? _appliedWater;
    private bool _shown;
    private bool _disposed;
    private double _played, _clock = double.NaN;

    internal DaggerfallEngineSea(IEngineContext engine, DaggerfallHorizonGround ground)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _ground = ground ?? throw new ArgumentNullException(nameof(ground));
        _outer = new(() => BuildOuterCoast(ground));
    }

    /// <summary>Whether the Engine's ocean is currently active and drawn for the exterior sea.</summary>
    internal bool IsActive => _shown && _ocean is not null;

    /// <summary>Whether the graphics device allows <see cref="IOceanService"/> without refusal.</summary>
    internal bool IsSupported() => _engine.RendererSettings.Read().OceanRefusal == default;

    /// <summary>
    /// Updates and shows the Engine's ocean for a player at map point (<paramref name="x"/>, <paramref name="z"/>) in
    /// exterior <paramref name="origin"/>. Returns <c>true</c> when the Engine's ocean owns the exterior sea (including
    /// when hidden deep inland where no sea is within horizon range), or <c>false</c> when the device refuses ocean
    /// rendering and the caller should fall back to flat sea sheets.
    /// </summary>
    internal bool Show(SpatialSession session, DaggerfallExteriorWorldOrigin origin, double x, double z,
        DaggerfallSeaWind.Blowing wind, int climate)
    {
        if (_disposed || !IsSupported())
        {
            Hide();
            return false;
        }

        OuterCoast outer = _outer.Value;
        if (!outer.HasSeaNear(x, z, SeaVisibleRadiusMetres))
        {
            Hide();
            return true;
        }

        EnsureOcean(session, origin, wind, outer);
        UpdateConditions(wind);
        UpdateFineCoast(origin, x, z);

        OceanWater water = WaterKind(climate);
        if (!_shown || _appliedWater != water)
        {
            _engine.Ocean.Show(_ocean!, _engine.Ocean.PresetLook(water));
            _appliedWater = water;
            _shown = true;
        }
        return true;
    }

    /// <summary>Stops drawing the Engine's ocean (indoors, dungeons, travel map, deep inland, or waves disabled).</summary>
    internal void Hide()
    {
        if (_ocean is not null && _shown)
        {
            _engine.Ocean.Hide(_ocean);
            _shown = false;
        }
    }

    /// <summary>Advances the step clock used for wave-height swimming samples between renderer updates.</summary>
    internal void Passed(float seconds)
    {
        if (_shown && _ocean is not null && float.IsFinite(seconds) && seconds > 0f)
            _played += seconds;
    }

    /// <summary>Samples the Engine's ocean at an Engine-local scene point for wave-height swimming, or null when inactive.</summary>
    internal OceanSample? Sample(Vector3 localPosition)
    {
        if (_disposed || !_shown || _ocean is null) return null;
        double now = _engine.Ocean.Read(_ocean).Time;
        if (now != _clock) (_clock, _played) = (now, now);
        _samplePoint[0] = localPosition;
        return _engine.Ocean.Sample(new OceanSampleRequest(_ocean, _samplePoint, (float)(_played - now))).Span[0];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DropOcean();
    }

    private void EnsureOcean(SpatialSession session, DaggerfallExteriorWorldOrigin origin, DaggerfallSeaWind.Blowing wind, OuterCoast outer)
    {
        var key = (session, origin.MapPixelX, origin.MapPixelY);
        if (_ocean is not null && _frame == key) return;

        double startSeconds = _ocean is not null ? _engine.Ocean.Read(_ocean).Time : 0d;
        DropOcean();

        OceanConditions conditions = ConditionsFor(_engine.Ocean, wind);
        _ocean = _engine.Ocean.Create(new OceanCreateRequest(
            SeaSeed, SeaDepth, conditions, startSeconds, session,
            Global(0, DaggerfallHorizonGround.OceanMetres, 0), Vector3.Zero));
        _frame = key;
        _appliedWind = wind;
        _fineCentre = null;
        _clock = double.NaN;
        _played = startSeconds;

        double offsetX = origin.MapPixelX * CellSize, offsetZ = origin.MapPixelY * CellSize;
        Vector2 outerCorner = new((float)(-offsetX), (float)(-offsetZ));
        _engine.Ocean.SetOuterCoast(new OceanCoastRequest(
            _ocean, outerCorner, OuterSpacing, (uint)outer.Width, (uint)outer.Height,
            outer.Bed, ReadOnlyMemory<float>.Empty, outer.Share, OceanCoastBeyond.ClampEdge));
    }

    private void UpdateConditions(DaggerfallSeaWind.Blowing wind)
    {
        if (_ocean is null) return;
        if (_appliedWind is { } prev
            && prev.Bearing == wind.Bearing
            && MathF.Abs(prev.Speed - wind.Speed) < WindChangeEpsilon)
            return;
        _engine.Ocean.SetConditions(_ocean, ConditionsFor(_engine.Ocean, wind), ConditionBlendSeconds);
        _appliedWind = wind;
    }

    private void UpdateFineCoast(DaggerfallExteriorWorldOrigin origin, double x, double z)
    {
        if (_ocean is null) return;
        if (_fineCentre is { } last
            && Math.Abs(x - last.X) < FineMoveThreshold
            && Math.Abs(z - last.Z) < FineMoveThreshold)
            return;

        double cx = Math.Round(x / FineSnap) * FineSnap;
        double cz = Math.Round(z / FineSnap) * FineSnap;
        double minX = cx - FineHalfSpan, minZ = cz - FineHalfSpan;
        double[] heights = _ground.WalkedGrid(minX, minZ, FineSpacing, FineSide);
        int ringed = FineSide + 2;
        DaggerfallTerrainRivers? rivers = _ground.Terrain.Rivers;

        Array.Clear(_fineShare);
        for (int j = 0; j < FineSide; j++)
        for (int i = 0; i < FineSide; i++)
        {
            int at = (j * FineSide) + i;
            double wx = minX + (i * FineSpacing), wz = minZ + (j * FineSpacing);
            double h = heights[((j + 1) * ringed) + i + 1];
            float bed = (float)(h - DaggerfallHorizonGround.OceanMetres);
            _fineBed[at] = bed;

            bool inlandWater = false;
            float mouth = 1f;
            if (rivers is not null && h <= DaggerfallHorizonGround.OceanMetres + BeachRunsUp)
            {
                DaggerfallRiverReach? near = rivers.Near(wx - CellSize, wz, FineSpacing * 2);
                if (near is { } river)
                {
                    if (river.Surface > DaggerfallHorizonGround.OceanMetres + RiverSeaLevelMargin && river.Distance <= river.HalfWidth)
                        inlandWater = true;
                    float bankBlend = SmoothStep((float)river.HalfWidth, (float)river.HalfWidth + FineSpacing, (float)river.Distance);
                    float depthBlend = SmoothStep(0f, 0.3f, -bed);
                    mouth = river.Surface > DaggerfallHorizonGround.OceanMetres + RiverSeaLevelMargin
                        ? depthBlend
                        : MathF.Max(depthBlend, bankBlend);
                }
            }
            _fineInland[at] = inlandWater;
            _fineMouth[at] = mouth;
        }

        FloodSeaShare(_fineBed, _fineInland, _fineShare, _bfsQueue, FineSide, FineSide, BeachRunsUp, BeachSteps);
        for (int at = 0; at < _fineShare.Length; at++) _fineShare[at] *= _fineMouth[at];

        double offsetX = origin.MapPixelX * CellSize, offsetZ = origin.MapPixelY * CellSize;
        Vector2 corner = new((float)(minX - offsetX), (float)(minZ - offsetZ));
        _engine.Ocean.SetCoast(new OceanCoastRequest(
            _ocean, corner, FineSpacing, FineSide, FineSide,
            _fineBed, ReadOnlyMemory<float>.Empty, _fineShare, OceanCoastBeyond.OpenSea));
        _fineCentre = (cx, cz);
    }

    private void DropOcean()
    {
        if (_ocean is not null)
        {
            if (_shown) _engine.Ocean.Hide(_ocean);
            _ocean.Dispose();
            _ocean = null;
        }
        _shown = false;
        _frame = null;
        _fineCentre = null;
        _appliedWind = null;
        _appliedWater = null;
    }

    internal static OceanConditions ConditionsFor(IOceanService oceans, DaggerfallSeaWind.Blowing wind)
    {
        float speed = MathF.Max(0.5f, wind.Speed);
        (float sin, float cos) = MathF.SinCos(wind.Bearing);
        Vector2 dir = new(cos, sin);
        return oceans.PresetConditions(OceanPreset.OpenSwell) with
        {
            Wind = dir * speed,
            Fetch = 40_000f,
            SwellHeight = Math.Clamp(0.25f + (speed * 0.055f), 0.25f, 1.8f),
            SwellPeriod = 8f,
            SwellDirection = dir,
            Chop = 0.85f,
        };
    }

    internal static OceanWater WaterKind(int climate) =>
        DaggerfallClimateArchives.IsDesertClimate(climate) || climate is 228 or 229
            ? OceanWater.Tropical
            : OceanWater.Temperate;

    internal static OuterCoast BuildOuterCoast(DaggerfallHorizonGround ground)
    {
        DaggerfallTerrainSet terrain = ground.Terrain;
        int width = (terrain.Width / OuterStridePixels) + 1;
        int height = (terrain.Height / OuterStridePixels) + 1;
        double[] heights = ground.OuterHeights(OuterSpacing, width, height);
        float[] bed = new float[width * height];
        float[] share = new float[width * height];
        bool[] inland = new bool[width * height];
        int[] queue = new int[width * height];

        for (int at = 0; at < heights.Length; at++)
        {
            double raw = heights[at];
            bool isSea = raw <= DaggerfallHorizonGround.OceanMetres + 0.5;
            bed[at] = isSea ? -SeaDepth : (float)(raw - DaggerfallHorizonGround.OceanMetres);
        }

        FloodSeaShare(bed, inland, share, queue, width, height, runsUp: float.PositiveInfinity, beachSteps: 1);
        return new(width, height, bed, share);
    }

    /// <summary>
    /// Marks sea share = 1 over every submerged cell reachable from ocean cells (and <paramref name="beachSteps"/> rings
    /// of dry beach up to <paramref name="runsUp"/> metres above calm sea level), leaving inland valleys and hollows at 0.
    /// </summary>
    internal static void FloodSeaShare(float[] bed, bool[] inland, float[] share, int[] queue,
        int width, int height, float runsUp, int beachSteps)
    {
        int count = 0;
        for (int at = 0; at < bed.Length; at++)
        {
            if (bed[at] < 0f && !inland[at])
            {
                share[at] = 1f;
                queue[count++] = at;
            }
        }

        int begins = 0;
        for (int step = 0; step < beachSteps; step++)
        {
            int end = count;
            for (; begins < end; begins++)
            {
                int at = queue[begins];
                int i = at % width, j = at / width;
                if (i > 0) TryBeach(at - 1);
                if (i < width - 1) TryBeach(at + 1);
                if (j > 0) TryBeach(at - width);
                if (j < height - 1) TryBeach(at + width);
            }
        }

        void TryBeach(int idx)
        {
            if (share[idx] > 0f || inland[idx] || bed[idx] < 0f || bed[idx] >= runsUp) return;
            share[idx] = 1f;
            queue[count++] = idx;
        }
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-5f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static WorldOriginGlobalPosition Global(double x, double y, double z)
    {
        double cellX = Math.Floor(x), cellY = Math.Floor(y), cellZ = Math.Floor(z);
        return new((long)cellX, (long)cellY, (long)cellZ, x - cellX, y - cellY, z - cellZ);
    }

    internal sealed record OuterCoast(int Width, int Height, float[] Bed, float[] Share)
    {
        internal bool HasSeaNear(double mapX, double mapZ, double radiusMetres)
        {
            int minI = Math.Clamp((int)Math.Floor((mapX - radiusMetres) / OuterSpacing), 0, Width - 1);
            int maxI = Math.Clamp((int)Math.Ceiling((mapX + radiusMetres) / OuterSpacing), 0, Width - 1);
            int minJ = Math.Clamp((int)Math.Floor((mapZ - radiusMetres) / OuterSpacing), 0, Height - 1);
            int maxJ = Math.Clamp((int)Math.Ceiling((mapZ + radiusMetres) / OuterSpacing), 0, Height - 1);
            for (int j = minJ; j <= maxJ; j++)
            for (int i = minI; i <= maxI; i++)
                if (Share[(j * Width) + i] > 0f) return true;
            return false;
        }
    }
}
