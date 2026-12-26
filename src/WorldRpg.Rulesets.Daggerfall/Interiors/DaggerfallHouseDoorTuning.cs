using System.Text.Json;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>How the player goes in by a house's door.</summary>
/// <param name="SwungToEnter">How far the door swings (0 shut, 1 open) before the player goes in, so it is seen to open; 0 goes in at once.</param>
internal sealed record DaggerfallHouseDoorTuning(float SwungToEnter)
{
    internal static DaggerfallHouseDoorTuning Default { get; } = new(.3F);

    internal DaggerfallHouseDoorTuning Validate()
    {
        if (!float.IsFinite(SwungToEnter) || SwungToEnter is < 0F or > 1F) throw new ArgumentOutOfRangeException(nameof(SwungToEnter));
        return this;
    }

    internal static DaggerfallHouseDoorTuning Read(JsonElement section) => new DaggerfallHouseDoorTuning(
        section.GetProperty("swungToEnter").GetSingle()).Validate();
}
