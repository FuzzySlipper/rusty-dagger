using System.Text.Json;
using WorldRpg.Kit.Actors;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How an actor's one-shot activities are timed: a melee strike by its body plan's rhythm (a wind-up, a hold a watcher
/// reads, a swift release its blow lands at the end of, and a recovery), and a shot, a cast and a flinch by their lengths
/// where its classic sprite authors none of its own.
/// </summary>
internal sealed record DaggerfallActivityTuning(DaggerfallStrikeRhythms Strikes, double ShootSeconds, double CastSeconds, double FlinchSeconds)
{
    internal static DaggerfallActivityTuning Default { get; } = new(
        new(new(.55d, .25d, .12d, .4d), new(.35d, .2d, .08d, .3d), new(.8d, .3d, .15d, .6d)), 1d, 1d, .5d);

    internal static DaggerfallActivityTuning Read(JsonElement root)
    {
        JsonElement strikes = root.GetProperty("strikes");
        return new(new(Beats(strikes, "person"), Beats(strikes, "beast"), Beats(strikes, "large")),
            Positive(root, "shootSeconds"), Positive(root, "castSeconds"), Positive(root, "flinchSeconds"));
    }

    private static StrikeBeats Beats(JsonElement strikes, string rhythm)
    {
        JsonElement beats = strikes.GetProperty(rhythm);
        StrikeBeats read = new(Seconds(beats, "windUpSeconds"), Seconds(beats, "holdSeconds"), Seconds(beats, "releaseSeconds"), Seconds(beats, "recoverSeconds"));
        return read.IsValid ? read
            : throw new InvalidOperationException($"Activity tuning strikes.{rhythm} must time its wind-up, hold and recovery at 0 or more, and its release above 0.");
    }

    private static double Seconds(JsonElement parent, string name) => parent.GetProperty(name).GetDouble();

    private static double Positive(JsonElement parent, string name) =>
        parent.GetProperty(name).GetDouble() is var value && double.IsFinite(value) && value > 0d
            ? value : throw new InvalidOperationException($"Activity tuning '{name}' must be positive and finite.");
}

/// <summary>Each body plan's strike rhythm.</summary>
internal sealed record DaggerfallStrikeRhythms(StrikeBeats Person, StrikeBeats Beast, StrikeBeats Large)
{
    internal StrikeBeats For(DaggerfallStrikeRhythm rhythm) => rhythm switch
    {
        DaggerfallStrikeRhythm.Beast => Beast,
        DaggerfallStrikeRhythm.Large => Large,
        _ => Person,
    };
}
