using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using WorldRpg.Kit.Actors;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// A strike's beats, and how long its actor idles from the end of one until its next is ready: a time drawn for each
/// strike between <paramref name="IdleFrom"/> and <paramref name="IdleTo"/> seconds.
/// </summary>
internal readonly record struct DaggerfallStrikePace(StrikeBeats Beats, double IdleFrom, double IdleTo)
{
    /// <summary>Whether its beats are, and its idle is a time of 0 or more, its longest no shorter than its shortest.</summary>
    internal bool IsValid => Beats.IsValid && double.IsFinite(IdleTo) && IdleFrom >= 0d && IdleTo >= IdleFrom;

    /// <summary>Reads <c>WINDUP/HOLD/RELEASE/RECOVERY/IDLE</c> in seconds, the idle one time or two joined by a dash.</summary>
    internal static bool TryParse(string text, out DaggerfallStrikePace strike)
    {
        strike = default;
        string[] parts = text.Split('/');
        if (parts.Length != 5) return false;
        string[] idle = parts[4].Split('-');
        if (idle.Length > 2 || !TryRead([.. parts[..4], .. idle], out double[]? times)) return false;
        strike = new(new StrikeBeats(times[0], times[1], times[2], times[3]), times[4], times[^1]);
        return strike.IsValid;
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
