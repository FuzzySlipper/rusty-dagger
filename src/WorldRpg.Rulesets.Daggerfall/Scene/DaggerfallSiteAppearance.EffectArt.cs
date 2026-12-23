using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>
/// World effects drawn in refreshed art, and the spells in flight. A spell flies as its element's missile and lands
/// as its impact, both classic animated sprites. The bright elements (fire, shock, magic) and the sparkle shine over
/// their own colours through emission at <see cref="DaggerfallSiteLightingTuning.SpellGlow"/>, so above 1 they bloom,
/// in either art. With refreshed art each effect draws its refreshed atlas at its own size, anchor, frames and rate, the
/// bright ones added to the scene rather than laid over it, and a flying spell trails glowing particles that burst where it lands. A human enemy whose corpse
/// is the sprite every human class shares lies as the refreshed bone pile mesh instead, which is no one in particular,
/// and a bone pile placed in a dungeon draws as the same mesh. Classic art draws the classic sprites alone.
/// </summary>
internal sealed partial class DaggerfallSiteAppearance
{
    private readonly Dictionary<string, (RenderResource Texture, DaggerfallEffectArt Art)> refreshedEffects = new(StringComparer.Ordinal);
    private readonly Dictionary<long, (EffectVisual Visual, int Element, PresentationEmitter? Trail, ulong TrailId)> spellFlightVisuals = [];
    private Func<bool> drawRefreshedEffects = () => false;
    private readonly Dictionary<string, SpriteAtlas> personAtlases = new(StringComparer.Ordinal);
    private IPresentationService? particles;
    private RenderResource? particleGlow;
    // The wisp strands the art pack draws (frames side by side), and the particles each spectre drawn as its splat body is
    // wreathed in (#11505): its emitters, a layer's heights after another's, and the layers they are made by.
    private (RenderResource Texture, ushort Frames)? particleWisp;
    private readonly Dictionary<long, List<(PresentationEmitter Emitter, ulong Id)>> spectralWreaths = [];
    private IReadOnlyList<DaggerfallSpectralParticles> spectralWreath = [];
    private IAnimationService? meshes;
    // Each sprite mesh's model, its width across, its glowing slots, and for a hanging one what it hangs as, the bodies
    // its rig names and the height it hangs from, read as its art is admitted.
    private readonly Dictionary<(int Archive, int Record), (RenderResource Model, float Width, Vector2 Size, IReadOnlyList<uint> Glow,
        (DaggerfallHangingKind Kind, DaggerfallHangingRig Rig, float Height)? Hangs)> worldMeshes = [];

    /// <summary>
    /// Admits the refreshed set's world effects and particle glow, drawn whenever <paramref name="refreshed"/> answers
    /// that the run does not draw classic art.
    /// </summary>
    /// <param name="report">Told, once each, of a hanging mesh whose rig could not hang: it loses only its swinging, so its
    /// sprite is drawn in its place.</param>
    internal void UseEffectArt(IPresentationService presentation, IAnimationService animation, DaggerfallArtReplacements art, Func<bool> refreshed,
        Action<string>? report = null)
    {
        particles = presentation;
        meshes = animation;
        drawRefreshedEffects = refreshed;
        foreach (NormalizedClassicEffect effect in classicEffects.Values.OrderBy(effect => effect.Name, StringComparer.Ordinal))
        {
            if (!art.Effects.TryGetValue(effect.MediaId, out DaggerfallEffectArt? effectArt)) continue;
            RenderResourceInfo texture = appearance.OpenTexture(content, effectArt.Path, effectArt.Sha256, TextureFilter.Linear);
            ownedResources.Add(texture.Handle);
            refreshedEffects.Add(effect.Name, (texture.Handle, effectArt));
        }
        if (art.EffectGlow is { } glow)
        {
            RenderResourceInfo texture = appearance.OpenTexture(content, glow.Path, glow.Sha256, TextureFilter.Linear);
            ownedResources.Add(texture.Handle);
            particleGlow = texture.Handle;
        }
        if (art.EffectWisp is { } wisp)
        {
            RenderResourceInfo texture = appearance.OpenTexture(content, wisp.File.Path, wisp.File.Sha256, TextureFilter.Linear);
            ownedResources.Add(texture.Handle);
            particleWisp = (texture.Handle, wisp.Frames);
        }
        // Each model is drawn at its placed width from its width across (x), as the Engine admitted it.
        Dictionary<string, (RenderResource Model, float Width)> models = new(StringComparer.Ordinal);
        foreach (var ((archive, record), mesh) in art.Meshes)
        {
            if (!models.TryGetValue(mesh.File.Path, out var model))
            {
                using ContentReference reference = content.ResolveReference(new ContentResolveRequest(mesh.File.Path, mesh.File.Sha256));
                RenderResource opened = animation.OpenAnimatedMeshFromContent(new(reference));
                ownedResources.Add(opened);
                AnimatedMeshInfo info = animation.ReadMeshInfo(opened);
                model = (opened, info.BoundsMax.X - info.BoundsMin.X);
                models.Add(mesh.File.Path, model);
            }
            (DaggerfallHangingKind, DaggerfallHangingRig, float)? hangs = null;
            if (mesh.Hangs is { } kind)
            {
                try
                {
                    hangs = (kind, DaggerfallHangingRig.Read(animation.ReadJoints(model.Model).Span, $"{archive}-{record}"),
                        DaggerfallHangingRig.Height(animation, model.Model, $"{archive}-{record}"));
                }
                catch (InvalidDataException refused)
                {
                    report?.Invoke($"{refused.Message} Its sprite is drawn in its place.");
                    continue;
                }
            }
            worldMeshes.Add((archive, record), (model.Model, model.Width, mesh.Size, mesh.Glow, hangs));
        }
        splatCharacters = art.SplatEnemies;
        foreach (ActorVisual visual in actors.Values) AttachCorpseMesh(visual);
        foreach (DecorationVisual decoration in decorations)
        {
            decoration.Animal = splatCharacters?.ForScenery(decoration.Definition.Source);
            AttachDecorationMesh(decoration);
        }
        UseSurfaceArt(art);
    }

    /// <summary>
    /// A refreshed mesh standing in for a classic sprite cut from <paramref name="source"/>, the scale that draws it at its own
    /// placed width, and its glowing slots; null when the refreshed set has no mesh for it.
    /// </summary>
    private (Appearance Appearance, float Scale, IReadOnlyList<uint> Glow)? WorldMesh((int Archive, int Record)? source) =>
        source is { } key && meshes is not null && worldMeshes.TryGetValue(key, out var mesh)
            ? (meshes.CreateAnimatedMeshAppearance(new(mesh.Model)), mesh.Size.X / mesh.Width, mesh.Glow) : null;

    /// <summary>Gives an actor whose corpse sprite has a refreshed mesh its own appearance of that mesh.</summary>
    private void AttachCorpseMesh(ActorVisual visual)
    {
        if (visual.CorpseMesh is not null || visual.Sprite.Corpse is not { } corpse) return;
        if (WorldMesh(corpse.SourceTexture) is { } mesh) (visual.CorpseMesh, visual.CorpseMeshScale, _) = mesh;
    }

    /// <summary>
    /// Gives a placed decoration whose sprite has a refreshed mesh its own appearance of that mesh, whose glowing slots
    /// shine at the lamps' level as a refreshed lamp's emission map does.
    /// </summary>
    private void AttachDecorationMesh(DecorationVisual decoration)
    {
        if (decoration.Mesh is not null || WorldMesh(decoration.Definition.Source) is not { } mesh) return;
        (decoration.Mesh, decoration.MeshScale, IReadOnlyList<uint> glow) = mesh;
        // A hanging mesh hangs from its sprite's top, so it is drawn at its sprite's height rather than its width.
        if (worldMeshes[decoration.Definition.Source] is { Hangs: { } hangs } hanging)
            (decoration.Hangs, decoration.Model, decoration.MeshScale) = (hangs, hanging.Model, hanging.Size.Y / hangs.Height);
        if (glow.Count == 0) return;
        glowingMeshes.Add((decoration.Mesh, glow));
        LightMesh(decoration.Mesh, glow);
    }

    /// <summary>Gives a standing person the set has art for a refreshed sprite, at the art's own size, on its own base.</summary>
    private void AttachRefreshedPerson(ActorVisual visual)
    {
        if (visual.Refreshed is not null || visual.Defeated) return;
        // A painted hem or foot can reach below the classic frame, so the person stands on the art's own base.
        visual.Refreshed = RefreshedPerson(looks(visual.EntityId), visual.Sprite.SourceTexture, onBase: true, tint: visual.Tint);
    }

    /// <summary>
    /// The refreshed sprite of a person selected by its look (<paramref name="lookId"/>, an art record) or its classic
    /// <paramref name="source"/> at the art's own size, hung from its own pivot or, where <paramref name="onBase"/>
    /// says, from its foot; null where the set has none.
    /// </summary>
    private Appearance? RefreshedPerson(string? lookId, (int Archive, int Record)? source, bool onBase, BillboardMode billboard = BillboardMode.Cylindrical, Color? tint = null)
    {
        if (surfaceArt?.Person(lookId, source) is not { } art) return null;
        if (!personAtlases.TryGetValue(art.File.Path, out SpriteAtlas? atlas))
        {
            RenderResourceInfo texture = appearance.OpenTexture(content, art.File.Path, art.File.Sha256, TextureFilter.Nearest);
            ownedResources.Add(texture.Handle);
            DaggerfallArtRect frame = art.Frames[0];
            atlas = appearance.CreateSpriteAtlas(new SpriteAtlasCreateRequest(texture.Handle, SpriteAtlasAdapter.ToAtlasFrames(art.Width, art.Height,
                [new NormalizedSpriteFrame(0, (int)frame.X, (int)frame.Y, (int)frame.Width, (int)frame.Height)])));
            atlases.Add(atlas);
            personAtlases.Add(art.File.Path, atlas);
        }
        return appearance.CreateSpriteFromAtlas(new SpriteFromAtlasRequest(atlas, 0, onBase ? art.Foot : art.Pivot, art.Size,
            billboard, SpriteSizeMode.World, 0, SpriteDepthPolicy.Default, tint ?? new Color(1F, 1F, 1F, 1F)));
    }

    /// <summary>The sprite a living actor shows: its refreshed one while refreshed art is drawn, else its classic one.</summary>
    private Appearance? DrawnLive(ActorVisual visual) => drawRefreshedEffects() && visual.Refreshed is { } refreshed ? refreshed : ClassicLive(visual);

    /// <summary>
    /// The non-billboarded sprite (<see cref="BillboardMode.None"/>) a sleeping non-rigged resident shows so the
    /// supine bed-aligned transform is honored instead of being overridden by upright cylindrical billboarding.
    /// </summary>
    private Appearance? DrawnSleeping(ActorVisual visual)
    {
        if (visual.Defeated) return null;
        if (drawRefreshedEffects() && visual.Refreshed is not null)
            return visual.SleepingRefreshed ??= RefreshedPerson(looks(visual.EntityId), visual.Sprite.SourceTexture, onBase: true, BillboardMode.None, visual.Tint);
        if (ClassicLive(visual) is null || visual.Atlas is null)
            return null;
        return visual.SleepingClassic ??= CreateSpriteFromExistingAtlas(
            visual.Atlas,
            visual.Texture,
            visual.Sprite,
            visual.Mobile,
            billboardOverride: BillboardMode.None,
            tint: visual.Tint);
    }

    /// <summary>The corpse a defeated actor shows: the refreshed mesh while refreshed art is drawn, else its sprite.</summary>
    private Appearance? DrawnCorpse(ActorVisual visual) => drawRefreshedEffects() && visual.CorpseMesh is { } mesh ? mesh : ClassicCorpse(visual);

    private static bool Additive(string effect) => effect == "magicSparkle"
        || effect.StartsWith("fire", StringComparison.Ordinal) || effect.StartsWith("shock", StringComparison.Ordinal) || effect.StartsWith("magic", StringComparison.Ordinal);

    /// <summary>Starts one effect where it happens, in refreshed art when that is drawn; null when the effect is not published.</summary>
    private EffectVisual? SpawnEffect(string name, WorldPoint position, PresentationEventIdentity identity,
        string? activeInstance = null, long? target = null, long? source = null, ulong? item = null)
    {
        if (EffectSprite(name) is not { } sprite) return null;
        EffectVisual spawned = new(DaggerfallPresentationObjectIds.TakeTransient(), position, sprite.Atlas, sprite.Visual, sprite.Playback)
        { ActiveInstance = activeInstance, TargetActor = target, SourceActor = source, SourceItem = item, Refreshed = sprite.Refreshed };
        effects.Add(spawned);
        return spawned;
    }

    /// <summary>
    /// One effect's sprite, playing, in refreshed art when that is drawn: at its world size, or <paramref name="scale"/>
    /// times it; null when the effect is not published.
    /// </summary>
    private (SpriteAtlas Atlas, Appearance Visual, SpritePlayback Playback, bool Refreshed)? EffectSprite(string name, float scale = 1F)
    {
        if (!classicEffects.TryGetValue(name, out NormalizedClassicEffect? effect)) return null;
        bool refreshed = drawRefreshedEffects() && refreshedEffects.ContainsKey(name);
        SpriteAtlas? atlas = null;
        Appearance? visual = null;
        SpritePlayback? playback = null;
        try
        {
            SpriteFromAtlasRequest request;
            uint[] sequence;
            float rate;
            bool loops;
            if (refreshed)
            {
                // The refreshed effect plays its own frames at its own size, anchor and rate: nothing of the classic effect places it.
                (RenderResource texture, DaggerfallEffectArt art) = refreshedEffects[name];
                SpriteAtlasFrame[] frames = SpriteAtlasAdapter.ToAtlasFrames(art.Width, art.Height, art.Frames.Select((frame, index) =>
                    new NormalizedSpriteFrame((uint)index, (int)frame.X, (int)frame.Y, (int)frame.Width, (int)frame.Height)).ToArray());
                atlas = appearance.CreateSpriteAtlas(new SpriteAtlasCreateRequest(texture, frames));
                (sequence, rate, loops) = ([.. art.Sequence.Select(index => (uint)index)], art.FramesPerSecond, art.Loops);
                SpriteMaterialDescriptor material = new(SpriteLightingMode.Unlit, default, default, 1f, 0f,
                    SpriteAlphaMode.Blend, .5f, SpriteShadowPolicy.None, Additive(name) ? SpriteBlendMode.Additive : SpriteBlendMode.Alpha, .15f);
                request = new SpriteFromAtlasRequest(atlas, sequence[0], art.Pivot, art.Size * scale, BillboardMode.Spherical, SpriteSizeMode.World, 0,
                    SpriteDepthPolicy.Default, new Color(1F, 1F, 1F, 1F), Additive(name) ? Glowing(material, texture, lighting.SpellGlow) : material);
            }
            else
            {
                RenderResourceInfo texture = ClassicEffectTexture(effect);
                SpriteAtlasFrame[] frames = SpriteAtlasAdapter.ToAtlasFrames(effect.AtlasWidth, effect.AtlasHeight,
                    effect.Frames.Select(frame => new NormalizedSpriteFrame(frame.Id, frame.X, frame.Y, frame.Width, frame.Height)).ToArray());
                atlas = appearance.CreateSpriteAtlas(new SpriteAtlasCreateRequest(texture.Handle, frames));
                (sequence, rate, loops) = ([.. effect.Sequence.Select(index => effect.Frames.Single(frame => frame.Id == index).Id)], effect.FramesPerSecond, effect.Loops);
                request = new SpriteFromAtlasRequest(atlas, sequence[0], effect.Pivot, effect.DisplaySize * scale, BillboardMode.Cylindrical, SpriteSizeMode.World, 0,
                    SpriteDepthPolicy.Default, new Color(1F, 1F, 1F, 1F));
                if (Additive(name)) request = request with { Material = Glowing(request.Material, texture.Handle, lighting.SpellGlow) };
            }
            visual = appearance.CreateSpriteFromAtlas(request);
            SpritePlaybackFrame[] playbackFrames = SpriteAtlasAdapter.ToPlaybackFrames(sequence, rate);
            playback = appearance.CreateSpritePlayback(new SpritePlaybackCreateRequest(visual, atlas, playbackFrames, Array.Empty<SpritePlaybackMarker>(), loops ? SpritePlaybackLoopMode.Loop : SpritePlaybackLoopMode.OneShot, 1d));
            appearance.ControlSpritePlayback(new SpritePlaybackControlRequest(playback, SpritePlaybackControl.Start));
            return (atlas, visual, playback, refreshed);
        }
        catch
        {
            playback?.Dispose();
            visual?.Dispose();
            atlas?.Dispose();
            throw;
        }
    }

    /// <summary>Keeps one missile visual (and, in refreshed art, its trail) on each spell in flight, and retires those that landed.</summary>
    private void ReconcileSpellFlights(IReadOnlyList<DaggerfallDungeonSpellFlightView> flights)
    {
        HashSet<long> live = [.. flights.Select(flight => flight.Sequence)];
        foreach (long landed in spellFlightVisuals.Keys.Where(sequence => !live.Contains(sequence)).ToArray())
        {
            var (visual, _, trail, _) = spellFlightVisuals[landed];
            spellFlightVisuals.Remove(landed);
            effects.Remove(visual);
            Retire(visual);
            if (trail is not null) Retire(trail);
        }
        foreach (DaggerfallDungeonSpellFlightView flight in flights)
        {
            if (spellFlightVisuals.TryGetValue(flight.Sequence, out var flying))
            {
                flying.Visual.Position = flight.Position;
                if (flying.Trail is { } trail) particles!.UpdateEmitter(trail, Trail(flying.TrailId, flight.Sequence, flight.Element, flight.Position.ToVector()));
                continue;
            }
            if (DaggerfallSpellElements.Name(flight.Element) is not { } element
                || SpawnEffect($"{element}Missile", flight.Position, Event(0, 0, checked((ulong)flight.Sequence), 0, "spell-flight")) is not { } spawned) continue;
            ulong trailId = DaggerfallPresentationObjectIds.TakeTransient();
            PresentationEmitter? emitter = spawned.Refreshed && particles is not null && particleGlow is not null
                ? particles.CreateEmitter(Trail(trailId, flight.Sequence, flight.Element, flight.Position.ToVector())) : null;
            spellFlightVisuals.Add(flight.Sequence, (spawned, flight.Element, emitter, trailId));
        }
    }

    /// <summary>Starts a landed spell's impact where it struck, bursting into particles in refreshed art.</summary>
    private void SpawnSpellImpact(long sequence, int element, Vector3 position)
    {
        if (DaggerfallSpellElements.Name(element) is not { } name
            || SpawnEffect($"{name}Impact", WorldPoint.From(position), Event(0, 0, checked((ulong)sequence), 0, "spell-impact")) is not { Refreshed: true }
            || particles is null || particleGlow is null) return;
        particles.EmitParticles(Particles(DaggerfallPresentationObjectIds.TakeTransient(), $"daggerfall.spell-impact.{sequence}", element, position,
            rate: 0, burst: 24, lifetime: (.35f, .7f), speed: 2.5f, size: .3f));
    }

    private PresentationParticleDescriptor Trail(ulong id, long sequence, int element, Vector3 position) =>
        Particles(id, $"daggerfall.spell-trail.{sequence}", element, position, rate: 40, burst: 0, lifetime: (.25f, .5f), speed: .3f, size: .25f);

    private PresentationParticleDescriptor Particles(ulong id, string signal, int element, Vector3 position, float rate, uint burst,
        (float Min, float Max) lifetime, float speed, float size)
    {
        Color color = ParticleColor(element);
        return new PresentationParticleDescriptor(id, signal, new PresentationAnchor(PresentationAnchorKind.World, position, 0, Vector3.Zero),
            PresentationParticleVisual.Billboard, new RenderResourceReference(particleGlow!), 1, rate, burst, lifetime.Min, lifetime.Max,
            new Vector3(-speed), new Vector3(speed), Vector3.Zero,
            new PresentationParticleScalarKey[] { new(0, size), new(1, size * .2f) },
            new PresentationParticleColorKey[] { new(0, color), new(1, color with { A = 0 }) },
            0, (ulong)id, 96, true, false, default, ReadOnlyMemory<PresentationParticleCollisionVolume>.Empty, PresentationParticleSizeMode.World,
            Additive($"{DaggerfallSpellElements.Name(element)}Missile") ? PresentationParticleBlendMode.Additive : PresentationParticleBlendMode.Alpha, .1f);
    }

    /// <summary>
    /// Keeps a mist rising round each spectre drawn as its splat body, its source at the spectre's feet as it moves, so it trails
    /// behind; retires the mist of each no longer drawn so. Refreshed art only, which alone draws splat bodies.
    /// </summary>
    private void ReconcileSpectralWreaths(List<(long Actor, Vector3 Feet)> spectres)
    {
        foreach (long gone in spectralWreaths.Keys.Where(actor => !spectres.Exists(spectre => spectre.Actor == actor)).ToArray())
        {
            foreach ((PresentationEmitter emitter, _) in spectralWreaths[gone]) Retire(emitter);
            spectralWreaths.Remove(gone);
        }
        if (particles is null || particleGlow is null) return;
        foreach ((long actor, Vector3 feet) in spectres)
        {
            (DaggerfallSpectralParticles Layer, float Height, string Signal)[] emitted = [.. spectralWreath.SelectMany((layer, index) =>
                layer.Heights.Select((height, at) => (layer, height, $"daggerfall.spectral.{actor}.{index}.{at}")))];
            if (spectralWreaths.TryGetValue(actor, out var wreathed))
                foreach (((PresentationEmitter emitter, ulong id), var made) in wreathed.Zip(emitted))
                    particles.UpdateEmitter(emitter, Wreath(id, made.Signal, feet + (Vector3.UnitY * made.Height), made.Layer));
            else
                spectralWreaths.Add(actor, [.. emitted.Select(made =>
                {
                    ulong id = DaggerfallPresentationObjectIds.TakeTransient();
                    return (particles.CreateEmitter(Wreath(id, made.Signal, feet + (Vector3.UnitY * made.Height), made.Layer)), id);
                })]);
        }
    }

    /// <summary>One emitter of a spectre's wreath: a wisp layer plays the wisp strands once through each particle's life.</summary>
    private PresentationParticleDescriptor Wreath(ulong id, string signal, Vector3 at, DaggerfallSpectralParticles layer)
    {
        (RenderResource texture, ushort frames) = layer.Wisp && particleWisp is { } wisp ? wisp : (particleGlow!, (ushort)1);
        float framesPerSecond = frames > 1 ? frames / ((layer.Lifetime.X + layer.Lifetime.Y) / 2) : 0;
        return new(id, signal, new PresentationAnchor(PresentationAnchorKind.World, at, 0, Vector3.Zero),
            PresentationParticleVisual.Billboard, new RenderResourceReference(texture), frames, layer.Rate, 0, layer.Lifetime.X, layer.Lifetime.Y,
            new Vector3(-layer.Drift, 0, -layer.Drift), new Vector3(layer.Drift, layer.Rise, layer.Drift), Vector3.Zero,
            new PresentationParticleScalarKey[] { new(0, layer.Size.X), new(1, layer.Size.Y) }, layer.ColorCurve(),
            framesPerSecond, id, layer.MaximumAlive, true, false, default, ReadOnlyMemory<PresentationParticleCollisionVolume>.Empty,
            PresentationParticleSizeMode.World, layer.Additive ? PresentationParticleBlendMode.Additive : PresentationParticleBlendMode.Alpha, .2F);
    }

    /// <summary>Each element's particle colour: brighter, fuller versions of its light.</summary>
    private static Color ParticleColor(int element) => element switch
    {
        0 => new(1f, .55f, .2f, .9f),
        1 => new(.75f, .9f, 1f, .8f),
        2 => new(.45f, .85f, .3f, .7f),
        3 => new(.6f, .8f, 1f, .9f),
        _ => new(.55f, .95f, .8f, .9f),
    };
}
