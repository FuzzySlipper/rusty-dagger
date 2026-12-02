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
/// upright box its envelope gives it.
/// </summary>
public interface IPosedActorBodies
{
    /// <summary>The actor's body as drawn now, or null when it isn't drawn on a skeleton (or not yet posed).</summary>
    PosedActorBody? Posed(long actor);
}
