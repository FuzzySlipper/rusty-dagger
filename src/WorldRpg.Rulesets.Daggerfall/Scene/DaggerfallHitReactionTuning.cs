using System.Text.Json;
using WorldRpg.Kit.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How a hurt splat enemy shows the blow (<see cref="SplatHitTuning"/>): the hurt clip of the side it came from, its body
/// springing away from it over its clip, or both. <c>enemies.splat-hit</c> changes the mode for the run.
/// </summary>
internal static class DaggerfallHitReactionTuning
{
    internal static SplatHitTuning Default { get; } = new(SplatHitMode.Clips, .35F, 2.2F, .35F, .45F, .5F, 1.6F);

    internal static SplatHitTuning Read(JsonElement e) => new SplatHitTuning(
        Mode(e.GetProperty("mode").GetString()) ?? throw new ArgumentException("hitReactions.mode is clips, spring or both."),
        e.GetProperty("lean").GetSingle(), e.GetProperty("frequency").GetSingle(), e.GetProperty("loosen").GetSingle(),
        e.GetProperty("damping").GetSingle(), e.GetProperty("twist").GetSingle(), e.GetProperty("met").GetSingle()).Validate();

    /// <summary>The mode a word names: clips, spring or both; null for any other.</summary>
    internal static SplatHitMode? Mode(string? word) => word switch
    {
        "clips" => SplatHitMode.Clips,
        "spring" => SplatHitMode.Spring,
        "both" => SplatHitMode.Both,
        _ => null,
    };
}
