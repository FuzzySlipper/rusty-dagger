using System.Numerics;
using Rusty.Engine;

namespace WorldRpg.Kit.Combat;

/// <summary>
/// One part of a body drawn on a skeleton: a shape where its bone holds it in the world now, the id contact queries
/// name it by (never 0, the id an entity's own box answers as), and the bone's name.
/// </summary>
public readonly record struct PosedBodyPart(uint Part, string Bone, SpatialShape Shape, SpatialPose Pose);

/// <summary>An actor's body as it is drawn now on its skeleton: the parts a strike meets, and the box that holds them all.</summary>
public sealed record PosedActorBody(IReadOnlyList<PosedBodyPart> Parts, Vector3 Minimum, Vector3 Maximum)
{
    /// <summary>
    /// Where the body is aimed at and sighted: the middle of its bulkiest part (a torso, a bat's body), which the middle
    /// of the box that holds it all can miss (the air between a bat's raised wings).
    /// </summary>
    public Vector3 Core
    {
        get
        {
            PosedBodyPart bulkiest = Parts[0];
            float most = -1f;
            foreach (PosedBodyPart part in Parts)
            {
                Vector3 half = part.Shape.HalfExtents;
                if (half.X * half.Y * half.Z > most) (bulkiest, most) = (part, half.X * half.Y * half.Z);
            }
            return bulkiest.Pose.Translation;
        }
    }

    /// <summary>
    /// The world box around each part, in part order: what sight is blocked by where a query takes only boxes (the
    /// Engine's perception), so the air between parts stays open, where the box around the whole body would fill it.
    /// </summary>
    public IReadOnlyList<(Vector3 Minimum, Vector3 Maximum)> PartBounds => _partBounds ??= [.. Parts.Select(Bounds)];
    private (Vector3 Minimum, Vector3 Maximum)[]? _partBounds;

    /// <summary>The world box around one turned part: each half extent along its turned axis, laid on the world's.</summary>
    public static (Vector3 Minimum, Vector3 Maximum) Bounds(PosedBodyPart part)
    {
        Vector3 half = part.Shape.HalfExtents;
        Matrix4x4 turn = Matrix4x4.CreateFromQuaternion(part.Pose.Rotation);
        Vector3 reach = new(
            MathF.Abs(turn.M11) * half.X + MathF.Abs(turn.M21) * half.Y + MathF.Abs(turn.M31) * half.Z,
            MathF.Abs(turn.M12) * half.X + MathF.Abs(turn.M22) * half.Y + MathF.Abs(turn.M32) * half.Z,
            MathF.Abs(turn.M13) * half.X + MathF.Abs(turn.M23) * half.Y + MathF.Abs(turn.M33) * half.Z);
        Vector3 at = part.Pose.Translation + Vector3.Transform(part.Shape.Center, part.Pose.Rotation);
        return (at - reach, at + reach);
    }

    /// <summary>
    /// The body moved by <paramref name="shift"/>, turned as it was: a drawn body stood where its actor has moved since it
    /// was drawn.
    /// </summary>
    public PosedActorBody Moved(Vector3 shift) => shift == Vector3.Zero ? this : new(
        [.. Parts.Select(part => part with { Pose = new SpatialPose(part.Pose.Translation + shift, part.Pose.Rotation) })],
        Minimum + shift, Maximum + shift);

    /// <summary>The bone of the part a contact names, or null for a part this body doesn't have.</summary>
    public string? Bone(uint part)
    {
        foreach (PosedBodyPart posed in Parts)
            if (posed.Part == part) return posed.Bone;
        return null;
    }
}

/// <summary>
/// The actors drawn on a skeleton, whose bodies contact and sight meet where they are posed. Any other actor keeps the
/// upright box its envelope gives it. A body is posed as the Engine last drew it, stood where its actor stands now: an
/// actor moved since that draw (staged, placed anew, or carried by an origin commit) is met where it is, not where it was.
/// </summary>
public interface IPosedActorBodies
{
    /// <summary>The actor's body as drawn now, or null when it isn't drawn on a skeleton (or not yet posed).</summary>
    PosedActorBody? Posed(long actor);
}
