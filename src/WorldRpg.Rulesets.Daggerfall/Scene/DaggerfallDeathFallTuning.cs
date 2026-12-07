using System.Text.Json;
using WorldRpg.Kit.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How a splat character falls when it dies: its ragdoll (<see cref="SplatRagdollTuning"/>), how many steps a second the
/// fall simulates, and how long a body may fall before it is laid where it is, settled or not.
/// </summary>
internal sealed record DaggerfallDeathFallTuning(SplatRagdollTuning Ragdoll, int StepsPerSecond, float LongestFallSeconds)
{
    internal static DaggerfallDeathFallTuning Default { get; } = new(new(.9f, .35f, 2f, 1f, .1f, .8f, .8f, 1200f, 4f, 45f, 1.5f, 4f, 1.5f, 3f), 60, 6f);

    internal DaggerfallDeathFallTuning Validate()
    {
        Ragdoll.Validate();
        if (StepsPerSecond is < 10 or > 480) throw new ArgumentException("A death fall steps 10 to 480 times a second.");
        if (!(LongestFallSeconds is > 0 and <= 60)) throw new ArgumentException("A body falls above 0 and up to 60 seconds before it is laid.");
        return this;
    }

    internal static DaggerfallDeathFallTuning Read(JsonElement e) => new DaggerfallDeathFallTuning(
        new SplatRagdollTuning(e.GetProperty("swing").GetSingle(), e.GetProperty("twist").GetSingle(), e.GetProperty("jointDamping").GetSingle(), e.GetProperty("jointDampingSeconds").GetSingle(),
            e.GetProperty("linearDamping").GetSingle(), e.GetProperty("angularDamping").GetSingle(), e.GetProperty("friction").GetSingle(),
            e.GetProperty("density").GetSingle(), e.GetProperty("minimumKilograms").GetSingle(), e.GetProperty("maximumKilograms").GetSingle(),
            e.GetProperty("push").GetSingle(), e.GetProperty("knock").GetSingle(), e.GetProperty("lift").GetSingle(), e.GetProperty("tip").GetSingle()),
        e.GetProperty("stepsPerSecond").GetInt32(), e.GetProperty("longestFallSeconds").GetSingle()).Validate();
}
