using System.Text.Json;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How long an actor's one-shot activities last when its classic sprite authors none of its own: a strike, a shot, a
/// cast and a flinch. A classic sprite's attack and hurt sequences time those it has.
/// </summary>
internal sealed record DaggerfallActivityTuning(double StrikeSeconds, double ShootSeconds, double CastSeconds, double FlinchSeconds)
{
    internal static DaggerfallActivityTuning Default { get; } = new(.8d, 1d, 1d, .5d);

    internal static DaggerfallActivityTuning Read(JsonElement root) => new(
        Positive(root, "strikeSeconds"), Positive(root, "shootSeconds"), Positive(root, "castSeconds"), Positive(root, "flinchSeconds"));

    private static double Positive(JsonElement parent, string name) =>
        parent.GetProperty(name).GetDouble() is var value && double.IsFinite(value) && value > 0d
            ? value : throw new InvalidOperationException($"Activity tuning '{name}' must be positive and finite.");
}
