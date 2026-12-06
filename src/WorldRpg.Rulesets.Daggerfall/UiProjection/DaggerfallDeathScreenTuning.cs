using System.Text.Json;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How the player's death is shown: the view fades to black over <paramref name="FadeSeconds"/> of admitted steps, the
/// world still drawn beneath while the camera falls, before the death screen and its choices appear.
/// </summary>
internal sealed record DaggerfallDeathScreenTuning(double FadeSeconds)
{
    internal static DaggerfallDeathScreenTuning Default { get; } = new(2d);

    internal DaggerfallDeathScreenTuning Validate()
    {
        if (!(FadeSeconds is >= 0d and <= 10d)) throw new ArgumentException("A death fades to black over 0 to 10 seconds.");
        return this;
    }

    internal static DaggerfallDeathScreenTuning Read(JsonElement e) => new DaggerfallDeathScreenTuning(e.GetProperty("fadeSeconds").GetDouble()).Validate();
}
