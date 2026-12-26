using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>
/// Owns Engine point and ambient lights for one admitted site. Older RDB records without a color
/// retain Daggerfall's neutral-white default, while Engine owns culling and rendering.
/// </summary>
internal sealed class DaggerfallSiteLighting : IDisposable
{
    // Engine refuses a logical light ID another live light owns. A replacement session builds its site
    // before the session it replaces is disposed, so each lighting instance names its lights apart.
    private static long s_lastInstance;
    private readonly List<Light> _lights = [];
    private readonly Dictionary<long, (Light Light, LightRequest Request)> _mobileLights = [];
    private readonly Dictionary<long, (Light Light, LightRequest Request)> _spellLights = [];
    private readonly long _instance;
    private readonly string _profileId;
    private readonly List<(Light Light, LightRequest Request)> _points = [];
    private readonly Dictionary<ulong, DaggerfallSiteLight> _authoredLights = [];
    // Each lamp's own level and the phase it flickers on, from its authored id, so it flickers alike in every session.
    private readonly Dictionary<ulong, (float Level, float Phase)> _flames = [];
    // The lamps' flicker clock, in admitted seconds, and when it last changed their brightness.
    private double _flickerSeconds;
    private double _flickered = double.NegativeInfinity;
    // The shadow each lamp carried off its place held when it left, given back when it returns (PlaceLamp).
    private readonly Dictionary<ulong, LightShadowIntent> _carriedShadows = [];
    private readonly List<LightRequest> _suspendedPoints = [];
    /// <summary>The player's shadow sector and the choice the lamps last asked by; null until the player stands in one.</summary>
    private (int X, int Z)? _shadowSector;
    private DaggerfallLampShadowChoice _shadowChoice;
    private readonly Dictionary<ulong, float> _cityIntensities = [];
    private bool? _lastCityLightsOn;
    private readonly IGraphicsService _graphics;
    private readonly ICameraViewService _camera;
    private readonly DaggerfallWorldProfileKind _profileKind;
    private readonly DaggerfallSiteLightingTuning _tuning;
    private Light? _magicCandle;
    private LightRequest? _magicCandleRequest;
    private readonly ulong _magicCandleId;
    private Light? _carried;
    private LightRequest? _carriedRequest;
    private readonly ulong _carriedId;
    private Light? _ambient;
    private readonly ulong _ambientId;
    private Light? _hemisphere;
    private readonly ulong _hemisphereId;
    private DaggerfallInteriorLightOverride? _lookOverride;
    private Light? _sun;
    private LightRequest? _sunRequest;
    private readonly ulong _sunId;
    private float _ambientLevel;
    private float _nightShare = 1;
    private float _daylight = 1f;
    private float? _dungeonLevel;
    private float _flash;
    private const float LowSunClimb = 3f;
    private const float LightsOutAmbientMultiplier = 0.22f;
    private readonly bool _carriesSky;
    private bool _interiorLightsOut;
    private bool _disposed;
    private bool _suspended;
    private bool _skyKept;

    /// <summary>Whether this interior's residential night lights-out mode is currently active.</summary>
    internal bool IsInteriorLightsOut => _interiorLightsOut;

    /// <param name="carriesSky">Whether this site lights the world with its sun and ambient. A resident location beside the
    /// active one brings only its own lamps: there is one sky, and a second sun would light the same ground twice.</param>
    internal DaggerfallSiteLighting(IGraphicsService graphics, ICameraViewService camera, DaggerfallSiteProfile inputs,
        DaggerfallSiteLightingTuning tuning, DaggerfallSkyTime sky, bool carriesSky = true)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(inputs);

        _graphics = graphics;
        _camera = camera;
        _profileKind = inputs.ProfileKind;
        _carriesSky = carriesSky;
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        long instance = _instance = Interlocked.Increment(ref s_lastInstance);
        _profileId = inputs.ProfileKey.LogicalId;
        _ambientId = LogicalLightId(inputs.ProfileKey.LogicalId, instance, "ambient");
        _hemisphereId = LogicalLightId(inputs.ProfileKey.LogicalId, instance, "hemisphere");
        _magicCandleId = LogicalLightId(inputs.ProfileKey.LogicalId, instance, "magic-candle");
        _carriedId = LogicalLightId(inputs.ProfileKey.LogicalId, instance, "carried");
        _sunId = LogicalLightId(inputs.ProfileKey.LogicalId, instance, "sun");
        _ambientLevel = AmbientLevel(sky);

        List<Light> created = [];
        HashSet<ulong> lightIds = [_ambientId, _hemisphereId, _sunId, _magicCandleId, _carriedId];
        try
        {
            foreach (DaggerfallSiteLight light in inputs.Lights)
            {
                ulong lightId = LogicalLightId(inputs.ProfileKey.LogicalId, instance, $"authored:{light.Id}");
                if (!lightIds.Add(lightId))
                    throw new InvalidOperationException($"Site light '{light.Id}' collides with another admitted light identity.");
                _authoredLights.Add(lightId, light);
                LightRequest request = new(
                    lightId,
                    false,
                    0,
                    new LightDescriptor(
                        LightKind.Point,
                        LampColor(light),
                        LampIntensity(light),
                        true,
                        light.Position.ToVector(),
                        Vector3.Zero,
                        true,
                        light.Range,
                        LampDecay,
                        0F,
                        0F,
                        LightShadowIntent.Disabled));
                request = request with { Descriptor = request.Descriptor with { ShadowResolution = _tuning.LampShadowResolution, ShadowSoft = LampShadowSoft } };
                _flames.Add(lightId, (LampIntensity(light), StableHash.Fnv1a64(light.Id) % 1000 / 1000f));
                if (light.CityLight)
                {
                    _cityIntensities.Add(lightId, LampIntensity(light));
                    request = CityRequest(request, sky);
                }
                Light point = graphics.CreateLight(request);
                created.Add(point);
                _points.Add((point, request));
            }
            if (carriesSky && _profileKind == DaggerfallWorldProfileKind.Exterior) _sunRequest = SunRequest(sky, sky.IsDay ? 1f : 0f);
            CreateSky(created);
            _lights.AddRange(created);
            if (_carriesSky) ApplyBackground();
        }
        catch
        {
            foreach (Light light in created.AsEnumerable().Reverse()) light.Dispose();
            throw;
        }
    }

    internal int Count => _lights.Count;

    /// <summary>
    /// Lets the lamps near <paramref name="player"/> ask for their shadows, by the player's <paramref name="choice"/>. A
    /// lit lamp whose light reaches as far as the chosen lamps' reach (<see cref="DaggerfallSiteLightingTuning.LampShadowReach"/>
    /// for the main lamps, <see cref="DaggerfallSiteLightingTuning.BigLampShadowReach"/> for the big ones) may cast, under a
    /// roof, and outdoors too if the choice says so. It asks while it stands in the player's sector of the ground plan or one
    /// of the eight around it, re-chosen as the player crosses into another sector, so a big dungeon's far lamps never ask
    /// while each lamp near the player always does; without sectors every one of the site's may. Every lamp stays lit: only
    /// far shadows go, where their toggling would not show. Of the lamps that ask, the Engine's shadow budget (the Shadow
    /// budget video option, whose default the Host's manifest sets) keeps the nearest the camera.
    /// </summary>
    internal void UpdateShadowSector(Vector3 player, DaggerfallLampShadowChoice choice)
    {
        float side = choice.SectorShare * _tuning.ShadowSectorMetres;
        (int X, int Z) sector = side > 0 ? ShadowSector(player, side) : default;
        if (sector == _shadowSector && choice == _shadowChoice) return;
        _shadowSector = sector;
        _shadowChoice = choice;
        float? reach = _profileKind == DaggerfallWorldProfileKind.Exterior && !choice.Outdoors ? null : choice.Lamps switch
        {
            DaggerfallLampShadowLamps.Off => null,
            DaggerfallLampShadowLamps.Big => _tuning.BigLampShadowReach,
            DaggerfallLampShadowLamps.Main => _tuning.LampShadowReach,
            _ => 0f,
        };
        for (int index = 0; index < _points.Count; index++)
        {
            (Light light, LightRequest request) = _points[index];
            LightDescriptor lamp = request.Descriptor;
            bool asks = reach is float minimum && lamp.Range >= minimum && lamp.Intensity > 0
                && (side <= 0 || ShadowSector(lamp.Position, side) is var at && Math.Abs(at.X - sector.X) <= 1 && Math.Abs(at.Z - sector.Z) <= 1);
            LightShadowIntent intent = asks ? LightShadowIntent.Requested : LightShadowIntent.Disabled;
            // A lamp carried off its place casts none while away and takes this choice when it returns (PlaceLamp).
            if (_carriedShadows.ContainsKey(request.LogicalId))
            {
                _carriedShadows[request.LogicalId] = intent;
                continue;
            }
            if (lamp.ShadowIntent == intent) continue;
            request = request with { Descriptor = lamp with { ShadowIntent = intent } };
            _graphics.UpdateLight(new LightUpdateRequest(light, request));
            _points[index] = (light, request);
        }
    }

    /// <summary>The ground plan's square of side <paramref name="side"/> holding <paramref name="at"/>, at every height.</summary>
    private static (int X, int Z) ShadowSector(Vector3 at, float side) => ((int)MathF.Floor(at.X / side), (int)MathF.Floor(at.Z / side));

    /// <summary>
    /// Carries authored lamp <paramref name="lamp"/> to <paramref name="position"/>, as a swinging lantern does, burning at
    /// its flame's level now; placed at its own position it is as authored. It casts no shadow while away from its own position.
    /// </summary>
    internal void PlaceLamp(DaggerfallSiteLight lamp, Vector3 position)
    {
        if (_disposed || _suspended) return;
        ulong id = LogicalLightId(_profileId, _instance, $"authored:{lamp.Id}");
        int index = _points.FindIndex(point => point.Request.LogicalId == id);
        (Light light, LightRequest request) = _points[index];
        // Away from its place it casts no shadow, which would be drawn again every frame it moves; back in place it casts
        // the shadow it held when it left.
        bool away = position != lamp.Position.ToVector();
        if (away) _carriedShadows.TryAdd(id, request.Descriptor.ShadowIntent);
        LightShadowIntent shadow = away ? LightShadowIntent.Disabled
            : _carriedShadows.Remove(id, out LightShadowIntent held) ? held : request.Descriptor.ShadowIntent;
        LightRequest placed = request with
        {
            Descriptor = request.Descriptor with
            {
                Position = position,
                Intensity = _interiorLightsOut ? 0f : Flame(id),
                ShadowIntent = _interiorLightsOut ? LightShadowIntent.Disabled : shadow,
            },
        };
        _graphics.UpdateLight(new(light, placed));
        _points[index] = (light, placed);
    }

    /// <summary>How often the lamps' brightness changes, in seconds: a flame's flicker reads the same at this rate, and a site of many lamps keeps its light updates few.</summary>
    private const double FlickerStep = 1 / 20d;

    /// <summary>
    /// Flickers each lit lamp within <see cref="DaggerfallSiteLightingTuning.FlickerReach"/> of <paramref name="eye"/> about
    /// its level, on its own phase, as <paramref name="elapsed"/> admitted seconds pass. A light's brightness redraws no
    /// shadow, so a casting lamp flickers for the price of its update.
    /// </summary>
    internal void Flicker(Vector3 eye, double elapsed)
    {
        if (_disposed || _suspended || elapsed <= 0) return;
        _flickerSeconds += elapsed;
        if (_flickerSeconds - _flickered < FlickerStep) return;
        _flickered = _flickerSeconds;
        float reach = _tuning.FlickerReach * _tuning.FlickerReach;
        for (int index = 0; index < _points.Count; index++)
        {
            (Light light, LightRequest request) = _points[index];
            if (request.Descriptor.Intensity <= 0 || Vector3.DistanceSquared(request.Descriptor.Position, eye) > reach) continue;
            LightRequest next = request with { Descriptor = request.Descriptor with { Intensity = Flame(request.LogicalId) } };
            _graphics.UpdateLight(new(light, next));
            _points[index] = (light, next);
        }
    }

    /// <summary>A lamp's light now, about its own level as its flame flickers.</summary>
    private float Flame(ulong id)
    {
        (float level, float phase) = _flames[id];
        return level * Flickering(_tuning.LampFlicker, _tuning.LampFlickerRate, phase, _flickerSeconds);
    }

    /// <summary>
    /// A flame's level as a share of its own: three sines at unrelated rates, so it never visibly repeats, rising and
    /// falling by <paramref name="share"/>. Window glass flickers by the same in its shader (<c>relief.wgsl</c>).
    /// </summary>
    internal static float Flickering(float share, float rate, float phase, double seconds)
    {
        double t = (seconds * rate + phase) * 2 * Math.PI;
        return 1 + share * (float)((Math.Sin(t) + .6 * Math.Sin(2.3 * t + 1.7) + .3 * Math.Sin(5.1 * t + .4)) / 1.9);
    }

    /// <summary>The share of the night's ambient the moons give tonight, from the next ambient update on. Under classic art it stays whole.</summary>
    internal void LightNightBy(float share) => _nightShare = share;

    /// <summary>
    /// The sun as this site holds it, null where it carries none: toward it, below the horizon by night, and its light's
    /// intensity on the ground.
    /// </summary>
    internal (Vector3 Toward, float Intensity)? Sun => _sunRequest is { Descriptor: var sun } ? (-sun.Direction, sun.Intensity) : null;

    /// <summary>
    /// What this site's sky gives a surface open to it, before the Engine divides by pi: the ambient in its colour and the
    /// sun whatever its angle, as a hand held up takes a low sun as well as a high one.
    /// </summary>
    internal Vector3 SkyLight
    {
        get
        {
            Vector3 fill = AmbientColor(_ambientLevel) * AmbientEffectiveIntensity(_ambientLevel) + Vector3.One * (_sunRequest?.Descriptor.Intensity ?? 0);
            if (_lookOverride is { HemisphereIntensity: > 0f } look)
                fill += (look.HemisphereSky + look.HemisphereGround) * (0.5f * look.HemisphereIntensity);
            return fill;
        }
    }

    /// <summary>
    /// Live interior/dungeon look override (Den #11040): swaps point-light colours, attenuation decay, soft shadows and
    /// chromatic <see cref="LightKind.Hemisphere"/> fill in place without re-importing content. Null restores shipped values.
    /// </summary>
    internal void ApplyLookOverride(DaggerfallInteriorLightOverride? look, DaggerfallSkyTime sky)
    {
        if (_disposed || _suspended || _profileKind == DaggerfallWorldProfileKind.Exterior) return;
        if (Equals(_lookOverride, look)) return;
        _lookOverride = look;

        if (_ambient is { } ambient)
            _graphics.UpdateLight(new LightUpdateRequest(ambient, AmbientRequest(_ambientLevel)));

        if (_carriesSky)
        {
            if (look is { HemisphereIntensity: > 0f })
            {
                LightRequest request = HemisphereRequest(look);
                if (_hemisphere is null)
                {
                    _hemisphere = _graphics.CreateLight(request);
                    _lights.Add(_hemisphere);
                }
                else _graphics.UpdateLight(new LightUpdateRequest(_hemisphere, request));
            }
            else if (_hemisphere is { } existing)
            {
                _lights.Remove(existing);
                existing.Dispose();
                _hemisphere = null;
            }
        }

        for (int index = 0; index < _points.Count; index++)
        {
            (Light light, LightRequest prior) = _points[index];
            if (!_authoredLights.TryGetValue(prior.LogicalId, out DaggerfallSiteLight? authored)) continue;
            float baseIntensity = LampIntensity(authored);
            if (_flames.TryGetValue(prior.LogicalId, out (float Level, float Phase) flame))
                _flames[prior.LogicalId] = (baseIntensity, flame.Phase);
            if (_cityIntensities.ContainsKey(prior.LogicalId))
                _cityIntensities[prior.LogicalId] = baseIntensity;
            float activeIntensity = (_interiorLightsOut || (_cityIntensities.ContainsKey(prior.LogicalId) && !CityLightsOn(sky))) ? 0f : baseIntensity;
            LightRequest next = prior with
            {
                Descriptor = prior.Descriptor with
                {
                    Color = LampColor(authored),
                    Intensity = activeIntensity,
                    Decay = LampDecay,
                    ShadowSoft = LampShadowSoft,
                    ShadowIntent = _interiorLightsOut ? LightShadowIntent.Disabled : prior.Descriptor.ShadowIntent,
                },
            };
            _graphics.UpdateLight(new LightUpdateRequest(light, next));
            _points[index] = (light, next);
        }

        if (_magicCandle is { } candle && _magicCandleRequest is { } candleRequest)
        {
            LightRequest nextCandle = candleRequest with
            {
                Descriptor = candleRequest.Descriptor with
                {
                    Color = _lookOverride?.LampWarmColor ?? Vector3.One,
                    Decay = LampDecay,
                },
            };
            _graphics.UpdateLight(new LightUpdateRequest(candle, nextCandle));
            _magicCandleRequest = nextCandle;
        }
    }

    /// <summary>What this site's lamps, glowing mobiles, flying spells, magic candle and the player's carried light give <paramref name="at"/>, by the renderer's own falloff.</summary>
    internal Vector3 LampLight(Vector3 at)
    {
        Vector3 light = Vector3.Zero;
        foreach ((_, LightRequest request) in _points) light += Reaching(request.Descriptor, at);
        foreach ((_, LightRequest request) in _mobileLights.Values) light += Reaching(request.Descriptor, at);
        foreach ((_, LightRequest request) in _spellLights.Values) light += Reaching(request.Descriptor, at);
        if (_magicCandleRequest is { } candle) light += Reaching(candle.Descriptor, at);
        if (_carriedRequest is { } carried) light += Reaching(carried.Descriptor, at);
        return light;
    }

    // Matches the Engine's lighting.wgsl distance_attenuation, with no surface to turn from the light.
    private static Vector3 Reaching(LightDescriptor lamp, Vector3 at)
    {
        float distance = Vector3.Distance(lamp.Position, at);
        if (distance >= lamp.Range) return Vector3.Zero;
        float ratio = distance / lamp.Range;
        float window = 1 - ratio * ratio * ratio * ratio;
        return lamp.Color * (lamp.Intensity * window * window / MathF.Max(MathF.Pow(distance, lamp.Decay), .01f));
    }

    internal void UpdateMagicCandle(Vector3? position, DaggerfallNormalLightTuning tuning)
    {
        if (_disposed || _suspended) return;
        if (position is not Vector3 value)
        {
            if (_magicCandle is { } ended) { _lights.Remove(ended); ended.Dispose(); _magicCandle = null; _magicCandleRequest = null; }
            return;
        }
        var request = new LightRequest(_magicCandleId, false, 0, new LightDescriptor(LightKind.Point,
            _lookOverride?.LampWarmColor ?? Vector3.One, tuning.Intensity, true, value, Vector3.Zero, true, tuning.Range, LampDecay, 0f, 0f, LightShadowIntent.Disabled));
        if (_magicCandle is null) { _magicCandle = _graphics.CreateLight(request); _lights.Add(_magicCandle); }
        else _graphics.UpdateLight(new(_magicCandle, request));
        _magicCandleRequest = request;
    }

    /// <summary>
    /// Shines the light the player carries, or none. Its flame steps with the lamps', so while the player stands still it
    /// asks the Engine for no more than the flicker does.
    /// </summary>
    internal void UpdateCarriedLight(DaggerfallCarriedFlame? flame)
    {
        if (_disposed || _suspended) return;
        if (flame is not { } value)
        {
            if (_carried is { } ended) { _lights.Remove(ended); ended.Dispose(); _carried = null; _carriedRequest = null; }
            return;
        }
        float level = Flickering(value.Flicker ?? _tuning.LampFlicker, _tuning.LampFlickerRate, 0f, Math.Max(_flickered, 0));
        LightRequest request = new(_carriedId, false, 0, new LightDescriptor(LightKind.Point, value.Color, value.Intensity * level, true,
            value.Position, Vector3.Zero, true, value.Range, value.Decay, 0f, 0f,
            value.CastsShadow ? LightShadowIntent.Requested : LightShadowIntent.Disabled) { ShadowResolution = _tuning.LampShadowResolution });
        if (request == _carriedRequest) return;
        if (_carried is null) { _carried = _graphics.CreateLight(request); _lights.Add(_carried); }
        else _graphics.UpdateLight(new(_carried, request));
        _carriedRequest = request;
    }

    internal void UpdateMobileLights(IEnumerable<WorldRpg.Kit.Actors.ActorState> actors,
        IReadOnlyDictionary<long, DaggerfallActorDefinition> definitions, DaggerfallMobileCatalogSet mobiles)
    {
        if (_disposed) return;
        HashSet<long> live = [];
        foreach (var actor in actors)
        {
            if (actor.IsDefeated || !definitions.TryGetValue(actor.DurableId, out var definition)
                || definition.MobileId is not int id || !mobiles.Mobiles.TryGetValue(id, out var mobile)
                || mobile.GlowColor is not Vector3 color) continue;
            live.Add(actor.DurableId);
            // SetupDemoEnemy's LightAura: local offset (0,.3,.2), intensity .1 and radius 4.
            Vector3 forward = WorldRpg.Kit.Actors.ActorHeading.Forward(actor.HeadingYawRadians);
            Vector3 position = actor.Position.ToVector() + Vector3.UnitY * .3f + forward * .2f;
            var request = new LightRequest(LogicalLightId(_profileId, _instance, $"mobile:{actor.DurableId}"), false, 0,
                new LightDescriptor(LightKind.Point, color, _tuning.MobileGlowIntensity, true, position, Vector3.Zero, true, _tuning.MobileGlowRange, 2f, 0f, 0f, LightShadowIntent.Disabled));
            if (_mobileLights.TryGetValue(actor.DurableId, out var held)) _graphics.UpdateLight(new(held.Light, request));
            else { held.Light = _graphics.CreateLight(request); _lights.Add(held.Light); }
            _mobileLights[actor.DurableId] = (held.Light, request);
        }
        foreach (long retired in _mobileLights.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            Light light = _mobileLights[retired].Light;
            _mobileLights.Remove(retired); _lights.Remove(light); light.Dispose();
        }
    }

    /// <summary>
    /// Each flying spell carries a point light in its element's colour, as the donor's missile prefabs do
    /// (fire, cold, poison, shock, magic), retired when its flight ends.
    /// </summary>
    internal void UpdateSpellLights(IReadOnlyList<DaggerfallDungeonSpellFlightView> flights)
    {
        if (_disposed || _suspended) return;
        HashSet<long> live = [];
        foreach (DaggerfallDungeonSpellFlightView flight in flights)
        {
            live.Add(flight.Sequence);
            var request = new LightRequest(LogicalLightId(_profileId, _instance, $"spell:{flight.Sequence}"), false, 0,
                new LightDescriptor(LightKind.Point, SpellLightColor(flight.Element), _tuning.SpellLightIntensity, true, flight.Position.ToVector(),
                    Vector3.Zero, true, _tuning.SpellLightRange, 2f, 0f, 0f, LightShadowIntent.Disabled));
            if (_spellLights.TryGetValue(flight.Sequence, out var held)) _graphics.UpdateLight(new(held.Light, request));
            else { held.Light = _graphics.CreateLight(request); _lights.Add(held.Light); }
            _spellLights[flight.Sequence] = (held.Light, request);
        }
        foreach (long retired in _spellLights.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            Light light = _spellLights[retired].Light;
            _spellLights.Remove(retired); _lights.Remove(light); light.Dispose();
        }
    }

    private static Vector3 SpellLightColor(int element) => element switch
    {
        0 => new(.604f, .094f, .031f),
        1 => new(.620f, .792f, .792f),
        2 => new(.396f, .627f, .235f),
        3 => new(.267f, .486f, .753f),
        _ => new(.396f, .537f, .471f),
    };

    internal void Rebase(Vector3 delta)
    {
        if (_suspended)
        {
            for (int index = 0; index < _suspendedPoints.Count; index++)
            {
                LightRequest request = _suspendedPoints[index];
                _suspendedPoints[index] = request with
                {
                    Descriptor = request.Descriptor with { Position = request.Descriptor.Position + delta },
                };
            }
            return;
        }
        for (int index = 0; index < _points.Count; index++)
        {
            (Light light, LightRequest request) = _points[index];
            request = request with { Descriptor = request.Descriptor with { Position = request.Descriptor.Position + delta } };
            _graphics.UpdateLight(new LightUpdateRequest(light, request));
            _points[index] = (light, request);
        }
    }

    internal void UpdateAmbient(DaggerfallSkyTime sky, float exteriorDaylight = 1f,
        float? dungeonLevel = null, float lightningFlash = 0f)
    {
        if (!float.IsFinite(exteriorDaylight) || exteriorDaylight is < 0f or > 1f
            || dungeonLevel is float variant && (!float.IsFinite(variant) || variant is < 0f or > 1f)
            || !float.IsFinite(lightningFlash) || lightningFlash < 0f)
            throw new ArgumentOutOfRangeException(nameof(exteriorDaylight), "Ambient context requires normalized daylight/zone values and finite nonnegative flash intensity.");
        UpdateCityLights(sky);
        _daylight = exteriorDaylight;
        _dungeonLevel = dungeonLevel;
        _flash = lightningFlash;
        if (_carriesSky && _profileKind == DaggerfallWorldProfileKind.Exterior
            && SunRequest(sky, exteriorDaylight) is var next && (_sunRequest is not { } held || Moved(held.Descriptor, next.Descriptor)))
        {
            // Its brightness and colour follow while it stands where it last turned to: only a turn redraws its shadows.
            if (_sunRequest is { } stood && !Turned(stood.Descriptor, next.Descriptor))
                next = next with { Descriptor = next.Descriptor with { Direction = stood.Descriptor.Direction } };
            _sunRequest = next;
            if (_sun is { } sun) _graphics.UpdateLight(new(sun, next));
        }
        float level = AmbientLevel(sky);
        if (level == _ambientLevel) return;
        if (_ambient is { } ambient)
            _graphics.UpdateLight(new LightUpdateRequest(ambient, AmbientRequest(level)));
        _ambientLevel = level;
    }

    // DaggerfallDateTime keeps city lamps on slightly beyond the ordinary night interval.
    internal static bool CityLightsOn(DaggerfallSkyTime sky) => sky.Hour >= 17 || sky.Hour < 8;

    /// <summary>Lights a location's window glass on the city lamps' hours, flickering as the fires behind it do.</summary>
    internal void UpdateWindowGlass(DaggerfallSiteAppearance appearance, DaggerfallSkyTime sky) =>
        appearance.UpdateWindowGlass(_tuning.WindowColor, CityLightsOn(sky) ? _tuning.WindowLevel : 0f, new(_tuning.WindowFlicker, _tuning.WindowFlickerRate));

    /// <summary>Whether a site's lamps burn: outdoors on the city lamps' hours, and always under a roof.</summary>
    internal static bool LampsLit(DaggerfallWorldProfileKind kind, DaggerfallSkyTime sky) =>
        kind != DaggerfallWorldProfileKind.Exterior || CityLightsOn(sky);

    /// <summary>Lights a site's refreshed lamps while they burn.</summary>
    internal void UpdateLampGlow(DaggerfallSiteAppearance appearance, DaggerfallSkyTime sky, float? levelOverride = null) =>
        appearance.UpdateLampGlow(!_interiorLightsOut && LampsLit(_profileKind, sky) ? (levelOverride ?? _lookOverride?.LampGlowLevel ?? _tuning.LampLevel) : 0f);

    /// <summary>
    /// Switches residential night lights-out mode on or off (#11139). While active, authored interior
    /// point lamps and lamp glow drop to zero and ambient/hemisphere fill dims to night levels; restoring
    /// re-lights every lamp to its authored level.
    /// </summary>
    internal void SetInteriorLightsOut(bool lightsOut, DaggerfallSiteAppearance? appearance = null, DaggerfallSkyTime? sky = null)
    {
        if (_disposed || _profileKind != DaggerfallWorldProfileKind.Interior) return;
        if (_interiorLightsOut == lightsOut) return;
        _interiorLightsOut = lightsOut;
        _shadowSector = null;

        if (!_suspended)
        {
            for (int index = 0; index < _points.Count; index++)
            {
                (Light light, LightRequest prior) = _points[index];
                if (_cityIntensities.ContainsKey(prior.LogicalId)) continue;
                float intensity = lightsOut
                    ? 0f
                    : _flames.TryGetValue(prior.LogicalId, out (float Level, float Phase) flame)
                        ? flame.Level
                        : _authoredLights.TryGetValue(prior.LogicalId, out DaggerfallSiteLight? authored)
                            ? LampIntensity(authored)
                            : prior.Descriptor.Intensity;
                LightShadowIntent shadow = lightsOut ? LightShadowIntent.Disabled : prior.Descriptor.ShadowIntent;
                LightRequest next = prior with { Descriptor = prior.Descriptor with { Intensity = intensity, ShadowIntent = shadow } };
                if (next == prior) continue;
                _graphics.UpdateLight(new LightUpdateRequest(light, next));
                _points[index] = (light, next);
            }
            if (_ambient is { } ambient)
                _graphics.UpdateLight(new LightUpdateRequest(ambient, AmbientRequest(_ambientLevel)));
            if (_hemisphere is { } hemisphere && _lookOverride is { HemisphereIntensity: > 0f } look)
                _graphics.UpdateLight(new LightUpdateRequest(hemisphere, HemisphereRequest(look)));
        }
        else
        {
            for (int index = 0; index < _suspendedPoints.Count; index++)
            {
                LightRequest prior = _suspendedPoints[index];
                if (_cityIntensities.ContainsKey(prior.LogicalId)) continue;
                float intensity = lightsOut
                    ? 0f
                    : _flames.TryGetValue(prior.LogicalId, out (float Level, float Phase) flame)
                        ? flame.Level
                        : prior.Descriptor.Intensity;
                LightShadowIntent shadow = lightsOut ? LightShadowIntent.Disabled : prior.Descriptor.ShadowIntent;
                _suspendedPoints[index] = prior with { Descriptor = prior.Descriptor with { Intensity = intensity, ShadowIntent = shadow } };
            }
        }

        if (appearance is not null && sky is { } currentSky)
            UpdateLampGlow(appearance, currentSky);
    }

    private LightRequest CityRequest(LightRequest request, DaggerfallSkyTime sky) =>
        _cityIntensities.TryGetValue(request.LogicalId, out float intensity)
            ? request with { Descriptor = request.Descriptor with { Intensity = CityLightsOn(sky) ? intensity : 0f } }
            : request;

    internal void UpdateCityLights(DaggerfallSkyTime sky)
    {
        bool on = CityLightsOn(sky);
        if (_cityIntensities.Count == 0 || _lastCityLightsOn == on) return;
        _lastCityLightsOn = on;
        _shadowSector = null;
        for (int index = 0; index < _points.Count; index++)
        {
            var (light, prior) = _points[index];
            var next = CityRequest(prior, sky);
            if (next == prior) continue;
            _graphics.UpdateLight(new(light, next));
            _points[index] = (light, next);
        }
        for (int index = 0; index < _suspendedPoints.Count; index++)
            _suspendedPoints[index] = CityRequest(_suspendedPoints[index], sky);
    }

    /// <summary>
    /// Releases the site's light resources while retaining their authored requests. <paramref name="keepSky"/> leaves the
    /// sun and ambient standing: they light the wilderness too, after the location itself has unloaded.
    /// </summary>
    internal void Suspend(bool keepSky = false)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSiteLighting));
        if (!_suspended)
        {
            _suspendedPoints.Clear();
            _suspendedPoints.AddRange(_points.Select(value => value.Request));
            foreach (Light light in _lights.AsEnumerable().Reverse().Where(light => !IsSky(light))) light.Dispose();
            _lights.RemoveAll(light => !IsSky(light));
            _mobileLights.Clear();
            _spellLights.Clear();
            _points.Clear();
            _magicCandle = null;
            _magicCandleRequest = null;
            _carried = null;
            _carriedRequest = null;
            _suspended = true;
        }

        _skyKept = keepSky;
        if (keepSky) return;
        foreach (Light light in _lights.AsEnumerable().Reverse()) light.Dispose();
        _lights.Clear();
        _ambient = null;
        _hemisphere = null;
        _sun = null;
    }

    /// <summary>Recreates the retained lights after a location is admitted again.</summary>
    internal void Resume()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSiteLighting));
        if (!_suspended) return;
        List<Light> created = [];
        try
        {
            foreach (LightRequest request in _suspendedPoints)
            {
                Light light = _graphics.CreateLight(request);
                created.Add(light);
                _points.Add((light, request));
            }
            CreateSky(created);
            _lights.AddRange(created);
            _suspendedPoints.Clear();
            _suspended = false;
            _shadowSector = null;
            // A sky that stood through the suspension still has its panorama up: a location loading ahead of the player would blink it out.
            if (_carriesSky && !_skyKept) ApplyBackground();
        }
        catch
        {
            DisposeCreated(created);
            throw;
        }
    }

    /// <summary>Stands the sky again over a suspended site, after a transition away from it fails.</summary>
    internal void RestoreSky()
    {
        List<Light> created = [];
        try
        {
            CreateSky(created);
            _lights.AddRange(created);
        }
        catch
        {
            DisposeCreated(created);
            throw;
        }
    }

    private bool IsSky(Light light) => ReferenceEquals(light, _sun) || ReferenceEquals(light, _ambient) || ReferenceEquals(light, _hemisphere);

    /// <summary>Creates whichever of the sun, ambient and hemisphere fill this site carries and isn't holding.</summary>
    private void CreateSky(List<Light> created)
    {
        if (!_carriesSky) return;
        if (_sun is null && _sunRequest is { } sunRequest) created.Add(_sun = _graphics.CreateLight(sunRequest));
        if (_ambient is null) created.Add(_ambient = _graphics.CreateLight(AmbientRequest(_ambientLevel)));
        if (_hemisphere is null && _lookOverride is { HemisphereIntensity: > 0f } look)
            created.Add(_hemisphere = _graphics.CreateLight(HemisphereRequest(look)));
    }

    private void DisposeCreated(List<Light> created)
    {
        foreach (Light light in created.AsEnumerable().Reverse())
        {
            if (ReferenceEquals(light, _sun)) _sun = null;
            if (ReferenceEquals(light, _ambient)) _ambient = null;
            if (ReferenceEquals(light, _hemisphere)) _hemisphere = null;
            light.Dispose();
        }
        _points.Clear();
    }

    internal void ApplyBackground()
    {
        if (_profileKind is DaggerfallWorldProfileKind.Interior or DaggerfallWorldProfileKind.Dungeon)
            _camera.SetBackgroundColor(new(new Color(0F, 0F, 0F, 1F)));
        else
            _camera.ClearSkyBackground(default);
    }

    private LightRequest AmbientRequest(float level) => new(
        _ambientId, false, 0,
        new LightDescriptor(LightKind.Ambient, AmbientColor(level), AmbientEffectiveIntensity(level), true,
            Vector3.Zero, Vector3.Zero, false, 0F, 0F, 0F, 0F, LightShadowIntent.Disabled));

    /// <summary>Whether the sun has turned, brightened, dimmed or changed colour by a step the eye can see.</summary>
    private static bool Moved(LightDescriptor held, LightDescriptor next) =>
        Turned(held, next)
        || MathF.Abs(next.Intensity - held.Intensity) > SunStep * MathF.Max(held.Intensity, SunStep)
        || Vector3.Distance(next.Color, held.Color) > SunStep;

    /// <summary>
    /// Whether the sun has moved <see cref="SunTurnDegrees"/> since its light last turned. Every turn makes the Engine
    /// redraw all of the sun's shadows, and game time moves the sun about a twentieth of a degree each real second.
    /// </summary>
    private static bool Turned(LightDescriptor held, LightDescriptor next) =>
        Vector3.Dot(Vector3.Normalize(held.Direction), Vector3.Normalize(next.Direction)) < SunTurnCosine;

    private const float SunTurnDegrees = .1f;
    private static readonly float SunTurnCosine = MathF.Cos(SunTurnDegrees * MathF.PI / 180f);
    /// <summary>A sun's brightness or colour changes by less than this share before it shows.</summary>
    private const float SunStep = .005f;

    private LightRequest SunRequest(DaggerfallSkyTime sky, float daylight)
    {
        float phase = (sky.SecondOfDay / 60f - DaggerfallSkyTime.DawnHour * 60f)
            / ((DaggerfallSkyTime.DuskHour - DaggerfallSkyTime.DawnHour) * 60f);
        // The sun rises in the east, crosses the southern sky leaning by its tilt, and sets in the west. The direction is
        // the way its light travels, with x east and z south: westward at dawn, and northward as it climbs.
        float tilt = _tuning.SunTiltDegrees * MathF.PI / 180f, height = MathF.Sin(phase * MathF.PI);
        Vector3 direction = Vector3.Normalize(new(-MathF.Cos(phase * MathF.PI), -height * MathF.Cos(tilt), -height * MathF.Sin(tilt)));
        // The sun climbs out of its low colour by a third of the way to noon.
        Vector3 color = Vector3.Lerp(_tuning.LowSunColor, Vector3.One, Math.Clamp(-direction.Y * LowSunClimb, 0, 1));
        return new(_sunId, false, 0, new LightDescriptor(LightKind.Directional, color,
            daylight * _tuning.ExteriorSun, true, Vector3.Zero, direction, true, _tuning.SunShadowRange, 0f, 0f, 0f,
            LightShadowIntent.Requested) with { ShadowResolution = _tuning.SunShadowResolution });
    }

    private LightRequest HemisphereRequest(DaggerfallInteriorLightOverride look) => new(
        _hemisphereId, false, 0,
        new LightDescriptor(LightKind.Hemisphere, look.HemisphereSky,
            _interiorLightsOut ? look.HemisphereIntensity * LightsOutAmbientMultiplier : look.HemisphereIntensity, true,
            Vector3.Zero, Vector3.Zero, false, 0F, 0F, 0F, 0F, LightShadowIntent.Disabled) with { GroundColor = look.HemisphereGround });

    /// <summary>An authored lamp's linear colour: shipped source value, or remapped warm/hearth/arcane firelight under an active look override.</summary>
    private Vector3 LampColor(DaggerfallSiteLight light)
    {
        if (_lookOverride is not { } look) return light.Color;
        if (light.Id.StartsWith("light-hearth/", StringComparison.Ordinal)) return look.HearthColor;
        if (light.Color.Z > light.Color.X * 1.05f || light.Color.Y > light.Color.X * 1.05f) return look.ArcaneColor;
        return look.LampWarmColor;
    }

    /// <summary>An authored lamp's light at its own level.</summary>
    private float LampIntensity(DaggerfallSiteLight light) => light.Intensity * LampScale * (_lookOverride?.LampIntensityMultiplier ?? 1f);

    private float LampDecay => _lookOverride?.LampDecay ?? 2F;

    private bool LampShadowSoft => _lookOverride?.LampShadowSoft ?? false;

    /// <summary>What this kind of place multiplies its lamps by.</summary>
    private float LampScale => _profileKind switch
    {
        DaggerfallWorldProfileKind.Exterior => _tuning.ExteriorLampScale,
        DaggerfallWorldProfileKind.Interior => _tuning.InteriorLampScale,
        _ => _tuning.DungeonLampScale,
    };

    /// <summary>Effective ambient intensity: shipped level × scale, or chromatic floor scaled gently by authored dungeon ambient zones.</summary>
    private float AmbientEffectiveIntensity(float level)
    {
        float baseIntensity = _lookOverride is { } look && _profileKind != DaggerfallWorldProfileKind.Exterior
            ? (_profileKind == DaggerfallWorldProfileKind.Dungeon && _dungeonLevel is { } zone && _tuning.Dungeon > 0f
                ? look.AmbientIntensity * Math.Clamp(zone / _tuning.Dungeon, 0.75f, 1.50f)
                : look.AmbientIntensity)
            : level * Scale;
        return _interiorLightsOut && _profileKind == DaggerfallWorldProfileKind.Interior
            ? baseIntensity * LightsOutAmbientMultiplier
            : baseIntensity;
    }

    /// <summary>What this kind of place multiplies its ambient by.</summary>
    private float Scale => _profileKind switch
    {
        DaggerfallWorldProfileKind.Exterior => _tuning.ExteriorScale,
        DaggerfallWorldProfileKind.Interior => _tuning.InteriorScale,
        _ => _tuning.DungeonScale,
    };

    /// <summary>The ambient's colour at a level: outdoors it cools toward the night's, and indoors it stays white unless a look override tints it.</summary>
    private Vector3 AmbientColor(float level) => _profileKind != DaggerfallWorldProfileKind.Exterior
        ? (_lookOverride?.AmbientColor ?? Vector3.One)
        : Vector3.Lerp(_tuning.NightColor, Vector3.One, Math.Clamp((level - _tuning.ExteriorNight) / (_tuning.ExteriorNoon - _tuning.ExteriorNight), 0, 1));

    /// <summary>
    /// The outdoor ambient: the night's, as much of it as the moons give, rising into the day's with the daylight. Dawn and
    /// dusk start from that same floor, so the light never steps as the hour turns.
    /// </summary>
    internal static float ExteriorAmbient(float night, float noon, float nightShare, float daylight)
    {
        float floor = night * nightShare;
        return floor + ((noon - floor) * daylight);
    }

    private float AmbientLevel(DaggerfallSkyTime sky)
    {
        bool night = sky.Hour is < 6 or >= 18;
        return _profileKind switch
        {
            DaggerfallWorldProfileKind.Interior => night ? _tuning.InteriorNight : _tuning.InteriorDay,
            DaggerfallWorldProfileKind.Dungeon => _dungeonLevel ?? _tuning.Dungeon,
            DaggerfallWorldProfileKind.Exterior => Math.Max(_flash, ExteriorAmbient(_tuning.ExteriorNight, _tuning.ExteriorNoon, _nightShare, night ? 0f : _daylight)),
            _ => throw new ArgumentOutOfRangeException(nameof(_profileKind)),
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception>? failures = null;
        foreach (Light light in _lights.AsEnumerable().Reverse())
        {
            try { light.Dispose(); }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        _mobileLights.Clear();
        _spellLights.Clear();
        _points.Clear();
        _flames.Clear();
        _lights.Clear();
        _suspendedPoints.Clear();
        _ambient = null;
        _hemisphere = null;
        _sun = null;
        _magicCandle = null;
        _magicCandleRequest = null;
        if (failures is { Count: > 0 }) throw new AggregateException(failures);
    }

    private static ulong LogicalLightId(string profile, long instance, string id)
    {
        const ulong jsonSafeMaximum = (1UL << 53) - 1UL;
        ulong hash = StableHash.Fnv1a64($"site-light:{profile}:{instance}:{id}");
        // Engine publishes light IDs through JSON; keep identities inside that exact range.
        return (hash % jsonSafeMaximum) + 1UL;
    }
}
