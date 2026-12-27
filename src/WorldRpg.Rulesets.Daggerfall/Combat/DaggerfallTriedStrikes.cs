using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using WorldRpg.Kit.Actors;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The strike rhythms a developer tries for one run (<c>actor.strike-beats</c>), by the kind of actor that strikes in
/// them, in place of its body plan's in <see cref="DaggerfallActivityTuning"/>. Nothing here is saved.
/// </summary>
internal sealed class DaggerfallTriedStrikes
{
    private readonly Dictionary<string, DaggerfallTriedStrike> _byKind = new(StringComparer.Ordinal);

    internal DaggerfallTriedStrike? For(string? kind) => kind is not null && _byKind.TryGetValue(kind, out DaggerfallTriedStrike tried) ? tried : null;

    internal void Try(string kind, DaggerfallTriedStrike? strike)
    {
        if (strike is { } tried) _byKind[kind] = tried;
        else _byKind.Remove(kind);
    }
}

/// <summary>
/// A strike's beats, and how long its actor idles from the end of one until its next is ready: a time drawn for each
/// strike between <paramref name="IdleFrom"/> and <paramref name="IdleTo"/> seconds.
/// </summary>
internal readonly record struct DaggerfallTriedStrike(StrikeBeats Beats, double IdleFrom, double IdleTo)
{
    /// <summary>Reads <c>WINDUP/HOLD/RELEASE/RECOVERY/IDLE</c> in seconds, the idle one time or two joined by a dash.</summary>
    internal static bool TryParse(string text, out DaggerfallTriedStrike strike)
    {
        strike = default;
        string[] parts = text.Split('/');
        if (parts.Length != 5) return false;
        string[] idle = parts[4].Split('-');
        if (idle.Length > 2 || !TryRead([.. parts[..4], .. idle], out double[]? times)) return false;
        strike = new(new StrikeBeats(times[0], times[1], times[2], times[3]), times[4], times[^1]);
        return strike.Beats.IsValid && double.IsFinite(strike.IdleTo) && strike.IdleFrom >= 0d && strike.IdleTo >= strike.IdleFrom;
    }

    private static bool TryRead(string[] parts, [NotNullWhen(true)] out double[]? times)
    {
        times = new double[parts.Length];
        for (int part = 0; part < parts.Length; part++)
            if (!double.TryParse(parts[part], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out times[part]))
            {
                times = null;
                return false;
            }
        return true;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Beats.WindUpSeconds:0.###}/{Beats.HoldSeconds:0.###}/{Beats.ReleaseSeconds:0.###}/{Beats.RecoverSeconds:0.###}/{IdleFrom:0.###}-{IdleTo:0.###}");
}
