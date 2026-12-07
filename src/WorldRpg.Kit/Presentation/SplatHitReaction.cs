using System.Numerics;
using Rusty.Engine;

namespace WorldRpg.Kit.Presentation;

/// <summary>How a splat figure shows a blow that hurt it.</summary>
public enum SplatHitMode
{
    /// <summary>It plays the hurt clip made for the side the blow came from (<see cref="SplatHurtClips"/>).</summary>
    Clips,
    /// <summary>It goes on resting while its body springs away from the blow over its clip and back (<see cref="SplatHitRig"/>).</summary>
    Spring,
    /// <summary>The side's hurt clip, and the spring over it.</summary>
    Both,
}

/// <summary>
/// How a hurt splat figure reacts: by <paramref name="Mode"/>, and, where it springs, how its body's springs (one a joint of
/// its <see cref="SplatHitRig"/>) take the blow.
/// </summary>
/// <param name="Lean">How far, in radians, a blow bends the body at the top of its chain at most, all its joints together.</param>
/// <param name="Frequency">How fast, in swings a second, the joints nearest the body's root spring back.</param>
/// <param name="Loosen">
/// How much slower each joint further out springs than the one it hangs from (0: all alike), so the head and arms follow
/// through after the trunk rather than with it.
/// </param>
/// <param name="Damping">The springs' damping ratio, above 0 and below 1: lower swings back past rest more often.</param>
/// <param name="Twist">How far, in radians, a blow met a metre off the body's upright turns it about that upright at most.</param>
/// <param name="Met">How many times more the joint the blow met, and those it carries, take than the rest of the chain.</param>
public sealed record SplatHitTuning(SplatHitMode Mode, float Lean, float Frequency, float Loosen, float Damping, float Twist, float Met)
{
    public SplatHitTuning Validate()
    {
        if (!(Lean is >= 0 and <= 1.5F)) throw new ArgumentException("A blow bends a body 0 to 1.5 radians.");
        if (!(Frequency is > 0 and <= 20)) throw new ArgumentException("A hit spring swings above 0 and up to 20 times a second.");
        if (!(Loosen is >= 0 and <= 4)) throw new ArgumentException("A hit spring loosens 0 to 4 a joint out.");
        if (!(Damping is > 0 and < 1)) throw new ArgumentException("A hit spring's damping ratio is above 0 and below 1.");
        if (!(Twist is >= 0 and <= 1.5F)) throw new ArgumentException("A blow twists a body 0 to 1.5 radians a metre.");
        if (!(Met is >= 1 and <= 4)) throw new ArgumentException("The joint a blow met takes 1 to 4 times the rest.");
        return this;
    }
}

/// <summary>
/// A figure's hurt clips by the side a blow came from, as it faces (+Z in its model, +X its left): the front, either side of
/// the front, the back and either side of it, each a sixth of the way round, and, where it has one, a blow to the head
/// from the front half (a bone the blow met named for the head or neck).
/// </summary>
public sealed record SplatHurtClips(string Front, string FrontLeft, string FrontRight, string Back, string BackLeft, string BackRight, string? Head = null)
{
    /// <summary>The clips named <c>hurt-front</c> and so on, by <paramref name="clip"/> (the id a name is bound under), or none unless it has all six sides.</summary>
    public static SplatHurtClips? Named(Func<string, string?> clip) =>
        clip("hurt-front") is { } front && clip("hurt-front-left") is { } frontLeft && clip("hurt-front-right") is { } frontRight
        && clip("hurt-back") is { } back && clip("hurt-back-left") is { } backLeft && clip("hurt-back-right") is { } backRight
            ? new(front, frontLeft, frontRight, back, backLeft, backRight, clip("hurt-head"))
            : null;

    /// <summary>
    /// The clip for a blow from <paramref name="toward"/> (the way from the body to where its dealer stood, in its model),
    /// met at <paramref name="bone"/> (none: not known): the front within 30 degrees of its facing, the back within 30 of
    /// behind it, and the sides between.
    /// </summary>
    public string Pick(Vector3 toward, string? bone)
    {
        float degrees = MathF.Atan2(toward.X, toward.Z) * 180F / MathF.PI;
        float off = MathF.Abs(degrees);
        bool left = degrees > 0;
        if (off <= 90 && Head is { } head && bone is not null && Heads(bone)) return head;
        return off <= 30 ? Front : off <= 90 ? (left ? FrontLeft : FrontRight) : off <= 150 ? (left ? BackLeft : BackRight) : Back;
    }

    private static bool Heads(string bone) =>
        bone.Contains("head", StringComparison.OrdinalIgnoreCase) || bone.Contains("neck", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The joints a blow bends over a figure's clip: each joint its hit boxes sit on that stands no lower than its root (the
/// shallowest such joint), leaving the root itself and its legs to the clip, by how many such joints lie between it and the
/// root (its depth, 1 nearest the root). A trunk, a neck and head, arms; a beast's back, head and tail.
/// </summary>
public sealed record SplatHitRig(IReadOnlyList<SplatHitJoint> Joints)
{
    /// <summary>
    /// The rig from a figure's joints (with parents), its hit boxes and its rest pose (model space); null when no joint
    /// carries a box above its root.
    /// </summary>
    public static SplatHitRig? From(ReadOnlySpan<AnimationJointInfo> joints, IReadOnlyList<SplatHitBox> boxes, ReadOnlySpan<JointPose> rest)
    {
        AnimationJointInfo[] rig = joints.ToArray();
        Vector3[] stands = [.. rest.ToArray().Select(pose => pose.Model.Translation)];
        HashSet<uint> carried = [.. boxes.Select(box => box.Joint).Where(joint => joint < rig.Length && joint < stands.Length)];
        if (carried.Count == 0) return null;
        Dictionary<uint, uint[]> above = carried.ToDictionary(joint => joint, joint => Carriers(rig, joint, carried));
        uint root = carried.OrderBy(joint => above[joint].Length).ThenBy(joint => joint).First();
        Vector3 from = stands[root];
        SplatHitJoint[] chain = [.. carried
            .Where(joint => joint != root && above[joint].Length > 0 && stands[joint].Y >= from.Y)
            .OrderBy(joint => above[joint].Length).ThenBy(joint => joint)
            .Select(joint => new SplatHitJoint(joint, above[joint].Length, stands[joint] - from, above[joint]))];
        return chain.Length == 0 ? null : new SplatHitRig(chain);
    }

    /// <summary>The deepest joint's depth: how many joints share the bend from the root to the chain's end.</summary>
    public int Reach => Joints.Max(joint => joint.Depth);

    private static uint[] Carriers(AnimationJointInfo[] joints, uint joint, HashSet<uint> carried)
    {
        List<uint> above = [];
        for (uint at = joints[joint].Parent; at != uint.MaxValue && at < joints.Length && above.Count <= joints.Length; at = joints[at].Parent)
            if (carried.Contains(at)) above.Add(at);
        return [.. above];
    }
}

/// <summary>
/// One joint of a <see cref="SplatHitRig"/>: its ReadJoints index, its depth from the root, where it stands from the root
/// at rest (model space), and the carrying joints above it, nearest first.
/// </summary>
public readonly record struct SplatHitJoint(uint Joint, int Depth, Vector3 FromRoot, IReadOnlyList<uint> Above);

/// <summary>
/// One figure's hit springs: each rig joint turned about its own origin over the clip (an additive model-space turn),
/// kicked by a blow away from its dealer and springing back to the clip's pose.
/// </summary>
public sealed class SplatHitSprings(SplatHitRig rig)
{
    /// <summary>The longest step the springs integrate in one go, in seconds.</summary>
    private const float Substep = 1F / 240F;

    /// <summary>Below this turn and turning speed every spring is at rest, and the body plays its clip alone.</summary>
    private const float Still = 1e-3F;

    /// <summary>The most any one joint is turned, however many blows pile up.</summary>
    private const float MostTurn = 1.2F;

    private readonly Vector3[] turn = new Vector3[rig.Joints.Count];
    private readonly Vector3[] spin = new Vector3[rig.Joints.Count];

    /// <summary>Whether any joint is still turned or turning.</summary>
    public bool Moving { get; private set; }

    /// <summary>
    /// A blow pushing the body along <paramref name="away"/> (model space; only its level part counts), met at joint
    /// <paramref name="met"/> (a ReadJoints index; none: not known): each joint starts turning so its spring would carry
    /// it to its share of the tuning's lean, about the level axis that tips the body's top that way, and a blow met off
    /// the body's upright turns it about that upright too.
    /// </summary>
    public void Kick(Vector3 away, uint? met, SplatHitTuning tuning)
    {
        Vector3 level = new(away.X, 0, away.Z);
        if (level.LengthSquared() < 1e-8F) return;
        level = Vector3.Normalize(level);
        Vector3 bend = Vector3.Cross(Vector3.UnitY, level);
        float twist = 0;
        if (met is uint struck && rig.Joints.FirstOrDefault(joint => joint.Joint == struck) is { Above: not null } hit)
        {
            Vector3 off = new(hit.FromRoot.X, 0, hit.FromRoot.Z);
            twist = tuning.Twist * Math.Clamp(Vector3.Cross(off, level).Y, -1F, 1F);
        }
        float share = tuning.Lean / rig.Reach;
        for (int index = 0; index < turn.Length; index++)
        {
            SplatHitJoint joint = rig.Joints[index];
            float stiffness = Stiffness(joint, tuning);
            float metShare = met is uint at && (joint.Joint == at || joint.Above.Contains(at)) ? tuning.Met : 1F;
            // The speed that carries an undamped joint to its share in a quarter swing, which damping then trims.
            float speed = stiffness * metShare / Peak(tuning.Damping);
            spin[index] += (bend * share + Vector3.UnitY * (twist / rig.Reach)) * speed;
        }
        Moving = true;
    }

    /// <summary>Lets <paramref name="seconds"/> pass: every joint springs back toward the clip's pose, damped.</summary>
    public void Step(float seconds, SplatHitTuning tuning)
    {
        if (!Moving || seconds <= 0) return;
        int steps = Math.Max(1, (int)MathF.Ceiling(seconds / Substep));
        float dt = seconds / steps;
        bool moving = false;
        for (int index = 0; index < turn.Length; index++)
        {
            float stiffness = Stiffness(rig.Joints[index], tuning);
            Vector3 at = turn[index], speed = spin[index];
            for (int step = 0; step < steps; step++)
            {
                speed += (-stiffness * stiffness * at - 2F * tuning.Damping * stiffness * speed) * dt;
                at += speed * dt;
            }
            if (at.Length() > MostTurn) at = Vector3.Normalize(at) * MostTurn;
            if (at.Length() < Still && speed.Length() < Still * stiffness)
                (at, speed) = (Vector3.Zero, Vector3.Zero);
            else moving = true;
            (turn[index], spin[index]) = (at, speed);
        }
        Moving = moving;
    }

    /// <summary>Stops every spring at once: the body died, or no longer springs.</summary>
    public void Stop()
    {
        Array.Clear(turn);
        Array.Clear(spin);
        Moving = false;
    }

    /// <summary>Each turned joint's turn, about its own origin on the model's axes, added over the clip; none at rest.</summary>
    public JointOverride[] Overrides()
    {
        List<JointOverride> turned = [];
        for (int index = 0; index < turn.Length; index++)
        {
            float angle = turn[index].Length();
            if (angle < 1e-6F) continue;
            Quaternion rotation = Quaternion.CreateFromAxisAngle(turn[index] / angle, angle);
            turned.Add(new JointOverride(rig.Joints[index].Joint, PoseSpace.Model, true, true, rotation, false, Vector3.Zero, false, 1, 1));
        }
        return [.. turned];
    }

    /// <summary>A joint's spring's natural rate, in radians a second: the tuning's, slower for each joint further out.</summary>
    private static float Stiffness(SplatHitJoint joint, SplatHitTuning tuning) =>
        2F * MathF.PI * tuning.Frequency / (1F + tuning.Loosen * (joint.Depth - 1));

    /// <summary>How far a damped spring set moving at its natural rate swings at most, of one moved undamped.</summary>
    private static float Peak(float damping)
    {
        float under = MathF.Sqrt(1F - damping * damping);
        return MathF.Exp(-damping / under * MathF.Atan2(under, damping));
    }
}
