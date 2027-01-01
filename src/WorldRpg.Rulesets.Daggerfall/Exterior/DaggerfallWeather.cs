using RustyWorlds.Weather;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The weather where the player is: the source climate and world coordinates of the map pixel they stand on,
/// and the moving Rusty Worlds front and conditions from <see cref="DaggerfallWeatherState"/>.
/// A rule that cares about the weather reads <see cref="Conditions"/> here, never which sky draws.
/// </summary>
/// <param name="state">The outdoor weather fronts, advanced and saved by the session.</param>
/// <param name="climateAt">The source climate of a world map pixel.</param>
/// <param name="streamedCell">The exterior cell under the player while the exterior streams cells; null otherwise.</param>
/// <param name="sitePixel">The active site's map pixel, when there is an active site.</param>
internal sealed class DaggerfallWeather(
    DaggerfallWeatherState state,
    Func<int, int, int> climateAt,
    Func<DaggerfallExteriorCellId?> streamedCell,
    Func<DaggerfallExteriorCellId?> sitePixel)
{
    private readonly DaggerfallWeatherState _state = state ?? throw new ArgumentNullException(nameof(state));
    private readonly Func<int, int, int> _climateAt = climateAt ?? throw new ArgumentNullException(nameof(climateAt));
    private readonly Func<DaggerfallExteriorCellId?> _streamedCell = streamedCell ?? throw new ArgumentNullException(nameof(streamedCell));
    private readonly Func<DaggerfallExteriorCellId?> _sitePixel = sitePixel ?? throw new ArgumentNullException(nameof(sitePixel));

    /// <summary>Every climate's weather: what the session advances with the calendar, saves and a developer forces.</summary>
    internal DaggerfallWeatherState State => _state;

    /// <summary>The active map pixel under the player.</summary>
    internal DaggerfallExteriorCellId Cell => _streamedCell() ?? _sitePixel()
        ?? throw new InvalidOperationException("Weather requires the session's admitted world geography.");

    /// <summary>World coordinates in metres corresponding to the active map pixel for Rusty Worlds fronts and lightning.</summary>
    internal (double X, double Z) WorldMetres
    {
        get
        {
            DaggerfallExteriorCellId cell = Cell;
            return (cell.X * (double)DaggerfallWorldGrid.HorizontalSize, cell.Y * (double)DaggerfallWorldGrid.HorizontalSize);
        }
    }

    /// <summary>The source climate where the player stands.</summary>
    internal int Climate
    {
        get
        {
            DaggerfallExteriorCellId cell = Cell;
            return _climateAt(cell.X, cell.Y);
        }
    }

    /// <summary>The actual outdoor weather at this geography, also available to indoor services.</summary>
    internal DaggerfallWeatherKind Current
    {
        get
        {
            (double x, double z) = WorldMetres;
            return _state.At(x, z);
        }
    }

    /// <summary>The active Rusty Worlds weather front stay at this geography, if any.</summary>
    internal Stay? ActiveFront
    {
        get
        {
            (double x, double z) = WorldMetres;
            return _state.ActiveFrontAt(x, z);
        }
    }

    /// <summary>The weather's facts here: what any rule that cares about the weather should read.</summary>
    internal DaggerfallWeatherConditions Conditions
    {
        get
        {
            DaggerfallExteriorCellId cell = Cell;
            double x = cell.X * (double)DaggerfallWorldGrid.HorizontalSize;
            double z = cell.Y * (double)DaggerfallWorldGrid.HorizontalSize;
            return _state.ConditionsAt(x, z, _climateAt(cell.X, cell.Y));
        }
    }

    /// <summary>The sky drawn for this place's weather.</summary>
    internal int SkyVariant
    {
        get
        {
            (double x, double z) = WorldMetres;
            return _state.SkyVariantAt(x, z);
        }
    }

    internal bool IsRaining => Current is DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Thunder;
    internal bool IsStorming => Current == DaggerfallWeatherKind.Thunder;
}
