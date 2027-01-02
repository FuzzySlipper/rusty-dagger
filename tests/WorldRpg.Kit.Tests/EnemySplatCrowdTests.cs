using System.Numerics;
using System.Reflection;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Presentation;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>Splat enemies playing their activities' clips.</summary>
public sealed class EnemySplatCrowdTests
{
    /// <summary>
    /// A creature with only its own walk (#11348: the giant bat and Dragonling 040) strikes with that walk, played once, and
    /// rests in it looping: after the strike its rest loops again rather than holding the strike's last frame.
    /// </summary>
    [Fact]
    public void A_strike_that_falls_back_to_the_rest_clip_loops_it_again_when_the_strike_ends()
    {
        Recorder engine = Recorder.Create();
        using EnemySplatCrowd crowd = new(new(() => engine.Service));
        EnemySplatFigure figure = new("creature-003", new Appearance(new AppearanceHandle(1), static () => { }),
            "walk", "walk", "walk", "walk", "walk", "walk", "walk", "walk", .25F, 1F);
        void Show(ActorActivityKind kind, uint sequence)
        {
            crowd.Show(9, 9, figure, new ActorActivity(kind, sequence, 1, 0, 0, 0), defeated: false);
            crowd.Publishing();
            crowd.Settle();
        }

        Show(ActorActivityKind.Idle, 0);
        Show(ActorActivityKind.Strike, 1);
        Show(ActorActivityKind.Idle, 0);
        Show(ActorActivityKind.Idle, 0);

        Assert.Equal(["walk Repeat", "walk Once", "walk Repeat"], engine.Plays);
    }

    /// <summary>
    /// People resting side by side (#12170: their idles blink) each rest from their own point in the clip and at their own
    /// pace, the same in every run and again after they have moved; their other clips play as they are.
    /// </summary>
    [Fact]
    public void Figures_at_rest_together_keep_their_own_point_and_pace_and_other_clips_play_as_they_are()
    {
        List<AnimationPlaybackRequest> Played(float jitter)
        {
            Recorder engine = Recorder.Create();
            using EnemySplatCrowd crowd = new(new(() => engine.Service)) { RestJitter = jitter };
            EnemySplatFigure figure = new("npc-191", new Appearance(new AppearanceHandle(1), static () => { }),
                "idle", "walk", "attack", "attack", "cast", "bow", "hurt", "death", .25F, 1.5F);
            foreach (ActorActivityKind kind in new[] { ActorActivityKind.Idle, ActorActivityKind.Move, ActorActivityKind.Idle })
            {
                for (ulong id = 1; id <= 20; id++) crowd.Show(id, 1000 + (long)id, figure, new ActorActivity(kind, 0, 1, 0, 0, 0), defeated: false);
                crowd.Publishing();
                crowd.Settle();
            }
            return engine.Requests;
        }

        List<AnimationPlaybackRequest> plays = Played(.06F);
        AnimationPlaybackRequest[] first = [.. plays.Take(20)], moves = [.. plays.Skip(20).Take(20)], again = [.. plays.Skip(40)];

        Assert.Equal(20, first.Select(play => play.NormalizedTime).Distinct().Count());
        Assert.Equal(20, first.Select(play => play.Speed).Distinct().Count());
        Assert.All(first, play => Assert.InRange(play.Speed, .94F, 1.06F));
        Assert.All(moves, play => Assert.Equal(("walk", 1.5F, 0F), (play.Clip, play.Speed, play.NormalizedTime)));
        Assert.Equal(first.Select(play => (play.Speed, play.NormalizedTime)), again.Select(play => (play.Speed, play.NormalizedTime)));
        Assert.Equal(first.Select(play => (play.Speed, play.NormalizedTime)), Played(.06F).Take(20).Select(play => (play.Speed, play.NormalizedTime)));
        Assert.All(Played(0F).Take(20), play => Assert.Equal(1F, play.Speed));
    }

    /// <summary>
    /// A revealing figure (#11396: npc-123's groups 2 and 3) is covered from the snapshot that first shows it while the crowd
    /// is modest, bared and covered again at the next snapshot as the setting changes, covered once more when it draws as a
    /// new instance, and told nothing while nothing changes; a figure with nothing to cover is never tinted.
    /// </summary>
    [Fact]
    public void A_modest_crowd_covers_a_revealing_figure_as_it_is_shown_and_as_the_setting_changes()
    {
        Recorder engine = Recorder.Create();
        using EnemySplatCrowd crowd = new(new(() => engine.Service)) { Modest = true };
        EnemySplatFigure plain = new("npc-024", new Appearance(new AppearanceHandle(1), static () => { }),
            "idle", "idle", "idle", "idle", "idle", "idle", "idle", "idle", .25F, 1F);
        EnemySplatFigure witch = plain with { Name = "npc-123", Modesty = new SplatModesty([2, 3], new Color(.63F, .49F, .37F, 1F)) };
        EnemySplatFigure recast = witch with { Name = "npc-123 [core]" };
        void Show(EnemySplatFigure figure)
        {
            crowd.Show(9, 9, figure, new ActorActivity(ActorActivityKind.Idle, 0, 1, 0, 0, 0), defeated: false);
            crowd.Show(10, 10, plain, new ActorActivity(ActorActivityKind.Idle, 0, 1, 0, 0, 0), defeated: false);
            crowd.Publishing();
            crowd.Settle();
        }

        Show(witch);
        Assert.Equal([(2, 1F), (3, 1F)], engine.Tints);
        Show(witch);
        Assert.Equal(2, engine.Tints.Count);
        crowd.Modest = false;
        Show(witch);
        Assert.Equal([(2, 1F), (3, 1F), (2, 0F), (3, 0F)], engine.Tints);
        crowd.Modest = true;
        Show(witch);
        engine.Tints.Clear();
        Show(recast);
        Assert.Equal([(2, 1F), (3, 1F)], engine.Tints);
    }

    /// <summary>A perching flyer (#11353) rests on the floor in its perch and lands and takes off once in its own clips; a figure without them plays its idle and its move.</summary>
    [Fact]
    public void A_flyer_perches_lands_and_takes_off_in_its_own_clips_or_its_idle_and_move()
    {
        Recorder engine = Recorder.Create();
        using EnemySplatCrowd crowd = new(new(() => engine.Service));
        EnemySplatFigure bare = new("creature-034", new Appearance(new AppearanceHandle(1), static () => { }),
            "idle", "walk", "walk", "walk", "walk", "walk", "walk", "walk", .25F, 1F);
        EnemySplatFigure perching = bare with { Name = "creature-003", PerchClip = "perch", TakeOffClip = "take-off", LandClip = "land" };
        foreach (EnemySplatFigure figure in new[] { perching, bare })
        {
            engine.Plays.Clear();
            ulong id = figure == perching ? 9UL : 10UL;
            foreach ((ActorActivityKind kind, uint sequence) in new[] { (ActorActivityKind.Land, 1U), (ActorActivityKind.Perch, 0U), (ActorActivityKind.TakeOff, 2U) })
            {
                crowd.Show(id, (long)id, figure, new ActorActivity(kind, sequence, 1, 0, 0, 0), defeated: false);
                crowd.Publishing();
                crowd.Settle();
            }
            Assert.Equal(figure == perching ? ["land Once", "perch Repeat", "take-off Once"] : ["walk Once", "idle Repeat", "walk Once"], engine.Plays);
        }
    }

    /// <summary>A stationed figure noticing one come near (#11345) looks round once in its own clip, then rests; a figure without one keeps its idle.</summary>
    [Fact]
    public void A_stationed_figure_looks_round_once_in_its_own_clip_or_keeps_its_idle()
    {
        Recorder engine = Recorder.Create();
        using EnemySplatCrowd crowd = new(new(() => engine.Service));
        EnemySplatFigure bare = new("npc-001", new Appearance(new AppearanceHandle(1), static () => { }),
            "idle", "idle", "idle", "idle", "idle", "idle", "idle", "idle", .25F, 1F);
        EnemySplatFigure looking = bare with { Name = "npc-024", LookClip = "look" };
        foreach (EnemySplatFigure figure in new[] { looking, bare })
        {
            engine.Plays.Clear();
            ulong id = figure == looking ? 9UL : 10UL;
            foreach ((ActorActivityKind kind, uint sequence) in new[] { (ActorActivityKind.Idle, 0U), (ActorActivityKind.Notice, 1U), (ActorActivityKind.Idle, 0U) })
            {
                crowd.Show(id, (long)id, figure, new ActorActivity(kind, sequence, 1, 0, 0, 0), defeated: false);
                crowd.Publishing();
                crowd.Settle();
            }
            Assert.Equal(figure == looking ? ["idle Repeat", "look Once", "idle Repeat"] : ["idle Repeat"], engine.Plays);
        }
    }

    /// <summary>
    /// A figure with a staff painted in hand (#11370: the orc shaman's swung back over his shoulder in the shared run) holds
    /// that arm from when it is first drawn, through its rest and its move, eases it out over a strike's short fade so the
    /// strike swings it, back in over its crossfade, and lets it go when it dies; a robed one (the liches, npc-458) eases the
    /// same way with its arm sent beside its cloth each step.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_held_arm_holds_through_rest_and_move_and_eases_out_for_a_strike_and_death(bool robed)
    {
        Recorder engine = Recorder.Create();
        using EnemySplatCrowd crowd = new(new(() => engine.Service));
        Quaternion grip = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .5F);
        SplatSkirtRig? skirt = null;
        if (robed)
        {
            skirt = SplatCrowdTests.Skirt(out JointPose[] rest);
            engine.Pose = rest;
        }
        EnemySplatFigure figure = new("creature-021", new Appearance(new AppearanceHandle(1), static () => { }),
            "mage-idle", "run", "attack-melee", "attack-melee-2", "attack-cast", "attack-bow", "hurt", "death", .25F, 1F, Skirt: skirt)
        { Held = [new(3, grip, .6F), new(4, grip, 1F)] };
        JointOverride[]? Show(ActorActivityKind kind, uint sequence, float seconds, bool defeated = false)
        {
            int before = engine.Poses.Count;
            crowd.Advance(seconds);
            crowd.Show(9, 9, figure, new ActorActivity(kind, sequence, 1, 0, 0, 0), defeated);
            crowd.Publishing();
            crowd.Settle();
            return engine.Poses.Count == before ? null : [.. engine.Poses[^1].Where(joint => joint.Space != PoseSpace.Model)];
        }

        JointOverride[] first = Show(ActorActivityKind.Idle, 0, 0)!;
        Assert.Equal([3U, 4U], first.Select(joint => joint.Joint));
        Assert.Equal([.6F, 1F], first.Select(joint => joint.Weight));
        Assert.All(first, joint => Assert.Equal(grip, joint.Rotation));
        if (robed) Assert.Equal([.6F, 1F], Show(ActorActivityKind.Move, 0, .1F)!.Select(joint => joint.Weight));
        else Assert.Null(Show(ActorActivityKind.Move, 0, .1F));
        Assert.Equal(.5F, Show(ActorActivityKind.Strike, 1, .06F)![1].Weight, 3);
        Assert.Empty(Show(ActorActivityKind.Strike, 1, .1F)!);
        Assert.Equal(.5F, Show(ActorActivityKind.Idle, 0, .125F)![1].Weight, 3);
        Assert.Equal(1F, Show(ActorActivityKind.Idle, 0, .2F)![1].Weight, 3);
        Assert.Empty(Show(ActorActivityKind.Dead, 0, .01F, defeated: true)!);
    }

    /// <summary>
    /// Den #11475: a hurt figure with a hit rig rests through its flinch while its body turns away from the
    /// blow over its clip, added on its joints in the model's space, and the turns ease out to nothing; one without a rig
    /// plays its hurt clip.
    /// </summary>
    [Fact]
    public void A_spring_flinch_rests_and_turns_the_body_away_from_the_blow_until_it_eases_out()
    {
        Recorder engine = Recorder.Create();
        engine.Pose = [Placed(Vector3.Zero)];
        using EnemySplatCrowd crowd = new(new(() => engine.Service)) { Hits = Hits };
        EnemySplatFigure bare = new("creature-007", new Appearance(new AppearanceHandle(1), static () => { }),
            "idle", "run", "attack", "attack-2", "cast", "bow", "hurt", "death", .25F, 1F);
        EnemySplatFigure figure = bare with { HitRig = SplatHitReactionTests.Rig() };
        JointOverride[]? Show(EnemySplatFigure shown, ActorActivityKind kind, uint sequence, float seconds)
        {
            int before = engine.Poses.Count;
            crowd.Advance(seconds);
            crowd.Show(9, 9, shown, new ActorActivity(kind, sequence, 1, 0, 0, 0), defeated: false);
            crowd.Publishing();
            crowd.Settle();
            return engine.Poses.Count == before ? null : engine.Poses[^1];
        }

        Assert.Null(Show(figure, ActorActivityKind.Idle, 0, 0));
        // Struck from straight in front: the body tips back, about its left-right axis, its top furthest.
        crowd.Hurt(9, new Vector3(0, 1, 3), null);
        JointOverride[] turned = Show(figure, ActorActivityKind.Flinch, 1, .1F)!;
        Assert.Equal(["idle Repeat"], engine.Plays);
        Assert.NotEmpty(turned);
        Assert.All(turned, joint => Assert.True(joint is { Space: PoseSpace.Model, Additive: true }));
        Vector3 top = Vector3.Transform(Vector3.UnitY, turned[^1].Rotation);
        Assert.True(top.Z < -.05F && MathF.Abs(top.X) < 1e-3F, $"{top}");
        for (int frame = 0; frame < 60 && Show(figure, ActorActivityKind.Idle, 0, .1F) is { Length: > 0 }; frame++) { }
        Assert.Empty(engine.Poses[^1]);
        Assert.Null(Show(figure, ActorActivityKind.Idle, 0, .1F));

        crowd.Hurt(10, new Vector3(0, 1, 3), null);
        crowd.Show(10, 10, bare, new ActorActivity(ActorActivityKind.Idle, 0, 1, 0, 0, 0), defeated: false);
        crowd.Publishing();
        crowd.Settle();
        crowd.Hurt(10, new Vector3(0, 1, 3), null);
        crowd.Show(10, 10, bare, new ActorActivity(ActorActivityKind.Flinch, 1, 1, 0, 0, 0), defeated: false);
        crowd.Publishing();
        crowd.Settle();
        Assert.Equal("hurt Once", engine.Plays[^1]);
    }

    /// <summary>
    /// The Engine reads back the pose it drew for the last snapshot. An enemy moved since (staged, or carried by an origin
    /// commit) is hit, sighted and searched as a corpse where it lies now (#11612), and once drawn there its body is taken
    /// as drawn.
    /// </summary>
    [Fact]
    public void An_enemy_moved_since_it_was_drawn_is_hit_where_it_stands_now()
    {
        Recorder engine = Recorder.Create();
        Vector3 feet = new(2F, 10F, 0F);
        using EnemySplatCrowd crowd = new(new(() => engine.Service), standing: actor => actor == 9 ? feet : null);
        EnemySplatFigure figure = new EnemySplatFigure("creature-007", new Appearance(new AppearanceHandle(1), static () => { }),
            "idle", "run", "attack", "attack-2", "cast", "bow", "hurt", "death", .25F, 1F)
        {
            HitBody = [new(0, "hips", new Vector3(0F, .1F, 0F), Quaternion.Identity, new Vector3(.2F, .2F, .2F))],
        };
        void Draw(bool dead)
        {
            crowd.Show(9, 9, figure, new ActorActivity(dead ? ActorActivityKind.Dead : ActorActivityKind.Idle, 0, 1, 0, 0, 0), dead);
            crowd.Publishing();
            crowd.Settle();
        }
        Draw(dead: false);
        // Drawn with its hips 1 m above its feet.
        engine.Pose = [Placed(feet + Vector3.UnitY)];
        Assert.Equal(new Vector3(2F, 11.1F, 0F), crowd.Posed(9)!.Core);

        // Moved 3 m along and 500 m down before the Engine draws it again: its body goes with it.
        feet = new(5F, -490F, 0F);
        Assert.Equal(new Vector3(5F, -488.9F, 0F), crowd.Posed(9)!.Core);

        // Dead and drawn where it now lies, its body is taken as drawn.
        Draw(dead: true);
        engine.Pose = [Placed(feet + new Vector3(0F, .2F, 0F))];
        Assert.Equal(.3F, crowd.Posed(9)!.Core.Y - feet.Y, 3);
    }

    internal static SplatHitTuning Hits { get; } = new(.35F, 2.2F, .35F, .45F, .5F, 1.6F);

    private static JointPose Placed(Vector3 at)
    {
        Transform placed = new(at, Quaternion.Identity, Vector3.One);
        return new(placed, placed);
    }

    /// <summary>
    /// A figure whose skin lives (#13458: the fire atronach) flares as it strikes and settles after, goes out once it is dead,
    /// and is told so only while that changes; one that was dead before it was first drawn is out from the start.
    /// </summary>
    [Fact]
    public void A_living_skin_flares_with_a_blow_settles_and_goes_out_with_its_wearer()
    {
        Recorder engine = Recorder.Create();
        using EnemySplatCrowd crowd = new(new(() => engine.Service));
        EnemySplatFigure figure = new("creature-035", new Appearance(new AppearanceHandle(1), static () => { }),
            "idle", "walk", "attack", "attack", "attack", "attack", "hurt", "death", .25F, 1F) { Living = new(.5F, 1F, 2F) };
        Vector4 Told(ulong id, ActorActivityKind kind, float seconds, bool dead = false)
        {
            crowd.Show(id, (long)id, figure, new ActorActivity(kind, 1, 1, 0, 0, 0), dead);
            crowd.Publishing();
            crowd.Advance(seconds);
            crowd.Settle();
            return engine.Parameters[^1];
        }

        float phase = Told(1, ActorActivityKind.Idle, 0).W;
        Assert.Equal(new Vector4(0, 0, 0, phase), engine.Parameters[^1]);
        Told(1, ActorActivityKind.Idle, 1);
        Assert.Single(engine.Parameters);
        Assert.Equal(new Vector4(.5F, 0, 0, phase), Told(1, ActorActivityKind.Strike, .25F));
        Assert.Equal(new Vector4(1, 0, 0, phase), Told(1, ActorActivityKind.Strike, 9));
        Assert.Equal(new Vector4(.5F, 0, 0, phase), Told(1, ActorActivityKind.Idle, .5F));
        Assert.Equal(new Vector4(0, .5F, 0, phase), Told(1, ActorActivityKind.Flinch, .25F) with { X = 0 });
        Assert.Equal(new Vector4(0, 0, .5F, phase), Told(1, ActorActivityKind.Dead, 1, dead: true));
        Assert.Equal(new Vector4(0, 0, 1, phase), Told(1, ActorActivityKind.Dead, 9, dead: true));

        Vector4 found = Told(2, ActorActivityKind.Dead, 0, dead: true);
        Assert.Equal(1F, found.Z);
        Assert.NotEqual(phase, found.W);
    }

    public class Recorder : DispatchProxy
    {
        /// <summary>Each value a figure's material was told.</summary>
        internal List<Vector4> Parameters { get; } = [];
        internal List<string> Plays { get; } = [];
        internal List<AnimationPlaybackRequest> Requests { get; } = [];
        /// <summary>The clip, speed and starting point of the last playback asked for.</summary>
        internal (string Clip, float Speed, float From) Last => (Requests[^1].Clip, Requests[^1].Speed, Requests[^1].NormalizedTime);
        internal List<JointOverride[]> Poses { get; } = [];
        /// <summary>Each group tint asked for, as group and weight.</summary>
        internal List<(byte Group, float Weight)> Tints { get; } = [];
        internal IAnimationService Service { get; private set; } = null!;
        internal JointPose[] Pose { get; set; } = [];

        internal static Recorder Create()
        {
            IAnimationService service = Create<IAnimationService, Recorder>();
            Recorder recorder = (Recorder)(object)service;
            recorder.Service = service;
            return recorder;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case nameof(IAnimationService.CreateInstance):
                    return new AnimationInstance(new AnimationInstanceHandle(1), static () => { });
                case nameof(IAnimationService.SetPlayback):
                    AnimationPlaybackRequest play = (AnimationPlaybackRequest)args![0]!;
                    Plays.Add($"{play.Clip} {play.LoopMode}");
                    Requests.Add(play);
                    return null;
                case nameof(IAnimationService.SetSplatGroupTint):
                    SplatGroupTintRequest tint = (SplatGroupTintRequest)args![0]!;
                    Tints.Add((tint.Group, tint.Weight));
                    return null;
                case nameof(IAnimationService.SetInstanceParameter):
                    Parameters.Add(((InstanceParameterRequest)args![0]!).Value);
                    return null;
                case nameof(IAnimationService.ReplaceInstance):
                    return new AnimationInstance(new AnimationInstanceHandle(2), static () => { });
                case nameof(IAnimationService.SetPose):
                    Poses.Add(((AnimationPoseRequest)args![0]!).Overrides.ToArray());
                    return null;
                case nameof(IAnimationService.SampleJointPose):
                    return new ReadOnlyMemory<JointPose>(Pose);
                case nameof(IAnimationService.ReadJointPose):
                    return new AnimationJointPoseResult(Pose, ReadOnlyMemory<IkChainReach>.Empty, default, 0, Pose.Length > 0);
                default:
                    throw new NotSupportedException(method?.Name);
            }
        }
    }
}
