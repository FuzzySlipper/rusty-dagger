using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.FirstPerson;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>
/// The 3D first-person weapon of one drawing (its family, its item's look and its metal): clip-led arms (Engine <see cref="FirstPersonArms.Lead"/>) that loop the
/// family's idle clip at rest and play an attack's clip fitted to the rules' timing, with the look riding the main
/// hand where the clip holds it (<see cref="FirstPersonArms.Ride"/>). It draws only: the rules' attack clock delivers the
/// hit, and the clip's strike mark lands with it as the windup ends. The clips play on world time
/// (<see cref="Step"/>), so a held world holds them too. A bow rides the off hand instead, bent as far as the string is
/// drawn, with its arrow on the string from the draw to the release.
/// </summary>
/// <remarks>
/// The clips are baked as their own camera saw them, with the eye at the model's origin, so the arms are placed with
/// their right upper arm at the definition's shoulder, where the clips' sits from the eye. The off hand rests below and
/// behind the view, as Daggerfall draws one weapon hand, unless the family holds its look in both hands or the strike
/// moves it. <see cref="DaggerfallViewmodelStyle.HeldRetro"/> samples the clips at a sprite's cadence and holds the
/// sample for the frame, so the hit shows the strike mark, and draws the set's retro arms (their colour map alone,
/// small and unfiltered): the classic look without redrawing the weapon. The developer workbench plays a
/// strike at any speed or shows it paused at a moment.
/// </remarks>
internal sealed class DaggerfallHeldViewmodel : IDisposable
{
    // The longest the retro style's chain waits for the hand: about one classic frame.
    private const float RetroChainSeconds = .1F;

    // How long the off hand takes to leave its shield carry for a cast's clip, and to return.
    private const float CarryEase = .12F;

    // Where a hand that holds nothing is sent (the left's place; the right's mirrors it): below the view and beside the
    // body, so its arm is never drawn in view.
    private static readonly Vector3 HandAway = new(-.25F, -.8F, .05F);

    private readonly DaggerfallHeldArt art;
    private readonly DaggerfallHeldFamily family;
    private readonly DaggerfallHeldItem? item;
    // The clips made for this item's own handle, by the shared clip each takes the place of.
    private readonly Dictionary<string, string> ownClips = [];
    private readonly bool retro;
    private readonly IEngineContext engine;
    private readonly FirstPersonArms arms;
    // What moves the arms off their clip: the mount's level turn about the eye, and a blow's jolt.
    private Vector3 level;
    private Vector3 jolt;
    // The arms' model for sampling where a clip puts the off hand, which the arms don't publish.
    private readonly RenderResource armsPose;
    private readonly RenderResource? model;
    // The shield on the off arm and its model: its appearance, drawn on the off hand's joint by the Engine, and where it sits.
    private readonly RenderResource? shieldModel;
    private readonly Appearance? shieldLook;
    private readonly DaggerfallHeldSeat? shieldSeat;
    private bool shieldAttached;
    // A bow: how it is carried, its arrow's model and appearance, the instance that bends it, and its draw clip.
    private readonly DaggerfallHeldBow? bow;
    private readonly RenderResource? arrowModel;
    private readonly Appearance? arrowLook;
    private readonly AnimationInstance? bowPose;
    private readonly AnimationLayerSet bowLayers = new();
    private readonly uint bowDraw;
    private readonly float bowDrawSeconds;
    private bool bowAttached;
    // An enchanted look's lightning and outline; null on a plain one.
    private readonly HeldArcs? arcs;
    // The look's joint they ride, for a look part of which swings free, and whether they have been bound to it.
    private readonly string? arcsJoint;
    private bool arcsAttached;
    // How this drawing raises its guard; how far up the rules' guard is, from 0 to 1, null with none, and whether it is
    // coming down; and the seconds it has been all the way up, which its hold plays on.
    private readonly DaggerfallHeldGuard? guard;
    private float? guarding;
    private bool lowering;
    private float guarded;
    // The guard's clips fade in this fast (seconds): any slower and the arms would lag behind the guard that counts.
    private const float GuardFade = .05F;
    // Seconds into the parry playing, a perfect guard's cut across; null with none.
    private float? parrying;
    private readonly Appearance look;
    // Every mesh drawn here, which the view's light tints.
    private readonly List<DaggerfallHeldLitLook> litLooks = [];
    // The model's chain, for an item that has one, and the world seconds it has not yet been stepped.
    private readonly HeldChain? chain;
    private float chainSeconds;
    // The clip frame last drawn, and whether the hand has moved to it since the chain last stepped.
    private ArmClipFrame drawn;
    private bool handMoved;
    // The strike playing: its action, timing, one classic frame, and how far into it (seconds); null at rest.
    private (string Action, PhaseTiming Timing, float Frame, float Seconds)? strike;
    // How fast the strike plays (the workbench plays it slower or holds it still); 1 in play.
    private float rate = 1;
    // World seconds at rest, which the idle loop plays on, and one classic idle frame.
    private double idle;
    private float idleFrame;
    // Whether these arms have yet to be led since taking over from others, which they don't fade in from.
    private bool takingOver;
    // World seconds since the arms were last led.
    private float since;
    // Whether the charged power attack is held, and for how long, which a looping hold plays on.
    private bool holding;
    private float held;
    // The shortest phase a clip is fitted to: a power attack's charge is all windup.
    private const float MinimumPhase = .001F;
    // The bow's draw clip by name, and how long a loosed string takes to snap back.
    private const string BowDrawClip = "draw";
    private const float StringSnap = .04F;

    internal DaggerfallHeldViewmodel(IEngineContext engine, DaggerfallHeldArt art, DaggerfallHeldDrawing drawing, DaggerfallDyeTint? metal, DaggerfallDyeTint? shieldMetal, DaggerfallViewmodelStyle style, ulong weaponObject, ulong armsObject, ulong shieldObject, ulong arrowObject, ulong arcsObject, ulong sparksObject, ulong rimObject)
    {
        this.art = art;
        Drawing = drawing;
        family = art.Document.Families[drawing.Family];
        item = drawing.Item is int template ? art.Document.Items[template] : null;
        retro = style == DaggerfallViewmodelStyle.HeldRetro;
        WeaponObject = weaponObject;
        this.engine = engine;
        DaggerfallHeldArmSet armSet = art.ArmSet(drawing.Arms);
        string armsPath = retro ? armSet.RetroModel : armSet.Model;
        using (ContentReference armsModel = art.Container.OpenReference(armsPath))
        {
            arms = new FirstPersonArms(engine.Animation, engine.Content, art.Document.Arms, art.Document.Rig, armsObject, armsModel);
            armsPose = engine.Animation.OpenAnimatedMeshFromContent(new(armsModel));
        }
        try
        {
            if (drawing.Item is int held)
                foreach (string shared in arms.Clips.Where(clip => arms.Clips.Contains(DaggerfallHeldFit.Clip(clip, held))))
                    ownClips.Add(shared, DaggerfallHeldFit.Clip(shared, held));
            string[] missing = [.. new[] { family.Idle.Clip }.Concat(family.Strikes.Values.Select(clip => clip.Clip))
                .Concat(family.Guard?.Parry is { } own ? [own.Clip] : []).Where(clip => !arms.Clips.Contains(clip))];
            if (missing.Length > 0)
                throw new InvalidDataException($"{DaggerfallHeldArt.DocumentPath}: families.{drawing.Family} names clips the arms lack: {string.Join(", ", missing)}. Rebuild {DaggerfallHeldArt.ContainerName} with authoring/tools/fp-arms/build.sh.");
            if ((item?.Model ?? family.Look.Model) is { } path)
            {
                using ContentReference lookModel = art.Container.OpenReference(path);
                model = engine.Animation.OpenAnimatedMeshFromContent(new(lookModel));
                try
                {
                    look = engine.Animation.CreateAnimatedMeshAppearance(new(model));
                    litLooks.Add(new(engine, look, art.SlotTints(path, metal)));
                    if (item?.Chain is { } hanging) chain = new HeldChain(engine, hanging, model, look, weaponObject);
                }
                catch { look?.Dispose(); model.Dispose(); throw; }
            }
            else
            {
                // A look with no model yet keeps its object, never shown, so its place is still published.
                look = engine.Graphics.CreatePrimitive(new(PrimitiveGeometry.Cube, false, new Color(1F, 1F, 1F, 1F)));
            }
        }
        catch { armsPose.Dispose(); arms.Dispose(); throw; }
        litLooks.Add(new(engine, arms.Fact(false).Appearance, art.SlotTints(armsPath, null)));
        ShieldObject = shieldObject;
        ArrowObject = arrowObject;
        bow = family.Bow;
        if (bow is not null)
        {
            AnimationClipInfo[] clips = engine.Animation.ReadClips(model!).ToArray();
            int draw = Array.FindIndex(clips, clip => clip.Id == BowDrawClip);
            if (draw < 0) throw new InvalidDataException($"{DaggerfallHeldArt.DocumentPath}: items.{drawing.Item}.model has no '{BowDrawClip}' clip.");
            bowDraw = (uint)draw;
            bowDrawSeconds = (float)clips[draw].DurationSeconds;
            using ContentReference arrowContent = art.Container.OpenReference(bow.Arrow);
            arrowModel = engine.Animation.OpenAnimatedMeshFromContent(new(arrowContent));
            arrowLook = engine.Animation.CreateAnimatedMeshAppearance(new(arrowModel));
            litLooks.Add(new(engine, arrowLook, art.SlotTints(bow.Arrow, null)));
            bowPose = engine.Animation.CreateInstance(new(look, weaponObject));
        }
        if (drawing.Enchanted && art.Document.Enchant is { } enchant && (item?.Model ?? family.Look.Model) is { } drawn && art.Lightning(drawn) is { } lightning)
        {
            using ContentReference shader = art.Container.OpenReference(enchant.Shader);
            arcs = new HeldArcs(engine, shader, lightning.Shape, retro ? enchant.Retro : enchant.Held, arcsObject, sparksObject, rimObject);
            arcsJoint = lightning.Joint;
        }
        guard = family.Guard;
        if (drawing.Shield is int shield && art.Document.Shield is { } shields)
        {
            guard = shields.Guard;
            DaggerfallHeldShieldItem carried = shields.Items[shield];
            shieldSeat = carried.Seat ?? shields.Seat;
            using ContentReference shieldContent = art.Container.OpenReference(carried.Model);
            shieldModel = engine.Animation.OpenAnimatedMeshFromContent(new(shieldContent));
            shieldLook = engine.Animation.CreateAnimatedMeshAppearance(new(shieldModel));
            litLooks.Add(new(engine, shieldLook, art.SlotTints(carried.Model, shieldMetal)));
        }
    }

    /// <summary>What this weapon is drawn as: its family, its item's look and its metal.</summary>
    internal DaggerfallHeldDrawing Drawing { get; }

    /// <summary>The published object the arms are drawn on.</summary>
    internal ulong ArmsObject => arms.Object;

    /// <summary>The published object a shield is drawn on.</summary>
    internal ulong ShieldObject { get; }

    /// <summary>The published object a bow's arrow is drawn on.</summary>
    internal ulong ArrowObject { get; }

    /// <summary>The published object the weapon's look is drawn on.</summary>
    internal ulong WeaponObject { get; }

    /// <summary>What the arms are sampling: the clip, its time and phase, and any clip fading out under it.</summary>
    internal ArmClipReading Clip => arms.Clip;

    /// <summary>The action whose clip the arms play now; null while they rest.</summary>
    internal string? Playing => strike?.Action;

    /// <summary>Whether the arms are in a strike, a held charge or a guard, or fading back from one, which another set of arms would cut short.</summary>
    internal bool Moving => strike is not null || holding || guarding is not null || parrying is not null || arms.Clip.From is not null;

    /// <summary>World seconds into the idle loop.</summary>
    internal double IdleSeconds => idle;

    /// <summary>Takes over from <paramref name="earlier"/> at rest: the same moment of the idle loop, led by it at once, so the arms hold their pose.</summary>
    internal void TakeOver(DaggerfallHeldViewmodel earlier)
    {
        idle = earlier.idle;
        takingOver = true;
    }

    /// <summary>Where the off hand's palm is drawn (camera space) while a cast has yet to let its spell go; null otherwise.</summary>
    internal Vector3? CastPalm()
    {
        if (strike is not { Action: DaggerfallAttackIds.Cast } cast || cast.Seconds >= cast.Timing.Windup + cast.Timing.Commit) return null;
        HandRig hand = arms.Hand(true);
        ReadOnlySpan<JointPose> joints = engine.Animation.SampleModelJointPose(
            AnimationModelPoseSampleRequest.OfClip(armsPose, drawn.Clip, drawn.Time, new(Vector3.Zero, Quaternion.Identity, Vector3.One))).Span;
        Vector3 palm = (joints[(int)hand.Wrist].Model.Translation + joints[(int)hand.Middle[0]].Model.Translation) / 2;
        Transform placed = arms.Fact(true).Transform;
        return placed.Translation + Vector3.Transform(palm * placed.Scale, placed.Rotation);
    }

    /// <summary>Draws the arms and all they hold under the view's light. The enchanted look's lightning keeps its own glow.</summary>
    internal void Light(Color level)
    {
        foreach (DaggerfallHeldLitLook lit in litLooks) lit.Light(level);
    }

    /// <summary>Turns the arms about the eye, as the mount's level turn does, so the hands stay on the reins as the view moves.</summary>
    internal void Level(Quaternion turn)
    {
        arms.CarryTurn = turn;
        level = Vector3.Transform(art.Document.Arms.Shoulder, turn) - art.Document.Arms.Shoulder;
        arms.Carry = level + jolt;
    }

    /// <summary>Moves the arms and what they hold from their clip by <paramref name="move"/>, in camera space.</summary>
    internal void Jolt(Vector3 move)
    {
        jolt = move;
        arms.Carry = level + jolt;
    }

    /// <summary>Whether the family has a clip for a classic strike action.</summary>
    internal bool Moves(string action) => action == DaggerfallAttackIds.PowerHold ? family.PowerHold is not null : family.Strikes.ContainsKey(action);

    /// <summary>
    /// Starts an attack's clip to the rules' <paramref name="timing"/>; it fades in over what the arms play now, which is
    /// also how a chained attack cuts the last one's recovery. The family's own hit frame for the attack sets the retro style's cadence.
    /// </summary>
    internal void Attack(string action, DaggerfallAttackTiming timing) =>
        Play(action, new PhaseTiming((float)timing.Windup, MathF.Max((float)timing.Commit, MinimumPhase), MathF.Max((float)timing.Recovery, MinimumPhase)),
            (float)(timing.Windup / family.Hit(action)), 1);

    /// <summary>
    /// Holds the guard as far up as the rules have it, from 0 to 1, for a drawing that has one: its raise and lower clips
    /// are played by that height alone, so the arms are where the guard that counts is, however fast it moves.
    /// </summary>
    internal void Guard(float height, bool falling)
    {
        if (guard is null) return;
        guarding = height > 0 ? height : null;
        lowering = falling;
        if (height < 1) guarded = 0;
    }

    /// <summary>
    /// Cuts the weapon across from its guard, as a perfect one does, for a drawing that has the clip. Its finish shows
    /// whatever the guard does meanwhile; it goes back to the guard only while that is still up.
    /// </summary>
    internal void Parry() { if (guard?.Parry is not null) parrying = 0; }

    /// <summary>Keeps the charged power attack where the family's <c>powerHold</c> says, until the release plays.</summary>
    internal void Hold()
    {
        strike = null;
        parrying = null;
        rate = 1;
        held = 0;
        holding = true;
    }

    /// <summary>
    /// Plays a strike's clip over <paramref name="timing"/> (<paramref name="frame"/> is one classic frame, which the
    /// retro style samples) <paramref name="speed"/> times as fast, or holds it <paramref name="pausedAt"/> seconds in.
    /// </summary>
    internal void Play(string action, PhaseTiming timing, float frame, float speed, float? pausedAt = null)
    {
        holding = false;
        guarding = parrying = null;
        strike = (action, timing, frame, pausedAt ?? 0);
        rate = pausedAt is null ? speed : 0;
    }

    /// <summary>Ends any strike: the arms loop the idle clip, sampled by the retro style once per frame of the family's own idle.</summary>
    internal void Rest() => Rest(family.Idle.FrameSeconds!.Value);

    /// <summary>Ends any strike: the arms loop the idle clip, sampled once per <paramref name="frame"/> seconds by the retro style.</summary>
    internal void Rest(float frame)
    {
        holding = false;
        strike = null;
        rate = 1;
        idleFrame = frame;
    }

    /// <summary>World seconds admitted, on which the clips play and fade.</summary>
    internal void Step(float seconds)
    {
        since += seconds;
        if (holding) held += seconds;
        if (guarding >= 1) guarded += seconds;
        if (parrying is { } cut && guard!.Parry is { } parry)
            parrying = cut + seconds < (guarding is null || lowering ? parry.Finish : parry.Seconds) ? cut + seconds : null;
        if (strike is { } playing) strike = playing with { Seconds = playing.Seconds + seconds * rate };
        else idle += seconds;
        StepChain(seconds);
    }

    /// <summary>Leads the arms by the clip playing now, and adds the look where the main hand holds it and the arms.</summary>
    internal void AppendFacts(List<AppearanceFact> facts, bool shown)
    {
        ArmClipFrame now = Frame();
        if (Fit is not null && ownClips.TryGetValue(now.Clip, out string? own)) now = now with { Clip = own };
        handMoved |= now != drawn;
        drawn = now;
        arms.Lead(takingOver ? now with { Fade = 0 } : now, since);
        takingOver = false;
        since = 0;
        (Vector3 grip, Quaternion turn) = arms.Ride(MainAim());
        // The model's origin is its own grip; the hand holds the look's grip point.
        Vector3 at = grip - Vector3.Transform(OnItem.Grip, turn);
        facts.Add(arms.Fact(shown));
        if (bow is not null)
        {
            facts.Add(BowFact(shown));
            facts.Add(ArrowFact(shown));
        }
        else facts.Add(new AppearanceFact(WeaponObject, false, 0, new Transform(at, turn, Vector3.One), look, shown && model is not null, RenderLayer.Viewmodel));
        if (shieldLook is not null) facts.Add(ShieldFact(shown));
        arcs?.AppendFacts(facts, WeaponObject, shown, strike is { } swing && swing.Seconds <= swing.Timing.Duration);
    }

    // The bow's fact: a child of the arms, its transform local to the off hand's joint.
    private AppearanceFact BowFact(bool shown) => new(WeaponObject, true, arms.Object,
        new Transform(bow!.Seat.At, HeldFrames.Turn(bow.Seat.Turn), new Vector3(bow.Seat.Scale)), look, shown, RenderLayer.Viewmodel);

    // The arrow's fact: a child of the bow, its transform local to the string's joint, drawn while it is on the string.
    private AppearanceFact ArrowFact(bool shown) => new(ArrowObject, true, WeaponObject,
        new Transform(bow!.Nock.At, HeldFrames.Turn(bow.Nock.Turn), new Vector3(bow.ArrowWidth, bow.ArrowWidth, 1) * bow.Nock.Scale), arrowLook!, shown && Nocked, RenderLayer.Viewmodel);

    // Whether an arrow is on the string: from the draw until it leaves as the shot's windup ends.
    private bool Nocked => holding || strike is { Action: DaggerfallAttackIds.ShotDraw }
        || strike is { Action: DaggerfallAttackIds.Shot } shot && shot.Seconds < shot.Timing.Windup;

    // How far the string is drawn, 0 to 1 of a full draw: it comes back with the hand, and snaps home once loosed.
    private float Pulled()
    {
        if (holding) return 1;
        if (strike is not { } playing) return 0;
        if (playing.Action == DaggerfallAttackIds.Shot) return 1 - Math.Clamp((playing.Seconds - playing.Timing.Windup) / StringSnap, 0, 1);
        if (playing.Action != DaggerfallAttackIds.ShotDraw) return 0;
        float pull = Math.Clamp((playing.Seconds / playing.Timing.Duration - bow!.PullFrom) / (1 - bow.PullFrom), 0, 1);
        return pull * pull * (3 - 2 * pull);
    }

    // Once the snapshot is published: seats the bow and its arrow, then bends the bow as far as the string is drawn.
    private void DrawBow()
    {
        if (bowPose is null) return;
        if (!bowAttached)
        {
            // Once: a later snapshot keeps the bindings, and the renderer moves them with the hand from then on.
            engine.Graphics.PublishChanges(new(new[] { BowFact(true), ArrowFact(true) }, ReadOnlyMemory<ulong>.Empty,
                new MeshJointAttachment[] { new(WeaponObject, art.Document.Rig.Off.Hand), new(ArrowObject, bow!.Joint) }));
            engine.Animation.SetPlayback(new(bowPose, AnimationPlaybackKind.Play, BowDrawClip, AnimationLoopMode.Repeat, 1, 1, true, 0, true, 0));
            bowAttached = true;
        }
        bowLayers.Clear();
        bowLayers.Override(bowDraw, Pulled() * item!.Drawn!.Value * bowDrawSeconds, 1);
        engine.Animation.SetLayers(bowLayers.ToRequest(bowPose));
    }

    // The shield's fact: a child of the arms, its transform local to the joint the Engine binds it to.
    private AppearanceFact ShieldFact(bool shown) => new(ShieldObject, true, arms.Object,
        new Transform(shieldSeat!.At, HeldFrames.Turn(shieldSeat.Turn), new Vector3(shieldSeat.Scale)), shieldLook!, shown, RenderLayer.Viewmodel);

    /// <summary>Once the snapshot with <see cref="AppendFacts"/> is published: poses the arms by their clip and aims.</summary>
    internal void Reach()
    {
        arms.Reach(MainAim(), OffAim());
        chain?.Published();
        DrawBow();
        BindArcs();
        if (shieldLook is null || shieldAttached) return;
        // Once: a later snapshot keeps the binding, and the renderer moves the shield with the hand from then on.
        engine.Graphics.PublishChanges(new(new[] { ShieldFact(true) }, ReadOnlyMemory<ulong>.Empty, new MeshJointAttachment[] { new(ShieldObject, art.Document.Rig.Off.Hand) }));
        shieldAttached = true;
    }

    // Once, as a shield is bound: lightning that rides a joint of the look, which the renderer moves with it from then on.
    private void BindArcs()
    {
        if (arcs is null || arcsJoint is null || arcsAttached) return;
        List<AppearanceFact> bound = [];
        arcs.AppendFacts(bound, WeaponObject, true, false);
        engine.Graphics.PublishChanges(new(bound.ToArray(), ReadOnlyMemory<ulong>.Empty, arcs.Objects.Select(child => new MeshJointAttachment(child, arcsJoint)).ToArray()));
        arcsAttached = true;
    }

    public void Dispose()
    {
        try
        {
            chain?.Dispose();
            arcs?.Dispose();
            bowPose?.Dispose();
            arms.Dispose();
        }
        finally
        {
            look.Dispose();
            model?.Dispose();
            shieldLook?.Dispose();
            shieldModel?.Dispose();
            arrowLook?.Dispose();
            arrowModel?.Dispose();
            armsPose.Dispose();
        }
    }

    // Swings the chain. The retro style moves the hand once per classic frame, which would tear a chain stepped between
    // those jumps, so its chain moves with the hand: one step over the seconds since it last moved, through which the
    // Engine carries the jump. A hand that stays still must not hold the chain up, so it also moves at the classic pace.
    private void StepChain(float seconds)
    {
        if (chain is null) return;
        chain.Swing(strike is { } playing && playing.Seconds <= playing.Timing.Duration);
        chainSeconds += seconds;
        if (retro && !handMoved && chainSeconds < RetroChainSeconds)
        {
            chain.Step(0);
            return;
        }
        chain.Step(chainSeconds);
        chainSeconds = 0;
        handMoved = false;
    }

    // The strike's clip where it has got to, or the idle loop at rest and once the strike is over.
    private ArmClipFrame Frame()
    {
        if (holding && family.PowerHold is { } hold)
            return new(hold.Clip, hold.At ?? held / hold.Seconds!.Value % 1);
        if (parrying is { } cut && guard?.Parry is { } parry) return new(parry.Clip, cut / parry.Seconds, Fade: 0);
        if (guarding is { } up && guard is { } stance)
            return lowering ? new(stance.Lower.Clip, 1 - up, Fade: GuardFade)
                : up < 1 ? new(stance.Raise.Clip, up, Fade: GuardFade)
                : new(stance.Hold.Clip, guarded / stance.Hold.Seconds % 1, Fade: GuardFade);
        // A drawn bow waits on its last frame for the hold or release the rules send next, rather than dipping to the idle.
        if (strike is { Action: DaggerfallAttackIds.ShotDraw } draw && draw.Seconds > draw.Timing.Duration)
            return family.Strikes[draw.Action].At(draw.Timing, draw.Timing.Duration);
        if (strike is { } playing && playing.Seconds <= playing.Timing.Duration)
            return family.Strikes[playing.Action].At(playing.Timing, Sampled(playing.Seconds, playing.Frame, playing.Timing.Duration));
        double seconds = retro && idleFrame > 0 ? Math.Floor(idle / idleFrame) * idleFrame : idle;
        return new(family.Idle.Clip, (float)(seconds / family.Idle.Seconds % 1));
    }

    // The moment the clip shows: as it is, or for the retro style the start of the classic frame it is in, so the hit
    // frame shows the strike mark; the first frame shows its middle, as a sprite's first frame already shows the swing
    // begun.
    private float Sampled(float seconds, float frame, float duration)
    {
        if (!retro || frame <= 0) return seconds;
        float start = MathF.Floor(seconds / frame) * frame;
        return MathF.Min(start > 0 ? start : frame / 2, duration);
    }

    // The grip and hold of the hand fitted to the item, on arms that carry the clips it was fitted in: a beast's don't.
    private DaggerfallHeldGrip? Fit => ownClips.Count > 0 ? art.Fit(Drawing.Family, Drawing.Item) : null;

    private DaggerfallHeldGrip OnItem => Fit ?? art.Held(Drawing.Family, Drawing.Item);

    // The main hand rides its clip, holding the look as it was fitted to it, or as the definition says; before the clip has faded in it rises
    // from where an empty hand rests.
    private HandAim MainAim() =>
        new(HeldFrames.Mirror(HandAway), Quaternion.Identity, OnItem.Hold, 0, art.Document.Arms.Pole);

    // The off hand carries a shield in view. Without one it rests out of view, unless the family's look is held in both
    // hands or the strike moves it: then it plays the clip (reach 0).
    private HandAim OffAim() => Drawing.Shield is not null && art.Document.Shield is { Carry: var carry }
        ? new(carry.Grip, Quaternion.Identity, carry.Hold, 0, HeldFrames.Mirror(art.Document.Arms.Pole), HoldMirrored: false, Reach: CarryReach())
        : new(HandAway, Quaternion.Identity, null, 0, HeldFrames.Mirror(art.Document.Arms.Pole), Reach: family.MovesLeft(strike?.Action) ? 0 : 1);

    // How far the off hand keeps to its carry: fully, but for the guard it raises and the cast it throws, which it plays
    // from their clips, easing out and back so the shield doesn't jump.
    private float CarryReach()
    {
        if (guarding is { } up) return 1 - up;
        if (strike is not { Action: DaggerfallAttackIds.Cast } cast) return 1;
        return Math.Clamp(MathF.Max(1 - cast.Seconds / CarryEase, 1 - (cast.Timing.Duration - cast.Seconds) / CarryEase), 0, 1);
    }
}
