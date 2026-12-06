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
    private static readonly SplatRagdollTuning Tuning = new(.9F, .35F, .1F, .1F, .8F, .8F, 985F, 1F, 30F, 1.2F);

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
        using EnemySplatCrowd crowd = new(() => fakes.Animation.Service, fakes.Falls());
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
        // It is pushed back from where it faced (+Z in its model), at the highest bone another hangs from (the hips here),
        // with that bone's own weight at the tuning's speed, so it topples rather than folds onto its knees.
        DynamicsRagdollImpulseRequest push = Assert.Single(fakes.Dynamics.Pushes);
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
    public void A_body_laid_before_is_drawn_as_it_lay_without_falling_again()
    {
        Fakes fakes = new();
        using EnemySplatCrowd crowd = new(() => fakes.Animation.Service, fakes.Falls());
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
        using EnemySplatCrowd crowd = new(() => fakes.Animation.Service, fakes.Falls());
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
        using EnemySplatCrowd crowd = new(() => fakes.Animation.Service, fakes.Falls());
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
        using EnemySplatCrowd crowd = new(() => fakes.Animation.Service, fakes.Falls());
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
        internal SplatFalls Falls() => new(() => Dynamics.Service, () => new SpatialSession(new SpatialSessionHandle(3), static () => { }), Tuning, 60, 6F);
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
            nameof(IAnimationService.CreateInstance) => new AnimationInstance(new AnimationInstanceHandle(++instances), static () => { }),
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
