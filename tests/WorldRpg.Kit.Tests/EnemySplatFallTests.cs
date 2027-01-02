using System.Numerics;
using System.Reflection;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Presentation;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>A splat enemy's death: its ragdoll's rig from its skeleton and hit boxes, its fall, how it is laid, and laid again from a save.</summary>
public sealed class EnemySplatFallTests
{
    private static readonly SplatRagdollTuning Tuning = new(.9F, .35F, 6F, 1.5F, .1F, .8F, .8F, 985F, 1F, 30F, 1.2F, 1.8F, 1.1F, 3F);

    // A little body: hips at 1 m, a spine above, a head atop it, and a leg below; the spine joint carries no box.
    private static readonly AnimationJointInfo[] Joints =
        [new("hips", uint.MaxValue), new("spine", 0), new("head", 1), new("leg", 0), new("foot", 3)];
    private static readonly JointPose[] Rest =
    [
        At(new Vector3(0, 1, 0)), At(new Vector3(0, 1.3F, 0)), At(new Vector3(0, 1.6F, 0)), At(new Vector3(.1F, .9F, 0)), At(new Vector3(.1F, .1F, 0)),
    ];
    private static readonly SplatHitBox[] Boxes =
    [
        new(0, "hips", new Vector3(0, .2F, 0), Quaternion.Identity, new Vector3(.15F, .25F, .1F)),
        new(2, "head", new Vector3(0, .1F, 0), Quaternion.Identity, new Vector3(.1F, .12F, .1F)),
        new(3, "leg", new Vector3(0, -.4F, 0), Quaternion.Identity, new Vector3(.06F, .4F, .06F)),
    ];

    [Fact]
    public void A_rig_has_a_capsule_for_each_joint_that_carries_a_box_linked_to_the_nearest_one_above()
    {
        SplatRagdollRig rig = Assert.IsType<SplatRagdollRig>(SplatRagdollRig.From(Joints, Boxes, Rest, 2F, Tuning));
        // Parents first: the hips, then the leg below them, then the head two joints up.
        Assert.Equal([0u, 3u, 2u], rig.Bones.Select(bone => bone.Joint));
        // The hips run up to the head (the next carrying joint along their box), the leg and the head stand alone.
        Assert.Equal(2u, rig.Bones[0].EndJoint);
        Assert.Equal(DynamicsRagdollBone.NoEndJoint, rig.Bones[1].EndJoint);
        Assert.Equal(DynamicsRagdollBone.NoEndJoint, rig.Bones[2].EndJoint);
        // As thick as the box is at its thinnest, drawn at twice its size.
        Assert.Equal(.1F * 2F, rig.Bones[0].Radius, 4);
        Assert.All(rig.Bones, bone => Assert.InRange(bone.Mass, Tuning.MinimumKilograms, Tuning.MaximumKilograms));
        Assert.Equal([(0u, 1u), (0u, 2u)], rig.Links.Select(link => (link.Parent, link.Child)));
        // Each link is damped by its drive alone, with no spring, harder for the longer, heavier leg than the head.
        Assert.All(rig.Links, link => Assert.Equal(0F, link.Limits.Damping));
        Assert.Equal(rig.Links.Count, rig.Drives.Count);
        Assert.All(rig.Drives, drive => Assert.True(drive is { Stiffness: 0, Damping: > 0 } && drive.MaxTorque > drive.Damping));
        Assert.True(rig.Drives[0].Damping > rig.Drives[1].Damping);
        Assert.Equal(2F * rig.Drives[0].Damping, SplatRagdollRig.From(Joints, Boxes, Rest, 2F, Tuning with { JointDamping = 2F * Tuning.JointDamping })!.Drives[0].Damping, 3);
        Assert.Null(SplatRagdollRig.From(Joints, [], Rest, 1F, Tuning));
    }

    [Fact]
    public void The_killing_push_is_the_struck_bones_own_weight_at_the_push_speed_along_the_way_back()
    {
        // Direction only from the way back, however long it is given.
        Vector3 back = new(0, 0, -3);
        Assert.True(Vector3.Distance(new Vector3(0, 0, -12F * Tuning.Push), Tuning.DeathImpulse(12F, back)) < 1e-4F);
        // Twice the bone's weight, twice the impulse: the bone starts back at the same speed.
        Assert.Equal(2F * Tuning.DeathImpulse(12F, back).Length(), Tuning.DeathImpulse(24F, back).Length(), 3);
        // Half the push, half the impulse; none, none.
        Assert.Equal(Tuning.DeathImpulse(12F, back).Length() / 2F, (Tuning with { Push = Tuning.Push / 2F }).DeathImpulse(12F, back).Length(), 3);
        Assert.Equal(Vector3.Zero, (Tuning with { Push = 0 }).DeathImpulse(12F, back));
    }

    [Fact]
    public void A_dead_enemy_falls_as_its_ragdoll_and_once_at_rest_is_laid_as_it_lies_and_its_ragdoll_let_go()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        EnemySplatFigure figure = Figure();

        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Idle), defeated: false);
        crowd.Publishing();
        crowd.Settle();
        Assert.Empty(fakes.Dynamics.Ragdolls);

        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        crowd.Publishing();
        crowd.Advance(.1F);
        crowd.Settle();
        DynamicsRagdollRequest fell = Assert.Single(fakes.Dynamics.Ragdolls);
        Assert.Equal(figure.Ragdoll!.Bones.Count, fell.Bones.Length);
        // It is limp but for its drives' damping, and pushed back from where it faced (+Z in its model): after the whole
        // body's knock, at the highest bone another hangs from (the hips here), with that bone's own weight at the push speed.
        DynamicsRagdollDriveRequest driven = Assert.Single(fakes.Dynamics.Drives);
        Assert.Equal(figure.Ragdoll.Drives, driven.Drives.ToArray());
        Assert.Equal(fell.Bones.Length + 1, fakes.Dynamics.Pushes.Count);
        DynamicsRagdollImpulseRequest push = fakes.Dynamics.Pushes[^1];
        Assert.Equal(0u, push.Bone);
        float kilograms = figure.Ragdoll.Bones[0].Mass;
        Assert.True(Vector3.Distance(new Vector3(0, 0, -kilograms * Tuning.Push), push.Impulse) < 1e-4F, $"Pushed {push.Impulse}.");
        Assert.True(fakes.Dynamics.Bound >= 1);
        Assert.Null(crowd.Lay(1));

        // Still falling: the world steps and nothing is laid. Then its bodies sleep, and it is laid as it was last drawn.
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        crowd.Publishing();
        crowd.Advance(.1F);
        crowd.Settle();
        Assert.True(fakes.Dynamics.Steps > 0);
        Assert.Null(crowd.Lay(1));
        fakes.Dynamics.Resting = true;
        fakes.Animation.Drawn = [.. Rest.Select((joint, at) => At(joint.Model.Translation + new Vector3(0, -.8F, at * .1F)))];
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        crowd.Publishing();
        crowd.Advance(.1F);
        crowd.Settle();
        SplatLay lay = Assert.IsType<SplatLay>(crowd.Lay(1));
        Assert.Equal(Joints.Select(joint => joint.Id), lay.Joints.Select(joint => joint.Joint));
        Assert.True(Vector3.Distance(new Vector3(0, .2F, 0), lay.Joints[0].Translation) < 1e-5F);
        Assert.Equal(1, fakes.Dynamics.LetGo);
        AnimationPoseRequest held = fakes.Animation.Poses[^1];
        Assert.Equal(Joints.Length, held.Overrides.Length);
        Assert.All(held.Overrides.ToArray(), joint => Assert.Equal(PoseSpace.Model, joint.Space));
    }

    [Fact]
    public void Another_enemy_given_the_object_of_one_falling_stands_and_the_fallen_one_is_laid()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        EnemySplatFigure figure = Figure();
        void Show(long actor, bool dead)
        {
            crowd.Show(10, actor, figure, Doing(dead ? ActorActivityKind.Dead : ActorActivityKind.Idle), dead);
            crowd.Publishing();
            crowd.Advance(.1F);
            crowd.Settle();
        }
        Show(1, dead: false);
        Show(1, dead: true);
        Assert.Single(fakes.Dynamics.Ragdolls);

        Show(2, dead: false);
        Assert.NotNull(crowd.Lay(1));
        Assert.Null(crowd.Lay(2));
        Assert.Equal(1, fakes.Dynamics.LetGo);
        Assert.Single(fakes.Dynamics.Ragdolls);
        Assert.Equal((false, true), (crowd.Drawn(1), crowd.Drawn(2)));
    }

    [Fact]
    public void The_killing_blow_knocks_the_whole_body_back_through_its_centre_of_mass_at_the_knock_speed()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        EnemySplatFigure figure = Figure();
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Idle), defeated: false);
        crowd.Publishing();
        crowd.Settle();
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        crowd.Publishing();
        crowd.Advance(.1F);
        crowd.Settle();

        IReadOnlyList<DynamicsRagdollBone> bones = figure.Ragdoll!.Bones;
        DynamicsRagdollImpulseRequest[] knocks = [.. fakes.Dynamics.Pushes.Take(bones.Count)];
        // One share a bone, each at its middle, its own weight at the velocity it has as the whole body flies back from where it
        // faced and up while turning over about its centre of mass: the top of the body back, the bottom forward.
        float kilograms = bones.Sum(bone => bone.Mass);
        Vector3 centre = knocks.Aggregate(Vector3.Zero, (sum, knock) => sum + knock.Point * bones[(int)knock.Bone].Mass) / kilograms;
        Vector3 thrown = new(0, Tuning.Lift, -Tuning.Knock);
        Vector3 over = new Vector3(-1, 0, 0) * Tuning.Tip; // Up across back (-Z): the head goes back, the feet forward.
        Assert.Equal(Enumerable.Range(0, bones.Count).Select(bone => (uint)bone), knocks.Select(knock => knock.Bone));
        foreach (DynamicsRagdollImpulseRequest knock in knocks)
        {
            Vector3 expected = (thrown + Vector3.Cross(over, knock.Point - centre)) * bones[(int)knock.Bone].Mass;
            Assert.True(Vector3.Distance(expected, knock.Impulse) < 1e-3F, $"Knocked {knock.Impulse}, not {expected}.");
        }
        // The highest middle, above the centre, goes back faster than the body; the lowest, below it, slower.
        DynamicsRagdollImpulseRequest top = knocks.MaxBy(knock => knock.Point.Y), bottom = knocks.MinBy(knock => knock.Point.Y);
        Assert.True(top.Impulse.Z / bones[(int)top.Bone].Mass < -Tuning.Knock);
        Assert.True(bottom.Impulse.Z / bones[(int)bottom.Bone].Mass > -Tuning.Knock);
        // Together, the whole body's weight at the throw's velocity: the turn moves its centre of mass nowhere.
        Vector3 total = knocks.Aggregate(Vector3.Zero, (sum, knock) => sum + knock.Impulse);
        Assert.True(Vector3.Distance(thrown * kilograms, total) < 1e-3F, $"Knocked {total} in all.");
        // Without the turn, nothing turns about the centre of mass.
        Vector3 torque = knocks.Aggregate(Vector3.Zero, (sum, knock) =>
            sum + Vector3.Cross(knock.Point - centre, thrown * bones[(int)knock.Bone].Mass));
        Assert.True(torque.Length() < 1e-3F, $"Turned by {torque}.");
        // Each at its bone's middle: the hips halfway to the head, the leg and head half their length up.
        Assert.True(Vector3.Distance(new Vector3(0, 1.3F, 0), knocks[0].Point) < 1e-4F, $"Hips knocked at {knocks[0].Point}.");
        Assert.True(Vector3.Distance(Rest[3].World.Translation + new Vector3(0, bones[1].Length / 2F, 0), knocks[1].Point) < 1e-4F);

        // Its links are damped through the start of the fall, then let go once, so it can come to rest limp.
        Assert.Single(fakes.Dynamics.Drives);
        for (int step = 0; step < 2; step++)
        {
            crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
            crowd.Publishing();
            crowd.Advance(Tuning.JointDampingSeconds);
            crowd.Settle();
        }
        Assert.Equal(2, fakes.Dynamics.Drives.Count);
        Assert.True(fakes.Dynamics.Drives[1].Drives.IsEmpty);

        // No knock, lift or turn, only the upper body's push.
        Fakes still = new();
        using EnemySplatCrowd quiet = new(new(() => still.Animation.Service), still.Falls(Tuning with { Knock = 0, Lift = 0, Tip = 0 }));
        quiet.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        quiet.Publishing();
        quiet.Advance(.1F);
        quiet.Settle();
        Assert.Equal(0u, Assert.Single(still.Dynamics.Pushes).Bone);
    }

    [Theory]
    [InlineData(0F, -5F, 0F, 1F)]   // From behind (it faces +Z): knocked forward, the way the blow travelled.
    [InlineData(5F, 0F, -1F, 0F)]   // From its left side: knocked to the right.
    [InlineData(-5F, 3F, 1F, -1F)]  // From ahead and to its right, at a slant: knocked along the blow's level way.
    public void The_killing_blow_knocks_the_body_away_from_where_its_killer_stood_whichever_way_it_faced(float x, float z, float awayX, float awayZ)
    {
        Fakes fakes = new();
        // No turn over, so every bone flies the same way.
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls(Tuning with { Tip = 0 }));
        EnemySplatFigure figure = Figure();
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        // Struck from a point at another height: only the level way counts.
        Vector3 from = Rest[0].World.Translation + new Vector3(x, .7F, z);
        crowd.Struck(1, from);
        crowd.Publishing();
        crowd.Advance(.1F);
        crowd.Settle();

        // Away from the killer along the level: the opposite of where it stood from the body. The whole body's knock lifts
        // it besides; the upper body's push is level.
        Vector3 away = Vector3.Normalize(new Vector3(-x, 0, -z));
        Assert.True(Vector3.Dot(away, new Vector3(awayX, 0, awayZ)) > 0);
        IReadOnlyList<DynamicsRagdollBone> bones = figure.Ragdoll!.Bones;
        Assert.Equal(bones.Count + 1, fakes.Dynamics.Pushes.Count);
        foreach ((DynamicsRagdollImpulseRequest push, int at) in fakes.Dynamics.Pushes.Select((push, at) => (push, at)))
        {
            Vector3 level = push.Impulse with { Y = 0 };
            Assert.True(Vector3.Dot(Vector3.Normalize(level), away) > .9999F, $"Pushed {push.Impulse}, not away along {away}.");
            float lift = at < bones.Count ? bones[(int)push.Bone].Mass * Tuning.Lift : 0;
            Assert.True(MathF.Abs(push.Impulse.Y - lift) < 1e-4F, $"Lifted {push.Impulse.Y}, not {lift}.");
        }
    }

    [Fact]
    public void A_body_laid_before_is_drawn_as_it_lay_without_falling_again()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        EnemySplatFigure figure = Figure();
        SplatLay lay = new([.. Joints.Select((joint, at) => new SplatLaidJoint(joint.Id, new Vector3(at, 0, 0), Quaternion.Identity))]);
        crowd.Lie(1, lay);
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        crowd.Publishing();
        crowd.Settle();
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        crowd.Publishing();
        crowd.Settle();
        Assert.Empty(fakes.Dynamics.Ragdolls);
        AnimationPoseRequest held = Assert.Single(fakes.Animation.Poses);
        Assert.Equal(new Vector3(4, 0, 0), held.Overrides.Span[4].Translation);
        Assert.Same(lay, crowd.Lay(1));
    }

    [Fact]
    public void A_body_lying_stands_in_the_fall_world_as_it_lies_while_another_falls_onto_it()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        // The first dies, falls and comes to rest.
        Draw(crowd, (10, 1, true));
        Draw(crowd, (10, 1, true));
        fakes.Dynamics.Resting = true;
        Draw(crowd, (10, 1, true));
        Assert.NotNull(crowd.Lay(1));
        Assert.Single(fakes.Dynamics.Ragdolls);
        // Nothing falls, so it does not stand.
        Draw(crowd, (10, 1, true));
        Assert.Single(fakes.Dynamics.Ragdolls);

        // A second dies beside it: it falls, and the first stands as it lies, every bone following its held pose, in the
        // same world and collision group, before the world steps.
        fakes.Dynamics.Resting = false;
        Draw(crowd, (10, 1, true), (11, 2, false));
        int steps = fakes.Dynamics.Steps;
        Draw(crowd, (10, 1, true), (11, 2, true));
        Assert.Equal(3, fakes.Dynamics.Ragdolls.Count);
        DynamicsRagdollRequest falling = fakes.Dynamics.Ragdolls[1], standing = fakes.Dynamics.Ragdolls[2];
        Assert.All(falling.Bones.ToArray(), bone => Assert.False(bone.Animated));
        Assert.All(standing.Bones.ToArray(), bone => Assert.True(bone.Animated));
        Assert.Equal(falling.World, standing.World);
        Assert.Equal(falling.CollisionGroups, standing.CollisionGroups);
        Assert.Equal(steps, fakes.Dynamics.StepsAtLastRagdoll);
        Assert.True(fakes.Dynamics.Steps > steps);
        // It stands once, and goes with the world.
        Draw(crowd, (10, 1, true), (11, 2, true));
        Assert.Equal(3, fakes.Dynamics.Ragdolls.Count);
        crowd.LetGo();
        Assert.Equal(3, fakes.Dynamics.LetGo);
    }

    [Fact]
    public void A_body_laid_from_a_save_stands_for_a_body_falling_onto_it()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        crowd.Lie(1, new([.. Joints.Select(joint => new SplatLaidJoint(joint.Id, Vector3.Zero, Quaternion.Identity))]));
        Draw(crowd, (10, 1, true), (11, 2, false));
        Draw(crowd, (10, 1, true), (11, 2, true));
        Assert.Equal(2, fakes.Dynamics.Ragdolls.Count);
        Assert.Single(fakes.Dynamics.Ragdolls, request => request.Bones.ToArray().All(bone => bone.Animated));
    }

    [Fact]
    public void Letting_go_lays_a_falling_body_where_it_was_drawn()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        EnemySplatFigure figure = Figure();
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Idle), defeated: false);
        crowd.Publishing();
        crowd.Settle();
        crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
        crowd.Publishing();
        crowd.Settle();
        Assert.Single(fakes.Dynamics.Ragdolls);
        crowd.LetGo();
        Assert.NotNull(crowd.Lay(1));
        Assert.Equal(1, fakes.Dynamics.LetGo);
        Assert.Equal(0, fakes.Dynamics.Worlds); // The world is let go with it.
    }

    [Fact]
    public void One_that_falls_by_its_clip_has_no_ragdoll_and_is_laid_as_the_clip_leaves_it()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(new(() => fakes.Animation.Service), fakes.Falls());
        EnemySplatFigure figure = Figure() with { FallsByClip = true };
        void Update()
        {
            crowd.Show(10, 1, figure, Doing(ActorActivityKind.Dead), defeated: true);
            crowd.Publishing();
            crowd.Advance(1F);
            crowd.Settle();
        }

        for (int second = 0; second < 5; second++) Update();
        Assert.Null(crowd.Lay(1));
        for (int second = 0; second < 2; second++) Update();
        Assert.Equal(Joints.Length, crowd.Lay(1)!.Joints.Count);
        Assert.Empty(fakes.Dynamics.Ragdolls);
    }

    private readonly EnemySplatFigure drawn = Figure();

    /// <summary>One update of the crowd drawing each (figure id, actor, dead).</summary>
    private void Draw(EnemySplatCrowd crowd, params (ulong Id, long Actor, bool Dead)[] enemies)
    {
        foreach ((ulong id, long actor, bool dead) in enemies)
            crowd.Show(id, actor, drawn, Doing(dead ? ActorActivityKind.Dead : ActorActivityKind.Idle), dead);
        crowd.Publishing();
        crowd.Advance(.1F);
        crowd.Settle();
    }

    private static EnemySplatFigure Figure()
    {
        Appearance appearance = new(new AppearanceHandle(7), static () => { });
        return new EnemySplatFigure("body", appearance, "idle", "walk", "attack", "attack", "cast", "bow", "hurt", "death", .2F, 1F,
            HitBody: Boxes, JointNames: [.. Joints.Select(joint => joint.Id)], Ragdoll: SplatRagdollRig.From(Joints, Boxes, Rest, 1F, Tuning));
    }

    private static ActorActivity Doing(ActorActivityKind kind) => new(kind, 1, 1, 0, ActorActivity.IsOneShot(kind) ? 60UL : 0UL, 0);

    private static JointPose At(Vector3 at)
    {
        Transform placed = new(at, Quaternion.Identity, Vector3.One);
        return new(placed, placed);
    }

    private sealed class Fakes
    {
        internal AnimationFake Animation { get; } = AnimationFake.Create();
        internal DynamicsFake Dynamics { get; } = DynamicsFake.Create();
        internal SplatFalls Falls(SplatRagdollTuning? tuning = null) =>
            new(() => Dynamics.Service, () => new SpatialSession(new SpatialSessionHandle(3), static () => { }), tuning ?? Tuning, 60, 6F);
    }

    private class AnimationFake : DispatchProxy
    {
        internal IAnimationService Service { get; private set; } = null!;
        internal List<AnimationPoseRequest> Poses { get; } = [];
        internal JointPose[] Drawn { get; set; } = Rest;
        private ulong instances;

        internal static AnimationFake Create()
        {
            IAnimationService service = Create<IAnimationService, AnimationFake>();
            AnimationFake fake = (AnimationFake)(object)service;
            fake.Service = service;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            nameof(IAnimationService.CreateInstance) or nameof(IAnimationService.ReplaceInstance) => new AnimationInstance(new AnimationInstanceHandle(++instances), static () => { }),
            nameof(IAnimationService.SetPlayback) => null,
            nameof(IAnimationService.SetPose) => Record((AnimationPoseRequest)args![0]!),
            nameof(IAnimationService.ReadJointPose) => new AnimationJointPoseResult(Drawn, ReadOnlyMemory<IkChainReach>.Empty, default, 0, true),
            _ => throw new NotSupportedException(method?.Name),
        };

        private object? Record(AnimationPoseRequest pose)
        {
            Poses.Add(pose with { Overrides = pose.Overrides.ToArray() });
            return null;
        }
    }

    private class DynamicsFake : DispatchProxy
    {
        internal IDynamicsService Service { get; private set; } = null!;
        internal List<DynamicsRagdollRequest> Ragdolls { get; } = [];
        internal int Worlds { get; private set; }
        internal int Bound { get; private set; }
        internal int Steps { get; private set; }
        internal int LetGo { get; private set; }
        internal int StepsAtLastRagdoll { get; private set; }
        internal List<DynamicsRagdollImpulseRequest> Pushes { get; } = [];
        internal List<DynamicsRagdollDriveRequest> Drives { get; } = [];
        internal bool Resting { get; set; }

        internal static DynamicsFake Create()
        {
            IDynamicsService service = Create<IDynamicsService, DynamicsFake>();
            DynamicsFake fake = (DynamicsFake)(object)service;
            fake.Service = service;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case nameof(IDynamicsService.CreateWorld):
                    return new DynamicsWorld(new DynamicsWorldHandle((ulong)++Worlds), () => Worlds--);
                case nameof(IDynamicsService.BindWorldCollision):
                    Bound++;
                    return null;
                case nameof(IDynamicsService.CreateRagdoll):
                    Ragdolls.Add((DynamicsRagdollRequest)args![0]!);
                    StepsAtLastRagdoll = Steps;
                    return new DynamicsRagdoll(new DynamicsRagdollHandle((ulong)Ragdolls.Count), () => LetGo++);
                case nameof(IDynamicsService.ApplyRagdollImpulse):
                    Pushes.Add((DynamicsRagdollImpulseRequest)args![0]!);
                    return null;
                case nameof(IDynamicsService.SetRagdollDrive):
                    Drives.Add((DynamicsRagdollDriveRequest)args![0]!);
                    return null;
                case nameof(IDynamicsService.Step):
                    Steps += (int)((DynamicsStepRequest)args![0]!).Steps;
                    return default(DynamicsStepReceipt);
                case nameof(IDynamicsService.ReadRagdoll):
                    return new DynamicsRagdollResult(ReadOnlyMemory<Transform>.Empty, Resting, 1);
                default:
                    throw new NotSupportedException(method?.Name);
            }
        }
    }
}
