using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Presentation;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>Den #11475: a hurt splat figure's reaction, its side's hurt clip or its body springing away from the blow.</summary>
public sealed class SplatHitReactionTests
{
    // A little body: hips at 1 m with a box, a bare spine joint, a chest, a head above it, an arm off the chest to its
    // left (+X), and a leg below the hips.
    private static readonly AnimationJointInfo[] Joints =
        [new("hips", uint.MaxValue), new("spine", 0), new("chest", 1), new("head", 2), new("arm", 2), new("leg", 0)];
    private static readonly JointPose[] Rest =
    [
        At(new Vector3(0, 1, 0)), At(new Vector3(0, 1.2F, 0)), At(new Vector3(0, 1.4F, 0)), At(new Vector3(0, 1.7F, 0)),
        At(new Vector3(.25F, 1.5F, 0)), At(new Vector3(.1F, .9F, 0)),
    ];
    private static readonly SplatHitBox[] Boxes =
    [
        Box(0, "hips"), Box(2, "chest"), Box(3, "head"), Box(4, "arm"), Box(5, "leg"),
    ];

    internal static SplatHitRig Rig() => SplatHitRig.From(Joints, Boxes, Rest)!;

    [Fact]
    public void A_rig_bends_the_carrying_joints_above_the_root_leaving_the_root_and_legs_to_the_clip()
    {
        SplatHitRig rig = Rig();
        Assert.Equal([2u, 3u, 4u], rig.Joints.Select(joint => joint.Joint));
        Assert.Equal([1, 2, 2], rig.Joints.Select(joint => joint.Depth));
        Assert.Equal(2, rig.Reach);
        Assert.Equal([2u, 0u], rig.Joints[1].Above);
        Assert.Equal(new Vector3(.25F, .5F, 0), rig.Joints[2].FromRoot);
        Assert.Null(SplatHitRig.From(Joints, [Box(0, "hips"), Box(5, "leg")], Rest));
        Assert.Null(SplatHitRig.From(Joints, [], Rest));
    }

    [Theory]
    [InlineData(0F, 0F, 1F, null, "front")]
    [InlineData(1F, 0F, 1F, null, "front-left")]
    [InlineData(-1F, 0F, 1F, null, "front-right")]
    [InlineData(1F, 0F, -1F, null, "back-left")]
    [InlineData(-1F, 0F, -1F, null, "back-right")]
    [InlineData(.2F, 0F, -1F, null, "back")]
    [InlineData(.5F, 0F, 1F, "mixamorig:Head", "head")]
    [InlineData(1F, 0F, .2F, "mixamorig:Neck", "head")]
    [InlineData(0F, 0F, -1F, "mixamorig:Head", "back")]
    [InlineData(0F, 0F, 1F, "mixamorig:Spine2", "front")]
    public void A_blow_picks_the_hurt_clip_of_its_side_or_the_head_from_the_front(float x, float y, float z, string? bone, string clip)
    {
        SplatHurtClips clips = new("front", "front-left", "front-right", "back", "back-left", "back-right", "head");
        Assert.Equal(clip, clips.Pick(new Vector3(x, y, z), bone));
        Assert.Equal(clip == "head" ? (z > .5F ? "front" : "front-left") : clip, (clips with { Head = null }).Pick(new Vector3(x, y, z), bone));
    }

    [Fact]
    public void Hurt_clips_are_named_by_side_and_need_all_six()
    {
        string[] sides = ["hurt-front", "hurt-front-left", "hurt-front-right", "hurt-back", "hurt-back-left", "hurt-back-right"];
        Assert.Equal(new SplatHurtClips("id:hurt-front", "id:hurt-front-left", "id:hurt-front-right", "id:hurt-back", "id:hurt-back-left", "id:hurt-back-right"),
            SplatHurtClips.Named(name => sides.Contains(name) ? $"id:{name}" : null));
        Assert.Equal("id:hurt-head", SplatHurtClips.Named(name => sides.Contains(name) || name == "hurt-head" ? $"id:{name}" : null)!.Head);
        Assert.Null(SplatHurtClips.Named(name => name == "hurt-back" ? null : $"id:{name}"));
    }

    [Fact]
    public void A_kick_tips_the_body_away_from_the_blow_near_its_lean_and_springs_back_to_rest()
    {
        SplatHitTuning tuning = EnemySplatCrowdTests.Hits(SplatHitMode.Spring);
        SplatHitSprings springs = new(Rig());
        Assert.False(springs.Moving);
        Assert.Empty(springs.Overrides());

        springs.Kick(new Vector3(0, 0, -1), null, tuning);
        float most = 0;
        for (int frame = 0; frame < 30; frame++)
        {
            springs.Step(1F / 60F, tuning);
            most = MathF.Max(most, Lean(springs, 3));
        }
        // The chest and head together reach about the tuning's lean, back (-Z), within the damping's trim.
        Assert.InRange(most, tuning.Lean * .6F, tuning.Lean * 1.1F);
        Assert.All(springs.Overrides(), joint => Assert.True(joint is { Space: PoseSpace.Model, Additive: true, Weight: 1 }));
        for (int frame = 0; frame < 600 && springs.Moving; frame++) springs.Step(1F / 60F, tuning);
        Assert.False(springs.Moving);
        Assert.Empty(springs.Overrides());
    }

    [Fact]
    public void A_blow_met_at_an_arm_turns_that_arm_more_and_twists_the_body_about_its_upright()
    {
        SplatHitTuning tuning = EnemySplatCrowdTests.Hits(SplatHitMode.Spring);
        SplatHitSprings plain = new(Rig()), met = new(Rig());
        plain.Kick(new Vector3(0, 0, -1), null, tuning);
        met.Kick(new Vector3(0, 0, -1), 4, tuning);
        plain.Step(.1F, tuning);
        met.Step(.1F, tuning);
        JointOverride Arm(SplatHitSprings springs) => springs.Overrides().Single(joint => joint.Joint == 4);
        Assert.True(Angle(Arm(met)) > Angle(Arm(plain)) * 1.3F);
        // The arm stands to the body's left, pushed back: the body turns about its upright, its left going back.
        Assert.True(Vector3.Transform(Vector3.UnitX, met.Overrides().Single(joint => joint.Joint == 2).Rotation).Z < -1e-3F);
        Assert.Equal(0F, Vector3.Transform(Vector3.UnitX, plain.Overrides().Single(joint => joint.Joint == 2).Rotation).Z, 4);
    }

    [Fact]
    public void Hit_tuning_refuses_values_outside_its_ranges()
    {
        SplatHitTuning tuning = EnemySplatCrowdTests.Hits(SplatHitMode.Both);
        Assert.Same(tuning, tuning.Validate());
        Assert.Throws<ArgumentException>(() => (tuning with { Damping = 1F }).Validate());
        Assert.Throws<ArgumentException>(() => (tuning with { Frequency = 0F }).Validate());
        Assert.Throws<ArgumentException>(() => (tuning with { Met = .5F }).Validate());
    }

    /// <summary>How far back the joints at and above <paramref name="joint"/> lean together, in radians.</summary>
    private static float Lean(SplatHitSprings springs, uint joint) =>
        springs.Overrides().Where(turned => turned.Joint is 2 || turned.Joint == joint).Sum(Angle);

    private static float Angle(JointOverride turned) => 2F * MathF.Acos(Math.Clamp(MathF.Abs(turned.Rotation.W), 0F, 1F));

    private static SplatHitBox Box(uint joint, string bone) => new(joint, bone, Vector3.Zero, Quaternion.Identity, new Vector3(.1F));

    private static JointPose At(Vector3 at)
    {
        Transform placed = new(at, Quaternion.Identity, Vector3.One);
        return new(placed, placed);
    }
}
