using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.World;

namespace WorldRpg.Kit.Presentation;

/// <summary>
/// Draws enemies as skinned splat (or billboard-card / core) figures in place of their classic directional sprites,
/// driving idle, move, melee/staff/bow/cast attacks, hurt reactions and death playback from each enemy's activity.
/// </summary>
public interface IEnemySplatCrowd
{
    /// <summary>
    /// The appearance object <paramref name="id"/> shows in the snapshot being built for enemy <paramref name="actor"/>,
    /// with the scale it draws at, or null when it should draw its classic sprite or corpse instead: the character of its look (<paramref name="lookId"/>), or
    /// with no look the one its art binds to its classic <paramref name="mobileId"/> and <paramref name="gender"/>, playing
    /// the clip of its <paramref name="activity"/>.
    /// </summary>
    EnemySplatDrawn? Show(ulong id, long actor, int? mobileId, string? gender, string? lookId, ActorActivity activity, bool defeated, Color? tint, string? liveryKey);

    /// <summary>Before the snapshot is published: releases animation instances for enemies not in the snapshot.</summary>
    void Publishing();

    /// <summary>After the snapshot is accepted: updates clip playback and cloth skirts/cloaks.</summary>
    void Settle();

    /// <summary>Counts drawn time toward the next settle's cloth skirt/cloak simulation.</summary>
    void Advance(float seconds);

    /// <summary>
    /// Enemy <paramref name="actor"/> was killed by a blow from <paramref name="from"/> (where its killer stood, in the
    /// world), so its body is knocked away from there as it falls. A death with no such blow falls back from where it faced.
    /// </summary>
    void Struck(long actor, Vector3 from);

    /// <summary>
    /// Enemy <paramref name="actor"/> lost health to a blow dealt from <paramref name="from"/> (where its dealer stood, in the
    /// world), which met it at <paramref name="bone"/> (none: not known), so its body reacts from that side.
    /// </summary>
    void Hurt(long actor, Vector3 from, string? bone);
}

/// <summary>An enemy's splat figure as drawn: its appearance, and the uniform scale its body draws at in the world.</summary>
public readonly record struct EnemySplatDrawn(Appearance Appearance, float Scale);

/// <summary>
/// One box of a splat figure's hit body, on the joint it moves with (<paramref name="Joint"/>, its ReadJoints index,
/// named <paramref name="Bone"/>): its centre, turn and half extents in the joint's frame, in the body's own units.
/// </summary>
public readonly record struct SplatHitBox(uint Joint, string Bone, Vector3 Centre, Quaternion Rotation, Vector3 HalfExtents);

/// <summary>
/// One joint of an arm a figure holds as painted while it rests and moves (a staff painted in hand stays upright instead of
/// swinging with the clip): the local rotation it holds (its <paramref name="Joint"/>, a ReadJoints index), mixed in by
/// <paramref name="Weight"/>, 0 to 1.
/// </summary>
public readonly record struct SplatHeldJoint(uint Joint, Quaternion Rotation, float Weight);

/// <summary>
/// How a body lay when it came to rest: each of its joints' placement in its own model space, by joint name, so it is
/// drawn there again without falling again.
/// </summary>
public sealed record SplatLay(IReadOnlyList<SplatLaidJoint> Joints);

/// <summary>One joint of a <see cref="SplatLay"/>: where it lies and how it is turned in the body's model space.</summary>
public readonly record struct SplatLaidJoint(string Joint, Vector3 Translation, Quaternion Rotation);

/// <summary>
/// What lets a crowd's dead fall as ragdolls: the Engine's Dynamics, the collision they fall onto (none while there is no
/// site), how they fall, how many steps a second they simulate, and how long one may fall before it is laid where it is.
/// </summary>
public sealed record SplatFalls(Func<IDynamicsService> Dynamics, Func<SpatialSession?> Collision, SplatRagdollTuning Tuning,
    int StepsPerSecond, float LongestFallSeconds, Action<string>? Refused = null);

/// <summary>
/// A skinned splat enemy figure, its bound combat clip names, the uniform scale its body draws at, the boxes on its
/// joints it is hit by (none: it is hit as its actor's box), the room its body takes at rest, its joints' names, and the
/// ragdoll it falls as when it dies (none: it plays its death clip).
/// </summary>
public sealed record EnemySplatFigure(
    string Name,
    Appearance Appearance,
    string IdleClip,
    string MoveClip,
    string AttackClip,
    string AlternateAttackClip,
    string CastClip,
    string BowClip,
    string HurtClip,
    string DeathClip,
    float CrossfadeSeconds,
    float MoveRate,
    SplatSkirtRig? Skirt = null,
    float Scale = 1F,
    IReadOnlyList<SplatHitBox>? HitBody = null,
    IReadOnlyList<string>? JointNames = null,
    SplatRagdollRig? Ragdoll = null)
{
    /// <summary>A flyer's rest on the floor; its idle when it has none.</summary>
    public string? PerchClip { get; init; }
    /// <summary>A flyer rising off the floor, played once; its move when it has none.</summary>
    public string? TakeOffClip { get; init; }
    /// <summary>A flyer sinking to the floor, played once; its move when it has none.</summary>
    public string? LandClip { get; init; }
    /// <summary>A stationed figure looking round at one who has come near, played once; its idle when it has none.</summary>
    public string? LookClip { get; init; }
    /// <summary>Where its attack clip coils and makes contact, which its strikes play to their beats by; none: it plays at its own pace.</summary>
    public StrikeClip? AttackStrike { get; init; }
    /// <summary>Its alternate attack clip's shape, as <see cref="AttackStrike"/>.</summary>
    public StrikeClip? AlternateAttackStrike { get; init; }
    /// <summary>The arm it holds as painted over its idle and move clips, eased out while it strikes, flinches or dies; none: the clips move every arm.</summary>
    public IReadOnlyList<SplatHeldJoint>? Held { get; init; }
    /// <summary>
    /// The clip ids its body binds, by clip name, for a clip forced by name (<see cref="EnemySplatCrowd.OverrideClip"/>): a
    /// fitted body binds its clips under ids, not names. None: it plays its live states only.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Clips { get; init; }
    /// <summary>The joints a blow bends over its rest as it flinches (<see cref="EnemySplatCrowd.Hits"/>); none: it plays its hurt clip.</summary>
    public SplatHitRig? HitRig { get; init; }
    /// <summary>What it covers while the crowd is modest (<see cref="EnemySplatCrowd.Modest"/>); none: it draws as baked either way.</summary>
    public SplatModesty? Modesty { get; init; }
    /// <summary>Whether it dies by its death clip though it has a ragdoll, and lies as that leaves it: a beast on four legs, which a ragdoll folds.</summary>
    public bool FallsByClip { get; init; }
    /// <summary>How fast its living skin follows what it does; none: its skin is only painted.</summary>
    public LivingSkinPace? Living { get; init; }
}

/// <summary>
/// Manages per-instance animation playback and cloth skirt/cloak physics for live and defeated splat enemies, and poses
/// each one's hit body where its skeleton was drawn. With <paramref name="falls"/>, a figure with a ragdoll falls as one
/// when it dies, in one Dynamics world on the site's collision, onto the floor, stairs and the other dead; once its bodies
/// sleep (or it has fallen as long as it may) it is laid as it lies (<see cref="Lay"/>) and the ragdoll let go. A body laid
/// before, as a save keeps it (<see cref="Lie"/>), is drawn so at once, without falling again. While the crowd is
/// <see cref="Modest"/>, each figure with a <see cref="EnemySplatFigure.Modesty"/> is drawn covered, from the snapshot that
/// first shows it, and one already shown is covered or bared again at the next snapshot after the switch changes.
/// </summary>
/// <param name="objects">What the session's crowds share, so that an object passes from one of them to another.</param>
/// <param name="standing">Where an actor's feet are now, which its drawn body moves with (<see cref="Posed"/>); null for one not standing anywhere.</param>
public sealed class EnemySplatCrowd(SplatObjects objects, SplatFalls? falls = null, Func<long, Vector3?>? standing = null) : IDisposable, IPosedActorBodies
{
    private readonly Dictionary<ulong, EnemyInstance> shown = [];
    private readonly HashSet<ulong> seen = [];
    // The figure each enemy actor showed in the last snapshot, and its body as posed there, read once an update.
    private readonly Dictionary<long, ulong> drawnAs = [];
    private readonly Dictionary<long, PosedActorBody?> posed = [];
    // How each dead enemy lies, kept past its instance so a save keeps it; and the lays a save gave that are not yet drawn.
    private readonly Dictionary<long, SplatLay> laid = [];
    /// <summary>Where each enemy's killing blow came from, until its body falls.</summary>
    private readonly Dictionary<long, Vector3> blows = [];
    private DynamicsWorld? world;
    private float fallSeconds;
    private static readonly Transform Unplaced = new(System.Numerics.Vector3.Zero, System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One);
    private float seconds;
    private bool disposed;

    /// <summary>
    /// Optional forced clip name (for developer animation review), played by the id each figure binds it under; a figure
    /// without it keeps its idle. Null plays live enemy states.
    /// </summary>
    public string? OverrideClip { get; set; }

    /// <summary>
    /// How a hurt figure's body springs away from a blow over its rest (<see cref="EnemySplatFigure.HitRig"/>); none: a
    /// flinch plays its hurt clip.
    /// </summary>
    public SplatHitTuning? Hits { get; init; }

    /// <summary>
    /// How far either side of 1 each figure's rest clip plays, drawn from its actor: figures at rest together keep apart, so
    /// a blink in the clip never falls in step.
    /// </summary>
    public float RestJitter { get; init; }

    /// <summary>How many enemies the last settled snapshot drew as splats.</summary>
    public int Count => shown.Count;

    /// <summary>The figures drawn by at least one enemy in the last published snapshot.</summary>
    public IEnumerable<EnemySplatFigure> DrawnFigures => shown.Values.Select(enemy => enemy.Figure).Distinct();

    /// <summary>Whether figures with something to cover are drawn covered (<see cref="EnemySplatFigure.Modesty"/>).</summary>
    public bool Modest { get; set; }

    public void Advance(float elapsed)
    {
        if (!float.IsFinite(elapsed) || elapsed < 0)
            throw new ArgumentOutOfRangeException(nameof(elapsed), elapsed, "Drawn time advances by 0 or more seconds.");
        seconds += elapsed;
    }

    public EnemySplatDrawn? Show(ulong id, long actor, EnemySplatFigure figure, ActorActivity activity, bool defeated)
    {
        if (disposed) return null;
        seen.Add(id);
        if (!shown.TryGetValue(id, out EnemyInstance? entry) || entry.Actor != actor)
        {
            AnimationInstance taken = objects.Take(id, figure.Appearance, Leave);
            shown[id] = entry = new(actor, figure, taken);
        }
        else if (entry.Figure != figure)
        {
            entry.Ragdoll?.Dispose();
            entry.Ragdoll = null;
            entry.Rest?.Dispose();
            entry.Rest = null;
            entry.Instance = objects.Change(id, figure.Appearance);
            entry.Figure = figure;
            entry.PlayedClip = null;
            entry.PlayedSequence = 0;
            entry.Skirt = null;
            entry.Lying = false;
            entry.HoldSent = -1F;
            // The new instance draws as baked.
            entry.Covered = false;
            entry.Living = null;
        }
        Cover(entry);
        drawnAs[actor] = id;
        entry.Standing = standing?.Invoke(actor);
        entry.Dead = defeated;
        (string wantedClip, bool loop, float speed, uint seq) = SelectPlayback(figure, actor, activity, defeated);
        entry.WantedClip = wantedClip;
        entry.WantedLoop = loop;
        entry.WantedSpeed = speed;
        entry.WantedSequence = seq;
        entry.WantedStrike = Strike(figure, wantedClip, activity, defeated);
        entry.Rests = loop && wantedClip == figure.IdleClip && activity.Kind != ActorActivityKind.Move;
        entry.Strikes = activity.Kind is ActorActivityKind.Strike or ActorActivityKind.Shoot or ActorActivityKind.Cast;
        entry.Flinches = activity.Kind == ActorActivityKind.Flinch;
        return new(figure.Appearance, figure.Scale);
    }

    public void Publishing()
    {
        if (disposed) return;
        List<Exception>? failures = null;
        foreach (ulong id in shown.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            Leave(id);
            Release(id, ref failures);
        }
        foreach (long actor in blows.Keys.Where(actor => !drawnAs.ContainsKey(actor)).ToArray()) blows.Remove(actor);
        seen.Clear();
        posed.Clear();
        if (failures is { Count: > 0 }) throw new AggregateException(failures);
    }

    /// <summary>The enemy who showed as an object does so no longer. One leaving the scene mid-fall is laid as it was last drawn.</summary>
    private void Leave(ulong id)
    {
        if (!shown.Remove(id, out EnemyInstance? entry)) return;
        if (entry.Ragdoll is not null) LayDown(entry);
        entry.Rest?.Dispose();
        if (drawnAs.GetValueOrDefault(entry.Actor) == id) drawnAs.Remove(entry.Actor);
    }

    /// <summary>Tints the figure's covered groups to its skin while the crowd is modest, and clears them while it is not, where that changed.</summary>
    private void Cover(EnemyInstance entry)
    {
        if (entry.Figure.Modesty is not { } modesty || entry.Covered == Modest) return;
        foreach (byte group in modesty.Groups)
            Engine.SetSplatGroupTint(new(entry.Instance, group, modesty.Skin, Modest ? 1F : 0F));
        entry.Covered = Modest;
    }

    /// <summary>Where the blow that killed <paramref name="actor"/> came from, for its fall (<see cref="IEnemySplatCrowd.Struck"/>).</summary>
    public void Struck(long actor, Vector3 from) => blows[actor] = from;

    /// <summary>
    /// A blow that hurt <paramref name="actor"/> from <paramref name="from"/>, met at <paramref name="bone"/>
    /// (<see cref="IEnemySplatCrowd.Hurt"/>): where it was last drawn, its body is kicked away from there, harder at that
    /// bone. One not drawn, dead, or without a hit rig takes no reaction.
    /// </summary>
    public void Hurt(long actor, Vector3 from, string? bone)
    {
        if (disposed || Hits is not { } tuning || !drawnAs.TryGetValue(actor, out ulong id) || !shown.TryGetValue(id, out EnemyInstance? entry)
            || entry.Dead || entry.Figure.HitRig is not { } rig) return;
        AnimationJointPoseResult pose = Engine.ReadJointPose(entry.Instance);
        if (!pose.Reported || pose.Joints.Length == 0) return;
        JointPose root = pose.Joints.Span[0];
        // The model's turn in the world, which takes the way from its root to the dealer into its own space.
        Quaternion toModel = Quaternion.Inverse(root.World.Rotation * Quaternion.Inverse(root.Model.Rotation));
        Vector3 toward = Vector3.Transform(from - root.World.Translation, toModel);
        toward.Y = 0;
        if (toward.LengthSquared() < 1e-6F) return;
        int at = bone is null || entry.Figure.JointNames is not { } names ? -1 : names.ToList().IndexOf(bone);
        uint? met = at >= 0 ? (uint)at : null;
        (entry.Springs ??= new SplatHitSprings(rig)).Kick(-toward, met, tuning);
    }

    public void Settle()
    {
        if (disposed) return;
        posed.Clear();
        float elapsed = seconds;
        seconds = 0;
        foreach (EnemyInstance entry in shown.Values)
        {
            // The snapshot just accepted is the one the Engine reads back next.
            entry.Stood = entry.Standing;
            // A creature whose strike or flinch falls back to its rest clip plays that clip once, then must loop it again.
            bool changed = entry.PlayedClip != entry.WantedClip || entry.PlayedLoop != entry.WantedLoop
                || (!entry.WantedLoop && entry.PlayedSequence != entry.WantedSequence);
            if (!changed)
            {
                Beat(entry, elapsed);
                continue;
            }
            bool fades = entry.PlayedClip is not null;
            float fade = fades ? (entry.WantedLoop ? entry.Figure.CrossfadeSeconds : MathF.Min(entry.Figure.CrossfadeSeconds, .12F)) : 0F;
            // A rest starts at its actor's own point and pace, as does any loop first shown; other clips start where they begin.
            float phase = entry.WantedLoop && (entry.Rests || !fades) ? Draw(entry.Actor, "phase") % 10000 / 10000F : 0F;
            float rate = entry.Rests ? 1F + RestJitter * (Draw(entry.Actor, "rate") % 10001 / 5000F - 1F) : 1F;
            Engine.SetPlayback(new(entry.Instance, AnimationPlaybackKind.Play, entry.WantedClip,
                entry.WantedLoop ? AnimationLoopMode.Repeat : AnimationLoopMode.Once,
                entry.WantedStrike is { } strike ? strike.Speed(0) : entry.WantedSpeed * rate, 1F, !fades || !entry.WantedLoop, fade, fades, phase));
            entry.PlayedClip = entry.WantedClip;
            entry.PlayedLoop = entry.WantedLoop;
            entry.PlayedSequence = entry.WantedSequence;
            entry.Strike = entry.WantedStrike;
            entry.StrikeSeconds = 0d;
            entry.StrikeBeat = 0;
        }
        Enliven(elapsed);
        Hold(elapsed);
        Spring(elapsed);
        DriveSkirts(elapsed);
        Pose();
        Fall(elapsed);
    }

    /// <summary>Tells each living skin how far its wearer's blows, hurts and death have taken it, where that changed.</summary>
    private void Enliven(float elapsed)
    {
        foreach (EnemyInstance entry in shown.Values)
        {
            if (entry.Figure.Living is not { } pace) continue;
            bool first = entry.Living is null;
            LivingSkinState living = entry.Living ??= new(Draw(entry.Actor, "skin") % 10000 / 100F);
            Vector4 before = living.Value;
            if (first && entry.Dead) living.GoOut();
            else living.Advance(elapsed, entry.Strikes, entry.Flinches, entry.Dead, pace);
            if (first || living.Value != before) Engine.SetInstanceParameter(new(entry.Instance, living.Value));
        }
    }

    /// <summary>
    /// Plays a strike on to its next beat once its time has come: the clip goes on from where that beat begins in it, at
    /// that beat's speed, so its contact comes as the blow lands however the drawn time falls.
    /// </summary>
    private void Beat(EnemyInstance entry, float elapsed)
    {
        if (entry.Strike is not { } strike) return;
        entry.StrikeSeconds += elapsed;
        int beat = strike.BeatAt(entry.StrikeSeconds);
        if (beat == entry.StrikeBeat || beat == 4) return;
        entry.StrikeBeat = beat;
        Engine.SetPlayback(new(entry.Instance, AnimationPlaybackKind.Play, entry.PlayedClip!, AnimationLoopMode.Once,
            strike.Speed(beat), 1F, true, 0F, false, strike.ClipAt(entry.StrikeSeconds)));
    }

    /// <summary>A strike's playback when its figure plays one of its shaped attack clips to beats the activity carries; none otherwise.</summary>
    private static StrikePlayback? Strike(EnemySplatFigure figure, string clip, ActorActivity activity, bool defeated)
    {
        if (defeated || activity.Kind != ActorActivityKind.Strike || activity.Beats is not { } beats) return null;
        StrikeClip? shape = clip == figure.AttackClip ? figure.AttackStrike : clip == figure.AlternateAttackClip ? figure.AlternateAttackStrike : null;
        return shape is { } made ? new StrikePlayback(beats, made) : null;
    }

    /// <summary>How the enemy's body lies now that it has come to rest, or null while it lives, falls or has never been laid.</summary>
    public SplatLay? Lay(long actor) => laid.GetValueOrDefault(actor);

    /// <summary>Lays the dead enemy's body as <paramref name="lay"/> keeps it, without falling, from when it is next drawn.</summary>
    public void Lie(long actor, SplatLay lay)
    {
        laid[actor] = lay;
        if (drawnAs.TryGetValue(actor, out ulong id) && shown.TryGetValue(id, out EnemyInstance? entry)) entry.Lying = false;
    }

    /// <summary>Forgets how the enemy's body lay: it is gone, or no longer drawn as a splat.</summary>
    public void Forget(long actor) => laid.Remove(actor);

    /// <summary>
    /// Lays every falling body as it was last drawn and lets the Dynamics world go: the site it fell in is leaving, or its
    /// origin moved under it.
    /// </summary>
    public void LetGo()
    {
        foreach (EnemyInstance entry in shown.Values.Where(entry => entry.Ragdoll is not null)) LayDown(entry);
        foreach (EnemyInstance entry in shown.Values)
        {
            entry.Rest?.Dispose();
            entry.Rest = null;
        }
        world?.Dispose();
        world = null;
    }

    /// <summary>
    /// The dead: one laid before is drawn as it lay; one that falls by its clip is laid as that left it; one with a ragdoll and none yet, posed by the Engine since it died, falls
    /// as one from where it stood; while any falls, each body lying stands in the world as it lies, for it to land on; then
    /// the world steps, and each fallen body at rest, or fallen as long as it may, is laid.
    /// </summary>
    private void Fall(float elapsed)
    {
        foreach (EnemyInstance entry in shown.Values)
        {
            if (!entry.Dead || entry.Lying) continue;
            if (laid.TryGetValue(entry.Actor, out SplatLay? lay))
            {
                Draw(entry, lay);
                continue;
            }
            if (entry.Figure.FallsByClip)
            {
                entry.Dying += elapsed;
                if (falls is not null && entry.Dying >= falls.LongestFallSeconds) LayDown(entry);
                continue;
            }
            // A ragdoll takes the pose the Engine drew for the instance, so it falls once the Engine has drawn one.
            if (falls is null || entry.Figure.Ragdoll is not { } rig || entry.Ragdoll is not null
                || falls.Collision() is not { } collision || !Engine.ReadJointPose(entry.Instance).Reported) continue;
            if (world is null)
            {
                world = falls.Dynamics().CreateWorld(new DynamicsWorldConfig(new Vector3(0, -9.81F, 0)));
                falls.Dynamics().BindWorldCollision(new(world, collision));
            }
            try
            {
                entry.Ragdoll = falls.Dynamics().CreateRagdoll(new(world, entry.Instance, rig.Bones.ToArray(), rig.Links.ToArray(), DeadGroup, DeadGroup,
                    falls.Tuning.Friction, 0, falls.Tuning.LinearDamping, falls.Tuning.AngularDamping, 1));
                entry.Fell = fallSeconds;
                entry.Damped = falls.Tuning.JointDampingSeconds > 0 && rig.Drives.Any(drive => drive.Damping > 0);
                if (entry.Damped) falls.Dynamics().SetRagdollDrive(new(entry.Ragdoll, rig.Drives.ToArray(), DynamicsRagdollRoot.Simulated));
                PushBack(entry.Ragdoll, entry.Instance, rig, blows.Remove(entry.Actor, out Vector3 from) ? from : null);
            }
            catch (EngineCallException refused)
            {
                // Nothing is lost: the body lies as it was last drawn, said once.
                falls.Refused?.Invoke($"{entry.Figure.Name} could not fall as a ragdoll, so it lies as it was drawn: {refused.Message}");
                LayDown(entry);
            }
        }
        if (world is null || falls is null || !shown.Values.Any(entry => entry.Ragdoll is not null)) return;
        foreach (EnemyInstance entry in shown.Values)
            if (entry.Lying && entry.Rest is null && !entry.RestRefused && entry.Figure.Ragdoll is { } rest) Stand(entry, rest, world);
        fallSeconds += elapsed;
        if (elapsed > 0 && falls.Collision() is { } site)
        {
            uint steps = (uint)Math.Max(1, MathF.Ceiling(elapsed * falls.StepsPerSecond));
            falls.Dynamics().BindWorldCollision(new(world, site));
            falls.Dynamics().Step(new(world, elapsed / steps, steps, ReadOnlyMemory<DynamicsAction>.Empty));
        }
        foreach (EnemyInstance entry in shown.Values)
        {
            if (entry.Ragdoll is not { } ragdoll) continue;
            // A driven body never sleeps, so the damping lets go once the fall is over and the body comes to rest limp.
            if (entry.Damped && fallSeconds - entry.Fell >= falls.Tuning.JointDampingSeconds)
            {
                falls.Dynamics().SetRagdollDrive(new(ragdoll, ReadOnlyMemory<DynamicsRagdollLinkDrive>.Empty, DynamicsRagdollRoot.Simulated));
                entry.Damped = false;
            }
            if (falls.Dynamics().ReadRagdoll(ragdoll).Resting || fallSeconds - entry.Fell >= falls.LongestFallSeconds) LayDown(entry);
        }
    }

    /// <summary>
    /// Knocks a body just fallen limp away from the blow that killed it, from <paramref name="struckFrom"/> (where its killer
    /// stood), or back from where it faced when nothing struck it: every bone takes its share of the blow at its middle
    /// (<see cref="SplatRagdollTuning.KnockImpulse"/>), throwing the whole body off and turning it over about its centre of mass, and its upper
    /// body, the highest of its bones another hangs from as it stood, is pushed on besides
    /// (<see cref="SplatRagdollTuning.DeathImpulse"/>), so it topples over its feet and lies down rather than folding onto its knees.
    /// </summary>
    private void PushBack(DynamicsRagdoll ragdoll, AnimationInstance instance, SplatRagdollRig rig, Vector3? struckFrom)
    {
        if (falls is null || (falls.Tuning.Push <= 0 && falls.Tuning.Knock <= 0 && falls.Tuning.Lift <= 0 && falls.Tuning.Tip <= 0)) return;
        AnimationJointPoseResult pose = Engine.ReadJointPose(instance);
        if (!pose.Reported || pose.Joints.Length == 0) return;
        ReadOnlySpan<JointPose> joints = pose.Joints.Span;
        Vector3 back = Away(joints[0], struckFrom);
        if (back.LengthSquared() < 1e-6F) return;
        // The body's centre of mass as it stands, its bones each weighed at its middle.
        List<int> posed = [];
        float kilograms = 0;
        Vector3 centre = Vector3.Zero;
        for (int bone = 0; bone < rig.Bones.Count; bone++)
        {
            DynamicsRagdollBone body = rig.Bones[bone];
            if (body.Joint >= joints.Length || (body.EndJoint != DynamicsRagdollBone.NoEndJoint && body.EndJoint >= joints.Length)) continue;
            posed.Add(bone);
            kilograms += body.Mass;
            centre += Middle(body, joints) * body.Mass;
        }
        if (kilograms <= 0) return;
        centre /= kilograms;
        int upper = -1;
        foreach (int bone in posed)
        {
            DynamicsRagdollBone body = rig.Bones[bone];
            Vector3 middle = Middle(body, joints);
            if (falls.Tuning.Knock > 0 || falls.Tuning.Lift > 0 || falls.Tuning.Tip > 0)
                falls.Dynamics().ApplyRagdollImpulse(new(ragdoll, (uint)bone, middle, falls.Tuning.KnockImpulse(body.Mass, back, middle - centre)));
            if (body.EndJoint == DynamicsRagdollBone.NoEndJoint) continue;
            if (upper < 0 || joints[(int)body.Joint].World.Translation.Y > joints[(int)rig.Bones[upper].Joint].World.Translation.Y) upper = bone;
        }
        if (upper < 0 || falls.Tuning.Push <= 0) return;
        falls.Dynamics().ApplyRagdollImpulse(new(ragdoll, (uint)upper, joints[(int)rig.Bones[upper].Joint].World.Translation,
            falls.Tuning.DeathImpulse(rig.Bones[upper].Mass, back)));
    }

    /// <summary>
    /// The level way a body falls from its root: away from where the blow came from, or with none, or one struck from
    /// right above or below it, back from where it faced (the figure faces +Z in its own model, and its root's world and
    /// model turns give where that points in the world).
    /// </summary>
    private static Vector3 Away(JointPose root, Vector3? struckFrom)
    {
        if (struckFrom is Vector3 from)
        {
            Vector3 away = root.World.Translation - from;
            away.Y = 0;
            if (away.LengthSquared() >= 1e-6F) return away;
        }
        Vector3 facing = Vector3.Transform(Vector3.UnitZ, root.World.Rotation * Quaternion.Inverse(root.Model.Rotation));
        return -new Vector3(facing.X, 0, facing.Z);
    }

    /// <summary>Where a bone's body is middled as the figure stands: halfway to its end joint, or half its length up its +Y.</summary>
    private static Vector3 Middle(DynamicsRagdollBone bone, ReadOnlySpan<JointPose> joints)
    {
        Transform from = joints[(int)bone.Joint].World;
        return bone.EndJoint == DynamicsRagdollBone.NoEndJoint
            ? from.Translation + Vector3.Transform(new Vector3(0, bone.Length / 2F, 0), from.Rotation)
            : (from.Translation + joints[(int)bone.EndJoint].World.Translation) / 2F;
    }

    /// <summary>Lays a falling body as it was last drawn and lets its ragdoll go.</summary>
    private void LayDown(EnemyInstance entry)
    {
        AnimationJointPoseResult pose = Engine.ReadJointPose(entry.Instance);
        IReadOnlyList<string>? names = entry.Figure.JointNames;
        if (pose.Reported && names is not null && pose.Joints.Length == names.Count)
        {
            ReadOnlySpan<JointPose> joints = pose.Joints.Span;
            SplatLaidJoint[] lay = new SplatLaidJoint[joints.Length];
            for (int joint = 0; joint < joints.Length; joint++)
                lay[joint] = new SplatLaidJoint(names[joint], joints[joint].Model.Translation, joints[joint].Model.Rotation);
            laid[entry.Actor] = new SplatLay(lay);
        }
        entry.Ragdoll?.Dispose();
        entry.Ragdoll = null;
        if (laid.TryGetValue(entry.Actor, out SplatLay? kept)) Draw(entry, kept);
    }

    /// <summary>
    /// Stands a lying body in the fall world as its rig, every bone following the pose it is held in, so a body falling
    /// after it lands on it rather than through it. It stands only while something falls, and goes with the world.
    /// </summary>
    private void Stand(EnemyInstance entry, SplatRagdollRig rig, DynamicsWorld fall)
    {
        if (falls is null || !Engine.ReadJointPose(entry.Instance).Reported) return;
        try
        {
            entry.Rest = falls.Dynamics().CreateRagdoll(new(fall, entry.Instance, rig.Bones.Select(bone => bone.FollowingPose()).ToArray(),
                rig.Links.ToArray(), DeadGroup, DeadGroup, falls.Tuning.Friction, 0, falls.Tuning.LinearDamping, falls.Tuning.AngularDamping, 0));
        }
        catch (EngineCallException refused)
        {
            // Nothing is lost but a landing on it: what falls on it falls through, said once.
            entry.RestRefused = true;
            falls.Refused?.Invoke($"{entry.Figure.Name} lying cannot be landed on: {refused.Message}");
        }
    }

    /// <summary>Holds every joint the lay names where it lay, in the body's model space.</summary>
    private void Draw(EnemyInstance entry, SplatLay lay)
    {
        IReadOnlyList<string>? names = entry.Figure.JointNames;
        if (names is null) return;
        Dictionary<string, int> index = names.Select((name, at) => (name, at)).ToDictionary(pair => pair.name, pair => pair.at, StringComparer.Ordinal);
        JointOverride[] held = [.. lay.Joints.Where(joint => index.ContainsKey(joint.Joint))
            .Select(joint => JointOverride.Place((uint)index[joint.Joint], PoseSpace.Model, joint.Translation, joint.Rotation, 1F))];
        Engine.SetPose(new(entry.Instance, ReadOnlyMemory<TwoBoneIk>.Empty, held));
        entry.Lying = true;
    }

    /// <summary>The collision group the dead fall in: they meet the site and one another, nothing else.</summary>
    private const uint DeadGroup = 1u << 4;

    /// <summary>A number drawn from <paramref name="actor"/> for <paramref name="what"/>, the same in every run.</summary>
    private static ulong Draw(long actor, string what) => StableHash.Mixed($"splat-rest/{what}/{actor}");

    /// <summary>
    /// The clip an activity plays: a rest loops, and a one-shot plays once for each of its sequences, until its activity
    /// returns to the rest and the rest's clip fades in.
    /// </summary>
    private (string Clip, bool Loop, float Speed, uint Sequence) SelectPlayback(EnemySplatFigure figure, long actor, ActorActivity activity, bool defeated)
    {
        if (!string.IsNullOrEmpty(OverrideClip))
        {
            if (figure.Clips is null || !figure.Clips.TryGetValue(OverrideClip, out string? forced)) return (figure.IdleClip, true, 1F, 1);
            bool loopOverride = OverrideClip is "idle" or "combat-idle" or "mage-idle" or "walk" or "gentle" or "run";
            return (forced, loopOverride, forced == figure.MoveClip ? figure.MoveRate : 1F, 1);
        }
        if (defeated || activity.Kind == ActorActivityKind.Dead) return (figure.DeathClip, false, 1.1F, 1);
        uint sequence = activity.Sequence;
        return activity.Kind switch
        {
            ActorActivityKind.Move => (figure.MoveClip, true, figure.MoveRate, 0),
            ActorActivityKind.Strike => ((actor + activity.Blow) % 2 == 0 ? figure.AttackClip : figure.AlternateAttackClip, false, 1.85F, sequence),
            ActorActivityKind.Shoot => (figure.BowClip, false, 1.5F, sequence),
            ActorActivityKind.Cast => (figure.CastClip, false, 1.6F, sequence),
            // A figure that springs rests through its flinch, the spring over its rest; one without a hit rig plays its hurt clip.
            ActorActivityKind.Flinch => Hits is not null && figure.HitRig is not null ? (figure.IdleClip, true, 1F, 0)
                : (figure.HurtClip, false, 1.7F, sequence),
            ActorActivityKind.Perch => (figure.PerchClip ?? figure.IdleClip, true, 1F, 0),
            ActorActivityKind.TakeOff => (figure.TakeOffClip ?? figure.MoveClip, false, 1F, sequence),
            ActorActivityKind.Land => (figure.LandClip ?? figure.MoveClip, false, 1F, sequence),
            ActorActivityKind.Notice => figure.LookClip is { } look ? (look, false, 1F, sequence) : (figure.IdleClip, true, 1F, 0),
            _ => (figure.IdleClip, true, 1F, 0),
        };
    }

    /// <summary>
    /// The enemy's hit body where the Engine last drew its skeleton: each box on its joint, scaled as the joint draws, moved
    /// as far as the enemy has moved since that draw. Null for an enemy not drawn as a splat, one whose figure has no hit
    /// body, or one not yet posed.
    /// </summary>
    public PosedActorBody? Posed(long actor)
    {
        if (disposed || !drawnAs.TryGetValue(actor, out ulong id) || !shown.TryGetValue(id, out EnemyInstance? entry)
            || entry.Figure.HitBody is not { Count: > 0 } boxes) return null;
        if (!posed.TryGetValue(actor, out PosedActorBody? drawn))
        {
            AnimationJointPoseResult pose = Engine.ReadJointPose(entry.Instance);
            posed[actor] = drawn = pose.Reported ? Pose(boxes, pose.Joints.Span) : null;
        }
        return drawn is not null && entry.Stood is Vector3 stood && standing?.Invoke(actor) is Vector3 now ? drawn.Moved(now - stood) : drawn;
    }

    /// <summary>Whether the enemy was drawn as a splat figure in the last snapshot.</summary>
    public bool Drawn(long actor) => !disposed && drawnAs.ContainsKey(actor);

    /// <summary>The boxes placed on the joints of a drawn pose, and the world box that holds them.</summary>
    public static PosedActorBody Pose(IReadOnlyList<SplatHitBox> boxes, ReadOnlySpan<JointPose> joints)
    {
        PosedBodyPart[] parts = new PosedBodyPart[boxes.Count];
        Vector3 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
        for (int index = 0; index < boxes.Count; index++)
        {
            SplatHitBox box = boxes[index];
            if (box.Joint >= joints.Length)
                throw new InvalidOperationException($"Hit box {index} sits on joint {box.Joint} ({box.Bone}), past the {joints.Length} joints drawn.");
            Transform joint = joints[(int)box.Joint].World;
            Vector3 scale = Vector3.Abs(joint.Scale);
            SpatialPose at = SpatialPose.Of(joint).Then(new SpatialPose(box.Centre * joint.Scale, box.Rotation));
            Vector3 half = box.HalfExtents * scale;
            parts[index] = new PosedBodyPart((uint)index + 1, box.Bone, SpatialShape.Box(half, Vector3.Zero), at);
            (Vector3 low, Vector3 high) = PosedActorBody.Bounds(parts[index]);
            minimum = Vector3.Min(minimum, low);
            maximum = Vector3.Max(maximum, high);
        }
        return new PosedActorBody(parts, minimum, maximum);
    }

    /// <summary>
    /// Eases each figure's held arm in while it rests or moves and out while it plays anything else, over its crossfade (a
    /// figure first drawn holds it at once, and the dead let it go at once); a figure without cloth is posed by it when it
    /// changes (<see cref="Pose"/>), and one with cloth takes it with its cloth's overrides each step, so it eases the same way.
    /// </summary>
    private void Hold(float elapsed)
    {
        foreach (EnemyInstance entry in shown.Values)
        {
            if (entry.Figure.Held is not { Count: > 0 }) continue;
            bool holds = !entry.Dead && (entry.PlayedClip == entry.Figure.IdleClip || entry.PlayedClip == entry.Figure.MoveClip);
            float fade = holds ? entry.Figure.CrossfadeSeconds : MathF.Min(entry.Figure.CrossfadeSeconds, .12F);
            entry.Hold = entry.Dead || entry.HoldSent < 0 || fade <= 0 ? (holds ? 1F : 0F)
                : Math.Clamp(entry.Hold + (holds ? elapsed : -elapsed) / fade, 0F, 1F);
            if (entry.Hold == entry.HoldSent) continue;
            entry.HoldSent = entry.Hold;
            entry.Posing = true;
        }
    }

    /// <summary>
    /// Lets each figure's hit springs run on by <paramref name="elapsed"/>: posed while they move, once more as they come to
    /// rest, and stopped, the pose let go, when it dies.
    /// </summary>
    private void Spring(float elapsed)
    {
        foreach (EnemyInstance entry in shown.Values)
        {
            if (entry.Springs is not { } springs || Hits is not { } tuning) continue;
            if (entry.Dead)
            {
                entry.Springs = null;
                entry.Posing = true;
                continue;
            }
            if (!springs.Moving) continue;
            springs.Step(elapsed, tuning);
            entry.Posing = true;
        }
    }

    /// <summary>Poses each figure without cloth whose held arm or hit springs changed, not one held as it lies.</summary>
    private void Pose()
    {
        foreach (EnemyInstance entry in shown.Values)
        {
            if (!entry.Posing || entry.Figure.Skirt is not null || entry.Lying) continue;
            entry.Posing = false;
            Engine.SetPose(new(entry.Instance, ReadOnlyMemory<TwoBoneIk>.Empty, (JointOverride[])[.. Held(entry), .. Turns(entry)]));
        }
    }

    /// <summary>The figure's hit springs' turns over its clip; none while they rest.</summary>
    private static JointOverride[] Turns(EnemyInstance entry) => entry.Springs is { Moving: true } springs ? springs.Overrides() : [];

    /// <summary>The figure's held arm as overrides, mixed in as far as it is eased in.</summary>
    private static JointOverride[] Held(EnemyInstance entry) => entry.Hold <= 0 || entry.Figure.Held is not { } held ? []
        : [.. held.Select(joint => JointOverride.LocalRotation(joint.Joint, joint.Rotation, joint.Weight * entry.Hold))];

    private void DriveSkirts(float elapsed)
    {
        List<(EnemyInstance Entry, JointPose[] Pose)> driven = [];
        foreach (EnemyInstance entry in shown.Values)
        {
            if (entry.Figure.Skirt is not { } skirt) continue;
            if (entry.PlayedClip == entry.Figure.DeathClip)
            {
                // Release cloth joint overrides on death so supine robes follow the animated skeleton instead of spiking upward.
                if (entry.Skirt is not null)
                {
                    entry.Skirt = null;
                    Engine.SetPose(new(entry.Instance, ReadOnlyMemory<TwoBoneIk>.Empty, ReadOnlyMemory<JointOverride>.Empty));
                }
                continue;
            }
            if (entry.Skirt is not null && elapsed == 0) continue;
            entry.Skirt ??= skirt.Sheet();
            driven.Add((entry, Engine.SampleJointPose(AnimationPoseSampleRequest.OfCurrentPlayback(entry.Instance, Unplaced, applyPoseControls: false)).ToArray()));
        }
        JointOverride[][] placed = new JointOverride[driven.Count][];
        if (driven.Count > 1) Parallel.For(0, driven.Count, index => placed[index] = driven[index].Entry.Skirt!.Step(elapsed, driven[index].Pose));
        else if (driven.Count == 1) placed[0] = driven[0].Entry.Skirt!.Step(elapsed, driven[0].Pose);
        for (int index = 0; index < driven.Count; index++)
        {
            driven[index].Entry.Posing = false;
            Engine.SetPose(new(driven[index].Entry.Instance, ReadOnlyMemory<TwoBoneIk>.Empty,
                (JointOverride[])[.. placed[index], .. Held(driven[index].Entry), .. Turns(driven[index].Entry)]));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        List<Exception>? failures = null;
        foreach ((ulong id, EnemyInstance entry) in shown)
        {
            entry.Ragdoll?.Dispose();
            entry.Rest?.Dispose();
            Release(id, ref failures);
        }
        shown.Clear();
        drawnAs.Clear();
        posed.Clear();
        world?.Dispose();
        world = null;
        if (failures is { Count: > 0 }) throw new AggregateException(failures);
    }

    private IAnimationService Engine => objects.Engine;

    private void Release(ulong id, ref List<Exception>? failures)
    {
        try { objects.Release(id); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
    }

    private sealed class EnemyInstance(long actor, EnemySplatFigure figure, AnimationInstance instance)
    {
        internal EnemySplatFigure Figure { get; set; } = figure;
        internal AnimationInstance Instance { get; set; } = instance;
        internal string WantedClip { get; set; } = string.Empty;
        internal bool WantedLoop { get; set; }
        internal float WantedSpeed { get; set; } = 1F;
        internal uint WantedSequence { get; set; }
        internal StrikePlayback? WantedStrike { get; set; }
        /// <summary>Whether its wanted clip is its rest, looping while it stays where it is.</summary>
        internal bool Rests { get; set; }
        /// <summary>The strike its clip plays to, how long it has played, and the beat it plays now; none when it plays no strike.</summary>
        internal StrikePlayback? Strike { get; set; }
        internal double StrikeSeconds { get; set; }
        internal int StrikeBeat { get; set; }
        internal string? PlayedClip { get; set; }
        internal bool PlayedLoop { get; set; }
        internal uint PlayedSequence { get; set; }
        internal SplatSkirtSheet? Skirt { get; set; }
        internal LivingSkinState? Living { get; set; }
        internal bool Strikes { get; set; }
        internal bool Flinches { get; set; }
        /// <summary>How far its held arm is eased in, 0 to 1, and how far it was when last posed by it (below 0: never).</summary>
        internal float Hold { get; set; }
        internal float HoldSent { get; set; } = -1F;
        internal long Actor { get; } = actor;
        /// <summary>Where its actor stood in the snapshot being built, and in the one the Engine last drew.</summary>
        internal Vector3? Standing { get; set; }
        internal Vector3? Stood { get; set; }
        /// <summary>Whether the actor it draws is dead.</summary>
        internal bool Dead { get; set; }
        internal DynamicsRagdoll? Ragdoll { get; set; }
        /// <summary>Its rig standing in the fall world as it lies, while anything falls.</summary>
        internal DynamicsRagdoll? Rest { get; set; }
        /// <summary>Whether the Engine refused to stand it, so it is not asked again.</summary>
        internal bool RestRefused { get; set; }
        /// <summary>When its fall began, on the crowd's fall clock.</summary>
        internal float Fell { get; set; }
        // Seconds since it died, for one that falls by its clip.
        internal float Dying { get; set; }
        /// <summary>Whether its falling ragdoll's links are still damped by their drives.</summary>
        internal bool Damped { get; set; }
        /// <summary>Whether it is drawn as it lies, held by pose overrides.</summary>
        internal bool Lying { get; set; }
        /// <summary>Its hit springs, once a blow has kicked it.</summary>
        internal SplatHitSprings? Springs { get; set; }
        /// <summary>Whether its held arm or hit springs changed since it was last posed.</summary>
        internal bool Posing { get; set; }
        /// <summary>Whether its instance draws its modesty's groups covered.</summary>
        internal bool Covered { get; set; }
    }
}
