using System.Text.Json;
using RustyWorlds.Actors;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>The numbers of the player's guard, all of them; <c>player.guard</c> changes them in a running game.</summary>
/// <param name="Rises">How long the arms take to come up, in seconds, and <paramref name="Falls"/> to come down.</param>
/// <param name="CountsFrom">From how far up it stops a blow, as a share of the way.</param>
/// <param name="Least">How long a tap keeps it up, from when it begins to rise.</param>
/// <param name="Covers">How far to either side of the view a striker may stand whose blow it stops, in degrees.</param>
/// <param name="Holds">What holding it costs in a second once it is tired, in stamina.</param>
/// <param name="Grace">How long it costs nothing, and <paramref name="Grows"/> how long it then takes to its whole cost.</param>
/// <param name="Bends">How late most of that comes: 1 is evenly.</param>
/// <param name="Rests">How many seconds of being up it forgets in each second that it is down.</param>
/// <param name="Again">How much stamina it needs to come up again once it has broken; a pool that holds less must be full.</param>
/// <param name="Blow">What stopping a blow costs once it is tired, in stamina.</param>
/// <param name="Shield">What share of those costs is left behind a shield.</param>
/// <param name="Blunt">What share of a blunt blow it stops.</param>
/// <param name="CommitsAt">Up to which share of a swing's wind-up a guard asked for breaks the swing off.</param>
/// <param name="Perfect">For how long after it began to count a guard is a perfect one, in seconds.</param>
/// <param name="PerfectAfter">How long it must have been down before that, so that tapping makes none.</param>
internal sealed record DaggerfallGuardTuning(double Rises, double Falls, double CountsFrom, double Least, double Covers, double Holds, double Grace, double Grows,
    double Bends, double Rests, double Again, double Blow, double Shield, double Blunt, double CommitsAt, double Perfect, double PerfectAfter)
{
    internal static DaggerfallGuardTuning Default { get; } = new(.13d, .18d, .8d, .3d, 60d, 5d, .6d, 1.4d, 2d, 1d, 25d, 20d, .6d, .5d, .55d, .15d, .5d);

    /// <summary>What a number may be; past it the guard would mean nothing.</summary>
    private static readonly Dictionary<string, (Func<DaggerfallGuardTuning, double> Read, Func<DaggerfallGuardTuning, double, DaggerfallGuardTuning> With, double Least, double Most)> Known = new(StringComparer.Ordinal)
    {
        ["risesSeconds"] = (now => now.Rises, (now, value) => now with { Rises = value }, .01d, 2d),
        ["fallsSeconds"] = (now => now.Falls, (now, value) => now with { Falls = value }, .01d, 2d),
        ["countsFromShare"] = (now => now.CountsFrom, (now, value) => now with { CountsFrom = value }, .05d, 1d),
        ["leastSeconds"] = (now => now.Least, (now, value) => now with { Least = value }, 0d, 5d),
        ["coversDegrees"] = (now => now.Covers, (now, value) => now with { Covers = value }, 0d, 180d),
        ["holdsPerSecond"] = (now => now.Holds, (now, value) => now with { Holds = value }, 0d, 1000d),
        ["graceSeconds"] = (now => now.Grace, (now, value) => now with { Grace = value }, 0d, 60d),
        ["growsSeconds"] = (now => now.Grows, (now, value) => now with { Grows = value }, .01d, 60d),
        ["bends"] = (now => now.Bends, (now, value) => now with { Bends = value }, 1d, 10d),
        ["restsPerSecond"] = (now => now.Rests, (now, value) => now with { Rests = value }, 0d, 100d),
        ["againStamina"] = (now => now.Again, (now, value) => now with { Again = value }, 1d, 1000d),
        ["blowStamina"] = (now => now.Blow, (now, value) => now with { Blow = value }, 0d, 1000d),
        ["shieldShare"] = (now => now.Shield, (now, value) => now with { Shield = value }, 0d, 1d),
        ["bluntShare"] = (now => now.Blunt, (now, value) => now with { Blunt = value }, 0d, 1d),
        ["commitsAtShare"] = (now => now.CommitsAt, (now, value) => now with { CommitsAt = value }, 0d, 1d),
        ["perfectSeconds"] = (now => now.Perfect, (now, value) => now with { Perfect = value }, 0d, 5d),
        ["perfectAfterSeconds"] = (now => now.PerfectAfter, (now, value) => now with { PerfectAfter = value }, 0d, 60d),
    };

    /// <summary>The numbers by name, as the tuning and <c>player.guard</c> name them.</summary>
    internal IEnumerable<(string Name, double Value)> Named => Known.Select(known => (known.Key, known.Value.Read(this)));

    /// <summary>These numbers with one changed, or null and what is wrong with it.</summary>
    internal DaggerfallGuardTuning? With(string name, double value, out string wrong)
    {
        if (!Known.TryGetValue(name, out var known))
        {
            wrong = $"'{name}' is none of the guard's numbers: {string.Join(", ", Known.Keys)}.";
            return null;
        }
        wrong = value >= known.Least && value <= known.Most ? string.Empty
            : FormattableString.Invariant($"The guard's '{name}' must lie between {known.Least} and {known.Most}.");
        return wrong.Length == 0 ? known.With(this, value) : null;
    }

    internal static DaggerfallGuardTuning Read(JsonElement root)
    {
        DaggerfallGuardTuning read = Default;
        foreach (string name in Known.Keys)
            read = read.With(name, root.GetProperty(name).GetDouble(), out string wrong) ?? throw new InvalidOperationException($"Contact tuning: {wrong}");
        return read;
    }

    /// <summary>These numbers as the guard takes them, for someone whose stamina is <paramref name="most"/> at its fullest.</summary>
    internal GuardValues For(bool shield, double most) => new()
    {
        Rises = (float)Rises, Falls = (float)Falls, CountsFrom = (float)CountsFrom, Least = (float)Least, Covers = (float)Covers,
        Holds = (float)(Holds * (shield ? Shield : 1d)), Grace = (float)Grace, Grows = (float)Grows, Bends = (float)Bends, Rests = (float)Rests,
        Again = (float)Math.Min(Again, most),
    };
}
