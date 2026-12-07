using System.Text.Json;
using WorldRpg.Kit.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>How a hurt splat enemy's body springs away from the blow over its rest (<see cref="SplatHitTuning"/>).</summary>
internal static class DaggerfallHitReactionTuning
{
    internal static SplatHitTuning Default { get; } = new(.35F, 2.2F, .35F, .45F, .5F, 1.6F);

    internal static SplatHitTuning Read(JsonElement e) => new SplatHitTuning(
        e.GetProperty("lean").GetSingle(), e.GetProperty("frequency").GetSingle(), e.GetProperty("loosen").GetSingle(),
        e.GetProperty("damping").GetSingle(), e.GetProperty("twist").GetSingle(), e.GetProperty("met").GetSingle()).Validate();
}
