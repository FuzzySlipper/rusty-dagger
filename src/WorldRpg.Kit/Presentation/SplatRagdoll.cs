using System.Numerics;
using Rusty.Engine;

namespace WorldRpg.Kit.Presentation;

/// <summary>How a splat figure's body falls limp: its joints' give, how its bodies slow and grip, and what they weigh.</summary>
/// <param name="Swing">How far a limb swings off its rest line about its parent, in radians.</param>
/// <param name="Twist">How far a limb twists about its rest line each way, in radians.</param>
/// <param name="Density">What a body weighs a cubic metre of it, in kilograms, within <paramref name="MinimumKilograms"/> and <paramref name="MaximumKilograms"/> a bone.</param>
/// <param name="Push">
/// How fast, in metres a second, a dying body's upper bone is pushed back as it begins to fall (<see cref="DeathImpulse"/>):
/// one struck dead standing still otherwise folds straight down onto its knees and rests there, its torso held up over its
/// legs. Only that bone is pushed, so the rest follows it through their joints rather than being yanked after it.
/// </param>
public sealed record SplatRagdollTuning(float Swing, float Twist, float JointDamping, float LinearDamping, float AngularDamping,
    float Friction, float Density, float MinimumKilograms, float MaximumKilograms, float Push)
{
    public SplatRagdollTuning Validate()
    {
        if (!(Swing is > 0 and <= MathF.PI) || !(Twist is >= 0 and <= MathF.PI))
            throw new ArgumentException("A ragdoll's joints swing above 0 and twist 0 or more, each up to half a turn.");
        foreach (float value in (float[])[JointDamping, LinearDamping, AngularDamping, Friction])
            if (!float.IsFinite(value) || value < 0) throw new ArgumentException("A ragdoll's damping and friction are 0 or more.");
        if (!float.IsFinite(Density) || Density <= 0 || !(MinimumKilograms > 0) || !(MaximumKilograms >= MinimumKilograms) || !float.IsFinite(MaximumKilograms))
            throw new ArgumentException("A ragdoll's bodies weigh above 0, within a least and a most weight.");
        if (!(Push is >= 0 and <= 10)) throw new ArgumentException("A dying body is pushed back at 0 to 10 metres a second.");
        return this;
    }

    /// <summary>
    /// The impulse that pushes a dying body's upper bone, of <paramref name="kilograms"/>, along <paramref name="back"/>:
    /// that bone's own weight at <see cref="Push"/>, so it starts back at that speed however heavy the rest of the body is.
    /// </summary>
    public Vector3 DeathImpulse(float kilograms, Vector3 back) => Vector3.Normalize(back) * (kilograms * Push);
}

/// <summary>
/// The ragdoll a splat figure falls as: one capsule a bone that carries part of its body (a joint its hit boxes sit on),
/// from that joint to the next such joint along the box's length, as thick as the box is at its thinnest, so a flat body
/// lies flat rather than on a rounder capsule than it is, each limited about the nearest such joint above it. A body with
/// no such bone has no ragdoll.
/// </summary>
public sealed record SplatRagdollRig(IReadOnlyList<DynamicsRagdollBone> Bones, IReadOnlyList<DynamicsRagdollLink> Links)
{
    /// <summary>How far a bone's end must lie along its box's own direction to be the end its capsule runs to.</summary>
    private const float Along = .5F;

    /// <summary>
    /// The rig of a figure drawn at <paramref name="scale"/>, from its joints (with parents), its hit boxes and its rest
    /// pose (model space); null when no joint carries a box.
    /// </summary>
    public static SplatRagdollRig? From(ReadOnlySpan<AnimationJointInfo> joints, IReadOnlyList<SplatHitBox> boxes, ReadOnlySpan<JointPose> rest,
        float scale, SplatRagdollTuning tuning)
    {
        // Each carrying joint's bulkiest box stands for its body.
        Dictionary<uint, SplatHitBox> carried = [];
        foreach (SplatHitBox box in boxes)
            if (!carried.TryGetValue(box.Joint, out SplatHitBox known) || Volume(box) > Volume(known)) carried[box.Joint] = box;
        if (carried.Count == 0) return null;
        AnimationJointInfo[] rig = joints.ToArray();
        uint[] order = [.. carried.Keys.OrderBy(joint => Depth(rig, joint)).ThenBy(joint => joint)];
        Dictionary<uint, uint> index = order.Select((joint, at) => (joint, (uint)at)).ToDictionary(pair => pair.joint, pair => pair.Item2);
        List<DynamicsRagdollBone> bones = [];
        List<DynamicsRagdollLink> links = [];
        DynamicsJointLimits limits = DynamicsJointLimits.Cone(tuning.Swing, -tuning.Twist, tuning.Twist, tuning.JointDamping);
        foreach (uint joint in order)
        {
            SplatHitBox box = carried[joint];
            Transform at = rest[(int)joint].World;
            float size = scale * MathF.Abs(at.Scale.X);
            float[] halves = [box.HalfExtents.X, box.HalfExtents.Y, box.HalfExtents.Z];
            Array.Sort(halves);
            float radius = halves[0] * size;
            // The box's length runs along its turned longest axis, from its middle, in the model.
            Vector3 middle = Vector3.Transform(box.Centre * at.Scale, at.Rotation) + at.Translation;
            uint? end = End(joints, joint, carried, rest, middle);
            float length = end is uint reach ? Vector3.Distance(at.Translation, rest[(int)reach].World.Translation) * scale
                : (Vector3.Distance(at.Translation, middle) * 2F * scale + halves[2] * size);
            float kilograms = Math.Clamp(tuning.Density * MathF.PI * radius * radius * (length + radius * 4F / 3F),
                tuning.MinimumKilograms, tuning.MaximumKilograms);
            bones.Add(end is uint to ? DynamicsRagdollBone.Capsule(joint, to, radius, kilograms)
                : DynamicsRagdollBone.CapsuleAlong(joint, MathF.Max(length, radius), radius, kilograms));
            if (Above(joints, joint, carried) is uint parent)
                links.Add(new DynamicsRagdollLink(index[parent], index[joint], Vector3.UnitY, limits));
        }
        return new SplatRagdollRig(bones, links);
    }

    private static float Volume(SplatHitBox box) => box.HalfExtents.X * box.HalfExtents.Y * box.HalfExtents.Z;

    private static int Depth(ReadOnlySpan<AnimationJointInfo> joints, uint joint)
    {
        int depth = 0;
        for (uint at = joints[(int)joint].Parent; at != uint.MaxValue && depth <= joints.Length; at = joints[(int)at].Parent) depth++;
        return depth;
    }

    /// <summary>The nearest joint above <paramref name="joint"/> that carries a box, or null for the body's root.</summary>
    private static uint? Above(ReadOnlySpan<AnimationJointInfo> joints, uint joint, Dictionary<uint, SplatHitBox> carried)
    {
        for (uint at = joints[(int)joint].Parent; at != uint.MaxValue; at = joints[(int)at].Parent)
            if (carried.ContainsKey(at)) return at;
        return null;
    }

    /// <summary>
    /// The carrying joint below <paramref name="joint"/> its capsule runs to: of those nearest it on each branch, the one
    /// lying most along the way from the joint to its box's middle; none where none lies that way (a head, a hand, a tail's tip).
    /// </summary>
    private static uint? End(ReadOnlySpan<AnimationJointInfo> joints, uint joint, Dictionary<uint, SplatHitBox> carried,
        ReadOnlySpan<JointPose> rest, Vector3 middle)
    {
        Vector3 from = rest[(int)joint].World.Translation;
        Vector3 toward = middle - from;
        if (toward.LengthSquared() < 1e-8F) return null;
        toward = Vector3.Normalize(toward);
        uint? best = null;
        float bestAlong = Along;
        foreach (uint below in carried.Keys)
        {
            if (below == joint || Above(joints, below, carried) != joint) continue;
            Vector3 reach = rest[(int)below].World.Translation - from;
            if (reach.LengthSquared() < 1e-8F) continue;
            float along = Vector3.Dot(Vector3.Normalize(reach), toward);
            if (along > bestAlong) (best, bestAlong) = (below, along);
        }
        return best;
    }
}
