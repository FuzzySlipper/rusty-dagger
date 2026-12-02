using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Presentation;
using Xunit;

namespace WorldRpg.Kit.Tests;

public sealed class SplatHitBodyTests
{
    private static readonly SplatHitBox[] Boxes =
    [
        new(0, "pelvis", new Vector3(0f, .1f, 0f), Quaternion.Identity, new Vector3(.2f, .1f, .15f)),
        new(1, "forewing_L", new Vector3(0f, .3f, 0f), Quaternion.Identity, new Vector3(.05f, .3f, .02f)),
    ];

    [Fact]
    public void Each_box_rides_its_joint_turned_and_scaled_as_the_joint_draws()
    {
        JointPose[] joints =
        [
            Joint(new Vector3(0f, 1f, 0f), Quaternion.Identity, 2f),
            // The wing's joint is turned a quarter about the forward axis: its +Y now points along -X.
            Joint(new Vector3(.4f, 1.2f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f), 2f),
        ];
        PosedActorBody body = EnemySplatCrowd.Pose(Boxes, joints);

        Assert.Equal([1u, 2u], body.Parts.Select(part => part.Part));
        Assert.Equal(["pelvis", "forewing_L"], body.Parts.Select(part => part.Bone));
        PosedBodyPart pelvis = body.Parts[0];
        Assert.Equal(new Vector3(0f, 1.2f, 0f), pelvis.Pose.Translation);
        Assert.Equal(new Vector3(.4f, .2f, .3f), pelvis.Shape.HalfExtents);
        PosedBodyPart wing = body.Parts[1];
        AssertNear(new Vector3(-.2f, 1.2f, 0f), wing.Pose.Translation);
        Assert.Equal(new Vector3(.1f, .6f, .04f), wing.Shape.HalfExtents);
        // The box holding the body: the turned wing lies along X, 0.6 m each side of its middle.
        AssertNear(new Vector3(-.8f, 1f, -.3f), body.Minimum);
        AssertNear(new Vector3(.4f, 1.4f, .3f), body.Maximum);
        Assert.Equal("forewing_L", body.Bone(2));
        // Aimed at its bulkiest part, the pelvis, not the middle of the box around its pelvis and wing.
        Assert.Equal(pelvis.Pose.Translation, body.Core);
        Assert.Null(body.Bone(3));
    }

    [Fact]
    public void A_new_pose_moves_the_boxes_with_it()
    {
        JointPose[] standing = [Joint(new Vector3(0f, 1f, 0f), Quaternion.Identity, 1f), Joint(new Vector3(.2f, 1.1f, 0f), Quaternion.Identity, 1f)];
        JointPose[] fallen = [Joint(new Vector3(1f, .2f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2f), 1f),
            Joint(new Vector3(1.1f, .2f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2f), 1f)];
        PosedActorBody up = EnemySplatCrowd.Pose(Boxes, standing), down = EnemySplatCrowd.Pose(Boxes, fallen);

        AssertNear(new Vector3(.2f, 1.4f, 0f), up.Parts[1].Pose.Translation);
        AssertNear(new Vector3(1.4f, .2f, 0f), down.Parts[1].Pose.Translation);
        Assert.True(down.Maximum.Y < up.Maximum.Y - .5f);
    }

    [Fact]
    public void A_box_on_a_joint_the_pose_lacks_is_refused()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() =>
            EnemySplatCrowd.Pose(Boxes, [Joint(Vector3.Zero, Quaternion.Identity, 1f)]));
        Assert.Contains("forewing_L", refused.Message);
    }

    private static JointPose Joint(Vector3 at, Quaternion turn, float scale)
    {
        Transform world = new(at, turn, new Vector3(scale));
        return new JointPose(world, world);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"Expected {expected}, got {actual}.");
}
