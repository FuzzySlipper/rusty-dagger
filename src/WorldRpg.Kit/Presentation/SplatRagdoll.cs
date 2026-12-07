using System.Numerics;
using Rusty.Engine;

namespace WorldRpg.Kit.Presentation;

/// <summary>How a splat figure's body falls limp: its joints' give, how its bodies slow and grip, and what they weigh.</summary>
/// <param name="Swing">How far a limb swings off its rest line about its parent, in radians.</param>
/// <param name="Twist">How far a limb twists about its rest line each way, in radians.</param>
/// <param name="JointDamping">
/// How fast, a second, a limb's turn about its joint slows against its parent's, swing and twist alike: each link is
/// driven with no spring and that rate times its limb's turning weight (<see cref="SplatRagdollRig.Drives"/>), so a heavy
/// thigh and a light hand settle alike rather than the light parts whipping about.
/// </param>
/// <param name="JointDampingSeconds">
/// How long into the fall, in seconds, the links stay damped: a driven body never comes to rest, so the drives then let
/// go and it settles limp. 0 damps none.
/// </param>
/// <param name="Density">What a body weighs a cubic metre of it, in kilograms, within <paramref name="MinimumKilograms"/> and <paramref name="MaximumKilograms"/> a bone.</param>
/// <param name="Push">
/// How fast, in metres a second, a dying body's upper bone is pushed away from the killing blow as it begins to fall (<see cref="DeathImpulse"/>):
/// one struck dead standing still otherwise folds straight down onto its knees and rests there, its torso held up over its
/// legs. Only that bone is pushed, so the rest follows it through their joints rather than being yanked after it.
/// </param>
/// <param name="Knock">
/// How fast, in metres a second, the killing blow sends the whole dying body away from it (<see cref="KnockImpulse"/>): every bone
/// takes its own weight at that speed, which is the body's weight through its centre of mass, so it is knocked off its feet
/// in the blow's direction rather than folding where it stood, however big it is.
/// </param>
/// <param name="Lift">
/// How fast, in metres a second, the killing blow sends the whole dying body up as it knocks it away (<see cref="KnockImpulse"/>):
/// a body knocked level with its feet on the ground has them gripped and stops within a hand's breadth, so the blow lifts it
/// clear for its flight and it lands some way off.
/// </param>
/// <param name="Tip">
/// How fast, in radians a second, the killing blow turns the whole dying body over away from it about its centre of mass
/// (<see cref="KnockImpulse"/>): its head goes back and its feet forward as one, so a hunched body topples rather than
/// folding onto its knees, at the same rate whatever its size.
/// </param>
public sealed record SplatRagdollTuning(float Swing, float Twist, float JointDamping, float JointDampingSeconds, float LinearDamping, float AngularDamping,
    float Friction, float Density, float MinimumKilograms, float MaximumKilograms, float Push, float Knock, float Lift, float Tip)
{
    public SplatRagdollTuning Validate()
    {
        if (!(Swing is > 0 and <= MathF.PI) || !(Twist is >= 0 and <= MathF.PI))
            throw new ArgumentException("A ragdoll's joints swing above 0 and twist 0 or more, each up to half a turn.");
        if (!(JointDampingSeconds is >= 0 and <= 60)) throw new ArgumentException("A ragdoll's links are damped 0 to 60 seconds into its fall.");
        foreach (float value in (float[])[JointDamping, LinearDamping, AngularDamping, Friction])
            if (!float.IsFinite(value) || value < 0) throw new ArgumentException("A ragdoll's damping and friction are 0 or more.");
        if (!float.IsFinite(Density) || Density <= 0 || !(MinimumKilograms > 0) || !(MaximumKilograms >= MinimumKilograms) || !float.IsFinite(MaximumKilograms))
            throw new ArgumentException("A ragdoll's bodies weigh above 0, within a least and a most weight.");
        if (!(Push is >= 0 and <= 10) || !(Knock is >= 0 and <= 10) || !(Lift is >= 0 and <= 10))
            throw new ArgumentException("A dying body and its upper bone are pushed back, and the body lifted, at 0 to 10 metres a second.");
        if (!(Tip is >= 0 and <= 20)) throw new ArgumentException("A dying body is turned over at 0 to 20 radians a second.");
        return this;
    }

    /// <summary>
    /// The impulse that pushes a dying body's upper bone, of <paramref name="kilograms"/>, along <paramref name="back"/>:
    /// that bone's own weight at <see cref="Push"/>, so it starts back at that speed however heavy the rest of the body is.
    /// </summary>
    public Vector3 DeathImpulse(float kilograms, Vector3 back) => Vector3.Normalize(back) * (kilograms * Push);

    /// <summary>
    /// The share of the killing blow a bone of <paramref name="kilograms"/> takes at its middle, <paramref name="offset"/> from
    /// the body's centre of mass, along level <paramref name="back"/>: its own weight at the velocity it has as the whole
    /// body flies off at <see cref="Knock"/> that way and <see cref="Lift"/> up while turning over at <see cref="Tip"/>.
    /// Every bone's share together sends the body off as one, turning about its centre of mass, with no bone turned about its joint.
    /// </summary>
    public Vector3 KnockImpulse(float kilograms, Vector3 back, Vector3 offset)
    {
        Vector3 away = Vector3.Normalize(back);
        Vector3 over = Vector3.Cross(Vector3.UnitY, away) * Tip;
        return (away * Knock + Vector3.UnitY * Lift + Vector3.Cross(over, offset)) * kilograms;
    }
}

/// <summary>
/// The ragdoll a splat figure falls as: one capsule a bone that carries part of its body (a joint its hit boxes sit on),
/// from that joint to the next such joint along the box's length, as thick as the box is at its thinnest, so a flat body
/// lies flat rather than on a rounder capsule than it is, each limited about the nearest such joint above it. A body with
/// no such bone has no ragdoll.
/// </summary>
/// <param name="Drives">One a link, in the links' order: no spring, only the tuning's joint damping, so a limb's turn slows.</param>
public sealed record SplatRagdollRig(IReadOnlyList<DynamicsRagdollBone> Bones, IReadOnlyList<DynamicsRagdollLink> Links,
    IReadOnlyList<DynamicsRagdollLinkDrive> Drives)
{
    /// <summary>How far a bone's end must lie along its box's own direction to be the end its capsule runs to.</summary>
    private const float Along = .5F;

    /// <summary>The turning speed, in radians a second, a link's damping holds out against before its torque runs out.</summary>
    private const float HeldTurn = 50F;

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
        List<DynamicsRagdollLinkDrive> drives = [];
        // The limits' own damping turns only about the twist; the drives damp the swing too.
        DynamicsJointLimits limits = DynamicsJointLimits.Cone(tuning.Swing, -tuning.Twist, tuning.Twist, 0);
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
            {
                links.Add(new DynamicsRagdollLink(index[parent], index[joint], Vector3.UnitY, limits));
                // A rod turning about its end: its weight times a third of its length squared.
                float span = MathF.Max(length, radius) + radius;
                float damping = tuning.JointDamping * kilograms * span * span / 3F;
                drives.Add(new DynamicsRagdollLinkDrive(0, damping, damping * HeldTurn));
            }
        }
        return new SplatRagdollRig(bones, links, drives);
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
