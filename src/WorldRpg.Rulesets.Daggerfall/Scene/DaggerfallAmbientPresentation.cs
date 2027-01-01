using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Weather;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldsWeatherKind = RustyWorlds.Weather.WeatherKind;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

internal readonly record struct DaggerfallAmbientContext(DaggerfallWorldProfileKey Profile,
    DaggerfallWeatherKind Weather, bool Night, bool Sheltered, bool Castle, bool SpecialArea);

/// <summary>
/// One session's ambient audio and lightning, stepped only by admitted product updates.
/// Thunderstorm flashes and distance-delayed thunder claps run through Rusty Worlds <see cref="Lightning"/>
/// and <see cref="Thunder"/> (DEC-14).
/// </summary>
internal sealed class DaggerfallAmbientPresentation : IDisposable
{
    /// <summary>The classic's wind, published among its dungeon ambience: the moan, the deep moan and the blow.</summary>
    private static readonly string[] WindGusts = ["dungeon.ambient.03", "dungeon.ambient.04", "dungeon.ambient.08"];
    private static readonly WorldsWeatherKind FallbackStormKind = new("thunder", default) { StrikesAnHour = 600d };
    private static long s_nextEmitter;

    private readonly IAudioService _audio;
    private readonly IRandomService _random;
    private readonly DaggerfallAmbientTuning _tuning;
    private readonly DaggerfallPresentationAudioTuning _audioTuning;
    private readonly Func<DaggerfallWorldProfileKey, string, AudioClip?> _openClip;
    private readonly Dictionary<(DaggerfallWorldProfileKey, string), AudioClip> _clips = [];
    private readonly HashSet<AudioSignalHandle> _oneShots = [];
    private readonly ulong _emitterId = checked((ulong)Interlocked.Increment(ref s_nextEmitter));
    private readonly Thunder _thunder;
    private readonly List<Strike> _flashes = [];
    private readonly List<Clap> _claps = [];

    private AudioVoice? _loop;
    private string? _loopClip;
    private DaggerfallAmbientContext? _context;
    private bool _playing;
    private double _wait;
    private double _fallbackClockSeconds;
    private double _flashRemainingSeconds;
    private float _flashStrength;
    private ulong _draw;
    private ulong _signal;
    private bool _disposed;

    internal DaggerfallAmbientPresentation(IAudioService audio, IRandomService random, DaggerfallAmbientTuning tuning,
        Func<DaggerfallWorldProfileKey, string, AudioClip?> openClip, DaggerfallPresentationAudioTuning? audioTuning = null,
        Lightning? lightning = null)
    {
        _audio = audio; _random = random;
        _tuning = tuning.Validate(); _openClip = openClip;
        _audioTuning = (audioTuning ?? DaggerfallPresentationAudioTuning.Classic).Validate();
        Lightning source = lightning ?? new Lightning(
            new FrontsByHand(new Front("ambient-storm", FallbackStormKind, 0d, 1_000_000d,
                [new FrontPoint(0d, 0d, 1d), new FrontPoint(0d, 0d, 1d)], 1e9d)),
            0x5448_554E_4445_5201UL,
            3600d);
        _thunder = new Thunder(source, skips: 120d);
    }

    internal float FlashIntensity => _flashRemainingSeconds > 0d ? _tuning.FlashIntensity * _flashStrength : 0f;

    internal void Update(DaggerfallAmbientContext context, Vector3 player, double admittedSeconds, bool playing,
        double? worldClockSeconds = null, double worldX = 0d, double worldZ = 0d)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(admittedSeconds) || admittedSeconds < 0) throw new ArgumentOutOfRangeException(nameof(admittedSeconds));
        RetireRealizedOneShots();
        bool changed = _context != context;
        if (changed)
        {
            RetireLoop();
            _flashRemainingSeconds = 0d;
            _flashStrength = 0f;
            _wait = NextWait();
            _context = context;
        }
        bool exterior = context.Profile.Kind == DaggerfallWorldProfileKind.Exterior;
        bool rain = context.Weather is DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Thunder;
        string? loop = exterior ? rain ? "ambient.rain"
            : context.Night && context.Weather is DaggerfallWeatherKind.Sunny or DaggerfallWeatherKind.Cloudy
                ? "ambient.crickets" : null : null;
        if (_loopClip != loop)
        {
            RetireLoop();
            if (loop is not null && Clip(context.Profile, loop) is { } clip)
            {
                _loop = _audio.CreateVoice(Descriptor(clip, looping: true));
                _loopClip = loop;
                // New voices start running; immediately pause a loop created by a held-context change.
                if (!playing) _audio.ControlVoice(new(_loop, AudioVoiceControl.Pause));
            }
        }
        if (!changed && playing != _playing && _loop is { } voice)
            _audio.ControlVoice(new(voice, playing ? AudioVoiceControl.Resume : AudioVoiceControl.Pause));
        _playing = playing;

        if (!playing || admittedSeconds == 0) return;

        if (_flashRemainingSeconds > 0d)
            _flashRemainingSeconds = Math.Max(0d, _flashRemainingSeconds - admittedSeconds);

        if (exterior && context.Weather == DaggerfallWeatherKind.Thunder)
        {
            _fallbackClockSeconds += admittedSeconds * 12d;
            double now = worldClockSeconds ?? _fallbackClockSeconds;
            _thunder.Step(now, admittedSeconds, worldX, worldZ, _flashes, _claps);
            foreach (Strike strike in _flashes)
            {
                double metres = strike.From(worldX, worldZ);
                float proximity = (float)Math.Clamp(1d - metres / _thunder.Seen, 0.25d, 1d);
                _flashStrength = MathF.Max(_flashStrength, proximity);
                _flashRemainingSeconds = Math.Max(_flashRemainingSeconds, _tuning.FlashSeconds * 4d);
            }
            foreach (Clap clap in _claps)
            {
                string cue = clap.Metres < 1500d ? "ambient.thunder-short"
                    : clap.Metres < 5000d ? "ambient.thunder"
                    : "ambient.lightning-roll";
                EmitThunder(context.Profile, cue, player, clap.Strike.X - worldX, clap.Strike.Z - worldZ, clap.Metres);
            }
        }

        bool hasOneShots = exterior
            ? context.Weather == DaggerfallWeatherKind.Snow
                || (!context.Night && context.Weather is DaggerfallWeatherKind.Sunny or DaggerfallWeatherKind.Cloudy)
            : context.Profile.Kind == DaggerfallWorldProfileKind.Dungeon && !context.Castle;
        if (!hasOneShots) return;
        _wait -= admittedSeconds;
        if (_wait > 0) return;
        _wait = NextWait();
        if (exterior && context.Weather == DaggerfallWeatherKind.Snow)
            Emit(context.Profile, WindGusts[Draw("wind", 0, WindGusts.Length - 1)], player);
        else if (exterior)
            Emit(context.Profile, Draw("bird", 1, 2) == 1 ? "ambient.bird1" : "ambient.bird2", player);
        else
            Emit(context.Profile, $"dungeon.ambient.{Draw("dungeon", 1, 14):00}", player);
    }

    private AudioClip? Clip(DaggerfallWorldProfileKey profile, string id)
    {
        if (_clips.TryGetValue((profile, id), out var existing)) return existing;
        AudioClip? clip = _openClip(profile, id);
        if (clip is not null) _clips.Add((profile, id), clip);
        return clip;
    }

    private AudioSourceDescriptor Descriptor(AudioClip clip, bool looping) => new(clip, AudioBus.Ambient,
        _audioTuning.Volume, _audioTuning.Pitch, looping, 0, _audioTuning.MaxDistance, AudioRolloff.Linear, 0, AudioEmitterKind.Global2d, Vector3.Zero, 0, Vector3.Zero);

    private void EmitThunder(DaggerfallWorldProfileKey profile, string id, Vector3 player, double dx, double dz, double metres)
    {
        if (Clip(profile, id) is not { } clip) return;
        float horiz = (float)Math.Sqrt(dx * dx + dz * dz);
        Vector3 dir = horiz > 1e-3f ? new Vector3((float)(dx / horiz), .34f, (float)(dz / horiz)) : new Vector3(0f, .34f, 1f);
        float distance = (float)Math.Clamp(metres, 200d, 15_000d);
        Vector3 position = player + Vector3.Normalize(dir) * distance;
        var descriptor = Descriptor(clip, false) with
        {
            SpatialBlend = 1,
            MaxDistance = 24_000,
            EmitterKind = AudioEmitterKind.World3d,
            Position = position,
        };
        _oneShots.Add(_audio.Emit(new($"daggerfall.ambient.{_emitterId}.{++_signal}.{id}", descriptor)));
    }

    private void Emit(DaggerfallWorldProfileKey profile, string id, Vector3 player)
    {
        if (Clip(profile, id) is not { } clip) return;
        float angle = Draw("sound-angle", 0, 359) * MathF.PI / 180;
        float distance = Draw("sound-distance", 10, 20);
        Vector3 position = player + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * distance;
        var descriptor = Descriptor(clip, false) with {SpatialBlend = 1, MaxDistance = 104,
            EmitterKind = AudioEmitterKind.World3d, Position = position};
        _oneShots.Add(_audio.Emit(new($"daggerfall.ambient.{_emitterId}.{++_signal}.{id}", descriptor)));
    }

    private int Draw(string purpose, int minimum, int maximum) => checked((int)_random.DrawKeyed(new(0,
        "daggerfall.ambient", $"{_emitterId}:{purpose}:{++_draw}", minimum, maximum)).Value);
    private int NextWait() => Draw("wait", _tuning.MinimumWaitSeconds, _tuning.MaximumWaitSeconds - 1);
    private void RetireLoop() {var loop = _loop; _loop = null; _loopClip = null; loop?.Dispose();}
    private void RetireRealizedOneShots()
    {
        if (_oneShots.Count == 0) return;
        AudioRealizationResult realization = _audio.ReadRealization();
        foreach (AudioRealizationFact fact in realization.Facts.Span)
            if (fact.SignalHandle != 0
                && (fact.Kind is AudioRealizationFactKind.NaturalCompletionOneShot or AudioRealizationFactKind.Diagnostic))
                _oneShots.Remove(new AudioSignalHandle(fact.SignalHandle));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception> failures = [];
        try {RetireLoop();} catch (Exception error) {failures.Add(error);}
        foreach (AudioSignalHandle signal in _oneShots)
            try {_audio.RetireOneShot(signal);} catch (Exception error) {failures.Add(error);}
        _oneShots.Clear();
        foreach (AudioClip clip in _clips.Values)
            try {clip.Dispose();} catch (Exception error) {failures.Add(error);}
        _clips.Clear();
        if (failures.Count != 0) throw new AggregateException(failures);
    }
}
