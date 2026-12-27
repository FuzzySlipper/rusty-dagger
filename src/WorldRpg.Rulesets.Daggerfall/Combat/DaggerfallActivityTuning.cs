using System.Text.Json;
using WorldRpg.Kit.Actors;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How an actor's one-shot activities are timed: a melee strike by its body plan's rhythm (a wind-up, a hold a watcher
/// reads, a swift release its blow lands at the end of, and a recovery) or, for an orc, in one of its own, and a shot, a cast and a flinch by their lengths
/// where its classic sprite authors none of its own.
/// </summary>
internal sealed record DaggerfallActivityTuning(DaggerfallStrikeRhythms Strikes, double ShootSeconds, double CastSeconds, double FlinchSeconds)
{
    internal static DaggerfallActivityTuning Default { get; } = new(
        new(new(.55d, .25d, .12d, .4d), new(.35d, .2d, .08d, .3d), new(.8d, .3d, .15d, .6d),
            new(new(.4d, .48d, .12d, .6d), 1.2d, 2d)), 1d, 1d, .5d);

    internal static DaggerfallActivityTuning Read(JsonElement root)
    {
        JsonElement strikes = root.GetProperty("strikes");
        return new(new(Beats(strikes, "person"), Beats(strikes, "beast"), Beats(strikes, "large"), Pace(strikes, "orc")),
            Positive(root, "shootSeconds"), Positive(root, "castSeconds"), Positive(root, "flinchSeconds"));
    }

    private static StrikeBeats Beats(JsonElement strikes, string rhythm)
    {
        JsonElement beats = strikes.GetProperty(rhythm);
        StrikeBeats read = new(Seconds(beats, "windUpSeconds"), Seconds(beats, "holdSeconds"), Seconds(beats, "releaseSeconds"), Seconds(beats, "recoverSeconds"));
        return read.IsValid ? read
            : throw new InvalidOperationException($"Activity tuning strikes.{rhythm} must time its wind-up, hold and recovery at 0 or more, and its release above 0.");
    }

    private static DaggerfallStrikePace Pace(JsonElement strikes, string rhythm)
    {
        JsonElement pace = strikes.GetProperty(rhythm);
        DaggerfallStrikePace read = new(Beats(strikes, rhythm), Seconds(pace, "idleFromSeconds"), Seconds(pace, "idleToSeconds"));
        return read.IsValid ? read
            : throw new InvalidOperationException($"Activity tuning strikes.{rhythm} must idle from 0 or more to no less than that.");
    }

    private static double Seconds(JsonElement parent, string name) => parent.GetProperty(name).GetDouble();

    private static double Positive(JsonElement parent, string name) =>
        parent.GetProperty(name).GetDouble() is var value && double.IsFinite(value) && value > 0d
            ? value : throw new InvalidOperationException($"Activity tuning '{name}' must be positive and finite.");
}

/// <summary>
/// Each body plan's strike rhythm, and the orc's own: it lifts its sword at once and holds it long enough to be answered,
/// and idles after each blow (Patch, #12934: its blow lands 1 s after it starts to move). After any other's blow the next
/// comes by its action's cooldown.
/// </summary>
internal sealed record DaggerfallStrikeRhythms(StrikeBeats Person, StrikeBeats Beast, StrikeBeats Large, DaggerfallStrikePace Orc)
{
    internal StrikeBeats For(DaggerfallStrikeRhythm rhythm) => rhythm switch
    {
        DaggerfallStrikeRhythm.Beast => Beast,
        DaggerfallStrikeRhythm.Large => Large,
        DaggerfallStrikeRhythm.Orc => Orc.Beats,
        _ => Person,
    };

    /// <summary>The rhythm with its own idle after a blow, or null for one that has none.</summary>
    internal DaggerfallStrikePace? PaceOf(DaggerfallStrikeRhythm rhythm) => rhythm == DaggerfallStrikeRhythm.Orc ? Orc : null;
}
