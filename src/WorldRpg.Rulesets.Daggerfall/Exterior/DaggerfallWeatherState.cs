using System.Numerics;
using System.Text.Json.Serialization;
using Rusty.Engine;
using RustyWorlds.Weather;
using WorldRpg.Kit.World;
using WorldsWeatherKind = RustyWorlds.Weather.WeatherKind;
using WorldsWeatherStay = RustyWorlds.Weather.Stay;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>Saved weather seed, ground wetness/snow per climate group, wind bearing, and any active forced weather.</summary>
internal sealed record DaggerfallWeatherSave(ulong Seed, float[] Wet, float[] Snow, int WindDegrees)
{
    public DaggerfallWeatherKind? ForcedKind { get; init; }
    public double? ForcedUntilHours { get; init; }

    internal DaggerfallWeatherSave Validate()
    {
        foreach (float[]? ground in new[] { Wet, Snow })
            if (ground is null || ground.Length != DaggerfallWeatherState.ClimateCount || ground.Any(value => !float.IsFinite(value) || value is < 0 or > 1))
                throw new ArgumentException("Weather must retain how wet and snowy each source climate is, from 0 to 1.");
        if (WindDegrees is < 0 or >= 360) throw new ArgumentException("Weather's wind blows toward a compass degree.");
        if (ForcedKind is { } kind && !Enum.IsDefined(kind))
            throw new ArgumentException("Forced weather must name an admitted weather pattern.");
        if (ForcedKind is not null && (ForcedUntilHours is not double until || !double.IsFinite(until)))
            throw new ArgumentException("Forced weather must carry a finite expiry hour.");
        return this;
    }
}

/// <summary>
/// Daggerfall's world weather backed by Rusty Worlds <see cref="FrontsByOdds"/>, <see cref="PushedFronts"/>,
/// <see cref="Skies"/>, and <see cref="Lightning"/> (DEC-14). Moving fronts drift over Iliac Bay from the
/// game's seed and clock, shaped by Daggerfall's 6-climate x 4-season weather odds table so weather shifts
/// naturally across the day and varies by location while keeping classic climate frequencies and snow-free regions.
/// </summary>
internal sealed class DaggerfallWeatherState
{
    internal const int ClimateCount = 6;
    private const double SecondsPerHour = DaggerfallCalendar.SecondsPerMinute * DaggerfallCalendar.MinutesPerHour;
    private const double FrontSpacingMetres = 120_000d;
    private const double PrevailingWindMetresPerHour = 25_000d;
    private const int FrontLifeHours = 72;
    private const double ForceDurationHours = 24d;
    private const double ForceRadiusMetres = 1e9d;
    private const double ClimateProbeStrideMetres = 400_000d;
    private const double ThunderStrikesPerHourPer100Km2 = 240d;
    private const double SkiesRuleStepSeconds = 300d;

    private readonly DaggerfallWeatherTuning _tuning;
    private readonly Func<double, double, int>? _climateAtWorldMetres;
    private readonly WorldsWeatherKind[] _worldsKinds;
    private readonly Dictionary<string, DaggerfallWeatherKind> _kindByName;
    private readonly WeatherOdds[] _oddsTable;
    private readonly FrontsByOdds _baseFronts;
    private readonly PushedFronts _pushed;
    private readonly Lightning _lightning;
    private readonly Skies? _skies;
    private readonly ulong _seed;
    private readonly float[] _wet = new float[ClimateCount];
    private readonly float[] _snow = new float[ClimateCount];
    private readonly int _windDegrees;
    private readonly List<Front> _scratch = [];

    private double _currentHours;
    private DaggerfallWeatherKind? _forcedKind;
    private double? _forcedUntilHours;

    internal DaggerfallWeatherState(
        IRandomService random,
        DaggerfallWeatherTuning tuning,
        DaggerfallCalendar calendar,
        DaggerfallWeatherSave? restored = null,
        IWeatherService? weatherService = null,
        Func<double, double, int>? climateAtWorldMetres = null)
    {
        ArgumentNullException.ThrowIfNull(random);
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        _climateAtWorldMetres = climateAtWorldMetres;
        _currentHours = CalendarHours(calendar);

        (_worldsKinds, _kindByName) = BuildWorldsKinds(_tuning);
        _oddsTable = BuildOddsTable(_tuning, _worldsKinds);

        if (restored is { } saved)
        {
            saved.Validate();
            _seed = saved.Seed;
            Array.Copy(saved.Wet, _wet, ClimateCount);
            Array.Copy(saved.Snow, _snow, ClimateCount);
            _windDegrees = saved.WindDegrees;
            _forcedKind = saved.ForcedKind;
            _forcedUntilHours = saved.ForcedUntilHours;
        }
        else
        {
            uint lo = unchecked((uint)random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.weather", "fronts:seed:lo", 0, int.MaxValue)).Value);
            uint hi = unchecked((uint)random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.weather", "fronts:seed:hi", 0, int.MaxValue)).Value);
            _seed = ((ulong)hi << 32) | lo;
            _windDegrees = (int)random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.weather", "fronts:wind", 0, 359)).Value;
        }

        float windRadians = _windDegrees * MathF.PI / 180f;
        Vector2 drift = new(MathF.Sin(windRadians) * (float)PrevailingWindMetresPerHour,
            -MathF.Cos(windRadians) * (float)PrevailingWindMetresPerHour);
        _baseFronts = new FrontsByOdds(_seed, drift, FrontSpacingMetres, OddsAt) { Lives = FrontLifeHours };
        _pushed = new PushedFronts(_baseFronts, _worldsKinds);
        _lightning = new Lightning(_pushed, _seed ^ 0x4C49_4748_544E_494EUL, SecondsPerHour);

        if (_forcedKind is { } forced && _forcedUntilHours is double until)
        {
            if (until > _currentHours)
                _pushed.Have(_worldsKinds[(int)forced], 0d, 0d, _currentHours, until - _currentHours, ForceRadiusMetres, "force");
            else
            {
                _forcedKind = null;
                _forcedUntilHours = null;
            }
        }

        if (weatherService is not null)
        {
            weatherService.SetFair(WeatherFair.Mild);
            _skies = new Skies(weatherService, _pushed, SecondsPerHour, SkiesRuleStepSeconds);
        }
    }

    internal PushedFronts Fronts => _pushed;
    internal Lightning Lightning => _lightning;
    internal Skies? Skies => _skies;
    internal double CurrentHours => _currentHours;
    internal double CurrentGameSeconds => _currentHours * SecondsPerHour;

    /// <summary>The weather over a world coordinate <c>(worldX, worldZ)</c> in metres at the current clock time.</summary>
    internal DaggerfallWeatherKind At(double worldX, double worldZ) => ResolveAt(worldX, worldZ, _currentHours).Kind;

    /// <summary>The active weather front covering <c>(worldX, worldZ)</c> at the current time, if any.</summary>
    internal WorldsWeatherStay? ActiveFrontAt(double worldX, double worldZ)
    {
        if (_skies is not null)
            return _skies.Strongest(worldX, worldZ, CurrentGameSeconds);
        Front? front = ResolveAt(worldX, worldZ, _currentHours).Front;
        if (front is null) return null;
        foreach (WorldsWeatherStay stay in front.Over(worldX, worldZ, 1e-3))
            if (stay.From <= _currentHours && _currentHours < stay.Until)
                return stay with { From = stay.From * SecondsPerHour, Until = stay.Until * SecondsPerHour };
        return new WorldsWeatherStay(front, front.Born * SecondsPerHour, front.Ends * SecondsPerHour, front.Covers(worldX, worldZ, _currentHours));
    }

    /// <summary>The weather for a source climate ID at its representative world probe.</summary>
    internal DaggerfallWeatherKind ForClimate(int sourceClimate)
    {
        (double x, double z) = ClimateProbe(ClimateGroup(sourceClimate));
        return ResolveAt(x, z, _currentHours).Kind;
    }

    /// <summary>The sky panorama variant (0 or 1) derived deterministically from the active front.</summary>
    internal int SkyVariant(int sourceClimate)
    {
        (double x, double z) = ClimateProbe(ClimateGroup(sourceClimate));
        return SkyVariantAt(x, z);
    }

    /// <summary>The sky panorama variant (0 or 1) at <c>(worldX, worldZ)</c> derived from the active front.</summary>
    internal int SkyVariantAt(double worldX, double worldZ)
    {
        (DaggerfallWeatherKind kind, Front? front) = ResolveAt(worldX, worldZ, _currentHours);
        if (front is null || kind is not (DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Thunder or DaggerfallWeatherKind.Fog or DaggerfallWeatherKind.Snow))
            return 0;
        return (int)(StableHash.Fnv1a64(front.Id) & 1UL);
    }

    internal DaggerfallWeatherSave Capture() => new(_seed, [.. _wet], [.. _snow], _windDegrees)
    {
        ForcedKind = _forcedKind,
        ForcedUntilHours = _forcedUntilHours,
    };

    /// <summary>The weather's facts over a climate now.</summary>
    internal DaggerfallWeatherConditions Conditions(int sourceClimate)
    {
        int group = ClimateGroup(sourceClimate);
        (double x, double z) = ClimateProbe(group);
        return ConditionsAt(x, z, sourceClimate);
    }

    /// <summary>The weather's facts at a world coordinate and source climate now.</summary>
    internal DaggerfallWeatherConditions ConditionsAt(double worldX, double worldZ, int sourceClimate)
    {
        int group = ClimateGroup(sourceClimate);
        DaggerfallWeatherKind kind = ResolveAt(worldX, worldZ, _currentHours).Kind;
        return new(kind, _tuning.Falling[(int)kind], _tuning.Wind[(int)kind], _windDegrees, _wet[group], _snow[group]);
    }

    /// <summary>For a developer or test: forces this weather across Iliac Bay through <see cref="PushedFronts.Have"/>.</summary>
    internal void Force(DaggerfallWeatherKind weather)
    {
        if (!Enum.IsDefined(weather)) throw new ArgumentOutOfRangeException(nameof(weather));
        _forcedKind = weather;
        _forcedUntilHours = _currentHours + ForceDurationHours;
        _pushed.Have(_worldsKinds[(int)weather], 0d, 0d, _currentHours, ForceDurationHours, ForceRadiusMetres, "force");
    }

    /// <summary>For a developer: every climate's ground is this wet and this snowed, and weather carries on from there.</summary>
    internal void Force(float wet, float snow)
    {
        Array.Fill(_wet, Math.Clamp(wet, 0f, 1f));
        Array.Fill(_snow, Math.Clamp(snow, 0f, 1f));
    }

    private (double X, double Z, int Revision, double Bucket)? _lastShown;

    /// <summary>Feeds the moving weather fronts around <c>(worldX, worldZ)</c> to the Engine's <see cref="IWeatherService"/> via Worlds' <see cref="Skies"/>.</summary>
    internal void ShowAt(double worldX, double worldZ)
    {
        if (_skies is null) return;
        double bucket = Math.Floor(_currentHours * 4d); // 15-minute buckets; fronts drift ~6 km per bucket vs 80 km radius
        if (_lastShown is { } prev
            && Math.Abs(prev.X - worldX) < 1000d
            && Math.Abs(prev.Z - worldZ) < 1000d
            && prev.Revision == _pushed.Revision
            && prev.Bucket == bucket)
            return;
        _lastShown = (worldX, worldZ, _pushed.Revision, bucket);
        _skies.Show(worldX, worldZ, about: 80_000d, at: CurrentGameSeconds, ahead: 6d * SecondsPerHour);
    }

    /// <param name="calendar">The time now.</param>
    /// <param name="elapsedHours">The world time since the last advance, over which the weather worked on the ground.</param>
    internal void Advance(DaggerfallCalendar calendar, double elapsedHours)
    {
        Settle(calendar, (float)elapsedHours);
        _currentHours = CalendarHours(calendar);
        if (_forcedUntilHours is double until && _currentHours >= until)
        {
            _forcedKind = null;
            _forcedUntilHours = null;
        }
        _pushed.Forget(_currentHours, keeps: ForceDurationHours);
    }

    /// <summary>Rain soaks in and sun dries it; snow settles, and lies through winter once it has.</summary>
    private void Settle(DaggerfallCalendar calendar, float hours)
    {
        if (hours <= 0f) return;
        for (int group = 0; group < ClimateCount; group++)
        {
            (double x, double z) = ClimateProbe(group);
            DaggerfallWeatherKind kind = ResolveAt(x, z, _currentHours).Kind;
            bool raining = kind is DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Thunder;
            bool snowing = kind == DaggerfallWeatherKind.Snow;
            _wet[group] = Math.Clamp(_wet[group] + (raining ? hours / _tuning.SoakHours : -hours / _tuning.DryHours), 0f, 1f);
            float melting = calendar.Season == DaggerfallSeason.Winter ? 0f : hours / _tuning.MeltHours;
            _snow[group] = Math.Clamp(_snow[group] + (snowing ? hours / _tuning.SnowHours : -melting), 0f, 1f);
        }
    }

    private (DaggerfallWeatherKind Kind, Front? Front) ResolveAt(double worldX, double worldZ, double hours)
    {
        if (_forcedKind is { } forced && (_forcedUntilHours is null || hours < _forcedUntilHours.Value))
            return (forced, FindActiveForcedFront(hours));

        _scratch.Clear();
        _pushed.Near(worldX, worldZ, 0d, hours, hours, _scratch);
        Front? strongest = null;
        double bestCover = 0d;
        for (int i = 0; i < _scratch.Count; i++)
        {
            Front front = _scratch[i];
            double cover = front.Covers(worldX, worldZ, hours);
            if (cover <= 0d) continue;
            if (strongest is null || cover > bestCover
                || (cover == bestCover && string.CompareOrdinal(front.Id, strongest.Id) < 0))
            {
                strongest = front;
                bestCover = cover;
            }
        }
        if (strongest is null) return (DaggerfallWeatherKind.Sunny, null);
        return (_kindByName.TryGetValue(strongest.Kind.Name, out DaggerfallWeatherKind mapped) ? mapped : DaggerfallWeatherKind.Sunny, strongest);
    }

    private Front? FindActiveForcedFront(double hours)
    {
        for (int i = _pushed.Called.Count - 1; i >= 0; i--)
        {
            CalledFront called = _pushed.Called[i];
            if (called.AtOnce && hours >= called.Born && hours < called.Born + called.Lasts)
                return _pushed.Find(called.Id);
        }
        return null;
    }

    private WeatherOdds OddsAt(double worldX, double worldZ, double hours)
    {
        int group = _climateAtWorldMetres is not null
            ? ClimateGroup(_climateAtWorldMetres(worldX, worldZ))
            : ClimateGroupFromProbe(worldX);
        DaggerfallSeason season = SeasonAt(hours);
        return _oddsTable[group * 4 + (int)season];
    }

    private static (double X, double Z) ClimateProbe(int group) => (group * ClimateProbeStrideMetres, 0d);

    private static int ClimateGroupFromProbe(double worldX)
    {
        long index = (long)Math.Round(worldX / ClimateProbeStrideMetres);
        return (int)(((index % ClimateCount) + ClimateCount) % ClimateCount);
    }

    internal static double CalendarHours(DaggerfallCalendar calendar) =>
        calendar.DayNumber * (double)DaggerfallCalendar.HoursPerDay + calendar.SecondOfDay / SecondsPerHour;

    private static DaggerfallSeason SeasonAt(double hours)
    {
        long day = (long)Math.Floor(hours / DaggerfallCalendar.HoursPerDay);
        int daysPerYear = DaggerfallCalendar.MonthsPerYear * DaggerfallCalendar.DaysPerMonth;
        int dayOfYear = (int)(((day % daysPerYear) + daysPerYear) % daysPerYear);
        int month = dayOfYear / DaggerfallCalendar.DaysPerMonth;
        return month switch
        {
            11 or 0 or 1 => DaggerfallSeason.Winter,
            2 or 3 or 4 => DaggerfallSeason.Spring,
            5 or 6 or 7 => DaggerfallSeason.Summer,
            _ => DaggerfallSeason.Autumn,
        };
    }

    private static (WorldsWeatherKind[] Kinds, Dictionary<string, DaggerfallWeatherKind> ByName) BuildWorldsKinds(DaggerfallWeatherTuning tuning)
    {
        WorldsWeatherKind[] kinds =
        [
            new("sunny", new WeatherBrings(0.1f, 0f, 1200f, 3000f, 0f, 0f, 0f, 0f, 0f, tuning.Wind[(int)DaggerfallWeatherKind.Sunny] * 10f, 0f)),
            new("cloudy", new WeatherBrings(0.45f, 0.2f, 1000f, 3200f, 0.15f, 0.1f, 0f, 0f, 0f, tuning.Wind[(int)DaggerfallWeatherKind.Cloudy] * 10f, 0f)),
            new("overcast", new WeatherBrings(0.85f, 0.5f, 900f, 3600f, 0.45f, 0.3f, 0f, 0.05f, 80f, tuning.Wind[(int)DaggerfallWeatherKind.Overcast] * 10f, 0f)),
            new("fog", new WeatherBrings(0.6f, 0.4f, 400f, 1600f, 0.35f, 0.1f, 0f, 0.8f, 120f, tuning.Wind[(int)DaggerfallWeatherKind.Fog] * 10f, 0f)),
            new("rain", new WeatherBrings(0.9f, 0.8f, 800f, 4200f, 0.65f, 0.4f, 6f * tuning.Falling[(int)DaggerfallWeatherKind.Rain], 0.15f, 100f, tuning.Wind[(int)DaggerfallWeatherKind.Rain] * 10f, -2f)),
            new("thunder", new WeatherBrings(1f, 1f, 700f, 5500f, 0.85f, 0.6f, 14f * tuning.Falling[(int)DaggerfallWeatherKind.Thunder], 0.25f, 120f, tuning.Wind[(int)DaggerfallWeatherKind.Thunder] * 10f, -3f))
            {
                StrikesAnHour = ThunderStrikesPerHourPer100Km2,
            },
            new("snow", new WeatherBrings(0.9f, 0.7f, 800f, 3600f, 0.55f, 0.35f, 4f * tuning.Falling[(int)DaggerfallWeatherKind.Snow], 0.2f, 100f, tuning.Wind[(int)DaggerfallWeatherKind.Snow] * 10f, -15f)),
        ];
        Dictionary<string, DaggerfallWeatherKind> byName = new(StringComparer.Ordinal);
        for (int i = 0; i < kinds.Length; i++)
            byName[kinds[i].Name] = (DaggerfallWeatherKind)i;
        return (kinds, byName);
    }

    private static WeatherOdds[] BuildOddsTable(DaggerfallWeatherTuning tuning, WorldsWeatherKind[] kinds)
    {
        WeatherOdds[] table = new WeatherOdds[tuning.Odds.Length];
        for (int row = 0; row < tuning.Odds.Length; row++)
        {
            int[] weights = tuning.Odds[row];
            (WorldsWeatherKind, int)[] pairs = new (WorldsWeatherKind, int)[weights.Length];
            for (int col = 0; col < weights.Length; col++)
                pairs[col] = (kinds[col], weights[col]);
            table[row] = new WeatherOdds(pairs);
        }
        return table;
    }

    internal static int ClimateGroup(int sourceClimate) => sourceClimate switch
    {
        224 or 225 => 0, // Desert / Desert2
        226 or 230 => 1, // Mountain / MountainWoods
        227 => 2,       // Rainforest
        223 or 228 => 3,// Ocean / Swamp
        229 => 4,       // Subtropical
        231 or 232 => 5,// Woodlands / HauntedWoodlands
        _ => throw new ArgumentOutOfRangeException(nameof(sourceClimate), sourceClimate, "Weather requires a named normalized climate."),
    };
}
