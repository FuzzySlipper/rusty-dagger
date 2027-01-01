using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Weather;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>Session-owned retained Engine weather resources over the currently admitted site.</summary>
internal sealed class DaggerfallWeatherPresentation : IDisposable
{
    private readonly IEngineContext _engine;
    private readonly DaggerfallSkyMedia? _media;
    private readonly DaggerfallAmbientTuning _tuning;
    private readonly DaggerfallHorizonTuning _horizon;
    private readonly DaggerfallAmbientPresentation _ambient;
    private readonly Dictionary<string, RenderResource> _sky = new(StringComparer.Ordinal);
    private Color _skyColor = new(.5f,.5f,.5f,1);
    private (float Cover, Vector2 Drift, Vector3 Color, bool Marched, (float, float) Edges) _clouds;
    private (float? Sharpness, float? Erosion) _edges;
    private AtmosphereRequest _air;
    private float _falling;
    private bool _fallingSnow, _outside, _closed;
    private (WetnessRequest Wet, SnowRequest Snow, WindRequest Wind)? _ground;
    private DaggerfallMoons? _moons;
    private bool _disposed;

    internal DaggerfallWeatherPresentation(IEngineContext engine, IRandomService random, DaggerfallSkyMedia? media,
        DaggerfallAmbientTuning tuning, DaggerfallHorizonTuning horizon,
        DaggerfallPresentationAudioTuning audioTuning, Func<DaggerfallWorldProfileKey, string, AudioClip?> openClip,
        Lightning? lightning = null)
    {
        _engine = engine; _media = media; _tuning = tuning.Validate(); _horizon = horizon;
        _ambient = new(engine.Audio, random, tuning, openClip, audioTuning, lightning);
    }

    /// <summary>Shows the weather over the active site, whose profile, frame offset, lighting and appearance it draws on.</summary>
    /// <param name="daylight">The share of clear noon's light the weather lets through now.</param>
    /// <param name="sunlight">The share of a clear sky's sun the weather lets through, whatever the hour.</param>
    /// <param name="cleared">Whether the sky is drawn cleared, as refreshed art draws it over the real horizon; the painted
    /// panoramas are classic art's alone, and a player's data leaves them out.</param>
    internal void Update(DaggerfallSiteProfile inputs, Vector3 worldOffset, DaggerfallSiteLighting lighting, DaggerfallSiteAppearance appearance,
        DaggerfallSkyTime sky, float daylight, float sunlight, int climate, DaggerfallWeatherConditions conditions, int variant, Vector3 player, bool sheltered,
        double seconds, bool playing, float? horizonFog, bool cleared, float? mapHaze = null,
        double? worldClockSeconds = null, double worldX = 0d, double worldZ = 0d)
    {
        DaggerfallWeatherKind weather = conditions.Kind;
        var zones = inputs.AmbientZones.Where(zone => zone.Contains(player - worldOffset)).ToArray();
        bool castle = zones.Any(zone => zone.Kind == DaggerfallAmbientZoneKind.Castle);
        bool special = zones.Any(zone => zone.Kind == DaggerfallAmbientZoneKind.SpecialArea);
        _ambient.Update(new(inputs.ProfileKey, weather, !sky.IsDay, sheltered, castle, special), player, seconds, playing,
            worldClockSeconds, worldX, worldZ);
        // Moons stand with the cleared sky: the classic's painted one has none, and thick weather closes over them.
        bool moons = _media is not null && horizonFog is not null && weather is DaggerfallWeatherKind.Sunny or DaggerfallWeatherKind.Cloudy or DaggerfallWeatherKind.Overcast;
        if (moons) _moons ??= new(_engine, _media!, _horizon);
        lighting.LightNightBy(horizonFog is null ? 1 : _horizon.MoonlessNight + ((1 - _horizon.MoonlessNight) * (moons ? _moons!.Moonlight(sky) : 0)));
        lighting.UpdateAmbient(sky, daylight, castle || special ? _tuning.ZoneAmbient : null, _ambient.FlashIntensity);
        lighting.UpdateWindowGlass(appearance, sky);
        lighting.UpdateLampGlow(appearance, sky);
        // Over a cleared sky, thick weather closes the sky in its own air. The world fades exactly into that, whatever the
        // panorama of the day would have shown under the clouds.
        bool outside = inputs.ProfileKind == DaggerfallWorldProfileKind.Exterior;
        Vector3 air = _horizon.AirColors[(int)weather];
        bool closed = outside && horizonFog is not null && air != Vector3.Zero;
        if (outside && _media is not null && !closed)
        {
            DaggerfallSkySelection selected = _media.Select(climate, sky, weather, variant);
            SelectSky(cleared ? _media.Cleared(selected) : selected);
        }
        else
        {
            // A panorama selected above replaces whatever stood; only a sky that goes without one needs its background put back.
            bool takenDown = ClearSky();
            if (!closed && (takenDown || _closed)) lighting.ApplyBackground();
        }
        air = (air * MathF.Max(daylight, _horizon.NightAir)) + new Vector3(_ambient.FlashIntensity * _horizon.FlashAir);
        Color airColor = new(air.X, air.Y, air.Z, 1);
        _engine.CameraView.SetFog(Fog(inputs.ProfileKind, weather, horizonFog, closed ? airColor : null, mapHaze));
        if (closed) _engine.CameraView.SetBackgroundColor(new(airColor));
        _closed = closed;
        Vector2 wind = Blowing(conditions);
        SetClouds(horizonFog is null || weather == DaggerfallWeatherKind.Fog ? 0
            : weather is DaggerfallWeatherKind.Sunny or DaggerfallWeatherKind.Cloudy ? _horizon.CloudCoverage : _horizon.StormCloudCoverage,
            wind * _horizon.CloudDrift.Length() * (1 + (conditions.Wind * _tuning.WindDrift)), _horizon.CloudColors[(int)weather]);
        SetSkySun(outside && horizonFog is not null ? lighting.Sun : null, sunlight);
        SetFall(conditions, outside, sheltered, wind, daylight, seconds);
        // Walked-scale wetness and snow texels map to kilometres on the 1:1000 travel map (and coat its ocean);
        // the map paints its own winter snow per climate and draws its own map-scale precipitation.
        SetGround(conditions, outside && mapHaze is null, wind, sky.Season == DaggerfallSeason.Winter);
        if (moons) _moons!.Show(sky, daylight);
        else _moons?.Hide();
    }

    /// <summary>The raymarched clouds' edge sharpness and erosion: the developer's for this run, else the tuning's.</summary>
    internal (float Sharpness, float Erosion) CloudEdges =>
        (_edges.Sharpness ?? _horizon.MarchedCloudEdgeSharpness, _edges.Erosion ?? _horizon.MarchedCloudErosion);

    /// <summary>Draws the raymarched clouds' rims at this sharpness and erosion for this run; null keeps the tuning's.</summary>
    internal void UseCloudEdges(float? sharpness, float? erosion) => _edges = (sharpness, erosion);

    /// <summary>
    /// The cloud layer, as the renderer draws it: raymarched while the player's video options draw volumetric clouds,
    /// else flat in fine cells. Each caps the fair weathers' white at its own brightness; the raymarched clouds take a
    /// share of the cover, which they fill more fully, and crisper, worn rims.
    /// </summary>
    private void SetClouds(float cover, Vector2 drift, Vector3 color)
    {
        bool marched = _engine.RendererSettings.Read().Effective.VolumetricClouds != VolumetricCloudsQuality.Off;
        if (_clouds == (cover, drift, color, marched, CloudEdges)) return;
        _clouds = (cover, drift, color, marched, CloudEdges);
        _engine.CameraView.SetClouds(marched
            ? new(cover * _horizon.MarchedCloudCover, drift, _horizon.CloudAltitudeMetres, _horizon.CloudScaleMetres,
                Vector3.Min(color, new(_horizon.MarchedCloudBrightness)), _horizon.MarchedCloudThicknessMetres, _horizon.MarchedCloudKind,
                _horizon.CloudTwilightDegrees) { EdgeSharpness = CloudEdges.Sharpness, DetailErosion = CloudEdges.Erosion }
            : new(cover, drift, _horizon.CloudAltitudeMetres, _horizon.CloudScaleMetres, Vector3.Min(color, new(_horizon.CloudBrightness)), 0,
                CloudKind.Cumulus, _horizon.CloudTwilightDegrees) { PixelMetres = _horizon.CloudPixelMetres, ShadeSteps = _horizon.CloudShadeSteps });
    }

    /// <summary>
    /// The sky's own sun, apart from the ground's light: the clouds, the water's sun path and the moons' lit limbs take it.
    /// It warms through gold and orange to rose as it nears the horizon (<see cref="DaggerfallHorizonTuning.SkySunColors"/>),
    /// and lights the clouds at least at <see cref="DaggerfallHorizonTuning.TwilightSun"/> while the ground's light fades,
    /// then below the horizon, where the Engine reddens and fades it on each cloud through its twilight. Once it has sunk
    /// past the highest cloud's twilight, as indoors and under classic art, the sky takes the ground's light again.
    /// </summary>
    private void SetSkySun((Vector3 Toward, float Intensity)? sun, float sunlight)
    {
        // The Engine's twilight reaches further for higher cloud, by the square root of its height over the layer's.
        float sets = _horizon.CloudTwilightDegrees
            * MathF.Sqrt((_horizon.CloudAltitudeMetres + _horizon.MarchedCloudThicknessMetres) / _horizon.CloudAltitudeMetres);
        AtmosphereRequest air = default;
        if (sun is var (toward, intensity) && MathF.Asin(Math.Clamp(toward.Y, -1, 1)) * 180 / MathF.PI is var degrees && degrees > -sets)
        {
            Vector3 color = _horizon.SkySunColor(degrees);
            air = default(AtmosphereRequest) with
            {
                SkySunDirection = toward,
                SkySunColor = new(color.X, color.Y, color.Z, 1),
                SkySunIntensity = MathF.Max(intensity, _horizon.TwilightSun * sunlight),
            };
        }
        if (air == _air) return;
        _air = air;
        _engine.CameraView.SetAtmosphere(air);
    }

    /// <summary>The way the wind blows over the ground: x east and y south, from its compass degree.</summary>
    private static Vector2 Blowing(DaggerfallWeatherConditions conditions)
    {
        float angle = conditions.WindDegrees * MathF.PI / 180;
        return new(MathF.Sin(angle), -MathF.Cos(angle));
    }

    /// <summary>
    /// Rain or snow falling around the player, driven by the wind. It eases with the weather and at a shelter's edge; through
    /// a door it is there or gone at once, so none falls in the room.
    /// </summary>
    private void SetFall(DaggerfallWeatherConditions conditions, bool outside, bool sheltered, Vector2 wind, float daylight, double seconds)
    {
        float target = outside && !sheltered ? conditions.Falling : 0;
        if (target > 0) _fallingSnow = conditions.Kind == DaggerfallWeatherKind.Snow;
        _falling = outside != _outside ? target
            : _falling + ((target - _falling) * (1 - MathF.Exp(-(float)seconds / _tuning.FallEaseSeconds)));
        _outside = outside;
        float light = _tuning.NightFall + ((1 - _tuning.NightFall) * Math.Clamp(daylight, 0, 1));
        float drift = conditions.Wind * _tuning.WindDrift;
        if (_fallingSnow)
            _engine.CameraView.SetPrecipitation(new((uint)(_tuning.SnowDrops * _falling), PrecipitationShape.Flake,
                new(wind.X * drift, -_tuning.SnowSpeed, wind.Y * drift), _tuning.SnowSize, 0, new(light, light, light * 1.04f, .9f), false,
                _tuning.PrecipitationRadius, _tuning.PrecipitationHeight, _tuning.PrecipitationPixels));
        else
            _engine.CameraView.SetPrecipitation(new((uint)(_tuning.RainDrops * _falling), PrecipitationShape.Streak,
                new(wind.X * drift * 2, -_tuning.RainSpeed, wind.Y * drift * 2), _tuning.RainSize, _tuning.RainStreakSeconds,
                new(light * .8f, light * .85f, light * .95f, .55f), false, _tuning.PrecipitationRadius, _tuning.PrecipitationHeight,
                _tuning.PrecipitationPixels));
    }

    /// <summary>What the weather has left on open ground, and the wind. Under a roof none of it shows.</summary>
    private void SetGround(DaggerfallWeatherConditions conditions, bool outside, Vector2 wind, bool winter)
    {
        float wet = outside ? conditions.Wet * _tuning.WetLook : 0, snow = outside ? conditions.Snow * _tuning.SnowLook : 0;
        (WetnessRequest, SnowRequest, WindRequest) ground = (new(wet, wet * _tuning.PuddleShare, winter ? 1 : 0),
            new(snow, Vector3.Zero, _tuning.SnowTexelsPerMetre), new(wind, conditions.Wind, conditions.Wind * .6f));
        if (_ground == ground) return;
        _ground = ground;
        _engine.CameraView.SetWetness(ground.Item1);
        _engine.CameraView.SetSnow(ground.Item2);
        _engine.CameraView.SetWind(ground.Item3);
    }

    /// <summary>Leaves the camera view without this session's weather, for whatever draws next.</summary>
    private void ClearFall()
    {
        _engine.CameraView.SetPrecipitation(new(0, PrecipitationShape.Streak, default, _tuning.RainSize, 0, default, false,
            _tuning.PrecipitationRadius, _tuning.PrecipitationHeight));
        _engine.CameraView.SetWetness(new(0, 0, 0));
        _engine.CameraView.SetSnow(new(0, Vector3.Zero, 0));
        _engine.CameraView.SetWind(new(Vector2.UnitX, 0, 0));
    }

    /// <summary>Takes the panorama down, if one stands.</summary>
    private bool ClearSky()
    {
        if (_sky.Count == 0) return false;
        _engine.CameraView.ClearSkyBackground(default);
        foreach (var resource in _sky.Values) resource.Dispose();
        _sky.Clear();
        return true;
    }

    private void SelectSky(DaggerfallSkySelection selection)
    {
        string[] ids = new[] {selection.First, selection.Second}.Distinct(StringComparer.Ordinal).ToArray();
        List<(string Id, RenderResource Resource)> opened = [];
        _skyColor = _media!.ClearColor(selection);
        try
        {
            foreach (string id in ids)
                if (!_sky.ContainsKey(id)) opened.Add((id, _media!.Open(_engine.Graphics, id)));
            RenderResource Resource(string id) => _sky.TryGetValue(id, out var retained)
                ? retained : opened.Single(entry => entry.Id == id).Resource;
            if (selection.First == selection.Second) _engine.CameraView.SetSkyBackground(Resource(selection.First));
            else _engine.CameraView.SetSkyBackgroundBlend(new(Resource(selection.First), Resource(selection.Second), selection.Amount));
        }
        catch
        {
            foreach (var entry in opened) entry.Resource.Dispose();
            throw;
        }
        foreach (var entry in opened) _sky.Add(entry.Id, entry.Resource);
        foreach (string id in _sky.Keys.Where(id => !ids.Contains(id, StringComparer.Ordinal)).ToArray())
        { _sky[id].Dispose(); _sky.Remove(id); }
    }

    /// <summary>Optional distance fog override for building interiors and dungeons, used by interior look presets.</summary>
    internal FogRequest? InteriorFogOverride { get; set; }

    /// <param name="mapHaze">The travel map's haze while it is open, which its land is seen through wherever the player stands.</param>
    private FogRequest Fog(DaggerfallWorldProfileKind kind, DaggerfallWeatherKind weather, float? horizonFog, Color? air, float? mapHaze)
    {
        if (mapHaze is { } map) return new(FogMode.Exponential, Color.FromSrgb(_skyColor.R, _skyColor.G, _skyColor.B), 0, 0, map);
        if (kind != DaggerfallWorldProfileKind.Exterior)
            return InteriorFogOverride ?? new(FogMode.Exponential, new Color(0,0,0,1), 0, 0,
                kind == DaggerfallWorldProfileKind.Dungeon ? _tuning.DungeonFogDensity : _tuning.InteriorFogDensity);
        float density = weather switch
        {
            DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Thunder => _tuning.RainFogDensity,
            DaggerfallWeatherKind.Snow => _tuning.SnowFogDensity,
            DaggerfallWeatherKind.Fog => _tuning.HeavyFogDensity, _ => 0,
        };
        // The fog meets the sky's own horizon: the panorama's colours are sRGB and a fog's are linear. A thick fog fills
        // the view, so it takes the sky's brightness without its blue.
        float grey = (_skyColor.R + _skyColor.G + _skyColor.B) / 3;
        Color color = air ?? (density > _tuning.RainFogDensity ? Color.FromSrgb(grey, grey, grey) : Color.FromSrgb(_skyColor.R, _skyColor.G, _skyColor.B));
        // The classic's clear fog ends with the walked ground, which would close over a horizon past it.
        if (density == 0 && horizonFog is { } haze) return new(FogMode.Exponential, color, 0, 0, haze);
        return density == 0 ? new(FogMode.Linear, color, 0, _tuning.ClearFogEnd, 0)
            : new(FogMode.Exponential, color, 0, 0, density);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception> failures = [];
        try {_ambient.Dispose();} catch (Exception error) {failures.Add(error);}
        try {if (_sky.Count != 0) _engine.CameraView.ClearSkyBackground(default);} catch (Exception error) {failures.Add(error);}
        try {_engine.CameraView.SetFog(new(FogMode.Off, new Color(0,0,0,1),0,0,0));} catch (Exception error) {failures.Add(error);}
        try {SetClouds(0, default, Vector3.One);} catch (Exception error) {failures.Add(error);}
        try {_engine.CameraView.SetAtmosphere(default);} catch (Exception error) {failures.Add(error);}
        try {ClearFall();} catch (Exception error) {failures.Add(error);}
        try {_moons?.Dispose();} catch (Exception error) {failures.Add(error);}
        foreach (var resource in _sky.Values)
            try {resource.Dispose();} catch (Exception error) {failures.Add(error);}
        _sky.Clear();
        if (failures.Count != 0) throw new AggregateException(failures);
    }
}
