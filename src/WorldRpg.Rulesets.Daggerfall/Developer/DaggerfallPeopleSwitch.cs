using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using RustyWorlds.Presentation;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How people whose look the art set draws as a Rusty Worlds <see cref="MotionBank"/> or gsplat townsperson character
/// draw, through every site appearance: by default as their own character (<see cref="MotionBank"/> cast binding first,
/// then <see cref="DaggerfallSplatPeople.ForLook"/>), while the refreshed art draws, walking while they walk and idling
/// while they stand. Townsperson art without a character is said once as a warning, and its wearers draw their sprites.
/// The developer switches draw every walker as one figure instead and back: people.splat ID as one character,
/// people.splat own as their own characters again, and off as their sprites. The gsplat people draw in the tuning's look
/// until people.splat-look changes it for the run; a character with a hybrid body draws it, in the tuning's hybrid look,
/// while the tuning (or people.splat-hybrid, for the run) says so. One figure is in use at a time. people.spawn stands a
/// few walkers in front of the player as a character of their own, whatever the rest are drawn as. Characters open on
/// first use and are kept for the session. Each walker walks one of its character's walks and stands in one of its idles,
/// picked by its name seed with a rate about 1 that its clips play at and it walks at, and a phase they start at
/// (<see cref="SplatGait"/>), so the same seed walks alike after a load.
/// </summary>
/// <param name="splats">The art set's gsplat townspeople, or null when it carries none.</param>
/// <param name="clips">The animations container the gsplat townspeople's clips are read from, or null when it is not installed.</param>
/// <param name="objects">What draws the animated characters, shared with the enemies: an object passes between the two.</param>
/// <param name="content">The product content the gsplat characters' bodies are read from.</param>
/// <param name="graphics">What opens the living skins' materials.</param>
/// <param name="walkerSpeed">How fast a townsperson walks, in metres a second, which a character's stride keeps pace with.</param>
/// <param name="tuning">How the gsplat people draw.</param>
/// <param name="actors">The actors, counted for who walks here now.</param>
/// <param name="stage">The staging people.spawn stands its walkers with.</param>
/// <param name="townspeople">Every classic townsperson archive a walker may wear, each of which should have a character.</param>
/// <param name="look">An actor's look, the art record it is drawn as (its render component's), or null when it has none.</param>
/// <param name="seed">A walker's stable seed, by actor, which picks its gait.</param>
/// <param name="refreshed">Whether the refreshed art draws; while the classic art does, walkers draw their sprites.</param>
/// <param name="warn">Says what the walkers draw that the art set did not mean them to.</param>
/// <param name="motionBank">Optional Rusty Worlds <see cref="MotionBank"/> driving shared plain-mesh/multi-part actor crowds (DEC-14).</param>
internal sealed class DaggerfallPeopleSwitch(DaggerfallSplatPeople? splats, DaggerfallAnimations? clips,
    SplatObjects objects, Func<IContentService> content, Func<IGraphicsService> graphics, float walkerSpeed, DaggerfallSplatPeopleTuning tuning, ActorsState actors,
    DaggerfallPeopleStage stage, IReadOnlyCollection<int> townspeople, Func<long, string?> look, Func<long, int> seed, Func<bool> refreshed, Action<string> warn,
    MotionBank? motionBank = null)
    : IWalkerCrowd, IDisposable, IDeveloperPeopleCommands
{
    /// <summary>Spawned walkers stand this far apart, in the first of these rows ahead that has clear ground.</summary>
    private const float SpawnSpacing = 1.5F;
    private static readonly Transform Unplaced = new(Vector3.Zero, Quaternion.Identity, Vector3.One);
    private static readonly float[] SpawnRows = [4F, 5.5F, 7F, 8.5F];

    /// <summary>The characters' opened bodies, by character, colour variant (0 its own, then its variants) and whether it is the hybrid body.</summary>
    private readonly Dictionary<(string Id, int Variant, bool Hybrid), (RenderResource Body, SplatWalk[] Walks, string[] Idles, SplatSkirtRig? Skirt, SplatHitBox[]? HitBody)> bodies = [];
    private readonly Dictionary<(string Id, int Variant, bool Hybrid, string LiveryKey), (Appearance Appearance, SplatFigure Figure, Color? Tint)> characters = [];
    private readonly DaggerfallLivingSkins living = new(graphics, content);
    /// <summary>Opened Rusty Worlds <see cref="MotionBank"/> figures, keyed by resolved body id (appearances owned by <paramref name="motionBank"/>).</summary>
    private readonly Dictionary<string, SplatFigure> motionBankFigures = new(StringComparer.Ordinal);
    /// <summary>How the gsplat people's plain bodies are finished: the tuning's look until a developer sets another for the run.</summary>
    private DaggerfallSplatLook look = tuning.Look;
    /// <summary>How their hybrid bodies are finished, the same way.</summary>
    private DaggerfallSplatLook hybridLook = tuning.HybridLook;
    /// <summary>The light the figures take where the player is, put on either look as a character is finished.</summary>
    private readonly DaggerfallSplatLight light = new(tuning.Light);
    /// <summary>How far through their base mesh the splats of a character whose mesh carries the paint draw: the tuning's until a developer sets another for the run.</summary>
    private float paintedMeshBias = tuning.Hybrid!.PaintedMeshBias;
    /// <summary>Whether characters with a hybrid body draw it: the tuning's choice until people.splat-hybrid.</summary>
    private bool hybrid = tuning.Hybrid!.Bodies;
    /// <summary>The clip packs opened for the characters, by path; each opens on the first character that plays it.</summary>
    private readonly Dictionary<string, RenderResource> packs = new(StringComparer.Ordinal);
    /// <summary>The characters that would not open, said once each; walkers wearing their art draw their sprites.</summary>
    private readonly HashSet<string> broken = new(StringComparer.Ordinal);
    /// <summary>The classic townsperson archives, whose records are a townsperson's look.</summary>
    private readonly HashSet<int> townspersonArt = [.. townspeople];
    /// <summary>Whether walkers drawn in a long skirt walk at their walk's own pace, not the walkers': the tuning's until people.splat-pace.</summary>
    private bool slow = tuning.SkirtsSlow;
    /// <summary>Whether walkers drawn as a character with eyes blink: the default, until people.splat-blinks off.</summary>
    private bool blinking = true;
    private SplatCrowd? splatCrowd;

    /// <summary>Whether walkers draw as the characters of their own townsperson art: the default, until people.splat off.</summary>
    private bool own = motionBank is not null || (splats is not null && clips is not null);

    /// <summary>Whether this session has given way to its replacement: its walkers draw their sprites from then on.</summary>
    private bool yielded;

    /// <summary>
    /// Whether the characters no walker draws go once the next snapshot is accepted: open characters cost the Engine's
    /// splat pass even when none is shown, so the sprites cost only what sprites cost.
    /// </summary>
    private bool letGo;

    /// <summary>The crowd walking people are drawn as, or null while they show their sprites.</summary>
    internal IWalkerCrowd? Crowd { get; private set; }

    public Appearance? Show(ulong id, long actor, float heightMetres, bool walking)
    {
        // Only a person who looks like a townsperson walks through these crowds: a classic townsperson's record, or one the
        // art set draws as a gsplat townsperson.
        if (yielded || !LooksLikeTownsperson(actor) && splatCrowd?.Assigned.ContainsKey(actor) != true) return null;
        if (own) Crowd ??= Splats();
        Appearance? character = splatCrowd?.Show(id, actor, heightMetres, walking);
        // A walker drawn as a character goes at its gait's pace, which its walk's stride keeps; one drawn otherwise at the walkers' own.
        Pace(actor, character is not null && splatCrowd!.Gait(id) is { } gait ? gait.Pace : 1F);
        return character ?? (Crowd == splatCrowd ? null : Crowd?.Show(id, actor, heightMetres, walking));
    }

    /// <summary>A walker's body as its gsplat character was last drawn, or null while it draws otherwise or isn't yet posed.</summary>
    internal PosedActorBody? Posed(long actor) => splatCrowd?.Posed(actor);

    public void Publishing()
    {
        splatCrowd?.Publishing();
    }

    /// <summary>Counts the drawn time of an admitted update toward the next settle, which moves the gsplat people's skirts on by it.</summary>
    internal void Advance(float seconds) => splatCrowd?.Advance(seconds);

    public void Settle()
    {
        splatCrowd?.Settle();
        if (letGo) LetGo();
    }

    public DebugCommandResult Splat(string character)
    {
        if (character == "off") return Off();
        if (motionBank is not null && motionBank.Manifest.TryResolveBodyId(character) is { } bankBodyId)
        {
            letGo = false;
            SplatFigure bankFigure = OpenMotionBank(bankBodyId);
            Splats().Use(bankFigure);
            Crowd = splatCrowd;
            return DebugCommandResult.Success($"Walking people draw as MotionBank {bankFigure.Name}; {Walking().Length} walk here now.");
        }
        if (character == "own" && motionBank is not null)
        {
            letGo = false;
            own = true;
            Splats().Use(null);
            Crowd = splatCrowd;
            ActorState[] walking = Walking();
            int sprites = walking.Count(walker => ResolveMotionBankBodyId(walker.DurableId) is null && ResolveCrowdCharacterId(walker.DurableId) is null);
            return DebugCommandResult.Success($"Walking people draw as their townsperson characters, lit; {walking.Length} walk here now" +
                (sprites == 0 ? "." : $", {sprites} of them as sprites, wearing art without a character."));
        }
        if (Unplayable() is { } refused) return refused;
        letGo = false;
        if (character == "own")
        {
            own = true;
            Splats().Use(null);
            Crowd = splatCrowd;
            ActorState[] walking = Walking();
            int sprites = walking.Count(walker => ResolveMotionBankBodyId(walker.DurableId) is null && ResolveCrowdCharacterId(walker.DurableId) is null);
            return DebugCommandResult.Success($"Walking people draw as the gsplat characters of their townsperson art, lit; {walking.Length} walk here now" +
                (sprites == 0 ? "." : $", {sprites} of them as sprites, wearing art without a character."));
        }
        if (!splats!.Characters.TryGetValue(character, out DaggerfallSplatPerson? person))
            return DaggerfallDeveloperReplies.Refused($"The art set has no gsplat character '{character}'; it has {string.Join(", ", splats.Characters.Keys.Order(StringComparer.Ordinal))}, own or off.");
        SplatFigure figure = Open(splats, character, person, 0);
        Splats().Use(figure);
        Crowd = splatCrowd;
        return DebugCommandResult.Success($"Walking people draw as gsplat {figure.Name}, lit; {Walking().Length} walk here now.");
    }

    public DebugCommandResult Spawn(string character, int count)
    {
        if (character == "off")
        {
            int released = splatCrowd?.Assigned.Count ?? 0;
            foreach (long actor in splatCrowd?.Assigned.Keys.ToArray() ?? []) splatCrowd!.Assign(actor, null);
            return DebugCommandResult.Success($"{released} spawned walkers draw as the rest do again.");
        }
        if (count is < 1 or > 16) return DaggerfallDeveloperReplies.Refused("people.spawn takes a COUNT of 1 to 16.");
        if (Unplayable() is { } refused) return refused;
        if (!splats!.Characters.TryGetValue(character, out DaggerfallSplatPerson? person))
            return DaggerfallDeveloperReplies.Refused($"The art set has no gsplat character '{character}'; it has {string.Join(", ", splats.Characters.Keys.Order(StringComparer.Ordinal))}, or off.");
        letGo = false;
        SplatFigure figure = Open(splats, character, person, 0);
        Splats();
        HashSet<long> spawned = [.. splatCrowd!.Assigned.Keys];
        DebugCommandResult placed = default!;
        ActorState[] walkers = [];
        // A row already full of spawned walkers is not clear ground, so later spawns stand further back.
        foreach (float metres in SpawnRows)
            if ((placed = stage.Place(count, metres, (count - 1) * SpawnSpacing, crossing: false, spawned, out walkers)).Succeeded) break;
        if (!placed.Succeeded) return placed;
        // They stand in the character's own colours and then each of its variants in turn, so one spawn shows them all.
        int worn = 1 + (person.Variants?.Count ?? 0);
        foreach ((ActorState walker, int at) in walkers.Select((walker, at) => (walker, at)))
            splatCrowd.Assign(walker.DurableId, at % worn == 0 ? figure : Open(splats, character, person, at % worn));
        return DebugCommandResult.Success($"{count} walking {(count == 1 ? "person stands" : "people stand")} in front of the player as gsplat {figure.Name}" +
            (worn == 1 ? "" : $" and its {worn - 1} colour variant{(worn == 2 ? "" : "s")}") + ", until people.unstage.");
    }

    public DebugCommandResult SplatLook(int grid, double coverage, string palette, double poseRate)
    {
        if (grid is < 0 or > 16 || !(coverage is > 0 and <= 1) || palette is not ("own" or "none") || !(poseRate >= 0) || !double.IsFinite(poseRate)
            || palette == "own" && grid == 0)
            return DaggerfallDeveloperReplies.Refused("people.splat-look takes GRID 0 to 16, COVERAGE above 0 to 1, own (needs a grid) or none, and POSERATE 0 or more.");
        Restyle(style => style with { Grid = (uint)grid, Coverage = (float)coverage, OwnPalette = palette == "own", PoseRate = (float)poseRate });
        return DebugCommandResult.Success(grid == 0
            ? $"Gsplat people draw smooth, posed {(poseRate == 0 ? "every frame" : $"{poseRate:0.#} times a second")}."
            : $"Gsplat people draw on a {grid}-pixel grid, blocks where they cover {coverage:0.##}, {(palette == "own" ? "in their own palette" : "in their own colours")}, posed {(poseRate == 0 ? "every frame" : $"{poseRate:0.#} times a second")}.");
    }

    public DebugCommandResult SplatPace(string pace)
    {
        if (DaggerfallSplatPeopleTuning.Slow(pace) is not { } walksSlow) return DaggerfallDeveloperReplies.Refused("people.splat-pace takes slow or clip.");
        slow = walksSlow;
        // Each character's walks play at the new rates: its figure is replaced wherever it is drawn.
        foreach (var (id, openedBody) in bodies.ToArray())
        {
            DaggerfallSplatPerson person = splats!.Characters[id.Id];
            SplatWalk[] updatedWalks = [.. splats.WalksOf(person).Select((clip, at) => Walk(person, clip) with { Clip = openedBody.Walks[at].Clip })];
            bodies[id] = openedBody with { Walks = updatedWalks };
        }
        foreach (var (key, opened) in characters.ToArray())
        {
            SplatWalk[] updatedWalks = bodies[(key.Id, key.Variant, key.Hybrid)].Walks;
            SplatFigure figure = opened.Figure with { Walks = updatedWalks };
            characters[key] = opened with { Figure = figure };
            if (splatCrowd?.Figure?.Appearance == opened.Appearance) splatCrowd.Use(figure);
            foreach ((long actor, SplatFigure given) in splatCrowd?.Assigned.ToArray() ?? [])
                if (given.Appearance == opened.Appearance) splatCrowd!.Assign(actor, figure);
        }
        return DebugCommandResult.Success(slow
            ? "Gsplat people in a long skirt walk at their gentle walk's own pace, slower than the rest."
            : "Gsplat people in a long skirt walk at the walkers' pace, their gentle walk played faster to keep up.");
    }

    public DebugCommandResult SplatBlinks(string state)
    {
        if (state is not ("on" or "off")) return DaggerfallDeveloperReplies.Refused("people.splat-blinks takes on or off.");
        blinking = state == "on";
        splatCrowd?.Blink(blinking ? tuning.Blinks : null);
        return DebugCommandResult.Success(blinking
            ? $"Gsplat people with eyes blink every {tuning.Blinks.IntervalMinSeconds:0.#} to {tuning.Blinks.IntervalMaxSeconds:0.#} seconds, each on its own clock."
            : "Gsplat people keep their eyes open.");
    }

    public DebugCommandResult SplatShadow(string caster)
    {
        if (DaggerfallSplatPeopleTuning.Caster(caster) is not { } shadow)
            return DaggerfallDeveloperReplies.Refused("people.splat-shadow takes none, ellipsoids, core or splats.");
        Restyle(style => style with { Shadow = shadow });
        return DebugCommandResult.Success(shadow switch
        {
            SplatShadowCaster.None => "Gsplat people cast no shadow.",
            SplatShadowCaster.Core => "Gsplat people cast their matte inset core into the sun's shadow.",
            SplatShadowCaster.Splats => "Gsplat people cast their own silhouette into the sun's shadow.",
            _ => "Gsplat people cast an ellipsoid a joint into the sun's shadow.",
        });
    }

    public DebugCommandResult SplatLight(double strength, double wrap)
    {
        if (!(strength is >= 0 and <= 4) || !(wrap is >= 0 and <= 1)) return DaggerfallDeveloperReplies.Refused("people.splat-light takes STRENGTH from 0 to 4 and WRAP from 0 to 1.");
        light.Paint = (float)strength;
        Restyle(style => style with { DiffuseWrap = (float)wrap });
        return DebugCommandResult.Success($"Gsplat people take the light at {strength:0.##} of their paint, wrapped {wrap:0.##}.");
    }

    public DebugCommandResult SplatFloor(double floor)
    {
        if (!(floor is >= 0 and <= 1)) return DaggerfallDeveloperReplies.Refused("people.splat-floor takes FLOOR from 0 to 1.");
        light.Floor = (float)floor;
        Restyle(style => style);
        return DebugCommandResult.Success(floor == 0
            ? "Gsplat people take the scene's own light however dark it is."
            : $"Gsplat people keep {floor:0.##} of their paint however dark the light.");
    }

    public DebugCommandResult SplatFade(double near, double far, double bias)
    {
        if (!double.IsFinite(near) || !double.IsFinite(far) || !double.IsFinite(bias) || near < 0 || far < 0 || bias < 0 || bias > .5 || (far > 0 && far <= near))
            return DaggerfallDeveloperReplies.Refused("people.splat-fade takes NEAR >= 0, FAR > NEAR (or 0 to disable), and BIAS in 0..0.5.");
        paintedMeshBias = (float)bias;
        Restyle(style => style with { FadeNear = (float)near, FadeFar = (float)far, SurfaceBias = (float)bias });
        return DebugCommandResult.Success(far > 0
            ? $"Gsplat people fade over {near:0.##}–{far:0.##} m with {bias:0.###} m surface bias."
            : $"Gsplat people distance fade disabled (surface bias {bias:0.###} m).");
    }

    public DebugCommandResult SplatHybrid(string state)
    {
        if (state is not ("on" or "off")) return DaggerfallDeveloperReplies.Refused("people.splat-hybrid takes on or off.");
        if (Unplayable() is { } refused) return refused;
        hybrid = state == "on";
        // Walkers drawn as their own characters take the other body as they are next shown; one figure in use for every
        // walker, and each spawned walker's, is replaced now. The bodies no walker draws go after the next snapshot.
        if (splatCrowd?.Figure is { } every && Reopen(every) is { } everyNow) splatCrowd.Use(everyNow);
        foreach ((long actor, SplatFigure given) in splatCrowd?.Assigned.ToArray() ?? [])
            if (Reopen(given) is { } givenNow) splatCrowd!.Assign(actor, givenNow);
        letGo = true;
        int with = splats!.Characters.Values.Count(person => person.Hybrid is not null);
        return DebugCommandResult.Success(hybrid
            ? $"Gsplat people with a hybrid body ({with} of {splats.Characters.Count}) draw it: their splats over a base mesh that fills their holes and casts their shadow."
            : "Gsplat people draw their plain splat bodies.");

        SplatFigure? Reopen(SplatFigure figure) => characters.FirstOrDefault(opened => opened.Value.Figure == figure) is { Value.Figure: not null } found
            ? Open(splats!, found.Key.Id, splats!.Characters[found.Key.Id], found.Key.Variant, found.Key.LiveryKey, found.Value.Tint)
            : null;
    }

    /// <summary>Lights the figures for <paramref name="place"/>, where the player now is.</summary>
    internal void LightFor(DaggerfallWorldProfileKind place)
    {
        if (light.Move(place)) Restyle(style => style);
    }

    /// <summary>
    /// Marks cached townsperson bodies and appearances not drawn by the next accepted snapshot for release (#12634),
    /// freeing GPU textures and rest skin data after leaving a site.
    /// </summary>
    internal void TrimUnused() => letGo = true;

    /// <summary>Changes the look of both bodies, plain and hybrid, for the run, and finishes every open character again.</summary>
    private void Restyle(Func<DaggerfallSplatLook, DaggerfallSplatLook> change)
    {
        look = change(look);
        hybridLook = change(hybridLook);
        foreach (var (key, opened) in characters) Finish(opened.Appearance, splats!.Characters[key.Id], key.Variant, key.Hybrid, opened.Tint);
    }

    /// <summary>
    /// Gives way to another session that will publish the same walkers' objects: from the next snapshot the walkers draw
    /// their sprites, so its publishing lets go of their instances (one left on an object that session shows as a sprite
    /// faults the Engine). Disposing after that snapshot lets go of the figures, whose bodies that session binds again.
    /// </summary>
    internal void Yield() => yielded = true;

    public void Dispose()
    {
        List<Exception>? failures = null;
        // The walkers' instances go before the characters they draw, and the characters before their clips.
        foreach (IDisposable? owned in new IDisposable?[] { splatCrowd, motionBank }
            .Concat(characters.Values.Select(opened => (IDisposable)opened.Appearance))
            .Append(living)
            .Concat(bodies.Values.Select(opened => (IDisposable)opened.Body))
            .Concat(packs.Values))
        {
            try { owned?.Dispose(); }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        motionBankFigures.Clear();
        characters.Clear();
        bodies.Clear();
        packs.Clear();
        splatCrowd = null;
        Crowd = null;
        if (failures is { Count: > 0 }) throw new AggregateException(failures);
    }

    private DebugCommandResult Off()
    {
        splatCrowd?.Use(null);
        own = false;
        letGo = true;
        Crowd = null;
        return DebugCommandResult.Success("Walking people draw their sprites.");
    }

    /// <summary>
    /// Lets go of the characters no walker draws, now that the accepted snapshot shows none of them (the Engine
    /// refuses to destroy an appearance a published snapshot still draws), and of the clips once no character is open.
    /// </summary>
    private void LetGo()
    {
        letGo = false;
        // A walker drawn as its own character keeps the figure it is shown as (people.splat-hybrid opens new ones under it).
        HashSet<SplatFigure> kept = [.. splatCrowd?.Assigned.Values ?? [], .. splatCrowd?.Drawn ?? []];
        if (splatCrowd?.Figure is { } forced) kept.Add(forced);
        List<Exception>? failures = null;
        foreach (var (key, opened) in characters.Where(opened => !kept.Contains(opened.Value.Figure)).ToArray())
        {
            characters.Remove(key);
            try { opened.Appearance.Dispose(); }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        living.Keep(characters.Keys.Select(key => key.Id).ToHashSet(StringComparer.Ordinal));
        HashSet<(string Id, int Variant, bool Hybrid)> retainedBodies = [.. characters.Keys.Select(key => (key.Id, key.Variant, key.Hybrid))];
        foreach (var (id, openedBody) in bodies.Where(pair => !retainedBodies.Contains(pair.Key)).ToArray())
        {
            bodies.Remove(id);
            try { openedBody.Body.Dispose(); }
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

    /// <summary>Why the gsplat townspeople cannot be drawn: the art set carries none, or their clips are not installed; null when they can.</summary>
    private DebugCommandResult? Unplayable() =>
        splats is null ? DaggerfallDeveloperReplies.Refused("The art set carries no gsplat townspeople.")
        : clips is null ? DaggerfallDeveloperReplies.Refused($"{DaggerfallAnimations.ContainerName} is not installed, so the gsplat townspeople have no clips.")
        : null;

    private ActorState[] Walking() =>
    [
        .. actors.All.Where(actor => actor.Actor.TryGet<WanderMemoryComponent>(out WanderMemoryComponent? wander) && wander.State != WanderState.Unloaded),
    ];

    /// <summary>
    /// The animated crowd, made on its first use, drawing each walker as its own character while <see cref="own"/>. As it is
    /// made it says which townsperson art has no character.
    /// </summary>
    private SplatCrowd Splats()
    {
        if (splatCrowd is not null) return splatCrowd;
        if (splats is not null)
        {
            int[] missing = [.. townspeople.Where(archive => !splats.ByArchive.ContainsKey(archive) && motionBank?.Manifest.TryResolveBodyId($"npc-{archive}") is null).Distinct().Order()];
            if (missing.Length != 0)
                warn($"Townsperson art {string.Join(", ", missing)} has no gsplat character; walkers wearing it draw their sprites.");
            string[] blind = [.. splats.Characters.Where(character => character.Value is { Archive: not null, Eyes: null, Clips: null }).Select(character => character.Key).Order(StringComparer.Ordinal)];
            if (blind.Length != 0)
                warn($"Gsplat character{(blind.Length == 1 ? "" : "s")} {string.Join(", ", blind)} {(blind.Length == 1 ? "has" : "have")} no eyes marked, so walkers drawn as them don't blink.");
        }
        splatCrowd = new(objects, seed, tuning.GaitJitter, actor => actors.TryGet(actor, out ActorState? walker) ? walker.Position.ToVector() : null);
        splatCrowd.UseOwn(Own);
        splatCrowd.Blink(blinking ? tuning.Blinks : null);
        return splatCrowd;
    }

    /// <summary>Whether actor <paramref name="actor"/>'s look is a classic townsperson's record (<c>npc-</c> and one of their archives), a MotionBank cast/body, or a gsplat townsperson's.</summary>
    private bool LooksLikeTownsperson(long actor) =>
        look(actor) is { } record
        && (record.StartsWith("npc-", StringComparison.Ordinal)
                && int.TryParse(record.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int archive)
                && townspersonArt.Contains(archive)
            || motionBank?.Manifest.TryResolveBodyId(record) is not null
            || splats?.ForLook(record) is not null);

    /// <summary>The Rusty Worlds <see cref="MotionBank"/> body id resolving actor <paramref name="actor"/>'s look, or null.</summary>
    private string? ResolveMotionBankBodyId(long actor) =>
        motionBank is not null && look(actor) is { } record ? motionBank.Manifest.TryResolveBodyId(record) : null;

    /// <summary>The gsplat character actor <paramref name="actor"/>'s look draws as, with the townsperson archive it states, or null.</summary>
    private (string Id, int? Archive)? ResolveCrowdCharacter(long actor) =>
        splats?.ForLook(look(actor)) is { } id ? (id, splats.Characters[id].Archive) : null;

    private string? ResolveCrowdCharacterId(long actor) => ResolveCrowdCharacter(actor)?.Id;

    /// <summary>
    /// Walker <paramref name="actor"/>'s own character, opened on its first use, while walkers draw as their own and the
    /// refreshed art draws; prefers Rusty Worlds <see cref="MotionBank"/> bodies before legacy gsplat characters, returning
    /// null (its sprite) when its art has no character or the character would not open.
    /// </summary>
    private SplatFigure? Own(long actor)
    {
        if (!own || !refreshed()) return null;
        if (ResolveMotionBankBodyId(actor) is { } bankBodyId && !broken.Contains($"mb:{bankBodyId}"))
        {
            try { return OpenMotionBank(bankBodyId); }
            catch (Exception exception)
            {
                broken.Add($"mb:{bankBodyId}");
                warn($"MotionBank character {bankBodyId} would not open, so walkers using it draw their sprites: {exception.Message}");
            }
        }
        if (ResolveCrowdCharacter(actor) is not { } resolved || broken.Contains(resolved.Id)) return null;
        (string liveryKey, Color? liveryTint) = actors.TryGet(actor, out ActorState? state)
            && state.Actor.TryGet<ActorRenderComponent>(out ActorRenderComponent? render)
            && render.Spec.Tint is { } tint
            ? (render.Spec.LiveryKey ?? DaggerfallHeraldry.Hex(tint), (Color?)tint)
            : (string.Empty, null);
        DaggerfallSplatPerson person = splats!.Characters[resolved.Id];
        try { return Open(splats!, resolved.Id, person, Variant(seed(actor), person), liveryKey, liveryTint); }
        catch (Exception exception)
        {
            broken.Add(resolved.Id);
            warn(resolved.Archive is int archive
                ? $"Gsplat character {resolved.Id} would not open, so walkers wearing townsperson art {archive} draw their sprites: {exception.Message}"
                : $"Gsplat character {resolved.Id} would not open, so actors using it draw their sprites: {exception.Message}");
            return null;
        }
    }

    private void Pace(long actor, float pace)
    {
        if (actors.TryGet(actor, out ActorState walker)
            && walker.Actor.TryGet<WanderMemoryComponent>(out WanderMemoryComponent? wander)
            && wander.Pace != pace)
            wander.SetPace(pace);
    }

    /// <summary>
    /// <paramref name="person"/>'s walk <paramref name="clip"/>: in a long skirt walked slow, at its own pace, which is the
    /// share of the walkers' speed its fitted stride travels, and otherwise at theirs; played at the rate that keeps its
    /// stride at that pace.
    /// </summary>
    private SplatWalk Walk(DaggerfallSplatPerson person, string clip)
    {
        float speed = person.Fits[clip].Speed!.Value, pace = slow && person.Skirt is not null ? speed / walkerSpeed : 1F;
        return new(clip, pace, walkerSpeed * pace / speed);
    }

    /// <summary>
    /// The colour variant a walker of <paramref name="person"/> with seed <paramref name="walkerSeed"/> wears: 0, the
    /// character's own colours, or one of its variants, each as often; the seed is mixed first, since its low bits pick the gait.
    /// </summary>
    private static int Variant(int walkerSeed, DaggerfallSplatPerson person) =>
        person.Variants is { Count: > 0 } variants ? (int)((uint)walkerSeed * 0x9E3779B1u >> 8) % (variants.Count + 1) : 0;

    /// <summary>
    /// Character <paramref name="id"/> in colour variant <paramref name="variant"/> (0 its own, else its variants by
    /// number; optionally in <paramref name="liveryKey"/> / <paramref name="tint"/> livery), opened on its first use: that
    /// body (its hybrid body while hybrids draw and it has one) with each walk and idle its walkers may play bound by joint
    /// names and fitted to its legs, drawn lit. One in a long skirt plays the skirt walks, its skirt fitted to its rig as
    /// it stands at rest.
    /// </summary>
    private SplatFigure Open(DaggerfallSplatPeople art, string id, DaggerfallSplatPerson person, int variant, string liveryKey = "", Color? tint = null)
    {
        DaggerfallSplatVariant? colours = variant == 0 ? null : person.Variants![variant - 1];
        bool drawsHybrid = person.Hybrid is not null && (hybrid || person.Body is null);
        (string Id, int Variant, bool Hybrid, string LiveryKey) cacheKey = (id, variant, drawsHybrid, liveryKey);
        if (characters.TryGetValue(cacheKey, out var opened)) return opened.Figure;
        IAnimationService engine = objects.Engine;
        if (!bodies.TryGetValue((id, variant, drawsHybrid), out var openedBody))
        {
            IReadOnlyList<string> walks = art.WalksOf(person), idleClips = art.IdlesOf(person);
            RenderResource body;
            DaggerfallArtFile drawn = drawsHybrid ? (colours?.Hybrid ?? person.Hybrid!) : (colours?.Body ?? person.Body!);
            using (ContentReference reference = Reference(drawn)) body = engine.OpenAnimatedMeshFromContent(new(reference));
            try
            {
                foreach (string clip in walks.Concat(idleClips))
                {
                    DaggerfallArtFile clipFile = (person.Clips ?? art.Clips)[clip];
                    if (!packs.TryGetValue(clipFile.Path, out RenderResource? pack))
                    {
                        using ContentReference reference = clips!.Open(clipFile);
                        packs.Add(clipFile.Path, pack = engine.OpenAnimationClipPackFromContent(new(reference)));
                    }
                    // Its own clips are made on its own skeleton, in its metres: they play as made.
                    if (person.Clips is not null)
                    {
                        engine.AssociateAnimationClipPack(new(body, pack, art.Producer, art.License));
                        continue;
                    }
                    engine.AssociateAnimationClipPackByJointNames(new(body, pack, art.Producer, art.License));
                    // A walk's pelvis carries its travel forward (+z); the walker moves itself, so the walk keeps only its sway.
                    DaggerfallSplatClipFit fit = person.Fits[clip];
                    engine.FitAnimationClipTranslation(new(body, pack, clip, art.Joint,
                        fit.Speed is null ? new(fit.Scale) : new(fit.Scale, fit.Scale, 0F), new(0F, fit.Lift, 0F)));
                }
                AnimationClipInfo[] bound = engine.ReadClips(body).ToArray();
                SplatWalk[] walking = [.. walks.Select(clip => Walk(person, clip) with { Clip = ClipId(bound, clip) })];
                string[] idles = [.. idleClips.Select(clip => ClipId(bound, clip))];
                AnimationJointInfo[] joints = engine.ReadJoints(body).ToArray();
                SplatSkirtRig? skirtRig = person.Skirt is { } worn
                    ? SplatSkirtRig.Resolve(worn, joints, engine.SampleModelJointPose(new(body, "", 0, "", 0, 0, false, Unplaced)).Span)
                    : null;
                // Either body is the same splats on the same rig, so both are hit by the boxes fitted to them.
                openedBody = (body, walking, idles, skirtRig, DaggerfallSplatHitBox.OnJoints($"Splat person {id}", person.HitBody, joints, warn));
                bodies.Add((id, variant, drawsHybrid), openedBody);
            }
            catch
            {
                body.Dispose();
                throw;
            }

            string ClipId(AnimationClipInfo[] bound, string name) => bound.Where(clip => clip.Name == name).Select(clip => clip.Id).FirstOrDefault()
                ?? throw new InvalidOperationException($"Gsplat character {id} carries no clip '{name}' after its clip packs were bound; it has {string.Join(", ", bound.Select(clip => clip.Name))}.");
        }

        Appearance? appearance = null;
        try
        {
            appearance = engine.CreateAnimatedMeshAppearance(new(openedBody.Body));
            Finish(appearance, person, variant, drawsHybrid, tint);
            if (person.Living is { } skin) living.Wear(engine, appearance, id, skin, person.PaintSlot!.Value);
            string body = (colours is null ? "" : $", {colours.Name}") + (drawsHybrid ? ", hybrid" : "");
            string figureLabel = string.IsNullOrEmpty(liveryKey)
                ? $"{id} ({person.Name}{body})"
                : $"{id} ({person.Name}{body}) [{liveryKey}]";
            SplatFigure figure = new(figureLabel, appearance, openedBody.Walks, openedBody.Idles, tuning.CrossfadeSeconds, openedBody.Skirt, person.Eyes, openedBody.HitBody, person.Living is not null);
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
    /// Draws <paramref name="person"/>'s appearance in colour variant <paramref name="variant"/> lit, in the run's look for
    /// its plain or <paramref name="hybridBody"/> and optional guard livery tint, snapping to that variant's own palette.
    /// </summary>
    private void Finish(Appearance appearance, DaggerfallSplatPerson person, int variant, bool hybridBody, Color? tint = null)
    {
        DaggerfallSplatLook style = light.On(hybridBody ? hybridLook : look);
        if (person.PaintedMesh) style = style.Within(paintedMeshBias);
        Vector3 tintVec = tint is { } c ? new Vector3(c.R, c.G, c.B) : Vector3.One;
        IReadOnlyList<Color> own = variant == 0 ? person.Palette : person.Variants![variant - 1].Palette;
        ReadOnlyMemory<Color> palette = style.OwnPalette
            ? (tint is { } tc
                ? own.Select(p => new Color(p.R * tc.R, p.G * tc.G, p.B * tc.B, p.A)).ToArray()
                : own.ToArray())
            : ReadOnlyMemory<Color>.Empty;
        objects.Engine.SetSplatAppearance(style.Request(appearance, tintVec, palette));
        if (person.PaintSlot is { } slot && person.Living is null && tintVec != Vector3.One)
            objects.Engine.UpdateAnimatedMeshMaterialFactors(new(appearance, new[] { MeshMaterialFactors.Tint(slot, new(tintVec.X, tintVec.Y, tintVec.Z, 1F)) }));
    }

    /// <summary>
    /// Opens (or returns cached) a Rusty Worlds <see cref="MotionBank"/> body as a crowd figure, deriving walk playback
    /// rate from each walk clip's pre-measured <c>StrideM / DurationSec</c> in <c>bank.runtime.json</c> (DEC-14).
    /// </summary>
    private SplatFigure OpenMotionBank(string bodyId)
    {
        if (motionBankFigures.TryGetValue(bodyId, out SplatFigure? cached))
            return cached;
        MotionBankLoadedBody loaded = motionBank!.OpenBody(bodyId, loadFar: false);
        MotionBankBodyLevel near = loaded.Near;

        List<SplatWalk> walks = [];
        List<string> idles = [];
        foreach (MotionBankLoadedClip clip in near.Clips.Values.OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            bool isWalk = clip.Name.Contains("walk", StringComparison.OrdinalIgnoreCase)
                || clip.Name.Contains("stroll", StringComparison.OrdinalIgnoreCase)
                || (clip.Meta is { StrideM: > 0.1f, DurationSec: > 0f } && !clip.Name.Contains("run", StringComparison.OrdinalIgnoreCase));
            bool isIdle = clip.Name.Contains("idle", StringComparison.OrdinalIgnoreCase)
                || clip.Name.Contains("stand", StringComparison.OrdinalIgnoreCase);

            if (isWalk)
            {
                float clipSpeed = clip.Meta is { StrideM: > 0.05f, DurationSec: > 0.05f } meta
                    ? meta.StrideM / meta.DurationSec
                    : walkerSpeed;
                walks.Add(new SplatWalk(clip.Name, 1F, walkerSpeed / clipSpeed));
            }
            if (isIdle)
                idles.Add(clip.Name);
        }

        if (walks.Count == 0 && near.Clips.Count > 0)
        {
            string fallback = near.Clips.Keys.Order(StringComparer.Ordinal).First();
            walks.Add(new SplatWalk(fallback, 1F, 1F));
        }
        if (idles.Count == 0 && near.Clips.Count > 0)
            idles.Add(near.Clips.Keys.Order(StringComparer.Ordinal).First());

        SplatFigure figure = new(bodyId, near.Appearance, [.. walks], [.. idles], tuning.CrossfadeSeconds);
        motionBankFigures.Add(bodyId, figure);
        return figure;
    }

    private ContentReference Reference(DaggerfallArtFile file) => content().ResolveReference(new ContentResolveRequest(file.Path, file.Sha256));
}
