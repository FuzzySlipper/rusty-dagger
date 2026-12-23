using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Presentation;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

internal sealed partial class DaggerfallSiteAppearance
{
    private readonly List<DecorationVisual> decorations = [];
    private readonly List<DecorationSprite> decorationSprites = [];
    private readonly Dictionary<string, SpriteAtlas> decorationAtlases = new(StringComparer.Ordinal);
    private readonly List<RenderResource> decorationResources = [];
    private readonly Dictionary<string, RenderResource> decorationGlowMaps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RenderResource> decorationTextures = new(StringComparer.Ordinal);
    private readonly List<Appearance> glowingDecorations = [];
    private readonly List<(Appearance Mesh, IReadOnlyList<uint> Slots)> glowingMeshes = [];
    private float lampLevel;
    private Func<(int Archive, int Record), bool> grownInField = _ => false;
    /// <summary>The splat characters the refreshed set has, among them the domestic animals that stand in for scenery flats.</summary>
    private DaggerfallSplatEnemies? splatCharacters;
    /// <summary>The height of the open ground under a scene point, or null where none is known (an interior, ground not yet in).</summary>
    private Func<Vector3, float?> openGround = _ => null;
    /// <summary>
    /// How far from its flat's own foot an animal may be moved to the open ground under it. Classic exterior flats are sunk a
    /// little into the ground, which hides a sprite's foot but buries a body's; ground further off than this is not the ground
    /// the flat was placed on (a raised floor, a step), so the flat's own foot stands.
    /// </summary>
    private const float AnimalGroundReach = .25F;
    private static readonly ActorActivity Resting = new(ActorActivityKind.Idle, 0, 0, 0, 0, 0);

    private sealed record DecorationVisual(DaggerfallSiteDecoration Definition, ulong Ordinal)
    {
        /// <summary>
        /// Its classic summer and winter sprites, built the first time classic art draws them: a decoration the refreshed
        /// set draws anew builds none while refreshed art is drawn.
        /// </summary>
        internal DecorationSprite? Summer { get; set; }
        internal DecorationSprite? Winter { get; set; }
        /// <summary>The refreshed mesh drawn in place of its sprite while refreshed art is drawn, when the refreshed set has one.</summary>
        internal Appearance? Mesh { get; set; }
        internal float MeshScale { get; set; } = 1f;
        /// <summary>How its mesh hangs and swings, and the model it is drawn from, when it is a hanging root, chain, cage or lantern.</summary>
        internal (DaggerfallHangingKind Kind, DaggerfallHangingRig Rig, float Height)? Hangs { get; set; }
        internal RenderResource? Model { get; set; }
        /// <summary>Where a hanging mesh hangs once <see cref="DaggerfallHanging"/> has fitted it clear of what is around it.</summary>
        internal Transform? HangingPose { get; set; }
        /// <summary>Whether it swings now, when it casts no shadow.</summary>
        internal bool Swinging { get; set; }
        /// <summary>The refreshed sprites drawn in place of its classic ones while refreshed art is drawn, where the refreshed set has them.</summary>
        internal DecorationSprite? RefreshedSummer { get; set; }
        internal DecorationSprite? RefreshedWinter { get; set; }
        /// <summary>The splat animal standing in its place while refreshed art is drawn, when its flat is a domestic animal's.</summary>
        internal string? Animal { get; set; }
    }

    private sealed class DecorationSprite(Appearance visual)
    {
        internal Appearance Visual { get; } = visual;
        internal SpritePlayback? Playback { get; set; }
    }

    private void AdmitDecorations(DaggerfallSiteProfile inputs)
    {
        foreach (var decoration in inputs.Decorations)
        {
            DecorationVisual visual = new(decoration, NextLocationVisualOrdinal());
            visual.Animal = splatCharacters?.ForScenery(decoration.Source);
            AttachDecorationMesh(visual);
            AttachDecorationSprites(visual);
            decorations.Add(visual);
            if (!drawRefreshedEffects() || visual.Mesh is null && visual.RefreshedSummer is null) ClassicDecoration(visual, winter: false);
            if (!drawRefreshedEffects() || visual.Mesh is null && visual.RefreshedWinter is null) ClassicDecoration(visual, winter: true);
        }
    }

    /// <summary>A decoration's classic sprite in summer or winter, built the first time it is drawn.</summary>
    private DecorationSprite ClassicDecoration(DecorationVisual decoration, bool winter)
    {
        if ((winter ? decoration.Winter : decoration.Summer) is { } built) return built;
        DaggerfallSiteDecoration definition = decoration.Definition;
        if (winter && definition.Summer == definition.Winter) return decoration.Winter = ClassicDecoration(decoration, winter: false);
        DecorationSprite created = winter
            ? CreateDecorationSprite(definition.Winter, definition.BaseAligned, Material(definition), GivesLight(definition, definition.WinterSource))
            : CreateDecorationSprite(definition.Summer, definition.BaseAligned, Material(definition), GivesLight(definition, definition.Source));
        return winter ? decoration.Winter = created : decoration.Summer = created;
    }

    /// <summary>
    /// The classic props besides the lamps that give light, as the donor marks them emissive: the fireplace, the glowing
    /// statue, the brewing potion, the Mantellan Crux's fire and the magic decorations. The lamps (archive 210) that burn
    /// are the importer's: it publishes each one beside the light it sheds.
    /// </summary>
    private static readonly IReadOnlyDictionary<int, int[]> GlowingProps = new Dictionary<int, int[]>
    {
        [87] = [0], [101] = [2, 3, 5, 6, 7, 8, 9, 11, 12], [190] = [3, 4, 5], [200] = [7, 8, 9, 10], [202] = [2], [208] = [2],
        [253] = [10, 17, 18, 19, 22, 41, 48, 49, 50, 51, 52, 75, 77], [356] = [0, 2, 3], [380] = [3], [434] = [3],
    };

    /// <summary>Whether <paramref name="decoration"/>, drawn as <paramref name="source"/>, gives light: a burning lamp, or a prop the donor marks emissive.</summary>
    private static bool GivesLight(DaggerfallSiteDecoration decoration, (int Archive, int Record) source) =>
        decoration.Lamp || GlowingProps.TryGetValue(source.Archive, out int[]? records) && records.Contains(source.Record);

    /// <summary>
    /// A decoration takes the light around it and casts a shadow, except one that gives light. A tree or plant from the
    /// nature archives leans in the wind as wild nature does.
    /// </summary>
    private SpriteMaterialDescriptor Material(DaggerfallSiteDecoration decoration)
    {
        SpriteMaterialDescriptor lit = GivesLight(decoration, decoration.Source) ? LitSprite : CastingSprite;
        return DaggerfallNatureArchives.Contains(decoration.Source.Archive) ? sprites.Flora(lit) : lit;
    }

    /// <summary>A sprite that gives light, under <paramref name="material"/>: what <paramref name="map"/> holds shines at the lamps' level.</summary>
    private SpriteMaterialDescriptor Lamp(SpriteMaterialDescriptor material, RenderResource map) => Glowing(material, map, lampLevel);

    /// <summary>
    /// A classic decoration's sprite. A light source takes the light around it like any sprite and shines over it through
    /// emission, with its own texture as the map, as the donor reuses a lamp's colours for its glow.
    /// </summary>
    private DecorationSprite CreateDecorationSprite(NormalizedBillboardSprite sprite, bool baseAligned, SpriteMaterialDescriptor material, bool givesLight)
    {
        if (!decorationAtlases.TryGetValue(sprite.TexturePath, out var atlas))
        {
            var resource = appearance.OpenTexture(content, sprite.TexturePath, sprite.TextureSha256);
            decorationResources.Add(resource.Handle);
            decorationTextures.Add(sprite.TexturePath, resource.Handle);
            var frames = SpriteAtlasAdapter.ToAtlasFrames(sprite.AtlasWidth, sprite.AtlasHeight,
                sprite.Frames.Select(frame => new NormalizedSpriteFrame(frame.Id, frame.X, frame.Y,
                    frame.Width, frame.Height, frame.DisplaySize)).ToArray());
            atlas = appearance.CreateSpriteAtlas(new(resource.Handle, frames));
            decorationAtlases.Add(sprite.TexturePath, atlas);
        }
        var result = new DecorationSprite(appearance.CreateSpriteFromAtlas(new(atlas, sprite.InitialFrameId,
            baseAligned ? new Vector2(.5f, 0f) : sprite.Pivot, sprite.Size, sprites.Decorations,
            SpriteSizeMode.World, 0, SpriteDepthPolicy.Default, new Color(1f, 1f, 1f, 1f),
            givesLight ? Lamp(material, decorationTextures[sprite.TexturePath]) : material)));
        if (givesLight) glowingDecorations.Add(result.Visual);
        decorationSprites.Add(result);
        StartDecorationPlayback(result, atlas, [.. sprite.Frames.Select(frame => frame.Id)], sprite.FramesPerSecond);
        return result;
    }

    /// <summary>Gives a placed decoration the refreshed sprites the set has for its summer and winter records.</summary>
    private void AttachDecorationSprites(DecorationVisual decoration)
    {
        if (surfaceArt is null) return;
        DaggerfallSiteDecoration definition = decoration.Definition;
        if (decoration.RefreshedSummer is null && surfaceArt.Scenery.TryGetValue(definition.Source, out DaggerfallArtSprite? summer))
            decoration.RefreshedSummer = CreateRefreshedDecorationSprite(summer, definition.BaseAligned, Material(definition), GivesLight(definition, definition.Source));
        if (decoration.RefreshedWinter is null && surfaceArt.Scenery.TryGetValue(definition.WinterSource, out DaggerfallArtSprite? winter))
            decoration.RefreshedWinter = definition.WinterSource == definition.Source ? decoration.RefreshedSummer
                : CreateRefreshedDecorationSprite(winter, definition.BaseAligned, Material(definition), GivesLight(definition, definition.WinterSource));
    }

    /// <summary>
    /// A refreshed decoration's sprite, at its own size and pivot (its foot's, when the placement is base-aligned), its frames
    /// numbered from 0 and played in order at its own rate. A light source shines through the emission map cut from its art, or,
    /// where the set has none, through its own texture as a classic one does.
    /// </summary>
    private DecorationSprite CreateRefreshedDecorationSprite(DaggerfallArtSprite art, bool baseAligned, SpriteMaterialDescriptor material, bool givesLight)
    {
        if (!decorationAtlases.TryGetValue(art.File.Path, out var atlas))
        {
            var resource = appearance.OpenTexture(content, art.File.Path, art.File.Sha256, TextureFilter.Nearest);
            decorationResources.Add(resource.Handle);
            decorationTextures.Add(art.File.Path, resource.Handle);
            atlas = appearance.CreateSpriteAtlas(new(resource.Handle, RefreshedSpriteFrames(art)));
            decorationAtlases.Add(art.File.Path, atlas);
        }
        var result = new DecorationSprite(appearance.CreateSpriteFromAtlas(new(atlas, 0, baseAligned ? art.Foot : art.Pivot, art.Size,
            sprites.Decorations, SpriteSizeMode.World, 0, SpriteDepthPolicy.Default, new Color(1f, 1f, 1f, 1f),
            art.Emission is { } emission ? Lamp(material, GlowMap(emission))
                : givesLight ? Lamp(material, decorationTextures[art.File.Path]) : material)));
        if (art.Emission is not null || givesLight) glowingDecorations.Add(result.Visual);
        decorationSprites.Add(result);
        StartDecorationPlayback(result, atlas, [.. art.Frames.Select((_, index) => (uint)index)], art.FramesPerSecond);
        return result;
    }

    /// <summary>A refreshed sprite's frames, numbered from 0 in the order its art states them, which is the order it plays them.</summary>
    private static SpriteAtlasFrame[] RefreshedSpriteFrames(DaggerfallArtSprite art) =>
        SpriteAtlasAdapter.ToAtlasFrames(art.Width, art.Height,
            art.Frames.Select((frame, index) => new NormalizedSpriteFrame((uint)index, (int)frame.X, (int)frame.Y, (int)frame.Width, (int)frame.Height)).ToArray());

    /// <summary>A refreshed lamp's emission map, opened once however many lamps share it.</summary>
    private RenderResource GlowMap(DaggerfallArtFile emission)
    {
        if (!decorationGlowMaps.TryGetValue(emission.Path, out RenderResource? map))
        {
            map = appearance.OpenTexture(content, emission.Path, emission.Sha256, TextureFilter.Nearest).Handle;
            decorationResources.Add(map);
            decorationGlowMaps.Add(emission.Path, map);
        }
        return map;
    }

    /// <summary>Lights the lamps at a level, which is zero while they are out.</summary>
    internal void UpdateLampGlow(float level)
    {
        if (level == lampLevel) return;
        lampLevel = level;
        foreach (Appearance lamp in glowingDecorations)
            appearance.SetSpriteEmission(new(lamp, level));
        foreach ((Appearance mesh, IReadOnlyList<uint> slots) in glowingMeshes) LightMesh(mesh, slots);
    }

    /// <summary>A refreshed mesh's glowing slots at the lamps' level: each shows its emissive map at that strength.</summary>
    private void LightMesh(Appearance mesh, IReadOnlyList<uint> slots) => meshes!.UpdateAnimatedMeshMaterialFactors(new(mesh,
        slots.Select(slot => new MeshMaterialFactors(slot, false, default, true, Vector3.One, lampLevel)).ToArray()));

    private void StartDecorationPlayback(DecorationSprite result, SpriteAtlas atlas, uint[] frames, float framesPerSecond)
    {
        if (frames.Length <= 1 || framesPerSecond <= 0f) return;
        result.Playback = appearance.CreateSpritePlayback(new(result.Visual, atlas,
            SpriteAtlasAdapter.ToPlaybackFrames(frames, framesPerSecond),
            Array.Empty<SpritePlaybackMarker>(), SpritePlaybackLoopMode.Loop, 1d));
        appearance.ControlSpritePlayback(new(result.Playback, SpritePlaybackControl.Start));
    }

    /// <summary>
    /// Leaves to the flora field each placed nature decoration whose drawn record <paramref name="grown"/> answers the field
    /// grows, as its record's mesh, where <see cref="PlacedNature"/> says it stands; the site draws the others itself.
    /// </summary>
    internal void UseNatureField(Func<(int Archive, int Record), bool> grown) => grownInField = grown;

    /// <summary>Stands the domestic animals on the open ground <paramref name="ground"/> answers under a scene point.</summary>
    internal void UseOpenGround(Func<Vector3, float?> ground) => openGround = ground;

    /// <summary>Where each placed nature decoration stands in the world, its foot, with its summer and winter records.</summary>
    internal IEnumerable<(Vector3 Foot, (int Archive, int Record) Summer, (int Archive, int Record) Winter)> PlacedNature() => decorations
        .Where(decoration => DaggerfallNatureArchives.Contains(decoration.Definition.Source.Archive))
        .Select(decoration => (Compose(worldAppearance.Transform, new Transform(Foot(decoration.Definition), Quaternion.Identity, Vector3.One)).Translation,
            decoration.Definition.Source, decoration.Definition.WinterSource));

    /// <summary>The floor a decoration's sprite stands on: its position less its pivot's share of its height.</summary>
    private static Vector3 Foot(DaggerfallSiteDecoration decoration) =>
        decoration.Position.ToVector() - (Vector3.UnitY * (decoration.BaseAligned ? 0f : decoration.Summer.Pivot.Y * decoration.Summer.Size.Y));

    /// <summary>The sprite a decoration draws now: its refreshed one while refreshed art is drawn and the set has it, else its classic one.</summary>
    private DecorationSprite DrawnDecoration(DecorationVisual decoration) => winterMaterials
        ? (drawRefreshedEffects() ? decoration.RefreshedWinter : null) ?? ClassicDecoration(decoration, winter: true)
        : (drawRefreshedEffects() ? decoration.RefreshedSummer : null) ?? ClassicDecoration(decoration, winter: false);

    private void AppendDecorationFacts(List<AppearanceFact> facts, int slot)
    {
        bool refreshed = drawRefreshedEffects();
        foreach (var decoration in decorations)
        {
            if (grownInField(winterMaterials ? decoration.Definition.WinterSource : decoration.Definition.Source)) continue;
            ulong id = DaggerfallPresentationObjectIds.LocationVisual(slot, decoration.Ordinal);
            // A domestic animal stands where its flat stands, resting in its idle, unless the splat characters are off.
            if (refreshed && decoration.Animal is { } animal
                && enemySplats()?.Show(id, 0, null, null, animal, Resting, false, null, null) is { } drawn)
            {
                facts.Add(new(id, false, 0, AnimalPose(decoration, drawn.Scale), drawn.Appearance, worldAppearance.Visible, worldAppearance.Layer));
                continue;
            }
            if (refreshed && decoration.Mesh is { } mesh)
            {
                facts.Add(new(id, false, 0, MeshPose(decoration), mesh,
                    worldAppearance.Visible, worldAppearance.Layer, decoration.Swinging ? ShadowCasting.None : ShadowCasting.Cast));
                continue;
            }
            facts.Add(new(id, false, 0,
                Compose(worldAppearance.Transform, new Transform(decoration.Definition.Position.ToVector(), Quaternion.Identity, Vector3.One)),
                DrawnDecoration(decoration).Visual, worldAppearance.Visible, worldAppearance.Layer));
        }
    }

    /// <summary>
    /// Where a decoration's mesh stands: on the floor its sprite stands on, the sprite's position less its pivot's share of its
    /// height, across the sprite's width. A hanging mesh so hangs from the sprite's top; each turns its own way about the
    /// vertical, so a room of them do not all face alike, and stands where it was fitted once fitted.
    /// </summary>
    private Transform MeshPose(DecorationVisual decoration)
    {
        if (decoration.HangingPose is { } fitted) return fitted;
        Quaternion turn = decoration.Hangs is null ? Quaternion.Identity
            : Quaternion.CreateFromAxisAngle(Vector3.UnitY, StableHash.Fnv1a64(decoration.Definition.Id) % 360 * MathF.PI / 180);
        return Compose(worldAppearance.Transform, new Transform(Foot(decoration.Definition), turn, new Vector3(decoration.MeshScale)));
    }

    /// <summary>
    /// Where a domestic animal stands: on the open ground under its flat where that is within <see cref="AnimalGroundReach"/>
    /// of the flat's own floor, else on that floor, at <paramref name="scale"/>, facing its own way about the vertical from its
    /// placement's id, so a pen of them do not all face alike.
    /// </summary>
    private Transform AnimalPose(DecorationVisual decoration, float scale)
    {
        Transform pose = Compose(worldAppearance.Transform, new Transform(Foot(decoration.Definition),
            PartsRigFigure.Facing(StableHash.Fnv1a64(decoration.Definition.Id) % 360 * MathF.PI / 180), new Vector3(scale)));
        return openGround(pose.Translation) is float ground && MathF.Abs(ground - pose.Translation.Y) <= AnimalGroundReach
            ? pose with { Translation = pose.Translation with { Y = ground } }
            : pose;
    }

    /// <summary>The active site's hanging meshes, drawn in place of their sprites while refreshed art is drawn: what <see cref="DaggerfallHanging"/> swings.</summary>
    internal IEnumerable<DaggerfallHangingPiece> HangingPieces() => decorations
        .Where(decoration => decoration is { Hangs: not null, Mesh: not null, Model: not null })
        .Select(decoration => new DaggerfallHangingPiece(decoration.Definition.Id, $"{decoration.Definition.Source.Archive}-{decoration.Definition.Source.Record}", decoration.Hangs!.Value.Kind,
            decoration.Mesh!, DaggerfallPresentationObjectIds.LocationVisual(DaggerfallPresentationObjectIds.ActiveLocationSlot, decoration.Ordinal), decoration.Model!,
            decoration.Hangs.Value.Rig, decoration.Hangs.Value.Height, MeshPose(decoration), Compose(worldAppearance.Transform, new Transform(decoration.Definition.Position.ToVector(), Quaternion.Identity, Vector3.One)).Translation,
            decoration.Definition.Light));

    /// <summary>Hangs a hanging mesh where it was fitted clear of what is around it.</summary>
    internal void PlaceHanging(string id, Transform pose)
    {
        foreach (DecorationVisual decoration in decorations)
            if (decoration.Definition.Id == id) decoration.HangingPose = pose;
    }

    /// <summary>Marks a hanging mesh swinging or at rest: swinging, it casts no shadow, which would be drawn again every frame it moves.</summary>
    internal void SwingHanging(string id, bool swinging)
    {
        foreach (DecorationVisual decoration in decorations)
            if (decoration.Definition.Id == id) decoration.Swinging = swinging;
    }

    private void AdvanceDecorations()
    {
        bool refreshed = drawRefreshedEffects();
        foreach (var decoration in decorations)
            // A decoration drawn as its refreshed mesh has no sprite playing.
            if (!(refreshed && decoration.Mesh is not null) && DrawnDecoration(decoration).Playback is { } playback)
                appearance.AdvanceSpritePlayback(new(playback));
    }

    /// <summary>
    /// Told as the decorations' meshes are retired, before any is let go, so whatever swings them lets go of the
    /// instances and ragdolls it made of them first: no instance may outlive its appearance.
    /// </summary>
    internal Action? DecorationsRetiring { get; set; }

    private IEnumerable<IDisposable> TakeDecorationResources()
    {
        DecorationsRetiring?.Invoke();
        List<IDisposable> values = [];
        foreach (var sprite in decorationSprites)
        {
            if (sprite.Playback is { } playback) values.Add(playback);
            values.Add(sprite.Visual);
        }
        values.AddRange(decorations.Select(decoration => decoration.Mesh).OfType<Appearance>());
        values.AddRange(decorationAtlases.Values);
        values.AddRange(decorationResources);
        decorations.Clear();
        decorationSprites.Clear();
        decorationAtlases.Clear();
        decorationResources.Clear();
        decorationGlowMaps.Clear();
        decorationTextures.Clear();
        glowingDecorations.Clear();
        glowingMeshes.Clear();
        return values;
    }
}
