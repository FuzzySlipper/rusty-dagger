using System.Numerics;

namespace WorldRpg.Kit.Actors;

/// <summary>
/// The world yaw convention shared by actor poses and player control: zero faces negative Z and
/// positive yaw turns toward positive X.
/// </summary>
public static class ActorHeading
{
    /// <summary>The unit horizontal direction a yaw faces.</summary>
    public static Vector3 Forward(float yawRadians) => new(MathF.Sin(yawRadians), 0f, -MathF.Cos(yawRadians));

    /// <summary>The rotation that turns a +Z-facing actor mesh/figure to face <paramref name="headingYawRadians"/>.</summary>
    public static Quaternion Facing(float headingYawRadians) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI - headingYawRadians);

    /// <summary>The yaw that faces a horizontal direction; the direction's vertical part is ignored.</summary>
    public static float Yaw(Vector3 direction) => MathF.Atan2(direction.X, -direction.Z);

    /// <summary>The signed shortest turn from <paramref name="from"/> to <paramref name="to"/>, in (-π, π].</summary>
    public static float Between(float from, float to)
    {
        float turn = MathF.IEEERemainder(to - from, MathF.Tau);
        return turn <= -MathF.PI ? turn + MathF.Tau : turn;
    }

    /// <summary>The yaw <paramref name="from"/> turns to toward <paramref name="to"/> the short way round, by at most <paramref name="maximumRadians"/>.</summary>
    public static float Turn(float from, float to, float maximumRadians)
    {
        float turn = Between(from, to);
        return MathF.Abs(turn) <= maximumRadians ? to : from + MathF.CopySign(maximumRadians, turn);
    }

    /// <summary>
    /// The yaw <paramref name="from"/> turns to toward <paramref name="to"/> in a step, gathering way up to
    /// <paramref name="radiansPerSecond"/> over <paramref name="easeSeconds"/> and losing it again so that it stops there.
    /// </summary>
    /// <param name="rate">How fast it turns, in radians a second, kept from step to step; it stands still at 0. One that comes from a faster turn slows to the new pace at once.</param>
    public static float Ease(float from, float to, ref float rate, float radiansPerSecond, float easeSeconds, float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return from;
        float off = Between(from, to), far = MathF.Abs(off), gains = radiansPerSecond / easeSeconds;
        // No faster than it can still stop from there, a step at a time.
        float least = gains * deltaSeconds / 2f, stops = MathF.Sqrt((least * least) + (2f * gains * far)) - least;
        float wants = MathF.CopySign(MathF.Min(MathF.Min(radiansPerSecond, stops), far / deltaSeconds), off);
        rate = Math.Clamp(rate, -radiansPerSecond, radiansPerSecond);
        rate += Math.Clamp(wants - rate, -gains * deltaSeconds, gains * deltaSeconds);
        return from + (rate * deltaSeconds);
    }
}
