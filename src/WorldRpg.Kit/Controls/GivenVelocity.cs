using System.Numerics;
using Rusty.Engine;

namespace WorldRpg.Kit.Controls;

/// <summary>
/// The speed a character has that it did not walk up itself: what knocks gave it, and what it still brings from
/// something moving that it stepped or jumped off. While it stands on that, the Engine keeps the support's own speed in
/// the same field, and that carries the character without being its speed.
/// </summary>
public static class GivenVelocity
{
    public static Vector3 Given(this CharacterMotion motion) =>
        motion.StandsOnSupport() ? motion.ExternalVelocity : motion.ExternalVelocity + motion.SupportPointVelocity;

    /// <summary>The motion with this as all it was given. A support it stands on keeps its speed.</summary>
    public static CharacterMotion WithGiven(this CharacterMotion motion, Vector3 velocity) => motion with
    {
        ExternalVelocity = velocity,
        SupportPointVelocity = motion.StandsOnSupport() ? motion.SupportPointVelocity : Vector3.Zero,
    };

    private static bool StandsOnSupport(this CharacterMotion motion) => motion.SupportEntityPresent || motion.SupportBody != default;
}
