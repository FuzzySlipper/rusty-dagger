using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Draws enemies, people and monsters, as their shipped skinned-splat characters (<see cref="DaggerfallSplatEnemies"/>) in place of
/// classic directional sprites, supporting live variant switching (<c>gaussians</c>, <c>core</c>,
/// <c>hybrid</c>: the splats over a skinned base mesh), classic sprite fallback (<c>enemies.splat off</c>),
/// and developer clip inspection. They draw their hybrid bodies where they have one while the tuning's
/// <c>splatPeople.hybrid</c> says so, and their gaussians otherwise or where that body will not open, in the tuning's look for each. Each drawn one is hit
/// by the boxes on its joints where its skeleton was drawn (<see cref="Posed"/>), stood where <paramref name="standing"/> says its actor stands now; a sprite keeps its actor's box. With
/// <paramref name="falls"/>, one with a hit body falls as a ragdoll built on its own skeleton when it dies, and lies as it
/// came to rest, which its corpse saves (<see cref="LaySave"/>, <see cref="Lie"/>); one without, or stated to, plays its death clip. A hurt
/// one with a hit body rests while its body springs away from the side the blow came from, as
/// <paramref name="hitReactions"/> says; one without plays its hurt clip. One that states a modesty is drawn covered
/// while <paramref name="modest"/> (the player's modesty setting) says so, read as each is shown. One drawn for a mobile
/// <paramref name="spectral"/> names (a spectre) is finished in the tuning's spectral look.
/// </summary>
internal sealed class DaggerfallEnemySplatSwitch(
    DaggerfallSplatEnemies? splats,
    DaggerfallAnimations? clips,
    SplatObjects objects,
    Func<IContentService> content,
    Func<IGraphicsService> graphics,
    DaggerfallSplatPeopleTuning tuning,
    float chaseSpeed,
    Func<bool> refreshed,
    Action<string> warn,
    SplatFalls? falls = null,
    Func<long, bool>? rested = null,
    SplatHitTuning? hitReactions = null,
    Func<bool>? modest = null,
    Func<int, bool>? spectral = null,
    Func<long, Vector3?>? standing = null)
    : IEnemySplatCrowd, IPosedActorBodies, IDisposable, IDeveloperEnemySplatCommands
{
    private static readonly Transform Unplaced = new(Vector3.Zero, Quaternion.Identity, Vector3.One);
    private static readonly string[] Variants = ["gaussians", "core", Hybrid];
    private const string Hybrid = "hybrid";

    private readonly Dictionary<(string Id, string Variant), (RenderResource Body, SplatSkirtRig? Skirt, Dictionary<string, string> Clips, SplatHitBox[]? HitBody,
        string[] Joints, ReadOnlyMemory<AnimationJointInfo> Rig, ReadOnlyMemory<JointPose> RestPose, SplatHeldJoint[]? Held,
        Dictionary<string, StrikeClip> Strikes)> bodies = [];
    // The dead's lays a save gave before the crowd that draws them was made.
    private readonly Dictionary<long, SplatLay> lays = [];
    private readonly Dictionary<(string Id, string Variant, string LiveryKey, bool Spectral), (Appearance Appearance, EnemySplatFigure Figure, Color? Tint)> characters = [];
    private readonly Dictionary<string, RenderResource> packs = new(StringComparer.Ordinal);
    private readonly DaggerfallLivingSkins living = new(graphics, content);
    private readonly HashSet<(string Id, string Variant)> broken = [];
    /// <summary>How the enemies' bodies are finished, a hybrid body apart: the tuning's looks until a developer sets another for the run.</summary>
    private DaggerfallSplatLook look = tuning.Look;
    private DaggerfallSplatLook hybridLook = tuning.HybridLook;
    /// <summary>The light the figures take where the player is, put on either look as a character is finished.</summary>
    private readonly DaggerfallSplatLight light = new(tuning.Light);
    /// <summary>How far through their base mesh the splats of a character whose mesh carries the paint draw: the tuning's until a developer sets another for the run.</summary>
    private float paintedMeshBias = tuning.Hybrid!.PaintedMeshBias;
    private EnemySplatCrowd? crowd;
    private bool enabled = splats is not null && clips is not null;
    private string? forcedCharacter;
    private string variant = tuning.Hybrid!.Bodies ? Hybrid : "gaussians";
    private bool yielded;
    private bool letGo;
    private readonly SplatHitTuning hits = hitReactions ?? DaggerfallHitReactionTuning.Default;
    // The bone each enemy's last blow met, until it hurts it or the update is drawn.
    private readonly Dictionary<long, string> met = [];

    public EnemySplatDrawn? Show(ulong id, long actor, int? mobileId, string? gender, string? lookId, ActorActivity activity, bool defeated, Color? tint, string? liveryKey)
    {
        if (yielded || !enabled || !refreshed() || splats is null || clips is null) return null;
        if (lookId is null && mobileId is null) return null;
        // A look draws as its own character or not at all; only an actor without one takes the character its mobile binds.
        string? resolvedId = forcedCharacter ?? lookId ?? splats.Resolve(mobileId!.Value, gender);
        if (resolvedId is null || !splats.Characters.TryGetValue(resolvedId, out DaggerfallSplatEnemy? enemy)) return null;
        // A body that rests draws its classic corpse, the shared corpse or bone pile (#11351).
        if (defeated && rested?.Invoke(actor) == true)
        {
            crowd?.Forget(actor);
            lays.Remove(actor);
            return null;
        }
        // One with no death clip of its own lies as its classic corpse, unless it falls as a ragdoll.
        if (defeated && !enemy.Plays("death") && (falls is null || enemy.HitBody is not { Count: > 0 })) return null;
        string key = tint is { } c ? (liveryKey ?? DaggerfallHeraldry.Hex(c)) : string.Empty;
        bool spectre = mobileId is int mobile && spectral?.Invoke(mobile) == true;
        // A body that will not open (art this machine has not pulled yet) gives way to its gaussians, and they to the classic sprite.
        foreach (string body in new[] { Drawn(enemy), "gaussians" }.Distinct().Where(body => enemy.Bodies.ContainsKey(body) && !broken.Contains((resolvedId, body))))
        {
            try
            {
                EnemySplatFigure figure = Open(splats, resolvedId, body, enemy, key, tint, spectre);
                EnemySplatCrowd drawing = Crowd();
                drawing.Modest = modest?.Invoke() == true;
                return drawing.Show(id, actor, figure, activity, defeated);
            }
            catch (Exception exception)
            {
                broken.Add((resolvedId, body));
                warn($"Splat enemy {resolvedId} ({body}) would not open, so enemies using it draw {(body != "gaussians" && enemy.Bodies.ContainsKey("gaussians") ? "its gaussians" : "their classic sprites")}: {exception.Message}");
            }
        }
        return null;
    }

    public void Publishing() => crowd?.Publishing();

    public PosedActorBody? Posed(long actor) => crowd?.Posed(actor);

    /// <summary>How the dead enemy's body lies, as its corpse saves it, or null while it falls, lives or isn't drawn as a splat.</summary>
    internal DaggerfallCorpseLaySave? LaySave(long actor) => (crowd?.Lay(actor) ?? lays.GetValueOrDefault(actor)) is { } lay
        ? new DaggerfallCorpseLaySave([.. lay.Joints.Select(joint => joint.Joint)],
            [.. lay.Joints.SelectMany(joint => (float[])[joint.Translation.X, joint.Translation.Y, joint.Translation.Z,
                joint.Rotation.X, joint.Rotation.Y, joint.Rotation.Z, joint.Rotation.W])])
        : null;

    /// <summary>Lays the dead enemy's body as its saved corpse kept it, without falling again.</summary>
    internal void Lie(long actor, DaggerfallCorpseLaySave saved)
    {
        SplatLay lay = new([.. saved.Joints.Select((joint, at) => new SplatLaidJoint(joint,
            new Vector3(saved.Places[at * 7], saved.Places[at * 7 + 1], saved.Places[at * 7 + 2]),
            new Quaternion(saved.Places[at * 7 + 3], saved.Places[at * 7 + 4], saved.Places[at * 7 + 5], saved.Places[at * 7 + 6])))]);
        if (crowd is { } made) made.Lie(actor, lay);
        else lays[actor] = lay;
    }

    /// <summary>Lays every falling body where it is: the site is leaving, or its origin moved.</summary>
    internal void LetGoFalls() => crowd?.LetGo();

    private EnemySplatCrowd Crowd()
    {
        if (crowd is not null) return crowd;
        crowd = new(objects, falls, standing) { Hits = hits, RestJitter = tuning.GaitJitter };
        foreach ((long actor, SplatLay lay) in lays) crowd.Lie(actor, lay);
        lays.Clear();
        return crowd;
    }

    /// <summary>Whether the actor was drawn as its splat character in the last snapshot.</summary>
    internal bool DrawsAsCharacter(long actor) => crowd?.Drawn(actor) == true;

    public void Advance(float seconds) => crowd?.Advance(seconds);

    public void Struck(long actor, Vector3 from) => crowd?.Struck(actor, from);

    /// <summary>A blow met enemy <paramref name="actor"/> at <paramref name="bone"/>: its hurt, if it hurts it, reacts there.</summary>
    internal void Met(long actor, string bone) => met[actor] = bone;

    public void Hurt(long actor, Vector3 from, string? bone)
    {
        if (met.Remove(actor, out string? at)) bone ??= at;
        crowd?.Hurt(actor, from, bone);
    }

    public void Settle()
    {
        met.Clear();
        crowd?.Settle();
        if (letGo) LetGo();
    }

    public DebugCommandResult EnemiesSplat(string mode)
    {
        if (mode == "off")
        {
            enabled = false;
            forcedCharacter = null;
            letGo = true;
            return DebugCommandResult.Success("Enemies draw their classic directional sprites.");
        }
        if (Unplayable() is { } refused) return refused;
        letGo = false;
        if (mode is "on" or "own")
        {
            enabled = true;
            forcedCharacter = null;
            return DebugCommandResult.Success($"Enemies draw as their shipped splat characters ({variant}); {crowd?.Count ?? 0} drawn now.");
        }
        if (!splats!.Characters.ContainsKey(mode))
            return DaggerfallDeveloperReplies.Refused($"No splat enemy '{mode}'; available: {string.Join(", ", splats.Characters.Keys.Order(StringComparer.Ordinal))}, on, or off.");
        enabled = true;
        forcedCharacter = mode;
        return DebugCommandResult.Success($"Enemies draw as splat {mode} ({splats.Characters[mode].Name}, {variant}).");
    }

    public DebugCommandResult EnemiesSplatVariant(string requested)
    {
        if (!Variants.Contains(requested, StringComparer.Ordinal))
            return DaggerfallDeveloperReplies.Refused($"enemies.splat-variant takes one of: {string.Join(", ", Variants)}.");
        if (Unplayable() is { } refused) return refused;
        variant = requested;
        letGo = true;
        return DebugCommandResult.Success($"Enemy splat variant set to '{variant}'.");
    }

    public DebugCommandResult EnemiesSplatClip(string clip)
    {
        if (Unplayable() is { } refused) return refused;
        EnemySplatCrowd crowd = Crowd();
        if (clip is "auto" or "off")
        {
            crowd.OverrideClip = null;
            return DebugCommandResult.Success("Splat enemies play their live combat states.");
        }
        if (!splats!.Clips.ContainsKey(clip))
            return DaggerfallDeveloperReplies.Refused($"Unknown enemy clip '{clip}'; available: {string.Join(", ", splats.Clips.Keys.Order(StringComparer.Ordinal))}, or auto.");
        crowd.OverrideClip = clip;
        return DebugCommandResult.Success($"Splat enemies forced to clip '{clip}'; those without it keep their idle (run enemies.splat-clip auto to resume live combat states).");
    }

    public DebugCommandResult EnemiesSplatLook(int grid, double coverage, string palette, double poseRate)
    {
        if (grid is < 0 or > 16 || !(coverage is > 0 and <= 1) || palette is not ("own" or "none") || !(poseRate >= 0) || !double.IsFinite(poseRate)
            || palette == "own" && grid == 0)
            return DaggerfallDeveloperReplies.Refused("enemies.splat-look takes GRID 0 to 16, COVERAGE above 0 to 1, own (needs a grid) or none, and POSERATE 0 or more.");
        Restyle(style => style with { Grid = (uint)grid, Coverage = (float)coverage, OwnPalette = palette == "own", PoseRate = (float)poseRate });
        return DebugCommandResult.Success(grid == 0
            ? $"Splat enemies draw smooth, posed {(poseRate == 0 ? "every frame" : $"{poseRate:0.#} times a second")}."
            : $"Splat enemies draw on a {grid}-pixel grid, coverage {coverage:0.##}, {(palette == "own" ? "own palette" : "own colours")}.");
    }

    public DebugCommandResult EnemiesSplatShadow(string caster)
    {
        if (DaggerfallSplatPeopleTuning.Caster(caster) is not { } shadow)
            return DaggerfallDeveloperReplies.Refused("enemies.splat-shadow takes none, ellipsoids, core or splats.");
        Restyle(style => style with { Shadow = shadow });
        return DebugCommandResult.Success($"Splat enemies cast shadows as {caster}.");
    }

    public DebugCommandResult EnemiesSplatLight(double strength, double wrap)
    {
        if (!(strength is >= 0 and <= 4) || !(wrap is >= 0 and <= 1)) return DaggerfallDeveloperReplies.Refused("enemies.splat-light takes STRENGTH from 0 to 4 and WRAP from 0 to 1.");
        light.Paint = (float)strength;
        Restyle(style => style with { DiffuseWrap = (float)wrap });
        return DebugCommandResult.Success($"Splat enemies take the light at {strength:0.##} of their paint, wrapped {wrap:0.##}.");
    }

    public DebugCommandResult EnemiesSplatFloor(double floor)
    {
        if (!(floor is >= 0 and <= 1)) return DaggerfallDeveloperReplies.Refused("enemies.splat-floor takes FLOOR from 0 to 1.");
        light.Floor = (float)floor;
        Restyle(style => style);
        return DebugCommandResult.Success(floor == 0
            ? "Splat enemies take the scene's own light however dark it is."
            : $"Splat enemies keep {floor:0.##} of their paint however dark the light.");
    }

    public DebugCommandResult EnemiesSplatFade(double near, double far, double bias)
    {
        if (!double.IsFinite(near) || !double.IsFinite(far) || !double.IsFinite(bias) || near < 0 || far < 0 || bias < 0 || bias > .5 || (far > 0 && far <= near))
            return DaggerfallDeveloperReplies.Refused("enemies.splat-fade takes NEAR >= 0, FAR > NEAR (or 0 to disable), and BIAS in 0..0.5.");
        paintedMeshBias = (float)bias;
        Restyle(style => style with { FadeNear = (float)near, FadeFar = (float)far, SurfaceBias = (float)bias });
        return DebugCommandResult.Success(far > 0
            ? $"Splat enemies fade over {near:0.##}–{far:0.##} m with {bias:0.###} m surface bias."
            : $"Splat enemy distance fade disabled (surface bias {bias:0.###} m).");
    }

    /// <summary>Lights the figures for <paramref name="place"/>, where the player now is.</summary>
    internal void LightFor(DaggerfallWorldProfileKind place)
    {
        if (light.Move(place)) Restyle(style => style);
    }

    /// <summary>
    /// Marks cached enemy and static-NPC bodies and appearances not drawn by the next accepted snapshot for release (#12634),
    /// freeing GPU textures and rest skin data after leaving a site.
    /// </summary>
    internal void TrimUnused() => letGo = true;

    /// <summary>Changes the look of every variant, hybrid or not, for the run, and finishes every open character again.</summary>
    private void Restyle(Func<DaggerfallSplatLook, DaggerfallSplatLook> change)
    {
        look = change(look);
        hybridLook = change(hybridLook);
        foreach (var (key, opened) in characters) Finish(opened.Appearance, splats!.Characters[key.Id], key.Variant, opened.Tint, key.Spectral);
    }

    internal void Yield() => yielded = true;

    public void Dispose()
    {
        List<Exception>? failures = null;
        foreach (IDisposable? owned in new IDisposable?[] { crowd }
            .Concat(characters.Values.Select(o => (IDisposable)o.Appearance))
            .Append(living)
            .Concat(bodies.Values.Select(o => (IDisposable)o.Body))
            .Concat(packs.Values))
        {
            try { owned?.Dispose(); }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        characters.Clear();
        bodies.Clear();
        packs.Clear();
        crowd = null;
        if (failures is { Count: > 0 }) throw new AggregateException(failures);
    }

    private void LetGo()
    {
        letGo = false;
        HashSet<EnemySplatFigure> drawn = [.. crowd?.DrawnFigures ?? []];
        List<Exception>? failures = null;
        foreach (var (key, opened) in characters.Where(p => !enabled || !drawn.Contains(p.Value.Figure)).ToArray())
        {
            characters.Remove(key);
            try { opened.Appearance.Dispose(); }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        living.Keep(characters.Keys.Select(k => k.Id).ToHashSet(StringComparer.Ordinal));
        HashSet<(string Id, string Variant)> retained = [.. characters.Keys.Select(k => (k.Id, k.Variant))];
        foreach (var (key, opened) in bodies.Where(p => !retained.Contains(p.Key)).ToArray())
        {
            bodies.Remove(key);
            try { opened.Body.Dispose(); }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        if (bodies.Count == 0)
        {
            foreach (RenderResource pack in packs.Values)
            {
                try { pack.Dispose(); }
                catch (Exception exception) { (failures ??= []).Add(exception); }
            }
            packs.Clear();
        }
        if (failures is { Count: > 0 }) throw new AggregateException(failures);
    }

    /// <summary>The body the enemy draws in the chosen variant: its gaussians where it has no body of that variant, or its hybrid where that is its one body.</summary>
    private string Drawn(DaggerfallSplatEnemy enemy) => enemy.Bodies.ContainsKey(variant) ? variant : enemy.Bodies.ContainsKey("gaussians") ? "gaussians" : Hybrid;

    private DebugCommandResult? Unplayable() =>
        splats is null ? DaggerfallDeveloperReplies.Refused("The art set carries no splat enemies.")
        : clips is null ? DaggerfallDeveloperReplies.Refused($"{DaggerfallAnimations.ContainerName} is not installed, so splat enemies have no clips.")
        : null;

    private EnemySplatFigure Open(DaggerfallSplatEnemies art, string id, string activeVariant, DaggerfallSplatEnemy enemy, string liveryKey, Color? tint,
        bool spectre)
    {
        (string Id, string Variant, string LiveryKey, bool Spectral) cacheKey = (id, activeVariant, liveryKey, spectre);
        if (characters.TryGetValue(cacheKey, out var opened)) return opened.Figure;
        IAnimationService engine = objects.Engine;
        (string Id, string Variant) bodyKey = (id, activeVariant);
        if (!bodies.TryGetValue(bodyKey, out var openedBody))
        {
            RenderResource body;
            using (ContentReference reference = Reference(enemy.Bodies[activeVariant]))
                body = engine.OpenAnimatedMeshFromContent(new(reference));
            try
            {
                if (enemy.Clips is { } own)
                {
                    // Its own clips are made on its own skeleton, in its metres: they play as made.
                    foreach (DaggerfallArtFile clipFile in own.Values)
                        engine.AssociateAnimationClipPack(new(body, Pack(engine, clipFile), art.Producer, art.License));
                }
                else
                {
                    foreach ((string clipName, DaggerfallSplatClipFit fit) in enemy.Fits)
                    {
                        if (!art.Clips.TryGetValue(clipName, out DaggerfallArtFile? clipFile)) continue;
                        RenderResource pack = Pack(engine, clipFile);
                        engine.AssociateAnimationClipPackByJointNames(new(body, pack, art.Producer, art.License));
                        engine.FitAnimationClipTranslation(new(body, pack, clipName, art.Joint, FitScale(clipName, fit), new(0F, fit.Lift, 0F)));
                    }
                }
                AnimationClipInfo[] bound = engine.ReadClips(body).ToArray();
                Dictionary<string, string> boundClips = bound.ToDictionary(c => c.Name, c => c.Id, StringComparer.Ordinal);
                // Each strike clip's shape, by the id it plays under: its length as bound, and where its marks put its coil and contact.
                IReadOnlyDictionary<string, DaggerfallStrikeMarks> marks = enemy.Clips is null ? art.Strikes ?? new Dictionary<string, DaggerfallStrikeMarks>() : enemy.Strikes ?? new Dictionary<string, DaggerfallStrikeMarks>();
                Dictionary<string, StrikeClip> strikes = bound.Where(c => marks.ContainsKey(c.Name))
                    .ToDictionary(c => c.Id, c => new StrikeClip((float)c.DurationSeconds, marks[c.Name].Coil, marks[c.Name].Contact), StringComparer.Ordinal);
                SplatSkirtRig? skirtRig = enemy.Skirt is { } worn
                    ? SplatSkirtRig.Resolve(worn, engine.ReadJoints(body).Span, engine.SampleModelJointPose(new(body, "", 0, "", 0, 0, false, Unplaced)).Span)
                    : null;
                ReadOnlyMemory<AnimationJointInfo> rig = engine.ReadJoints(body).ToArray();
                ReadOnlyMemory<JointPose> rest = engine.SampleModelJointPose(new(body, "", 0, "", 0, 0, false, Unplaced)).ToArray();
                SplatHitBox[]? hitBody = DaggerfallSplatHitBox.OnJoints($"Splat enemy {id}", enemy.HitBody, rig.Span, warn);
                openedBody = (body, skirtRig, boundClips, hitBody, [.. rig.ToArray().Select(joint => joint.Id)], rig, rest, Held(id, enemy, rig.Span, rest.Span), strikes);
                bodies.Add(bodyKey, openedBody);
            }
            catch
            {
                body.Dispose();
                throw;
            }
        }

        Appearance? appearance = null;
        try
        {
            appearance = engine.CreateAnimatedMeshAppearance(new(openedBody.Body));
            Finish(appearance, enemy, activeVariant, tint, spectre);
            if (enemy.Living is { } skin) living.Wear(engine, appearance, id, skin, enemy.PaintSlot!.Value);
            // A clip it lacks plays the fallback; its rest is the clip it names to rest in, else its idle, or its walk when it
            // has no idle (a creature's own clips). A fitted one rests in its role's fighting idle and moves in its run (a
            // long skirt in its walk), unless it names the clips it rests and moves in (a spectre's hover and drift).
            string Clip(string name, string fallback) => openedBody.Clips.TryGetValue(name, out string? found) ? found : fallback;
            string? Own(string name) => openedBody.Clips.TryGetValue(name, out string? found) ? found : null;
            string rest = openedBody.Clips.TryGetValue(enemy.Rest ?? "idle", out string? idle) ? idle : openedBody.Clips["walk"];
            bool isCaster = enemy.Role is "caster" or "staff";
            string idleClip = enemy.Rest is not null ? rest : Clip(isCaster ? "mage-idle" : "combat-idle", rest);
            string moveKey = enemy.Move ?? (enemy.Skirt is not null ? "walk" : "run");
            if (!openedBody.Clips.ContainsKey(moveKey)) moveKey = "walk";
            string moveClip = Clip(moveKey, rest);
            // Its feet hold the ground at the speed it chases at, at the size it draws at.
            float moveRate = enemy.Fits.TryGetValue(moveKey, out DaggerfallSplatClipFit? mfit) && mfit.Speed is > 0
                ? Math.Clamp(chaseSpeed / (mfit.Speed.Value * enemy.Scale), .5F, 1.6F)
                : 1F;
            (string blow, string other) = enemy.Blows is { } blows ? (blows[0], blows[1])
                : isCaster ? ("attack-melee", "attack-melee-2") : ("attack-sword", "attack-sword-2");
            string attackClip = Clip(blow, Clip("attack-melee", idleClip));
            string altAttackClip = Clip(other, attackClip);
            string castClip = Clip("attack-cast", attackClip);
            string bowClip = Clip("attack-bow", attackClip);
            string hurtClip = Clip("hurt", idleClip);
            string deathClip = Clip("death", idleClip);
            EnemySplatFigure figure = new($"{id} ({enemy.Name}) [{activeVariant}]", appearance,
                idleClip, moveClip, attackClip, altAttackClip, castClip, bowClip, hurtClip, deathClip,
                tuning.CrossfadeSeconds, moveRate, openedBody.Skirt, enemy.Scale, openedBody.HitBody, openedBody.Joints,
                falls is not null && openedBody.HitBody is { } boxes && openedBody.RestPose.Length == openedBody.Rig.Length
                    ? SplatRagdollRig.From(openedBody.Rig.Span, boxes, openedBody.RestPose.Span, enemy.Scale, falls.Tuning) : null)
            {
                // A perching flyer's own floor rest, take-off and landing, where it has them.
                PerchClip = Own("perch"),
                // A stationed person's look round at one come near, where it has one.
                LookClip = Own("look"),
                TakeOffClip = Own("take-off"),
                LandClip = Own("land"),
                Held = openedBody.Held,
                Clips = openedBody.Clips,
                AttackStrike = openedBody.Strikes.TryGetValue(attackClip, out StrikeClip strike) ? strike : null,
                AlternateAttackStrike = openedBody.Strikes.TryGetValue(altAttackClip, out StrikeClip alternate) ? alternate : null,
                Modesty = enemy.Modesty,
                FallsByClip = enemy.FallsByClip,
                Living = enemy.Living?.Pace,
                HitRig = openedBody.HitBody is { } hitBoxes && openedBody.RestPose.Length == openedBody.Rig.Length
                    ? SplatHitRig.From(openedBody.Rig.Span, hitBoxes, openedBody.RestPose.Span) : null,
            };
            characters.Add(cacheKey, (appearance, figure, tint));
            return figure;
        }
        catch
        {
            appearance?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The arm it holds as painted, at the rest pose's local turns (the bind pose the staff was painted and bound in), as
    /// layer_clip.py held it for the bake's previews: the shoulder part way, so it still rides the clip's shrug, the arm,
    /// forearm and hand wholly. None when it holds no arm; none, said once, when its body lacks one of those joints.
    /// </summary>
    private SplatHeldJoint[]? Held(string id, DaggerfallSplatEnemy enemy, ReadOnlySpan<AnimationJointInfo> joints, ReadOnlySpan<JointPose> rest)
    {
        if (enemy.HeldArm is not { } side) return null;
        (string Bone, float Weight)[] arm = [($"{side}Shoulder", .6F), ($"{side}Arm", 1F), ($"{side}ForeArm", 1F), ($"{side}Hand", 1F)];
        SplatHeldJoint[] held = new SplatHeldJoint[arm.Length];
        for (int index = 0; index < arm.Length; index++)
        {
            string name = $"mixamorig:{arm[index].Bone}";
            int joint = -1;
            for (int at = 0; at < joints.Length && joint < 0; at++)
                if (string.Equals(joints[at].Id, name, StringComparison.Ordinal)) joint = at;
            if (joint < 0 || joint >= rest.Length || joints[joint].Parent >= rest.Length)
            {
                warn($"Splat enemy {id} holds its {side.ToLowerInvariant()} arm, but its body has no posed {name}, so the clips move it.");
                return null;
            }
            Quaternion local = Quaternion.Inverse(rest[(int)joints[joint].Parent].Model.Rotation) * rest[joint].Model.Rotation;
            held[index] = new SplatHeldJoint((uint)joint, Quaternion.Normalize(local), arm[index].Weight);
        }
        return held;
    }

    /// <summary>
    /// How a fitted clip's pelvis travel scales: a move walks in place (the actor carries it forward), and a strike stays
    /// over its feet too, since the actor never moves while it swings: the shared sword clips step up to 2.7 m forward,
    /// which a big figure carried through the player it struck (#11354). Every other clip keeps its travel.
    /// </summary>
    private static Vector3 FitScale(string clip, DaggerfallSplatClipFit fit) =>
        fit.Speed is not null ? new(fit.Scale, fit.Scale, 0F)
        : clip.StartsWith("attack", StringComparison.Ordinal) ? new(0F, fit.Scale, 0F)
        : new(fit.Scale);

    /// <summary>
    /// Sets how its splats draw: the variant's look, its livery's tint, and for a spectre the spectral cast and light floor
    /// (the light floor never lowered below the look's).
    /// </summary>
    private void Finish(Appearance appearance, DaggerfallSplatEnemy enemy, string bodyVariant, Color? tint, bool spectre)
    {
        DaggerfallSplatLook style = light.On(bodyVariant == Hybrid ? hybridLook : look);
        if (enemy.PaintedMesh) style = style.Within(paintedMeshBias);
        Vector3 tintVec = tint is { } c ? new Vector3(c.R, c.G, c.B) : Vector3.One;
        if (spectre && tuning.Spectral is { } ghostly)
        {
            // Its pale light is its own, in any place.
            style = style with { Strength = 1F, LightFloor = MathF.Max(style.LightFloor, ghostly.LightFloor) };
            tintVec *= ghostly.Tint;
        }
        ReadOnlyMemory<Color> palette = style.OwnPalette
            ? (tint is { } tc
                ? enemy.Palette.Select(p => new Color(p.R * tc.R, p.G * tc.G, p.B * tc.B, p.A)).ToArray()
                : enemy.Palette.ToArray())
            : ReadOnlyMemory<Color>.Empty;
        objects.Engine.SetSplatAppearance(style.Request(appearance, tintVec, palette));
        if (enemy.PaintSlot is { } slot && enemy.Living is null && tintVec != Vector3.One)
            objects.Engine.UpdateAnimatedMeshMaterialFactors(new(appearance, new[] { MeshMaterialFactors.Tint(slot, new(tintVec.X, tintVec.Y, tintVec.Z, 1F)) }));
    }

    /// <summary>The clip pack <paramref name="clipFile"/> names, opened once and shared by every body that plays it.</summary>
    private RenderResource Pack(IAnimationService engine, DaggerfallArtFile clipFile)
    {
        if (!packs.TryGetValue(clipFile.Path, out RenderResource? pack))
        {
            using ContentReference reference = clips!.Open(clipFile);
            packs.Add(clipFile.Path, pack = engine.OpenAnimationClipPackFromContent(new(reference)));
        }
        return pack;
    }

    private ContentReference Reference(DaggerfallArtFile file) =>
        content().ResolveReference(new ContentResolveRequest(file.Path, file.Sha256));
}
