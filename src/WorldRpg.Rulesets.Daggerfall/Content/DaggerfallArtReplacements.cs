using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using WorldRpg.Kit.Presentation;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>
/// Where a replacement image is drawn in the paper doll, in doll units (the classic 110x184 grid). It is the
/// generated image's own rect, independent of its pixel size, and may extend past the doll's frame.
/// </summary>
internal sealed record DaggerfallDollRect(double X, double Y, double Width, double Height)
{
    /// <summary>Metres per doll unit: the doll's 184 units hold a body about 1.8 m tall.</summary>
    internal const double Metres = .01;
}

/// <summary>One refreshed image that stands in for a classic media identity.</summary>
/// <param name="Replaces">The classic media identity it stands in for.</param>
/// <param name="MediaId">Its own media identity.</param>
/// <param name="Path">Its content-root path.</param>
/// <param name="ByteLength">Its length, as promotion recorded it.</param>
/// <param name="Doll">Where the paper doll draws it, for a paper-doll layer.</param>
/// <param name="DyeMask">For clothing, the image of the neutral cloth a dye recolours, and for armour or a weapon, of the
/// bare steel a metal recolours; the same size as this one.</param>
/// <param name="World">For an item's image, the PNG a dropped item stands as on the ground.</param>
/// <param name="Icon">For a held weapon, whose doll layer leaves a gap where the hand holds it, the whole weapon: what the
/// inventory, a shop and the ground draw. It shares the layer's tint, and is drawn in place of it by its own identity.</param>
internal sealed record DaggerfallArtReplacement(string Replaces, string MediaId, string Path, long ByteLength, DaggerfallDollRect? Doll,
    DaggerfallArtImage? DyeMask = null, DaggerfallArtWorldImage? World = null, DaggerfallArtReplacement? Icon = null)
{
    /// <summary>For an item icon, its height standing on the ground, in metres; a worn image stands at its doll height.</summary>
    internal double? Ground { get; init; }

    /// <summary>For a targeting or element tile of the spell makers, its shape: its width over its height.</summary>
    internal double? Aspect { get; init; }

    /// <summary>For the clothed body, the row it is split at for clothing worn above and below, in doll units from its top.</summary>
    internal double? Waist { get; init; }

    /// <summary>
    /// For a worn item whose classic record clears what lies beneath it (a helmet over hair), its own mask: drawn for the
    /// refreshed item and heads, never read from the classic.
    /// </summary>
    internal DaggerfallDollMask? Mask { get; init; }

    /// <summary>The height an item's world image stands on the ground at, in metres: an icon's own, a worn image's doll height.</summary>
    internal double GroundHeight => Ground ?? Doll!.Height * DaggerfallDollRect.Metres;
}

/// <summary>
/// A worn item's own mask: where it is opaque, the paper doll clears what it drew beneath the item. A null
/// <paramref name="Image"/> and <paramref name="Rect"/> state that the refreshed item hides nothing beneath it.
/// </summary>
/// <param name="Rect">Where the mask is drawn, in doll units.</param>
internal sealed record DaggerfallDollMask(DaggerfallArtImage? Image, DaggerfallDollRect? Rect);

/// <summary>One published image of the refreshed art set beside its replacement: its identity, path and length.</summary>
/// <param name="World">For a worn item's dye mask, its PNG the same size as the item's <see cref="DaggerfallArtReplacement.World"/>.</param>
internal sealed record DaggerfallArtImage(string MediaId, string Path, long ByteLength, DaggerfallArtWorldImage? World = null);

/// <summary>A PNG of an item's image for the world, which reads PNG: its file and pixel size.</summary>
internal sealed record DaggerfallArtWorldImage(DaggerfallArtFile File, int Width, int Height);

/// <summary>A rect of an image in pixels, or, for <see cref="DaggerfallEffectArt.Slot"/>, in fractions of a frame.</summary>
internal sealed record DaggerfallArtRect(double X, double Y, double Width, double Height);

/// <summary>
/// One refreshed world effect: a PNG atlas of its frames, each the same box, and its own placement: a frame's world size
/// in metres, the pivot (fractions of a frame, from its left and bottom), the frames in playing order, their rate, and
/// whether it loops; for an inventory glint, also the part of a frame an item's slot holds (fractions, top-down).
/// </summary>
internal sealed record DaggerfallEffectArt(string Replaces, string Path, ContentSha256 Sha256, long ByteLength, int Width, int Height,
    IReadOnlyList<DaggerfallArtRect> Frames, Vector2 Size, Vector2 Pivot, IReadOnlyList<int> Sequence, float FramesPerSecond, bool Loops,
    DaggerfallArtRect? Slot);

/// <summary>
/// The walking test figure the developer command draws every walking person as: one compiled parts rig per view
/// (<see cref="DaggerfallPeopleRigView"/>, by view name), its standing height in rig units, the clips every view
/// holds, its walk and idle among them, its layer stack, and its view sets by name (<c>4</c>, <c>8</c>): which view
/// a camera sees from each direction around it.
/// </summary>
internal sealed record DaggerfallPeopleRig(string Name, float Height, string Walk, string Idle, float CrossfadeSeconds, IReadOnlySet<string> Clips,
    PartsRigLayerStack Layers, IReadOnlyDictionary<string, DaggerfallPeopleRigView> Views,
    IReadOnlyDictionary<string, IReadOnlyList<DaggerfallPeopleRigDirection>> Directions)
{
    /// <summary>The figure seen from view set <paramref name="set"/>, its pages sampled by <paramref name="filter"/> and lit as <paramref name="material"/>.</summary>
    internal PartsRigFigure Figure(string set, TextureFilter filter, SpriteMaterialDescriptor material) => new($"{Name} {set}",
        [.. Directions[set].Select(direction => PartsRigFigureView.AtCamera(Views[direction.View].Model.Path, direction.Angle, direction.Mirror))],
        Height, Walk, Idle, Clips, Layers, CrossfadeSeconds, filter, material);
}

/// <summary>One view's compiled rig: its model document and the pages beside it.</summary>
internal sealed record DaggerfallPeopleRigView(DaggerfallArtFile Model, IReadOnlyList<DaggerfallArtFile> Pages);

/// <summary>A direction of a view set: the view a camera <paramref name="Angle"/> degrees around the figure sees (0 in front, 90 at its left), mirrored or not.</summary>
internal sealed record DaggerfallPeopleRigDirection(string Label, float Angle, string View, bool Mirror);

/// <summary>
/// The gsplat townspeople walking people draw as: their clip packs by the clip each carries (PINOC motions on the Mixamo
/// rig, one clip a pack, named as the pack is listed), each a path in the animations container
/// (<see cref="DaggerfallAnimations"/>), not in the pack; the walks a walker may walk (<paramref name="Walks"/>), the softer
/// ones a walker in a long skirt walks instead (<paramref name="SkirtWalks"/>), and the idles any walker may stand in,
/// each walker playing one of each by its seed; the top joint their pelvis fits move; the producer and licence the
/// packs are associated under; and the characters by asset-pipeline id.
/// </summary>
internal sealed record DaggerfallSplatPeople(IReadOnlyDictionary<string, DaggerfallArtFile> Clips, IReadOnlyList<string> Walks,
    IReadOnlyList<string> SkirtWalks, IReadOnlyList<string> Idles, string Joint, string Producer, string License,
    IReadOnlyDictionary<string, DaggerfallSplatPerson> Characters)
{
    /// <summary>The character that draws each classic townsperson archive, by its id (cast-only characters without an archive are looked up by key).</summary>
    internal IReadOnlyDictionary<int, string> ByArchive { get; } = Characters
        .Where(character => character.Value.Archive is int)
        .ToDictionary(character => character.Value.Archive!.Value, character => character.Key);

    /// <summary>
    /// The character that draws <paramref name="look"/>, an art record: the character keyed by it, else for a classic
    /// townsperson record (<c>npc-</c> and its archive) the character stating that archive; null when the set has none.
    /// </summary>
    internal string? ForLook(string? look) =>
        look is null ? null
        : Characters.ContainsKey(look) ? look
        : look.StartsWith("npc-", StringComparison.Ordinal)
            && int.TryParse(look.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int archive)
            && ByArchive.TryGetValue(archive, out string? character) ? character
        : null;

    private static readonly string[] OwnWalks = ["walk"], OwnIdles = ["idle"];

    /// <summary>The walks <paramref name="person"/>'s walkers walk: its own where it brings its clips, else the skirt walks in a long skirt and the walks otherwise.</summary>
    internal IReadOnlyList<string> WalksOf(DaggerfallSplatPerson person) => person.Clips is not null ? OwnWalks : person.Skirt is null ? Walks : SkirtWalks;

    /// <summary>The idles <paramref name="person"/>'s walkers stand in: its own where it brings its clips, else any of the set's.</summary>
    internal IReadOnlyList<string> IdlesOf(DaggerfallSplatPerson person) => person.Clips is not null ? OwnIdles : Idles;
}

/// <summary>
/// One gsplat character: what asset-pipeline calls it, the classic townsperson art it draws (a texture archive, which
/// walkers wearing it draw as this character, or null for a cast-specific character selected by asset id), its skinned-splat GLB (metres, standing on y = 0, facing +z), the
/// pelvis fit of each clip it plays to its legs, by clip, the colours of its own paint a pixel finish may snap to, its
/// long skirt, or null, its eyes (the splat group its eye Gaussians are in, and its lids' colour), which blink, or null,
/// its hybrid body, or null: the same splats on the same rig over a skinned base mesh (`extras.splatBaseMesh`) that
/// fills what they leave open and casts the shadow, the boxes on its joints it is hit by where it is drawn, either
/// body, or null to be hit as its actor's box, and its colour variants, which its walkers wear by their seed beside it.
/// One on a skeleton of its own brings its clips (<paramref name="Clips"/>: its <c>walk</c> and <c>idle</c>, made on its joints
/// and played unfitted, its fits stating only the speed its walk travels), and may have its hybrid body alone. One that is a
/// mesh without splats states the material slot its paint is in (<paramref name="PaintSlot"/>), which a livery tints.
/// </summary>
internal sealed record DaggerfallSplatPerson(string Name, int? Archive, DaggerfallArtFile? Body, IReadOnlyDictionary<string, DaggerfallSplatClipFit> Fits,
    IReadOnlyList<Color> Palette, SplatSkirt? Skirt = null, SplatEyes? Eyes = null, DaggerfallArtFile? Hybrid = null,
    IReadOnlyList<DaggerfallSplatHitBox>? HitBody = null, IReadOnlyList<DaggerfallSplatVariant>? Variants = null,
    IReadOnlyDictionary<string, DaggerfallArtFile>? Clips = null, uint? PaintSlot = null)
{
    /// <summary>Whether its hybrid body is its only one: finished as cards over a mesh that carries the paint itself.</summary>
    internal bool PaintedMesh => Body is null && Hybrid is not null;
}

/// <summary>
/// One colour variant of a gsplat character (rusty-dagger #11269): its body with a garment or two recoloured, the same
/// splats on the same rig in the same order (its eyes, skirt, fits and hit boxes are the character's), its hybrid body
/// made the same way where the character has one, and the colours of its own paint a pixel finish may snap to.
/// </summary>
internal sealed record DaggerfallSplatVariant(string Name, DaggerfallArtFile Body, DaggerfallArtFile? Hybrid, IReadOnlyList<Color> Palette);

/// <summary>
/// A clip's pelvis fit: the top joint's translation t becomes (<paramref name="Scale"/> t.x, <paramref name="Lift"/> +
/// <paramref name="Scale"/> t.y, <paramref name="Scale"/> t.z); a walk, fitted so, travels <paramref name="Speed"/>
/// metres a second, and an idle travels none (null).
/// </summary>
internal sealed record DaggerfallSplatClipFit(float Scale, float Lift, float? Speed);

/// <summary>A mobile/gender binding pointing a classic human enemy mobile to one shipped splat enemy.</summary>
internal sealed record DaggerfallSplatEnemyBinding(int MobileId, string? Gender);

/// <summary>
/// One box a splat character is hit by, on the joint named <paramref name="Joint"/>: its centre, turn and half extents
/// in the joint's frame, in the body's own units (fitted to the splats the joint moves by splat_hit_body.py).
/// </summary>
internal sealed record DaggerfallSplatHitBox(string Joint, Vector3 Centre, Quaternion Rotation, Vector3 HalfExtents)
{
    /// <summary>
    /// <paramref name="boxes"/> on the body whose joints are <paramref name="joints"/>, each by its joint's index; none,
    /// said once, when there are no boxes or one names a joint the body lacks, so <paramref name="who"/> is hit as its
    /// actor's box.
    /// </summary>
    internal static SplatHitBox[]? OnJoints(string who, IReadOnlyList<DaggerfallSplatHitBox>? boxes, ReadOnlySpan<AnimationJointInfo> joints, Action<string> warn)
    {
        if (boxes is not { Count: > 0 })
        {
            warn($"{who} states no hit body, so it is hit as its actor's box.");
            return null;
        }
        SplatHitBox[] placed = new SplatHitBox[boxes.Count];
        for (int index = 0; index < boxes.Count; index++)
        {
            DaggerfallSplatHitBox box = boxes[index];
            int joint = -1;
            for (int at = 0; at < joints.Length && joint < 0; at++)
                if (string.Equals(joints[at].Id, box.Joint, StringComparison.Ordinal)) joint = at;
            if (joint < 0)
            {
                warn($"{who}'s hit box {index} sits on joint {box.Joint}, which its body lacks, so it is hit as its actor's box.");
                return null;
            }
            placed[index] = new SplatHitBox((uint)joint, box.Joint, box.Centre, box.Rotation, box.HalfExtents);
        }
        return placed;
    }
}

/// <summary>
/// One shipped splat enemy character with its optional geometry variants (gaussians, core, hybrid) and
/// either the shared combat clips fitted to its Mixamo bones (<paramref name="Fits"/>) or, for a creature on its own rig,
/// its own clip packs by the name the crowd plays (<paramref name="Clips"/>), which are made on its joints and play unfitted
/// (a fit then states only the speed a move travels);
/// its body draws at <paramref name="Scale"/> times its own metres, the size chosen for it in the world. A domestic animal binds
/// no mobile: it stands in place of the classic flats it states (<paramref name="Scenery"/>, by archive and record), as a person
/// content names no look for does in place of the billboard they were placed as.
/// Each is hit by the boxes on its joints (<paramref name="HitBody"/>), where it is drawn. One with a staff painted in hand
/// holds that arm (<paramref name="HeldArm"/>, Left or Right) as painted while it rests and moves. One that rests in a
/// clip other than its idle names it (<paramref name="Rest"/>: one of its own, or of the shared clips it is fitted to; none:
/// its idle, else its walk, and a fitted one its role's fighting idle), as a fitted one moving in a clip other than its run
/// or walk does (<paramref name="Move"/>): King Lysandus's spectre hovers and drifts (#11505). A fitted one that strikes in
/// blows other than its role's names the two it takes turns with (<paramref name="Blows"/>, #12934). A revealing one
/// states what the game's modesty setting covers (<paramref name="Modesty"/>, as asset-pipeline marked it in its GLB's
/// asset.extras.modesty), or none. One that is a mesh without splats states the material slot its paint is in
/// (<paramref name="PaintSlot"/>), which a livery tints.
/// </summary>
internal sealed record DaggerfallSplatEnemy(string Name, string Role, IReadOnlyList<DaggerfallSplatEnemyBinding> Bindings,
    IReadOnlyDictionary<string, DaggerfallArtFile> Bodies, IReadOnlyDictionary<string, DaggerfallSplatClipFit> Fits,
    IReadOnlyList<Color> Palette, SplatSkirt? Skirt = null, IReadOnlyDictionary<string, DaggerfallArtFile>? Clips = null, float Scale = 1F,
    IReadOnlyList<(int Archive, int Record)>? Scenery = null, IReadOnlyList<DaggerfallSplatHitBox>? HitBody = null, string? HeldArm = null,
    IReadOnlyDictionary<string, DaggerfallStrikeMarks>? Strikes = null, string? Rest = null, SplatModesty? Modesty = null, string? Move = null,
    IReadOnlyList<string>? Blows = null, uint? PaintSlot = null)
{
    /// <summary>Whether it has a clip named <paramref name="clip"/> to play.</summary>
    internal bool Plays(string clip) => Clips?.ContainsKey(clip) ?? Fits.ContainsKey(clip);

    /// <summary>Whether its hybrid body is its only one: finished as cards over a mesh that carries the paint itself.</summary>
    internal bool PaintedMesh => Bodies.Count == 1 && Bodies.ContainsKey("hybrid");
}

/// <summary>The shipped splat enemies, their combat clip packs in animations.rpak, and lookup by mobile id and gender, or by the classic flat an animal or a person stands in for.</summary>
internal sealed record DaggerfallSplatEnemies(IReadOnlyDictionary<string, DaggerfallArtFile> Clips, string Joint, string Producer, string License,
    IReadOnlyDictionary<string, DaggerfallSplatEnemy> Characters, IReadOnlyDictionary<string, DaggerfallStrikeMarks>? Strikes = null)
{
    /// <summary>The clips an enemy strikes in melee by, each of which states its <see cref="DaggerfallStrikeMarks"/>.</summary>
    internal static readonly string[] StrikeClips = ["attack-sword", "attack-sword-2", "attack-melee", "attack-melee-2", "attack-overhead", "attack-side"];

    private readonly Dictionary<(int MobileId, string Gender), string> byMobileGender = Characters
        .SelectMany(pair => pair.Value.Bindings.Where(binding => !string.IsNullOrWhiteSpace(binding.Gender))
            .Select(binding => ((binding.MobileId, binding.Gender!.ToLowerInvariant()), pair.Key)))
        .ToDictionary(pair => pair.Item1, pair => pair.Key);

    private readonly Dictionary<int, string> byMobileAny = Characters
        .SelectMany(pair => pair.Value.Bindings.Where(binding => string.IsNullOrWhiteSpace(binding.Gender))
            .Select(binding => (binding.MobileId, pair.Key)))
        .ToDictionary(pair => pair.MobileId, pair => pair.Key);

    private readonly Dictionary<(int Archive, int Record), string> byScenery = Characters
        .SelectMany(pair => (pair.Value.Scenery ?? []).Select(flat => (flat, pair.Key)))
        .ToDictionary(pair => pair.flat, pair => pair.Key);

    /// <summary>The character standing in place of the classic flat <paramref name="flat"/>, an animal's scenery or a person's billboard, or null where none does.</summary>
    internal string? ForScenery((int Archive, int Record) flat) => byScenery.GetValueOrDefault(flat);

    internal string? Resolve(int mobileId, string? gender)
    {
        if (!string.IsNullOrWhiteSpace(gender) && byMobileGender.TryGetValue((mobileId, gender.Trim().ToLowerInvariant()), out string? exact))
            return exact;
        if (byMobileAny.TryGetValue(mobileId, out string? any)) return any;
        if (byMobileGender.TryGetValue((mobileId, "male"), out string? fallbackMale)) return fallbackMale;
        if (byMobileGender.TryGetValue((mobileId, "female"), out string? fallbackFemale)) return fallbackFemale;
        return null;
    }
}

/// <summary>A published file of the refreshed set: its path and digest.</summary>
internal sealed record DaggerfallArtFile(string Path, ContentSha256 Sha256);

/// <summary>
/// Where in a strike clip, as fractions of it, the swing coils and makes contact (authoring/tools/people/strike_marks.py
/// measures them from its motion): the marks it is played to a strike's beats by.
/// </summary>
internal readonly record struct DaggerfallStrikeMarks(float Coil, float Contact);

/// <summary>
/// The sea's art (#10906, #10910): the shader the sea and the rivers draw with, its ripple map (tilt in xy, squared tilt in
/// alpha) and its foam map (a mottle evenly spread from 0 to 1), the maps read as data.
/// </summary>
internal sealed record DaggerfallSeaArt(DaggerfallArtFile Shader, DaggerfallArtFile Ripples, DaggerfallArtFile Foam);

/// <summary>The miniature forest clump silhouette kinds the travel map instances across wooded climates (#11113).</summary>
internal enum DaggerfallTravelMapForestKind { Temperate, Pine, Palm, Deadwood }

/// <summary>
/// The travel map's art (#10950): the drops that fall on it in rain and snow (atlases of four frames from seen to faint),
/// the detail its land takes close in (a mottle read as data and its relief as a normal map), a soft radial contact-shadow
/// mask, a small model for each kind of place, and miniature forest clump models by climate, all in house widths.
/// </summary>
internal sealed record DaggerfallTravelMapArt(DaggerfallArtFile Rain, DaggerfallArtFile Snow, DaggerfallArtFile Detail, DaggerfallArtFile DetailNormal,
    IReadOnlyDictionary<DaggerfallSiteKind, DaggerfallTravelMapPlace> Places, DaggerfallArtFile? Shadow = null,
    IReadOnlyDictionary<DaggerfallTravelMapForestKind, DaggerfallTravelMapPlace>? Forests = null)
{
    /// <summary>The kind of place each model in the art pack's <c>travelMap.places</c> stands for, by the name it is listed under.</summary>
    internal static IReadOnlyDictionary<string, DaggerfallSiteKind> PlaceNames { get; } = new Dictionary<string, DaggerfallSiteKind>(StringComparer.Ordinal)
    {
        ["city"] = DaggerfallSiteKind.TownCity, ["town"] = DaggerfallSiteKind.TownHamlet, ["village"] = DaggerfallSiteKind.TownVillage,
        ["farm"] = DaggerfallSiteKind.HomeFarms, ["wealthy-home"] = DaggerfallSiteKind.HomeWealthy, ["poor-home"] = DaggerfallSiteKind.HomePoor,
        ["tavern"] = DaggerfallSiteKind.Tavern, ["temple"] = DaggerfallSiteKind.ReligionTemple, ["cult"] = DaggerfallSiteKind.ReligionCult,
        ["coven"] = DaggerfallSiteKind.Coven, ["labyrinth"] = DaggerfallSiteKind.DungeonLabyrinth, ["keep"] = DaggerfallSiteKind.DungeonKeep,
        ["ruin"] = DaggerfallSiteKind.DungeonRuin, ["graveyard"] = DaggerfallSiteKind.Graveyard, ["ship"] = DaggerfallSiteKind.HomeYourShips,
    };

    /// <summary>The forest clump silhouette each model in <c>travelMap.forests</c> stands for, by the name it is listed under.</summary>
    internal static IReadOnlyDictionary<string, DaggerfallTravelMapForestKind> ForestNames { get; } = new Dictionary<string, DaggerfallTravelMapForestKind>(StringComparer.Ordinal)
    {
        ["temperate"] = DaggerfallTravelMapForestKind.Temperate, ["pine"] = DaggerfallTravelMapForestKind.Pine,
        ["palm"] = DaggerfallTravelMapForestKind.Palm, ["deadwood"] = DaggerfallTravelMapForestKind.Deadwood,
    };
}

/// <summary>
/// A kind of place's model on the travel map: an Engine static mesh, the linear default colour each of its material slots is
/// painted, and the optional semantic role name of each slot (such as <c>window</c>, <c>tile</c>, <c>stone</c> or <c>shadow</c>).
/// </summary>
internal sealed record DaggerfallTravelMapPlace(DaggerfallArtFile File, IReadOnlyList<Color> Slots, IReadOnlyList<string>? SlotNames = null)
{
    /// <summary>The semantic role name of material slot <paramref name="slot"/>, or empty when none was stated.</summary>
    internal string SlotName(int slot) => SlotNames is not null && (uint)slot < (uint)SlotNames.Count ? SlotNames[slot] : string.Empty;
}

/// <summary>
/// A refreshed mesh standing in for the classic sprite cut from one texture record: a GLB resting on the floor, drawn at
/// its own placed width in the world from its own width across (x), as the Engine admits it, or, hung from its sprite's top,
/// at its placed height.
/// </summary>
/// <param name="Size">Its size in the world, in metres: the width it is drawn across and, for a hanging mesh, the height it hangs.</param>
/// <param name="Glow">The GLB material slots whose emissive maps shine at the lamps' level, as a refreshed scenery sprite's
/// emission map does: a lamp's glass and flame.</param>
internal sealed record DaggerfallArtMesh(DaggerfallArtFile File, Vector2 Size, IReadOnlyList<uint> Glow)
{
    /// <summary>
    /// How it hangs from its sprite's top and swings when an actor walks through it, for a mesh that does: its rig names the
    /// point it hangs from and the bodies that swing below it.
    /// </summary>
    internal DaggerfallHangingKind? Hangs { get; init; }
}

/// <summary>What a hanging mesh is, which sets how its bodies weigh and turn: a root, a chain, a cage or a lantern on a chain.</summary>
internal enum DaggerfallHangingKind { Root, Chain, Cage, Lantern }

/// <summary>
/// A remodel standing in for one classic ARCH3D model wherever an assembled location places it: an Engine static mesh in the
/// classic model's own frame, drawn at the classic's pose while refreshed art is drawn. It is render-only: promotion holds it
/// inside the classic's volume, whose mesh still serves the automap, collision and navigation.
/// </summary>
/// <param name="Slots">What each of its material slots draws, every slot once.</param>
internal sealed record DaggerfallArtModel(DaggerfallArtFile File, IReadOnlyList<DaggerfallArtModelSlot> Slots);

/// <summary>
/// One material slot of a remodel: a classic texture identity (<c>material/texture-A-R</c>), drawn as the location's own
/// surface for it with its refreshed art, climate, season and dungeon remaps, or else a PNG the art pack ships, opaque or,
/// with <paramref name="Mask"/>, cut out where its alpha is under half, as a cutout layer of goods before a shelf's back.
/// A classic texture may instead be drawn as one layer of a shell stack (<paramref name="Shell"/>). A slot with both an
/// identity and a PNG is painted for that identity: it draws its own PNG, or, where the location draws the identity as
/// another (a classic stone swapped by climate), the PNG <paramref name="Drawn"/> holds for that one, so a generated rock
/// wears the town's stone as the classic it stands in for does. A PNG of the pack's own may be a <paramref name="Flipbook"/>
/// the game steps through, and may be drawn <paramref name="Unlit"/>, at its own colours whatever the light, as a hearth's
/// flames are.
/// </summary>
internal sealed record DaggerfallArtModelSlot(uint Slot, string? Material, DaggerfallArtFile? Texture, bool Mask = false, DaggerfallArtShell? Shell = null,
    IReadOnlyDictionary<string, DaggerfallArtFile>? Drawn = null, DaggerfallArtFlipbook? Flipbook = null, bool Unlit = false)
{
    /// <summary>What a painted slot draws where the location draws its identity as <paramref name="drawn"/>.</summary>
    internal DaggerfallArtFile Painted(string drawn) => Drawn?.GetValueOrDefault(drawn) ?? Texture!;
}

/// <summary>
/// A texture that is a strip of <paramref name="Frames"/> equal frames side by side, left to right, shown one at a time at
/// <paramref name="FramesPerSecond"/> on faces whose uvs cover one frame's width of [0, 1].
/// </summary>
internal sealed record DaggerfallArtFlipbook(int Frames, float FramesPerSecond);

/// <summary>
/// One layer of a remodel's shell stack, the ground cover's effect on a model's faces: the mesh draws its classic texture's
/// faces again in <paramref name="Layers"/> layers, each a step deeper inside the classic than the one over it, and each layer
/// draws the relief of the texture the location draws there (<see cref="DaggerfallGroundCoverArt.Relief"/>), whose alpha is
/// each texel's height. Layer 0 is the stack's core and draws every texel; layer K the texels at least K/N tall, so a
/// texel's column rises from the core toward the classic's own faces.
/// </summary>
internal sealed record DaggerfallArtShell(int Layer, int Layers)
{
    /// <summary>
    /// The height a texel must reach to show in this layer, as a share of the stack: the ground's cutoffs, for the ground's
    /// own core is the ground under its shells, so a stack of N layers cuts where N - 1 shells over the ground do.
    /// </summary>
    internal float Cutoff => (float)Layer / Layers;

    /// <summary>How high the layer stands in its stack, from 0 at the core to 1 at the classic's faces.</summary>
    internal float Height => (float)Layer / (Layers - 1);
}

/// <summary>
/// A refreshed surface texture standing in for one classic texture record that walls, floors and ceilings draw: an RGBA
/// PNG the renderer repeats over the same faces the classic record covers.
/// </summary>
/// <param name="Glass">For a window, its own glass: white where the windows glow at night over black, on the surface's UVs.</param>
internal sealed record DaggerfallArtSurface(DaggerfallArtFile File, int Width, int Height, DaggerfallArtFile? Glass = null);

/// <summary>
/// The refreshed ground cover: a tileable shell texture whose alpha is each texel's blade height, this many texels square and
/// drawn this many to the metre, the shader that sways the shells, and a grass tuft, both images greyscale; and each ground archive's grass, the
/// linear tints that colour the shells and the tufts there. An archive the set names no grass for grows no grass. The relief
/// of each classic texture record shells lift (every open ground layer, and each surface a remodel stacks in shells), or a
/// building's walls, doors and roofs march into, by its archive and record, is that record's own refreshed texture with its
/// texels' heights: the set's one home for them. <paramref name="SurfaceShader"/> is the shader a location's faces draw a
/// relief with a depth in (<c>relief.wgsl</c>), where the set has such relief.
/// </summary>
internal sealed record DaggerfallGroundCoverArt(DaggerfallArtFile Shell, int ShellTexels, float ShellTexelsPerMetre, DaggerfallArtFile Shader, DaggerfallArtFile Tuft,
    IReadOnlyDictionary<int, (Vector3 Shells, Vector3 Tufts)> Grass, IReadOnlyDictionary<(int Archive, int Record), DaggerfallGroundRelief> Relief,
    DaggerfallArtFile? SurfaceShader = null);

/// <summary>
/// A refreshed nature mesh standing in for a flora sprite: a prop mesh (bark, leaf and stone parts, its vertex alpha the
/// share each vertex flutters) and its own height in metres; the height it is drawn at and how high its foot stands, in
/// metres; its bark and leaves, which a bare tree has no leaves of; its stone,
/// which a rock wears and the wind does not move; and the snow a winter tree's leaves or a winter rock's stone carry: the
/// share of their upward faces it covers, its linear colour and that texture's texels a side.
/// </summary>
internal sealed record DaggerfallTreeArt(DaggerfallArtFile Mesh, float MeshHeight, float Height, float Foot, DaggerfallArtFile? Bark, DaggerfallArtFile? Leaves,
    (float Share, Vector3 Colour, int Texels)? Snow = null, DaggerfallArtFile? Stone = null);

/// <summary>
/// A classic texture record's relief, the art set's one home for its texels' heights, which a ground layer's shells and a
/// remodel's shell stack draw: its refreshed texture, whose alpha is each texel's height as a share of the shell stack; the
/// tallest texel's share, so the stack draws only the layers it reaches; its size in texels, as the record's (a ground
/// tile's is square, a wall's need not be); how far its top sways in the wind, as a share of the shells' sway (a remodel's
/// shells stand still); the linear colour its lowest layer is shaded to, rising to its own at the top; what share of its
/// top texels glint as the viewer moves; whether lying snow buries it, as it buries all but the snow's own relief; and, for
/// a record a building's walls, doors or roofs draw, <paramref name="Depth"/>: how far under the face its floor lies, in
/// metres, which a location's face marches into near the camera. A relief without a depth draws on no face.
/// </summary>
internal sealed record DaggerfallGroundRelief(DaggerfallArtFile File, float Tallest, int Width, int Height, float Sway, Vector3 Shade, float Glints, bool SinksUnderSnow,
    float? Depth = null, float? Extrude = null);

/// <summary>
/// A refreshed world billboard standing in for one classic texture record: a PNG atlas of its frames, each the same box, and
/// its own placement: a frame's size in the world in metres, its pivot and its foot (fractions of a frame, from its left and
/// bottom: where the sprite stands on its position, and where it stands on the ground), and, for an atlas of several frames,
/// the rate it plays them at, in order. A sprite that gives light names its emission map, an atlas of the same layout holding
/// only what glows.
/// </summary>
internal sealed record DaggerfallArtSprite(DaggerfallArtFile File, int Width, int Height, IReadOnlyList<DaggerfallArtRect> Frames, Vector2 Size,
    Vector2 Pivot, Vector2 Foot, float FramesPerSecond, DaggerfallArtFile? Emission = null);

/// <summary>
/// How refreshed clothing, painted neutral, is drawn in one classic dye, or refreshed armour or a weapon, in bare
/// steel, in one classic metal: its dye mask multiplied by <paramref name="Multiply"/> (a CSS colour), the image first
/// brightened by <paramref name="Brightness"/> where the dye or metal is lighter than a multiply can reach.
/// </summary>
internal sealed record DaggerfallDyeTint(string Multiply, double Brightness);

/// <summary>
/// The notice board's art (#11138): the refreshed plank surfaces its frame, backboard and roof are made of, named by the
/// classic records they refresh, and one sheet of parchment for each kind of posting.
/// </summary>
internal sealed record DaggerfallNoticeBoardArt((int Archive, int Record) Frame, (int Archive, int Record) Board, (int Archive, int Record) Roof,
    DaggerfallArtFile Bounty, DaggerfallArtFile Decree, DaggerfallArtFile Notice);

/// <summary>The street dressing a region's condition puts in its towns (#11169).</summary>
internal enum DaggerfallTownDressingKind
{
    Festival,
    Prosperity,
    Unrest,
    WitchHunt,
}

/// <summary>
/// One piece of street dressing (#11169): a flat that stands, its foot on the ground, while a condition of
/// <paramref name="Kind"/> holds, on a free spot of the first of its <paramref name="Spots"/> kinds that has one.
/// </summary>
internal sealed record DaggerfallTownDressingPiece(string Id, DaggerfallTownDressingKind Kind, IReadOnlyList<DaggerfallDressingSpotKind> Spots,
    DaggerfallArtSprite Sprite);

/// <summary>A coat of arms' art: the banner hung on palaces, gates and offices, and the shield the map's key shows.</summary>
internal sealed record DaggerfallHeraldryArt(DaggerfallArtFile Banner, DaggerfallArtFile Shield);

/// <summary>
/// The refreshed art set: generated images promoted from <c>authoring/</c> (<c>promote.py</c>), each standing in for
/// one classic media identity. A presentation that draws a classic identity draws its replacement instead unless a
/// developer switched the run to classic art (<c>world.classic-art</c>), so every category substitutes through this
/// one map and classic art stays the fallback.
/// </summary>
internal sealed class DaggerfallArtReplacements
{
    /// <summary>
    /// The art pack's folder, a content-root path: its descriptor, its payload and the media the payload names, and
    /// beside them the committed art read without the pack, the authored UI kit (<see cref="DaggerfallUiArt.AuthoredRoot"/>)
    /// and the held definition (<c>DaggerfallHeldArt.DocumentPath</c>), so all of the game's own art is one unit.
    /// </summary>
    internal const string Folder = "worldrpg/packs/daggerfall.art-replacements";

    private readonly Dictionary<string, DaggerfallArtReplacement> _byClassic;
    private readonly Dictionary<string, DaggerfallArtReplacement> _byMediaId;

    private DaggerfallArtReplacements(Dictionary<string, DaggerfallArtReplacement> byClassic, IReadOnlyDictionary<string, DaggerfallDyeTint> tints,
        IReadOnlyDictionary<string, DaggerfallEffectArt> effects, DaggerfallArtFile? effectGlow, IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtMesh> meshes,
        IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtSurface> surfaces, IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtSprite> scenery,
        IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtSprite> people)
    {
        Meshes = meshes;
        Surfaces = surfaces;
        Scenery = scenery;
        People = people;
        _byClassic = byClassic;
        _byMediaId = Every(byClassic.Values).ToDictionary(replacement => replacement.MediaId, StringComparer.Ordinal);
        Tints = tints;
        Effects = effects;
        EffectGlow = effectGlow;
    }

    /// <summary>The refreshed world effects, by the classic effect media identity each stands in for.</summary>
    internal IReadOnlyDictionary<string, DaggerfallEffectArt> Effects { get; }

    /// <summary>The soft white glow the refreshed spell trails and impact bursts tint, when the set has effects.</summary>
    internal DaggerfallArtFile? EffectGlow { get; }

    /// <summary>
    /// The white wisp strands, curling as they play, a spectre's wreath draws (#11505), when the set has them: its file, a
    /// strip of <c>Frames</c> equal frames side by side.
    /// </summary>
    internal (DaggerfallArtFile File, ushort Frames)? EffectWisp { get; private init; }

    /// <summary>
    /// The meshes drawn in place of classic world sprites, by the texture archive and record each replaces: the bone pile
    /// for the corpse every human enemy class shares (so it is no one in particular) and for the bone piles placed in dungeons,
    /// the placed rocks, logs and barrel, and the roots, chains, cage and lanterns that hang and swing.
    /// </summary>
    internal IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtMesh> Meshes { get; }

    /// <summary>The remodels drawn in place of classic ARCH3D models, by the ARCH3D record id each replaces.</summary>
    internal IReadOnlyDictionary<string, DaggerfallArtModel> Models { get; private init; } = new Dictionary<string, DaggerfallArtModel>();

    /// <summary>The refreshed grass that covers open ground near the player, when the set has it.</summary>
    internal DaggerfallGroundCoverArt? GroundCover { get; private init; }

    /// <summary>The shader that lays a winter tree's snow on its leaves, where the set has snowy trees.</summary>
    internal DaggerfallArtFile? TreeSnow { get; private init; }

    /// <summary>What the sea and the rivers draw with: their waves, ripples and whitecaps, and the moons' and the low sun's paths on the water.</summary>
    internal DaggerfallSeaArt? Sea { get; private init; }

    /// <summary>The travel map's drops, land detail and place models, when the set has them.</summary>
    internal DaggerfallTravelMapArt? TravelMap { get; private init; }

    /// <summary>
    /// Each coat of arms' hanging banner and shield (#11144), by the arms' id in the heraldry (<c>seat:daggerfall</c>,
    /// <c>region:glenpoint</c>); rendered from it by <c>authoring/tools/heraldry/arms.py</c>.
    /// </summary>
    internal IReadOnlyDictionary<string, DaggerfallHeraldryArt> Heraldry { get; private init; } = new Dictionary<string, DaggerfallHeraldryArt>(StringComparer.Ordinal);

    /// <summary>The notice board's wood and parchment (#11138), when the set has them.</summary>
    internal DaggerfallNoticeBoardArt? NoticeBoard { get; private init; }
    /// <summary>The street dressing's flats, in the order each kind places them (#11169).</summary>
    internal IReadOnlyList<DaggerfallTownDressingPiece> TownDressing { get; private init; } = [];

    /// <summary>The tree meshes standing in for flora sprites, by nature archive and record.</summary>
    internal IReadOnlyDictionary<(int Archive, int Record), DaggerfallTreeArt> Trees { get; private init; } = new Dictionary<(int, int), DaggerfallTreeArt>();

    /// <summary>The refreshed surface textures, by the classic texture archive and record each replaces.</summary>
    internal IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtSurface> Surfaces { get; }

    /// <summary>The refreshed world sprites that are not people (nature, props and animals), by the classic texture archive and record each replaces.</summary>
    internal IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtSprite> Scenery { get; }

    /// <summary>The refreshed standing people, by the classic billboard record each stands in for.</summary>
    internal IReadOnlyDictionary<(int Archive, int Record), DaggerfallArtSprite> People { get; }

    /// <summary>The refreshed standing people keyed by stable cast/asset id (e.g. <c>npc-022</c>), taking precedence over shared classic archive/record keys.</summary>
    internal IReadOnlyDictionary<string, DaggerfallArtSprite> PeopleByAssetId { get; private init; } =
        new Dictionary<string, DaggerfallArtSprite>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the set depicts <paramref name="look"/>, an art record: as a refreshed person, a gsplat townsperson or a fighting splat character.</summary>
    internal bool Depicts(string look) =>
        PeopleByAssetId.ContainsKey(look) || SplatPeople?.ForLook(look) is not null || SplatEnemies?.Characters.ContainsKey(look) == true;

    /// <summary>Resolves the refreshed standing person sprite for an optional cast/asset id before falling back to classic <paramref name="source"/>.</summary>
    internal DaggerfallArtSprite? Person(string? assetId, (int Archive, int Record)? source) =>
        !string.IsNullOrWhiteSpace(assetId) && PeopleByAssetId.TryGetValue(assetId, out DaggerfallArtSprite? byAsset)
            ? byAsset
            : source is { } key && People.TryGetValue(key, out DaggerfallArtSprite? bySource)
                ? bySource
                : null;

    /// <summary>The walking test figure, when the set has one.</summary>
    internal DaggerfallPeopleRig? PeopleRig { get; private init; }

    /// <summary>The gsplat townspeople, when the set has them.</summary>
    internal DaggerfallSplatPeople? SplatPeople { get; private init; }

    /// <summary>The gsplat human enemies, when the set has them.</summary>
    internal DaggerfallSplatEnemies? SplatEnemies { get; private init; }

    /// <summary>The title drawn as an animated scene over the title's replacement, when the set has one.</summary>
    internal DaggerfallTitleScene? TitleScene { get; private init; }

    /// <summary>
    /// The refreshed surface for a classic texture record the importer published at <paramref name="texturePath"/>
    /// (<c>…/texture-ARCHIVE-RECORD.png</c>), if the set has one.
    /// </summary>
    internal DaggerfallArtSurface? Surface(string texturePath) =>
        Record(texturePath) is { } record && Surfaces.TryGetValue(record, out DaggerfallArtSurface? surface) ? surface : null;

    /// <summary>
    /// The relief of the classic texture record the importer published at <paramref name="texturePath"/>, which a remodel's
    /// shell stack draws, and a location's face where it has a depth, if the set has one.
    /// </summary>
    internal DaggerfallGroundRelief? Relief(string texturePath) =>
        Record(texturePath) is { } record && GroundCover?.Relief.TryGetValue(record, out DaggerfallGroundRelief? relief) == true ? relief : null;

    private static (int Archive, int Record)? Record(string texturePath) =>
        System.Text.RegularExpressions.Regex.Match(texturePath, @"/texture-(\d+)-(\d+)\.png$") is { Success: true } match
            ? (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : null;

    /// <summary>Every replacement.</summary>
    internal IEnumerable<DaggerfallArtReplacement> All => _byClassic.Values;

    /// <summary>Every image the set publishes: each replacement, its icon, their dye masks, a worn item's own mask, and the title scene's layers.</summary>
    internal IEnumerable<DaggerfallArtImage> Images => Every(_byClassic.Values).SelectMany(replacement =>
        new[] { new DaggerfallArtImage(replacement.MediaId, replacement.Path, replacement.ByteLength), replacement.DyeMask, replacement.Mask?.Image }
            .OfType<DaggerfallArtImage>()).Concat(TitleScene?.Images ?? []);

    /// <summary>
    /// Refuses a set that replaces a worn record whose classic image clears what lies beneath it (a helmet over hair)
    /// without stating its own mask, naming each: the refreshed doll never draws a classic mask.
    /// </summary>
    /// <exception cref="InvalidOperationException">A replaced masking record states no mask of its own.</exception>
    internal void RequireOwnMasks(DaggerfallCharacterPresentationSet presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        string[] missing = [.. presentation.PaperDollItems.Values
            .Where(image => image.MaskMediaId is not null)
            .Select(image => $"paper-doll.{image.Archive}.{image.Record}")
            .Where(key => For(key) is { Mask: null })
            .Order(StringComparer.Ordinal)];
        if (missing.Length > 0)
            throw new InvalidOperationException($"The refreshed art set replaces worn records that clear what lies beneath them without a mask of "
                + $"their own: {string.Join(", ", missing)}. Draw them with authoring/tools/paper-doll/hairmask.py and promote them.");
    }

    /// <summary>Each classic clothing dye's and metal's tint, by dye or metal name.</summary>
    internal IReadOnlyDictionary<string, DaggerfallDyeTint> Tints { get; }

    private static IEnumerable<DaggerfallArtReplacement> Every(IEnumerable<DaggerfallArtReplacement> replacements) =>
        replacements.SelectMany(replacement => replacement.Icon is { } icon ? [replacement, icon] : new[] { replacement });

    /// <summary>The replacement for a classic media identity, if the set has one.</summary>
    internal DaggerfallArtReplacement? For(string classicMediaId) =>
        _byClassic.TryGetValue(classicMediaId, out DaggerfallArtReplacement? replacement) ? replacement : null;

    /// <summary>The replacement whose own media identity this is, if the set has one.</summary>
    internal DaggerfallArtReplacement? ByMediaId(string mediaId) =>
        _byMediaId.TryGetValue(mediaId, out DaggerfallArtReplacement? replacement) ? replacement : null;

    /// <summary>The media identity the page knows a refreshed effect atlas by, as the UI draws the inventory glints.</summary>
    internal static string EffectMediaId(string classicMediaId) => $"refreshed.{classicMediaId}";

    /// <summary>The media identity drawn in place of a classic one: its replacement's, or the classic one when the set has none.</summary>
    internal string Drawn(string classicMediaId) => For(classicMediaId)?.MediaId ?? classicMediaId;

    /// <summary>Reads the <c>artReplacements</c> section of the pack payload.</summary>
    /// <exception cref="InvalidOperationException">The section is unreadable, or names one identity twice.</exception>
    internal static DaggerfallArtReplacements Read(ReadOnlyMemory<byte> payload, string packId)
    {
        Dictionary<string, DaggerfallArtReplacement> byClassic = new(StringComparer.Ordinal);
        HashSet<string> ids = new(StringComparer.Ordinal);
        Dictionary<string, DaggerfallDyeTint> tints = new(StringComparer.Ordinal);
        Dictionary<string, DaggerfallEffectArt> effects = new(StringComparer.Ordinal);
        DaggerfallArtFile? glow = null;
        (DaggerfallArtFile File, ushort Frames)? wisp = null;
        DaggerfallGroundCoverArt? groundCover = null;
        Dictionary<(int, int), DaggerfallTreeArt> trees = [];
        DaggerfallArtFile? treeSnow = null;
        DaggerfallSeaArt? sea = null;
        DaggerfallTravelMapArt? travelMap = null;
        Dictionary<string, DaggerfallHeraldryArt> heraldry = new(StringComparer.Ordinal);
        DaggerfallNoticeBoardArt? noticeBoard = null;
        List<DaggerfallTownDressingPiece> townDressing = [];
        DaggerfallPeopleRig? peopleRig = null;
        DaggerfallSplatPeople? splatPeople = null;
        DaggerfallSplatEnemies? splatEnemies = null;
        DaggerfallTitleScene? titleScene = null;
        Dictionary<(int Archive, int Record), DaggerfallArtMesh> meshes = [];
        Dictionary<string, DaggerfallArtModel> models = new(StringComparer.Ordinal);
        Dictionary<(int Archive, int Record), DaggerfallArtSurface> surfaces = [];
        Dictionary<(int Archive, int Record), DaggerfallArtSprite> scenery = [], people = [];
        Dictionary<string, DaggerfallArtSprite> peopleByAssetId = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            DaggerfallArtReplacement Image(JsonElement image, string replaces)
            {
                string mediaId = image.GetProperty("mediaId").GetString()!;
                string path = image.GetProperty("path").GetString()!;
                long byteLength = image.GetProperty("byteLength").GetInt64();
                if (string.IsNullOrWhiteSpace(replaces) || string.IsNullOrWhiteSpace(mediaId) || string.IsNullOrWhiteSpace(path) || byteLength <= 0)
                    throw new InvalidOperationException($"Content pack '{packId}' states a replacement without a usable identity, path or length.");
                DaggerfallDollRect? doll = image.TryGetProperty("doll", out JsonElement rect) && rect.ValueKind == JsonValueKind.Object
                    ? new(rect.GetProperty("x").GetDouble(), rect.GetProperty("y").GetDouble(), rect.GetProperty("width").GetDouble(), rect.GetProperty("height").GetDouble())
                    : null;
                if (doll is { Width: <= 0 } or { Height: <= 0 })
                    throw new InvalidOperationException($"Content pack '{packId}' places replacement '{mediaId}' in an empty doll rect.");
                DaggerfallArtImage? dyeMask = image.TryGetProperty("dyeMask", out JsonElement mask)
                    ? new(mask.GetProperty("mediaId").GetString()!, mask.GetProperty("path").GetString()!, mask.GetProperty("byteLength").GetInt64(), World(mask, mediaId))
                    : null;
                DaggerfallArtWorldImage? world = World(image, mediaId);
                JsonElement? placement = image.TryGetProperty("placement", out JsonElement placed) ? placed : null;
                // An icon stands on the ground at its own height, a worn image at its doll height.
                double? ground = world is not null && doll is null ? Positive(Placement(placement, $"the world image of '{mediaId}'", "ground"), "ground", $"the world image of '{mediaId}'") : null;
                double? waist = replaces.StartsWith("character.body-clothed.", StringComparison.Ordinal)
                    ? Placement(placement, $"the clothed body '{mediaId}'", "waist").GetProperty("waist").GetDouble() : null;
                double? aspect = replaces.StartsWith("spell.target.", StringComparison.Ordinal) || replaces.StartsWith("spell.element.", StringComparison.Ordinal)
                    ? Positive(Placement(placement, $"the spell tile '{mediaId}'", "aspect"), "aspect", $"the spell tile '{mediaId}'") : null;
                if (waist is { } row && (!double.IsFinite(row) || row < 0 || row > doll?.Height))
                    throw new InvalidOperationException($"Content pack '{packId}' splits the clothed body '{mediaId}' at row {row}, outside its doll rect.");
                if (dyeMask?.World is { } maskWorld && (world is null || maskWorld.Width != world.Width || maskWorld.Height != world.Height))
                    throw new InvalidOperationException($"Content pack '{packId}' states a world dye mask for '{mediaId}' that is not the size of its world image.");
                DaggerfallDollMask? ownMask = DollMask(image, placement, mediaId);
                if (!ids.Add(mediaId) || dyeMask is not null && !ids.Add(dyeMask.MediaId) || ownMask?.Image is { } maskImage && !ids.Add(maskImage.MediaId))
                    throw new InvalidOperationException($"Content pack '{packId}' names replacement '{mediaId}' for '{replaces}' twice.");
                DaggerfallArtReplacement? icon = image.TryGetProperty("icon", out JsonElement whole) ? Image(whole, replaces) : null;
                // The icon is drawn in the layer's tint, so it needs a dye mask exactly when the layer has one.
                if (icon is not null && (icon.DyeMask is null) != (dyeMask is null))
                    throw new InvalidOperationException($"Content pack '{packId}' states an icon for '{mediaId}' that is not dyed as its layer is.");
                return new(replaces, mediaId, path, byteLength, doll, dyeMask, world, icon) { Ground = ground, Waist = waist, Aspect = aspect, Mask = ownMask };
            }

            // A worn item's own mask: its rect in the placement, null where it hides nothing, and its image beside it.
            DaggerfallDollMask? DollMask(JsonElement image, JsonElement? placement, string mediaId)
            {
                bool hasImage = image.TryGetProperty("mask", out JsonElement file);
                if (placement is not { ValueKind: JsonValueKind.Object } values || !values.TryGetProperty("mask", out JsonElement rect))
                    return hasImage ? throw new InvalidOperationException($"Content pack '{packId}' states a mask for '{mediaId}' without its rect.") : null;
                if (rect.ValueKind == JsonValueKind.Null)
                    return hasImage ? throw new InvalidOperationException($"Content pack '{packId}' states a mask for '{mediaId}' whose rect says it hides nothing.")
                        : new(null, null);
                if (!hasImage)
                    throw new InvalidOperationException($"Content pack '{packId}' places a mask for '{mediaId}' without its image.");
                DaggerfallDollRect at = new(rect.GetProperty("x").GetDouble(), rect.GetProperty("y").GetDouble(), rect.GetProperty("width").GetDouble(), rect.GetProperty("height").GetDouble());
                if (at is { Width: <= 0 } or { Height: <= 0 })
                    throw new InvalidOperationException($"Content pack '{packId}' places the mask of '{mediaId}' in an empty doll rect.");
                return new(new(file.GetProperty("mediaId").GetString()!, file.GetProperty("path").GetString()!, file.GetProperty("byteLength").GetInt64()), at);
            }

            foreach (JsonElement image in document.RootElement.GetProperty("artReplacements").GetProperty("images").EnumerateArray())
            {
                string replaces = image.GetProperty("replaces").GetString()!;
                DaggerfallArtReplacement replacement = Image(image, replaces);
                if (!byClassic.TryAdd(replaces, replacement))
                    throw new InvalidOperationException($"Content pack '{packId}' names replacement '{replacement.MediaId}' for '{replaces}' twice.");
            }

            if (document.RootElement.GetProperty("artReplacements").TryGetProperty("dyeTints", out JsonElement dyes))
                foreach (JsonProperty dye in dyes.EnumerateObject())
                {
                    string multiply = dye.Value.GetProperty("multiply").GetString()!;
                    double brightness = dye.Value.GetProperty("brightness").GetDouble();
                    if (!System.Text.RegularExpressions.Regex.IsMatch(multiply, "^#[0-9a-f]{6}$") || !double.IsFinite(brightness) || brightness < 1)
                        throw new InvalidOperationException($"Content pack '{packId}' states an unusable tint for dye '{dye.Name}'.");
                    tints[dye.Name] = new(multiply, brightness);
                }

            JsonElement section = document.RootElement.GetProperty("artReplacements");
            // The title scene lays its layers over the title's replacement, the town painting, so it needs that image and its size.
            if (section.TryGetProperty("titleScene", out JsonElement sceneSection))
            {
                JsonElement town = section.GetProperty("images").EnumerateArray().FirstOrDefault(image => image.GetProperty("replaces").GetString() == "screen.title");
                if (town.ValueKind != JsonValueKind.Object || !town.TryGetProperty("width", out JsonElement townWidth) || !town.TryGetProperty("height", out JsonElement townHeight))
                    throw new InvalidOperationException($"Content pack '{packId}' states a title scene without the sized title image it lays over.");
                titleScene = DaggerfallTitleScene.Read(sceneSection, packId, townWidth.GetInt32(), townHeight.GetInt32());
                foreach (DaggerfallArtImage image in titleScene.Images)
                    if (!ids.Add(image.MediaId))
                        throw new InvalidOperationException($"Content pack '{packId}' names title scene layer '{image.MediaId}' twice.");
            }
            if (section.TryGetProperty("effects", out JsonElement effectArt))
                foreach (JsonElement effect in effectArt.EnumerateArray())
                {
                    string replaces = effect.GetProperty("replaces").GetString()!;
                    int width = effect.GetProperty("width").GetInt32(), height = effect.GetProperty("height").GetInt32();
                    DaggerfallArtRect[] frames = [.. effect.GetProperty("frames").EnumerateArray().Select(Rect)];
                    if (frames.Length == 0 || frames.Any(frame => frame.X < 0 || frame.Y < 0 || frame.Width <= 0 || frame.Height <= 0 || frame.X + frame.Width > width || frame.Y + frame.Height > height))
                        throw new InvalidOperationException($"Content pack '{packId}' places refreshed effect '{replaces}' outside its atlas.");
                    string subject = $"refreshed effect '{replaces}'";
                    JsonElement placement = Placement(effect.TryGetProperty("placement", out JsonElement placed) ? placed : null, subject,
                        ["size", "pivot", "sequence", "framesPerSecond", "loops", .. replaces.StartsWith("effect.glint.", StringComparison.Ordinal) ? ["slot"] : Array.Empty<string>()]);
                    JsonElement size = placement.GetProperty("size"), pivot = placement.GetProperty("pivot");
                    Vector2 metres = new(size.GetProperty("width").GetSingle(), size.GetProperty("height").GetSingle());
                    int[] sequence = [.. placement.GetProperty("sequence").EnumerateArray().Select(index => index.GetInt32())];
                    float rate = placement.GetProperty("framesPerSecond").GetSingle();
                    DaggerfallArtRect? slot = placement.TryGetProperty("slot", out JsonElement held) ? Rect(held) : null;
                    if (!float.IsFinite(metres.X) || !float.IsFinite(metres.Y) || metres.X <= 0 || metres.Y <= 0 || !float.IsFinite(rate) || rate <= 0
                        || slot is { Width: <= 0 } or { Height: <= 0 })
                        throw new InvalidOperationException($"Content pack '{packId}' states an empty size, rate or slot for {subject}.");
                    if (sequence.Length == 0 || sequence.Any(index => index < 0 || index >= frames.Length))
                        throw new InvalidOperationException($"Content pack '{packId}' plays {subject} through a frame of its {frames.Length} it lacks.");
                    if (!effects.TryAdd(replaces, new(replaces, effect.GetProperty("path").GetString()!,
                            DaggerfallContentHash.Parse(effect.GetProperty("sha256").GetString()!, $"Refreshed effect '{replaces}'"),
                            effect.GetProperty("byteLength").GetInt64(), width, height, frames, metres,
                            new(pivot.GetProperty("x").GetSingle(), pivot.GetProperty("y").GetSingle()), sequence, rate,
                            placement.GetProperty("loops").GetBoolean(), slot)))
                        throw new InvalidOperationException($"Content pack '{packId}' names refreshed effect '{replaces}' twice.");
                }
            if (section.TryGetProperty("effectGlow", out JsonElement glowValue))
                glow = new(glowValue.GetProperty("path").GetString()!, DaggerfallContentHash.Parse(glowValue.GetProperty("sha256").GetString()!, "The refreshed effect glow"));
            if (section.TryGetProperty("effectWisp", out JsonElement wispValue))
                wisp = (new(wispValue.GetProperty("path").GetString()!, DaggerfallContentHash.Parse(wispValue.GetProperty("sha256").GetString()!, "The refreshed effect wisp")),
                    wispValue.GetProperty("frames").GetUInt16() is var frames and > 0 ? frames
                        : throw new InvalidOperationException($"Content pack '{packId}' names an effect wisp of no frames."));
            if (section.TryGetProperty("meshes", out JsonElement meshArt))
                foreach (JsonElement mesh in meshArt.EnumerateArray())
                {
                    (int, int) replaces = (mesh.GetProperty("replaces").GetProperty("archive").GetInt32(), mesh.GetProperty("replaces").GetProperty("record").GetInt32());
                    uint[] glowing = mesh.TryGetProperty("glow", out JsonElement slots) ? [.. slots.EnumerateArray().Select(slot => slot.GetUInt32())] : [];
                    DaggerfallHangingKind? hangs = mesh.TryGetProperty("hangs", out JsonElement kind) ? kind.GetString() switch
                    {
                        "root" => DaggerfallHangingKind.Root,
                        "chain" => DaggerfallHangingKind.Chain,
                        "cage" => DaggerfallHangingKind.Cage,
                        "lantern" => DaggerfallHangingKind.Lantern,
                        var other => throw new InvalidOperationException(
                            $"Content pack '{packId}' hangs the mesh replacing {replaces.Item1}/{replaces.Item2} as '{other}', which is no root, chain, cage or lantern."),
                    } : null;
                    JsonElement size = Placement(mesh.TryGetProperty("placement", out JsonElement placed) ? placed : null,
                        $"the refreshed mesh for {replaces.Item1}/{replaces.Item2}", "size").GetProperty("size");
                    Vector2 metres = new(size.GetProperty("width").GetSingle(), size.GetProperty("height").GetSingle());
                    if (!float.IsFinite(metres.X) || !float.IsFinite(metres.Y) || metres.X <= 0 || metres.Y <= 0)
                        throw new InvalidOperationException($"Content pack '{packId}' draws the mesh replacing {replaces.Item1}/{replaces.Item2} {metres.X} by {metres.Y} metres.");
                    if (!meshes.TryAdd(replaces, new(new(mesh.GetProperty("path").GetString()!,
                            DaggerfallContentHash.Parse(mesh.GetProperty("sha256").GetString()!, $"The refreshed mesh for {replaces.Item1}/{replaces.Item2}")), metres, glowing) { Hangs = hangs }))
                        throw new InvalidOperationException($"Content pack '{packId}' names two meshes for {replaces.Item1}/{replaces.Item2}.");
                }
            if (section.TryGetProperty("models", out JsonElement modelArt))
                foreach (JsonProperty model in modelArt.EnumerateObject())
                {
                    string subject = $"the remodel of ARCH3D model {model.Name}";
                    // A key that is no ARCH3D record id would never meet a placed model, so the remodel would never draw.
                    if (!uint.TryParse(model.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
                        throw new InvalidOperationException($"Content pack '{packId}' states {subject} without an ARCH3D record id.");
                    DaggerfallArtModelSlot[] slots = [.. model.Value.GetProperty("slots").EnumerateArray().Select(slot =>
                    {
                        string? material = slot.TryGetProperty("material", out JsonElement named) ? named.GetString() : null;
                        DaggerfallArtFile? texture = slot.TryGetProperty("texture", out JsonElement shipped) ? File(shipped, $"A texture of {subject}") : null;
                        // A slot is classic (an identity), the pack's own (a texture), or painted for an identity (both).
                        if (material is null && texture is null || material is not null && !material.StartsWith("material/texture-", StringComparison.Ordinal))
                            throw new InvalidOperationException($"Content pack '{packId}' states a slot of {subject} that names neither one classic texture identity nor one texture of its own.");
                        string? alpha = slot.TryGetProperty("alpha", out JsonElement cut) ? cut.GetString() : null;
                        if (alpha is not (null or "mask") || alpha is not null && texture is null)
                            throw new InvalidOperationException($"Content pack '{packId}' cuts out a slot of {subject} by '{alpha}': only a texture of its own is cut out, by \"mask\".");
                        DaggerfallArtShell? shell = slot.TryGetProperty("shell", out JsonElement stack)
                            ? new(stack.GetProperty("layer").GetInt32(), stack.GetProperty("layers").GetInt32()) : null;
                        if (shell is not null && (material is null || texture is not null || shell.Layers is < 2 or > 16 || shell.Layer < 0 || shell.Layer >= shell.Layers))
                            throw new InvalidOperationException($"Content pack '{packId}' states a slot of {subject} as no layer of a shell stack of 2 to 16 drawing a classic texture.");
                        Dictionary<string, DaggerfallArtFile>? drawn = null;
                        if (slot.TryGetProperty("drawn", out JsonElement others))
                        {
                            // A painted slot's other textures stand for identities the location draws its own as.
                            if (material is null || texture is null)
                                throw new InvalidOperationException($"Content pack '{packId}' states textures by drawn identity for a slot of {subject} that is not painted for a classic identity.");
                            drawn = new(StringComparer.Ordinal);
                            foreach (JsonProperty other in others.EnumerateObject())
                                drawn.Add(other.Name.StartsWith("material/texture-", StringComparison.Ordinal) ? other.Name
                                    : throw new InvalidOperationException($"Content pack '{packId}' paints a slot of {subject} for '{other.Name}', which is no classic texture identity."),
                                    File(other.Value, $"A texture of {subject}"));
                        }
                        DaggerfallArtFlipbook? flipbook = slot.TryGetProperty("frames", out JsonElement frames) | slot.TryGetProperty("framesPerSecond", out JsonElement rate)
                            ? new(frames.ValueKind == JsonValueKind.Number ? frames.GetInt32() : 0, rate.ValueKind == JsonValueKind.Number ? rate.GetSingle() : 0F) : null;
                        // A slot drawing only a classic identity takes the location's own surface, which would drop a strip or
                        // unlit stated for it unseen; a strip of no frames draws none, and one at no rate never steps.
                        if (flipbook is not null && (texture is null || flipbook.Frames < 1 || !float.IsFinite(flipbook.FramesPerSecond) || flipbook.FramesPerSecond <= 0F))
                            throw new InvalidOperationException($"Content pack '{packId}' states a slot of {subject} as {flipbook.Frames} frames at {flipbook.FramesPerSecond} a second: only a texture of its own is a strip, of a frame or more at a rate above zero.");
                        bool unlit = slot.TryGetProperty("unlit", out JsonElement light) && light.GetBoolean();
                        if (unlit && texture is null)
                            throw new InvalidOperationException($"Content pack '{packId}' draws a slot of {subject} unlit: only a texture of its own is, as a classic identity draws as the location's lit surface.");
                        return new DaggerfallArtModelSlot(slot.GetProperty("slot").GetUInt32(), material, texture, alpha == "mask", shell, drawn, flipbook, unlit);
                    })];
                    if (slots.Length == 0 || slots.DistinctBy(slot => slot.Slot).Count() != slots.Length)
                        throw new InvalidOperationException($"Content pack '{packId}' states {subject} without its slots, each once.");
                    models.Add(model.Name, new(File(model.Value, $"The mesh of {subject}"), slots));
                }
            if (section.TryGetProperty("surfaces", out JsonElement surfaceArt))
                foreach (JsonElement surface in surfaceArt.EnumerateArray())
                {
                    (int, int) replaces = (surface.GetProperty("replaces").GetProperty("archive").GetInt32(), surface.GetProperty("replaces").GetProperty("record").GetInt32());
                    int width = surface.GetProperty("width").GetInt32(), height = surface.GetProperty("height").GetInt32();
                    if (width <= 0 || height <= 0)
                        throw new InvalidOperationException($"Content pack '{packId}' states an empty surface for {replaces.Item1}/{replaces.Item2}.");
                    DaggerfallArtFile? glass = surface.TryGetProperty("glass", out JsonElement mask)
                        ? File(mask, $"The glass of the refreshed surface for {replaces.Item1}/{replaces.Item2}") : null;
                    if (!surfaces.TryAdd(replaces, new(new(surface.GetProperty("path").GetString()!,
                            DaggerfallContentHash.Parse(surface.GetProperty("sha256").GetString()!, $"The refreshed surface for {replaces.Item1}/{replaces.Item2}")), width, height, glass)))
                        throw new InvalidOperationException($"Content pack '{packId}' names two surfaces for {replaces.Item1}/{replaces.Item2}.");
                }
            foreach ((string name, string kind, Dictionary<(int Archive, int Record), DaggerfallArtSprite> sprites) in new[] { ("scenery", "scenery sprite", scenery), ("people", "person", people) })
                if (section.TryGetProperty(name, out JsonElement spriteArt))
                foreach (JsonElement sprite in spriteArt.EnumerateArray())
                {
                    string? assetId = name == "people" && sprite.TryGetProperty("assetId", out JsonElement assetIdEl) && assetIdEl.ValueKind != JsonValueKind.Null
                        ? assetIdEl.GetString()
                        : null;
                    if (assetId is not null && string.IsNullOrWhiteSpace(assetId))
                        throw new InvalidOperationException($"Content pack '{packId}' states a refreshed person with an empty assetId.");
                    (int, int)? replaces = assetId is null
                        ? (sprite.GetProperty("replaces").GetProperty("archive").GetInt32(), sprite.GetProperty("replaces").GetProperty("record").GetInt32())
                        : null;
                    string label = assetId is not null ? $"'{assetId}'" : $"{replaces!.Value.Item1}/{replaces.Value.Item2}";
                    int width = sprite.GetProperty("width").GetInt32(), height = sprite.GetProperty("height").GetInt32();
                    DaggerfallArtRect[] frames = [.. sprite.GetProperty("frames").EnumerateArray().Select(Rect)];
                    if (frames.Length == 0 || frames.Any(frame => frame.X < 0 || frame.Y < 0 || frame.Width <= 0 || frame.Height <= 0 || frame.X + frame.Width > width || frame.Y + frame.Height > height))
                        throw new InvalidOperationException($"Content pack '{packId}' places the refreshed {kind} for {label} outside its atlas.");
                    // A scenery sprite of several frames plays them at its own rate; a person shows the one frame.
                    string subject = $"the refreshed {kind} for {label}";
                    JsonElement placement = Placement(sprite.TryGetProperty("placement", out JsonElement placed) ? placed : null, subject,
                        ["size", "pivot", "foot", .. frames.Length > 1 && kind == "scenery sprite" ? ["framesPerSecond"] : Array.Empty<string>()]);
                    JsonElement size = placement.GetProperty("size");
                    Vector2 metres = new(size.GetProperty("width").GetSingle(), size.GetProperty("height").GetSingle());
                    Vector2 pivot = Point(placement.GetProperty("pivot")), foot = Point(placement.GetProperty("foot"));
                    float rate = placement.TryGetProperty("framesPerSecond", out JsonElement perSecond) ? perSecond.GetSingle() : 0F;
                    if (!float.IsFinite(metres.X) || !float.IsFinite(metres.Y) || metres.X <= 0 || metres.Y <= 0 || !float.IsFinite(rate) || rate < 0
                        || frames.Length > 1 && kind == "scenery sprite" && rate == 0)
                        throw new InvalidOperationException($"Content pack '{packId}' states an empty size or no rate for {subject}.");
                    DaggerfallArtFile? emission = sprite.TryGetProperty("emission", out JsonElement map)
                        ? new(map.GetProperty("path").GetString()!, DaggerfallContentHash.Parse(map.GetProperty("sha256").GetString()!, $"The emission map for {label}"))
                        : null;
                    DaggerfallArtSprite parsed = new(new(sprite.GetProperty("path").GetString()!,
                            DaggerfallContentHash.Parse(sprite.GetProperty("sha256").GetString()!, $"The refreshed {kind} for {label}")),
                            width, height, frames, metres, pivot, foot, rate, emission);
                    if (assetId is not null)
                    {
                        if (!peopleByAssetId.TryAdd(assetId, parsed))
                            throw new InvalidOperationException($"Content pack '{packId}' names two people sprites for asset '{assetId}'.");
                    }
                    else if (!sprites.TryAdd(replaces!.Value, parsed))
                    {
                        throw new InvalidOperationException($"Content pack '{packId}' names two {name} sprites for {replaces.Value.Item1}/{replaces.Value.Item2}.");
                    }
                }
            if (section.TryGetProperty("peopleRig", out JsonElement rig)) peopleRig = PeopleRig(rig);
            if (section.TryGetProperty("splatPeople", out JsonElement splats)) splatPeople = SplatPeople(splats);
            if (section.TryGetProperty("splatEnemies", out JsonElement enemySplats)) splatEnemies = SplatEnemies(enemySplats);
            if (section.TryGetProperty("treeSnow", out JsonElement snowShader)) treeSnow = File(snowShader, "The trees' snow shader");
            if (section.TryGetProperty("sea", out JsonElement seaArt))
                sea = new(File(seaArt.GetProperty("shader"), "The sea's shader"), File(seaArt.GetProperty("ripples"), "The sea's ripple map"),
                    File(seaArt.GetProperty("foam"), "The sea's foam map"));
            if (section.TryGetProperty("noticeBoard", out JsonElement board))
            {
                JsonElement wood = board.GetProperty("wood"), sheets = board.GetProperty("sheets");
                (int, int) Record(string part) => (wood.GetProperty(part)[0].GetInt32(), wood.GetProperty(part)[1].GetInt32());
                noticeBoard = new(Record("frame"), Record("board"), Record("roof"), File(sheets.GetProperty("bounty"), "The notice board's bounty sheet"),
                    File(sheets.GetProperty("decree"), "The notice board's decree sheet"), File(sheets.GetProperty("notice"), "The notice board's notice sheet"));
            }
            if (section.TryGetProperty("townDressing", out JsonElement dressing))
                foreach (JsonElement piece in dressing.GetProperty("pieces").EnumerateArray())
                {
                    string id = piece.GetProperty("id").GetString()!;
                    string subject = $"the town dressing '{id}'";
                    int width = piece.GetProperty("width").GetInt32(), height = piece.GetProperty("height").GetInt32();
                    JsonElement size = Placement(piece.TryGetProperty("placement", out JsonElement placed) ? placed : null, subject, "size", "foot")
                        .GetProperty("size");
                    Vector2 metres = new(size.GetProperty("width").GetSingle(), size.GetProperty("height").GetSingle());
                    Vector2 foot = Point(placed.GetProperty("foot"));
                    if (width <= 0 || height <= 0 || !float.IsFinite(metres.X) || !float.IsFinite(metres.Y) || metres.X <= 0 || metres.Y <= 0)
                        throw new InvalidOperationException($"Content pack '{packId}' states an empty size for {subject}.");
                    DaggerfallDressingSpotKind[] spots = [.. piece.GetProperty("spots").EnumerateArray().Select(spot =>
                        Enum.TryParse(spot.GetString(), ignoreCase: true, out DaggerfallDressingSpotKind parsed) ? parsed
                            : throw new InvalidOperationException($"Content pack '{packId}' names an unknown spot '{spot.GetString()}' for {subject}."))];
                    if (!Enum.TryParse(piece.GetProperty("kind").GetString(), ignoreCase: true, out DaggerfallTownDressingKind kind) || spots.Length == 0)
                        throw new InvalidOperationException($"Content pack '{packId}' states no known kind or no spot for {subject}.");
                    if (townDressing.Any(other => other.Id == id))
                        throw new InvalidOperationException($"Content pack '{packId}' names the town dressing '{id}' twice.");
                    townDressing.Add(new(id, kind, spots, new(File(piece, $"The flat of {subject}"), width, height, [new(0, 0, width, height)],
                        metres, foot, foot, 0F)));
                }
            if (section.TryGetProperty("heraldry", out JsonElement arms))
                foreach (JsonProperty coat in arms.EnumerateObject())
                    heraldry.Add(coat.Name, new(File(coat.Value.GetProperty("banner"), $"The banner of {coat.Name}"),
                        File(coat.Value.GetProperty("shield"), $"The shield of {coat.Name}")));
            if (section.TryGetProperty("travelMap", out JsonElement mapArt))
            {
                Dictionary<DaggerfallSiteKind, DaggerfallTravelMapPlace> places = [];
                foreach (JsonProperty place in mapArt.GetProperty("places").EnumerateObject())
                {
                    Color[] slots = [.. place.Value.GetProperty("slots").EnumerateArray().Select(slot =>
                        Color.FromSrgbHex(int.Parse(slot.GetString()!.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture), 1F))];
                    string[]? slotNames = place.Value.TryGetProperty("slotNames", out JsonElement names)
                        ? [.. names.EnumerateArray().Select(name => name.GetString()!)] : null;
                    if (slotNames is not null && slotNames.Length != slots.Length)
                        throw new InvalidOperationException($"Content pack '{packId}' states {slotNames.Length} slot names for travel map place '{place.Name}', not {slots.Length}.");
                    places.Add(DaggerfallTravelMapArt.PlaceNames.TryGetValue(place.Name, out DaggerfallSiteKind kind) ? kind
                        : throw new InvalidOperationException($"Content pack '{packId}' models travel map place '{place.Name}', which is no kind of place."),
                        new(File(place.Value, $"The travel map's {place.Name}"), slots, slotNames));
                }
                if (places.Count != DaggerfallTravelMapArt.PlaceNames.Count)
                    throw new InvalidOperationException($"Content pack '{packId}' models {places.Count} kinds of place for the travel map, not all {DaggerfallTravelMapArt.PlaceNames.Count}.");
                DaggerfallArtFile? shadow = mapArt.TryGetProperty("shadow", out JsonElement shadowFile)
                    ? File(shadowFile, "The travel map's contact shadow") : null;
                Dictionary<DaggerfallTravelMapForestKind, DaggerfallTravelMapPlace>? forests = null;
                if (mapArt.TryGetProperty("forests", out JsonElement forestArt))
                {
                    forests = [];
                    foreach (JsonProperty clump in forestArt.EnumerateObject())
                    {
                        Color[] slots = [.. clump.Value.GetProperty("slots").EnumerateArray().Select(slot =>
                            Color.FromSrgbHex(int.Parse(slot.GetString()!.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture), 1F))];
                        string[]? slotNames = clump.Value.TryGetProperty("slotNames", out JsonElement names)
                            ? [.. names.EnumerateArray().Select(name => name.GetString()!)] : null;
                        if (slotNames is not null && slotNames.Length != slots.Length)
                            throw new InvalidOperationException($"Content pack '{packId}' states {slotNames.Length} slot names for travel map forest '{clump.Name}', not {slots.Length}.");
                        forests.Add(DaggerfallTravelMapArt.ForestNames.TryGetValue(clump.Name, out DaggerfallTravelMapForestKind kind) ? kind
                            : throw new InvalidOperationException($"Content pack '{packId}' models travel map forest '{clump.Name}', which is no forest kind."),
                            new(File(clump.Value, $"The travel map's {clump.Name} forest"), slots, slotNames));
                    }
                    if (forests.Count != DaggerfallTravelMapArt.ForestNames.Count)
                        throw new InvalidOperationException($"Content pack '{packId}' models {forests.Count} forest kinds for the travel map, not all {DaggerfallTravelMapArt.ForestNames.Count}.");
                }
                travelMap = new(File(mapArt.GetProperty("rain"), "The travel map's rain"), File(mapArt.GetProperty("snow"), "The travel map's snow"),
                    File(mapArt.GetProperty("detail"), "The travel map's detail"), File(mapArt.GetProperty("detailNormal"), "The travel map's detail relief"), places, shadow, forests);
            }
            if (section.TryGetProperty("trees", out JsonElement treeArt))
                foreach (JsonProperty tree in treeArt.EnumerateObject())
                {
                    string[] key = tree.Name.Split('-');
                    JsonElement t = tree.Value, mesh = t.GetProperty("mesh");
                    if (key.Length != 2)
                        throw new InvalidOperationException($"Content pack '{packId}' states tree '{tree.Name}' without an archive and record.");
                    DaggerfallArtFile? bark = t.TryGetProperty("bark", out JsonElement treeBark) ? File(treeBark, $"Tree {tree.Name}'s bark") : null;
                    DaggerfallArtFile? stone = t.TryGetProperty("stone", out JsonElement treeStone) ? File(treeStone, $"Tree {tree.Name}'s stone") : null;
                    JsonElement placement = Placement(t.TryGetProperty("placement", out JsonElement placed) ? placed : null, $"tree '{tree.Name}'", "height", "foot");
                    float treeHeight = placement.GetProperty("height").GetSingle(), foot = placement.GetProperty("foot").GetSingle(), meshHeight = mesh.GetProperty("height").GetSingle();
                    if (!float.IsFinite(treeHeight) || treeHeight <= 0 || !float.IsFinite(foot) || foot < 0 || !float.IsFinite(meshHeight) || meshHeight <= 0)
                        throw new InvalidOperationException($"Content pack '{packId}' draws tree '{tree.Name}' {treeHeight} metres tall at a foot of {foot}, from a mesh {meshHeight} metres tall.");
                    trees.Add((int.Parse(key[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(key[1], System.Globalization.CultureInfo.InvariantCulture)),
                        new(File(mesh, $"Tree {tree.Name}'s mesh"), meshHeight, treeHeight, foot, bark,
                            t.TryGetProperty("leaves", out JsonElement treeLeaves) ? File(treeLeaves, $"Tree {tree.Name}'s leaves") : null,
                            t.TryGetProperty("snow", out JsonElement snow) ? (snow.GetProperty("share").GetSingle(), Tint(snow.GetProperty("colour")), snow.GetProperty("texels").GetInt32()) : null,
                            stone));
                }
            if (section.TryGetProperty("groundCover", out JsonElement cover))
            {
                JsonElement shell = cover.GetProperty("shell"), tuft = cover.GetProperty("tuft");
                float texels = shell.GetProperty("texelsPerMetre").GetSingle();
                int side = shell.GetProperty("width").GetInt32();
                if (side <= 0 || side != shell.GetProperty("height").GetInt32())
                    throw new InvalidOperationException($"Content pack '{packId}' states a ground cover shell texture that is not square.");
                if (!float.IsFinite(texels) || texels <= 0)
                    throw new InvalidOperationException($"Content pack '{packId}' draws its ground cover's shells at {texels} texels to the metre.");
                Dictionary<int, (Vector3, Vector3)> grass = [];
                foreach (JsonProperty archive in cover.GetProperty("grass").EnumerateObject())
                    grass.Add(int.Parse(archive.Name, System.Globalization.CultureInfo.InvariantCulture),
                        (Tint(archive.Value.GetProperty("shells")), Tint(archive.Value.GetProperty("tufts"))));
                Dictionary<(int, int), DaggerfallGroundRelief> relief = [];
                foreach (JsonProperty layer in cover.GetProperty("relief").EnumerateObject())
                {
                    string[] key = layer.Name.Split('-');
                    float tallest = layer.Value.GetProperty("tallest").GetSingle();
                    int width = layer.Value.GetProperty("width").GetInt32(), height = layer.Value.GetProperty("height").GetInt32();
                    if (key.Length != 2 || !float.IsFinite(tallest) || tallest is <= 0 or > 1 || width <= 0)
                        throw new InvalidOperationException($"Content pack '{packId}' states relief '{layer.Name}' without an archive, record, width and tallest texel.");
                    float? depth = layer.Value.TryGetProperty("depth", out JsonElement metres) ? metres.GetSingle() : null;
                    if (depth is { } deep && (!float.IsFinite(deep) || deep <= 0))
                        throw new InvalidOperationException($"Content pack '{packId}' sinks relief '{layer.Name}' {deep} metres under a face.");
                    float? extrude = layer.Value.TryGetProperty("extrude", out JsonElement extMetres) ? extMetres.GetSingle() : null;
                    if (extrude is { } ext && (!float.IsFinite(ext) || ext < 0))
                        throw new InvalidOperationException($"Content pack '{packId}' projects relief '{layer.Name}' {ext} metres outward from a face.");
                    relief.Add((int.Parse(key[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(key[1], System.Globalization.CultureInfo.InvariantCulture)),
                        new(File(layer.Value, $"The relief {layer.Name}"), tallest, width, height, layer.Value.GetProperty("sway").GetSingle(),
                            Tint(layer.Value.GetProperty("shade")), layer.Value.GetProperty("glints").GetSingle(),
                            layer.Value.GetProperty("sinksUnderSnow").GetBoolean(), depth, extrude));
                }
                DaggerfallArtFile? surfaceShader = cover.TryGetProperty("surfaceShader", out JsonElement faces) ? File(faces, "The surfaces' relief shader") : null;
                // A face draws its relief only through the shader, so depths without it would ship relief nothing draws.
                if (surfaceShader is null && relief.Values.Any(entry => entry.Depth is not null))
                    throw new InvalidOperationException($"Content pack '{packId}' gives its surfaces' relief depths but no surfaceShader to draw them with.");
                groundCover = new(File(shell, "The ground cover's shell texture"), side, texels, File(cover.GetProperty("shader"), "The ground cover's shader"),
                    File(tuft, "The ground cover's tuft"), grass, relief, surfaceShader);
            }
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new InvalidOperationException($"Content pack '{packId}' carries an unreadable artReplacements section: {exception.Message}", exception);
        }

        return new DaggerfallArtReplacements(byClassic, tints, effects, glow, meshes, surfaces, scenery, people)
        { EffectWisp = wisp, PeopleByAssetId = peopleByAssetId, GroundCover = groundCover, Trees = trees, TreeSnow = treeSnow, Sea = sea, TravelMap = travelMap, Heraldry = heraldry, NoticeBoard = noticeBoard, TownDressing = townDressing, PeopleRig = peopleRig, SplatPeople = splatPeople, SplatEnemies = splatEnemies, Models = models, TitleScene = titleScene };

        DaggerfallPeopleRig PeopleRig(JsonElement rig)
        {
            string name = rig.GetProperty("figure").GetString()!;
            float height = rig.GetProperty("height").GetSingle(), crossfade = rig.GetProperty("crossfade").GetSingle();
            string walk = rig.GetProperty("walk").GetString()!, idle = rig.GetProperty("idle").GetString()!;
            HashSet<string> clips = [.. rig.GetProperty("clips").EnumerateArray().Select(clip => clip.GetString()!)];
            Dictionary<string, DaggerfallPeopleRigView> views = rig.GetProperty("views").EnumerateObject().ToDictionary(view => view.Name,
                view => new DaggerfallPeopleRigView(File(view.Value.GetProperty("model"), $"People rig {name}'s {view.Name} model"),
                    [.. view.Value.GetProperty("pages").EnumerateArray().Select(page => File(page, $"People rig {name}'s {view.Name} pages"))]), StringComparer.Ordinal);
            Dictionary<string, IReadOnlyList<DaggerfallPeopleRigDirection>> directions = rig.GetProperty("directions").EnumerateObject().ToDictionary(set => set.Name,
                set => (IReadOnlyList<DaggerfallPeopleRigDirection>)[.. set.Value.EnumerateArray().Select(direction => new DaggerfallPeopleRigDirection(
                    direction.GetProperty("label").GetString()!, direction.GetProperty("angle").GetSingle(), direction.GetProperty("view").GetString()!,
                    direction.TryGetProperty("mirror", out JsonElement mirror) && mirror.GetBoolean()))], StringComparer.Ordinal);
            if (!float.IsFinite(height) || height <= 0 || !float.IsFinite(crossfade) || crossfade < 0 || !clips.Contains(walk) || !clips.Contains(idle))
                throw new InvalidOperationException($"Content pack '{packId}' states people rig '{name}' without a height, a crossfade, or its walk and idle among its clips.");
            if (directions.Count == 0 || directions.Values.Any(set => set.Count == 0 || set.Any(direction => !views.ContainsKey(direction.View) || !float.IsFinite(direction.Angle))))
                throw new InvalidOperationException($"Content pack '{packId}' states a view set of people rig '{name}' that is empty or names a view it lacks.");
            return new(name, height, walk, idle, crossfade, clips, PartsRigLayerStack.Read(rig.GetProperty("layers")), views, directions);
        }

        // The boxes a splat character (WHO) is hit by, each on a joint of its body, or null when it states none.
        IReadOnlyList<DaggerfallSplatHitBox>? HitBody(string who, JsonElement character)
        {
            if (!character.TryGetProperty("hitBody", out JsonElement boxes)) return null;
            return [.. boxes.EnumerateArray().Select(box =>
            {
                Vector3 half = Point(box.GetProperty("half"));
                if (!float.IsFinite(half.X + half.Y + half.Z) || half.X <= 0F || half.Y <= 0F || half.Z <= 0F)
                    throw new InvalidOperationException($"Content pack '{packId}' states a hit box of {who} with half extents {half}, not a box.");
                JsonElement turn = box.GetProperty("rotation");
                return new DaggerfallSplatHitBox(box.GetProperty("joint").GetString()!, Point(box.GetProperty("centre")),
                    Quaternion.Normalize(new(turn[0].GetSingle(), turn[1].GetSingle(), turn[2].GetSingle(), turn[3].GetSingle())), half);
            })];
            static Vector3 Point(JsonElement point) => new(point[0].GetSingle(), point[1].GetSingle(), point[2].GetSingle());
        }

        // The material slot a mesh body's paint is in, or null for a body of splats.
        static uint? PaintSlot(JsonElement character) => character.TryGetProperty("paintSlot", out JsonElement slot) ? slot.GetUInt32() : null;

        DaggerfallSplatPeople SplatPeople(JsonElement splats)
        {
            Dictionary<string, DaggerfallArtFile> clips = splats.GetProperty("clips").EnumerateObject()
                .ToDictionary(clip => clip.Name, clip => File(clip.Value, $"The splat people's clip {clip.Name}"), StringComparer.Ordinal);
            string[] walks = Set("walks"), skirtWalks = Set("skirtWalks"), idles = Set("idles");
            Dictionary<string, DaggerfallSplatPerson> characters = splats.GetProperty("characters").EnumerateObject().ToDictionary(character => character.Name, character =>
            {
                int? archive = character.Value.TryGetProperty("archive", out JsonElement archiveEl) && archiveEl.ValueKind != JsonValueKind.Null
                    ? archiveEl.GetInt32()
                    : null;
                DaggerfallArtFile? hybridBody = character.Value.TryGetProperty("hybrid", out JsonElement hybrid) ? File(hybrid, $"Splat person {character.Name}'s hybrid body") : null;
                DaggerfallArtFile? plainBody = character.Value.TryGetProperty("body", out JsonElement plain) ? File(plain, $"Splat person {character.Name}'s body") : null;
                if (plainBody is null && hybridBody is null)
                    throw new InvalidOperationException($"Content pack '{packId}' gives splat person {character.Name} no body.");
                DaggerfallSplatPerson person = new(character.Value.GetProperty("name").GetString()!, archive, plainBody,
                    character.Value.GetProperty("fits").EnumerateObject().ToDictionary(fit => fit.Name, fit => new DaggerfallSplatClipFit(
                        fit.Value.GetProperty("k").GetSingle(), fit.Value.GetProperty("A").GetSingle(),
                        fit.Value.TryGetProperty("speed", out JsonElement speed) ? speed.GetSingle() : null), StringComparer.Ordinal),
                    Palette(character.Name, character.Value), Skirt(character.Name, character.Value), Eyes(character.Name, character.Value), hybridBody,
                    HitBody($"splat person {character.Name}", character.Value),
                    character.Value.TryGetProperty("variants", out JsonElement variants) ? [.. variants.EnumerateArray().Select(variant =>
                    {
                        string name = variant.GetProperty("name").GetString()!, who = $"{character.Name}~{name}";
                        // A variant is drawn wherever its character is, so it has a hybrid body exactly when the character does.
                        DaggerfallArtFile? variantHybrid = variant.TryGetProperty("hybrid", out JsonElement drawn) ? File(drawn, $"Splat person {who}'s hybrid body") : null;
                        if ((variantHybrid is null) != (hybridBody is null))
                            throw new InvalidOperationException($"Content pack '{packId}' gives splat person {who} {(variantHybrid is null ? "no" : "a")} hybrid body, where {character.Name} has {(hybridBody is null ? "none" : "one")}.");
                        return new DaggerfallSplatVariant(name, File(variant.GetProperty("body"), $"Splat person {who}'s body"), variantHybrid, Palette(who, variant));
                    })] : null,
                    OwnClips($"splat person {character.Name}", character.Value), PaintSlot(character.Value));
                if (person.Variants?.GroupBy(variant => variant.Name).FirstOrDefault(named => named.Count() > 1) is { } twice)
                    throw new InvalidOperationException($"Content pack '{packId}' gives splat person {character.Name} two variants named {twice.Key}.");
                if (person.Clips is { } own && !(own.ContainsKey("walk") && own.ContainsKey("idle")))
                    throw new InvalidOperationException($"Content pack '{packId}' gives splat person {character.Name} clips of its own without a walk and an idle, which its walkers play.");
                // Every clip a walker of it may play is fitted to its legs, a walk with the speed its stride travels.
                string[] walked = person.Clips is not null ? ["walk"] : person.Skirt is null ? walks : skirtWalks;
                foreach (string clip in walked.Concat(person.Clips is not null ? ["idle"] : idles))
                {
                    bool walk = walked.Contains(clip);
                    if (!person.Fits.TryGetValue(clip, out DaggerfallSplatClipFit? fit))
                        throw new InvalidOperationException($"Content pack '{packId}' gives splat person {character.Name} no fit of clip {clip}, which its walkers play.");
                    if (!float.IsFinite(fit.Scale) || fit.Scale <= 0 || !float.IsFinite(fit.Lift) || walk != (fit.Speed is not null) || fit.Speed is { } speed && !(float.IsFinite(speed) && speed > 0))
                        throw new InvalidOperationException($"Content pack '{packId}' fits splat person {character.Name}'s clip {clip} by scale {fit.Scale} and lift {fit.Lift} " +
                            $"at {fit.Speed?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no"} speed; a fit scales by more than 0 and a walk, not an idle, travels faster than 0.");
                }
                return person;
            }, StringComparer.Ordinal);
            if (characters.Count == 0)
                throw new InvalidOperationException($"Content pack '{packId}' states splat people without a character.");
            // Two archive-keyed characters drawing one townsperson's art would leave one of them never drawn, whichever the reader kept.
            if (characters.Where(character => character.Value.Archive is int)
                .GroupBy(character => character.Value.Archive!.Value)
                .FirstOrDefault(archive => archive.Count() > 1) is { } shared)
                throw new InvalidOperationException($"Content pack '{packId}' gives townsperson archive {shared.Key} to splat people {string.Join(" and ", shared.Select(character => character.Key))}.");
            return new(clips, walks, skirtWalks, idles, splats.GetProperty("joint").GetString()!,
                splats.GetProperty("producer").GetString()!, splats.GetProperty("license").GetString()!, characters);

            // The colours of a body's own paint a pixel finish may snap to: 1 to 256 of them.
            Color[] Palette(string who, JsonElement body)
            {
                Color[] palette = [.. body.GetProperty("palette").EnumerateArray().Select(colour => Color.FromSrgbHex(
                    int.Parse(colour.GetString()!.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture), 1F))];
                return palette.Length is 0 or > 256
                    ? throw new InvalidOperationException($"Content pack '{packId}' gives splat person {who} {palette.Length} palette colours, not 1 to 256.")
                    : palette;
            }

            // A set of clips walkers pick from: one at least, each a pack, none twice, and no clip both a walk and an idle.
            string[] Set(string name)
            {
                string[] set = [.. splats.GetProperty(name).EnumerateArray().Select(clip => clip.GetString()!)];
                if (set.Length == 0 || set.Distinct().Count() != set.Length || set.Any(clip => !clips.ContainsKey(clip)))
                    throw new InvalidOperationException($"Content pack '{packId}' states splat people {name} [{string.Join(", ", set)}]: a set of clips names one or more packs, each once.");
                if (name != "idles" && splats.GetProperty("idles").EnumerateArray().Select(clip => clip.GetString()).FirstOrDefault(set.Contains) is { } both)
                    throw new InvalidOperationException($"Content pack '{packId}' states clip {both} as one of the splat people's {name} and one of their idles.");
                return set;
            }

            // Its eyes, as asset-pipeline marked them: the splat group (1 to 255) of the Gaussians that paint them, and the lids'
            // sRGB colour, which the Engine's group tint takes as it is, not as linear light.
            SplatEyes? Eyes(string id, JsonElement character)
            {
                if (!character.TryGetProperty("eyes", out JsonElement eyes)) return null;
                int group = eyes.GetProperty("group").GetInt32();
                string lid = eyes.GetProperty("lid").GetString()!;
                if (group is < 1 or > 255 || lid.Length != 7 || lid[0] != '#' || !int.TryParse(lid.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out int rgb))
                    throw new InvalidOperationException($"Content pack '{packId}' gives splat person {id} eyes in group {group} with lids '{lid}'; eyes are a group of 1 to 255 with lids #rrggbb.");
                return new((byte)group, new(((rgb >> 16) & 0xFF) / 255F, ((rgb >> 8) & 0xFF) / 255F, (rgb & 0xFF) / 255F, 1F));
            }

            // A long skirt on joints of its own, as asset-pipeline's rig laid it out: a cloth sheet on two tiers, or a ring on one.
            SplatSkirt? Skirt(string id, JsonElement character)
            {
                if (!character.TryGetProperty("skirt", out JsonElement skirt)) return null;
                JsonElement legs = skirt.GetProperty("legs");
                string[] left = Names(legs.GetProperty("left")), right = Names(legs.GetProperty("right"));
                if (left.Length != 3 || right.Length != 3)
                    throw new InvalidOperationException($"Content pack '{packId}' gives splat person {id}'s skirt legs of {left.Length} and {right.Length} joints, not hip, knee and ankle.");
                SplatSkirtLegs pushers = new(left[0], left[1], left[2], right[0], right[1], right[2]);
                string hips = skirt.GetProperty("hips").GetString()!;
                Vector2 centre = new(skirt.GetProperty("centre")[0].GetSingle(), skirt.GetProperty("centre")[1].GetSingle());
                SplatSkirt rest;
                try
                {
                    rest = skirt.GetProperty("tiers").GetInt32() switch
                    {
                        2 => new SplatClothSkirt(hips, pushers, centre, skirt.GetProperty("columns").GetInt32(), skirt.GetProperty("rows").GetInt32(),
                            Points(skirt.GetProperty("grid")), [.. skirt.GetProperty("boneColumns").EnumerateArray().Select(column => column.GetInt32())],
                            Names(skirt.GetProperty("upper")), Names(skirt.GetProperty("lower")), ClothMode(skirt)),
                        1 => new SplatRingSkirt(hips, pushers, centre, skirt.GetProperty("top").GetSingle(), skirt.GetProperty("hem").GetSingle(),
                            Names(skirt.GetProperty("joints")), Floats(skirt.GetProperty("theta")), Points(skirt.GetProperty("pivots")),
                            Floats(skirt.GetProperty("heights")), [.. skirt.GetProperty("reach").EnumerateArray().Select(Floats)]),
                        int tiers => throw new ArgumentException($"A skirt hangs on one tier of joints or two, not {tiers}."),
                    };
                    rest.Validate();
                }
                catch (ArgumentException refused)
                {
                    throw new InvalidOperationException($"Content pack '{packId}' states splat person {id}'s skirt wrongly: {refused.Message}", refused);
                }
                return rest;

                static string[] Names(JsonElement names) => [.. names.EnumerateArray().Select(name => name.GetString()!)];
                static float[] Floats(JsonElement values) => [.. values.EnumerateArray().Select(value => value.GetSingle())];
                static Vector3[] Points(JsonElement points) => [.. points.EnumerateArray().Select(point => new Vector3(point[0].GetSingle(), point[1].GetSingle(), point[2].GetSingle()))];
            }
        }

        // The clips a figure on a skeleton of its own brings, by the name the game plays each by; null for one fitted to its section's.
        Dictionary<string, DaggerfallArtFile>? OwnClips(string who, JsonElement character) => character.TryGetProperty("clips", out JsonElement clips)
            ? clips.EnumerateObject().ToDictionary(clip => clip.Name, clip => File(clip.Value, $"The {who}'s clip {clip.Name}"), StringComparer.Ordinal)
            : null;

        DaggerfallSplatEnemies SplatEnemies(JsonElement splats)
        {
            Dictionary<string, DaggerfallArtFile> clips = splats.GetProperty("clips").EnumerateObject()
                .ToDictionary(clip => clip.Name, clip => File(clip.Value, $"The splat enemies' clip {clip.Name}"), StringComparer.Ordinal);
            Dictionary<string, DaggerfallStrikeMarks> strikes = Strikes("the splat enemies'", splats.GetProperty("clips"));
            Dictionary<string, DaggerfallSplatEnemy> characters = splats.GetProperty("characters").EnumerateObject().ToDictionary(character => character.Name, character =>
            {
                DaggerfallSplatEnemyBinding[] bindings = [.. character.Value.GetProperty("bindings").EnumerateArray().Select(binding =>
                    new DaggerfallSplatEnemyBinding(binding.GetProperty("mobileId").GetInt32(),
                        binding.TryGetProperty("gender", out JsonElement g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null))];
                Dictionary<string, DaggerfallArtFile> bodies = character.Value.GetProperty("bodies").EnumerateObject()
                    .ToDictionary(body => body.Name, body => File(body.Value, $"Splat enemy {character.Name}'s {body.Name} body"), StringComparer.Ordinal);
                Dictionary<string, DaggerfallArtFile>? own = OwnClips($"splat enemy {character.Name}", character.Value);
                Dictionary<string, DaggerfallSplatClipFit> fits = character.Value.GetProperty("fits").EnumerateObject()
                    .ToDictionary(fit => fit.Name, fit => new DaggerfallSplatClipFit(
                        fit.Value.GetProperty("k").GetSingle(), fit.Value.GetProperty("A").GetSingle(),
                        fit.Value.TryGetProperty("speed", out JsonElement speed) ? speed.GetSingle() : null), StringComparer.Ordinal);
                Color[] palette = [.. character.Value.GetProperty("palette").EnumerateArray().Select(colour => Color.FromSrgbHex(
                    int.Parse(colour.GetString()!.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture), 1F))];
                (int, int)[]? scenery = character.Value.TryGetProperty("scenery", out JsonElement flats)
                    ? [.. flats.EnumerateArray().Select(flat => (flat.GetProperty("archive").GetInt32(), flat.GetProperty("record").GetInt32()))]
                    : null;
                return new DaggerfallSplatEnemy(character.Value.GetProperty("name").GetString()!,
                    character.Value.GetProperty("role").GetString()!, bindings, bodies, fits, palette, ReadEnemySkirt(character.Name, character.Value), own,
                    Scale(character.Name, character.Value), scenery, HitBody($"splat enemy {character.Name}", character.Value),
                    character.Value.TryGetProperty("heldArm", out JsonElement arm) ? arm.GetString() : null,
                    own is null ? null : Strikes($"splat enemy {character.Name}'s", character.Value.GetProperty("clips")),
                    Stated("rest", character.Name, character.Value, own, fits), Modesty(character.Name, character.Value),
                    own is null ? Stated("move", character.Name, character.Value, own, fits) : null,
                    own is null ? Blows(character.Name, character.Value, fits) : null, PaintSlot(character.Value));
            }, StringComparer.Ordinal);
            return new(clips, splats.GetProperty("joint").GetString()!, splats.GetProperty("producer").GetString()!,
                splats.GetProperty("license").GetString()!, characters, strikes);

            // A strike clip without its marks would play out of time with the blow it shows.
            Dictionary<string, DaggerfallStrikeMarks> Strikes(string owner, JsonElement stated) => stated.EnumerateObject()
                .Where(clip => DaggerfallSplatEnemies.StrikeClips.Contains(clip.Name, StringComparer.Ordinal))
                .ToDictionary(clip => clip.Name, clip =>
                {
                    if (!clip.Value.TryGetProperty("strike", out JsonElement strike))
                        throw new InvalidOperationException($"Content pack '{packId}' states {owner} strike clip {clip.Name} without where it coils and makes contact (strike).");
                    DaggerfallStrikeMarks marks = new(strike.GetProperty("coil").GetSingle(), strike.GetProperty("contact").GetSingle());
                    return marks.Coil >= 0F && marks.Coil < marks.Contact && marks.Contact <= 1F ? marks
                        : throw new InvalidOperationException($"Content pack '{packId}' states {owner} strike clip {clip.Name} coiling at {marks.Coil} and making contact at {marks.Contact}, not coiling before contact within the clip.");
                }, StringComparer.Ordinal);


            // The clip it rests or moves in, in place of its idle or its run: one of its own, or of the shared clips it is fitted
            // to. A figure with no such clip would stand or move in no clip at all.
            string? Stated(string key, string id, JsonElement character, Dictionary<string, DaggerfallArtFile>? own,
                Dictionary<string, DaggerfallSplatClipFit> fits)
            {
                if (!character.TryGetProperty(key, out JsonElement stated)) return null;
                string clip = stated.GetString()!;
                return (own?.ContainsKey(clip) ?? (fits.ContainsKey(clip) && clips.ContainsKey(clip))) ? clip
                    : throw new InvalidOperationException($"Content pack '{packId}' states splat enemy {id}'s {key} clip {clip}, which is not one it plays.");
            }

            // The two marked strike clips a fitted figure takes turns with, in place of its role's.
            string[]? Blows(string id, JsonElement character, Dictionary<string, DaggerfallSplatClipFit> fits)
            {
                if (!character.TryGetProperty("blows", out JsonElement stated)) return null;
                string[] blows = [.. stated.EnumerateArray().Select(blow => blow.GetString()!)];
                return blows.Length == 2 && blows.All(blow => fits.ContainsKey(blow) && strikes.ContainsKey(blow)) ? blows
                    : throw new InvalidOperationException($"Content pack '{packId}' states splat enemy {id}'s blows [{string.Join(", ", blows)}], not two marked strike clips it is fitted to.");
            }

            // What the modesty setting covers, as asset-pipeline marked it: one to eight splat groups (1 to 255), each tinted
            // to the skin's sRGB colour, which the Engine's group tint takes as it is. The Engine tints at most eight groups an instance.
            SplatModesty? Modesty(string id, JsonElement character)
            {
                if (!character.TryGetProperty("modesty", out JsonElement modesty)) return null;
                int[] groups = [.. modesty.GetProperty("groups").EnumerateArray().Select(group => group.GetInt32())];
                string skin = modesty.GetProperty("skin").GetString()!;
                if (groups.Length is 0 or > 8 || groups.Distinct().Count() != groups.Length || groups.Any(group => group is < 1 or > 255)
                    || skin.Length != 7 || skin[0] != '#' || !int.TryParse(skin.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out int rgb))
                    throw new InvalidOperationException($"Content pack '{packId}' gives splat enemy {id} modesty over groups [{string.Join(", ", groups)}] in skin '{skin}'; " +
                        "modesty covers one to eight distinct groups of 1 to 255 in a skin #rrggbb.");
                return new([.. groups.Select(group => (byte)group)], new(((rgb >> 16) & 0xFF) / 255F, ((rgb >> 8) & 0xFF) / 255F, (rgb & 0xFF) / 255F, 1F));
            }

            float Scale(string id, JsonElement character)
            {
                if (!character.TryGetProperty("scale", out JsonElement scale)) return 1F;
                float value = scale.GetSingle();
                return float.IsFinite(value) && value > 0F ? value
                    : throw new InvalidOperationException($"Content pack '{packId}' states splat enemy {id}'s scale as {value}, not a size above 0.");
            }

            SplatSkirt? ReadEnemySkirt(string id, JsonElement character)
            {
                if (!character.TryGetProperty("skirt", out JsonElement skirt)) return null;
                JsonElement legs = skirt.GetProperty("legs");
                string[] left = [.. legs.GetProperty("left").EnumerateArray().Select(v => v.GetString()!)];
                string[] right = [.. legs.GetProperty("right").EnumerateArray().Select(v => v.GetString()!)];
                SplatSkirtLegs pushers = new(left[0], left[1], left[2], right[0], right[1], right[2]);
                string hips = skirt.GetProperty("hips").GetString()!;
                Vector2 centre = new(skirt.GetProperty("centre")[0].GetSingle(), skirt.GetProperty("centre")[1].GetSingle());
                SplatSkirt rest = skirt.GetProperty("tiers").GetInt32() switch
                {
                    2 => new SplatClothSkirt(hips, pushers, centre, skirt.GetProperty("columns").GetInt32(), skirt.GetProperty("rows").GetInt32(),
                        [.. skirt.GetProperty("grid").EnumerateArray().Select(p => new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle()))],
                        [.. skirt.GetProperty("boneColumns").EnumerateArray().Select(v => v.GetInt32())],
                        [.. skirt.GetProperty("upper").EnumerateArray().Select(v => v.GetString()!)],
                        [.. skirt.GetProperty("lower").EnumerateArray().Select(v => v.GetString()!)],
                        ClothMode(skirt)),
                    1 => new SplatRingSkirt(hips, pushers, centre, skirt.GetProperty("top").GetSingle(), skirt.GetProperty("hem").GetSingle(),
                        [.. skirt.GetProperty("joints").EnumerateArray().Select(v => v.GetString()!)],
                        [.. skirt.GetProperty("theta").EnumerateArray().Select(v => v.GetSingle())],
                        [.. skirt.GetProperty("pivots").EnumerateArray().Select(p => new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle()))],
                        [.. skirt.GetProperty("heights").EnumerateArray().Select(v => v.GetSingle())],
                        [.. skirt.GetProperty("reach").EnumerateArray().Select(col => col.EnumerateArray().Select(v => v.GetSingle()).ToArray())]),
                    int tiers => throw new InvalidOperationException($"Content pack '{packId}' states splat enemy {id}'s skirt with {tiers} tiers."),
                };
                rest.Validate();
                return rest;
            }
        }

        // How a two-tier skirt's sheet meets itself at the front, in the rig's word for it.
        SplatClothMode ClothMode(JsonElement skirt) => skirt.GetProperty("mode").GetString() switch
        {
            "bell" => SplatClothMode.Bell,
            "slit" => SplatClothMode.Slit,
            "cloak" => SplatClothMode.Cloak,
            var mode => throw new InvalidOperationException($"Content pack '{packId}' states a cloth skirt of mode '{mode}', not bell, slit or cloak."),
        };

        DaggerfallArtWorldImage? World(JsonElement owner, string mediaId)
        {
            if (!owner.TryGetProperty("world", out JsonElement world)) return null;
            int width = world.GetProperty("width").GetInt32(), height = world.GetProperty("height").GetInt32();
            if (width <= 0 || height <= 0)
                throw new InvalidOperationException($"Content pack '{packId}' states an empty world image for '{mediaId}'.");
            return new(new(world.GetProperty("path").GetString()!, DaggerfallContentHash.Parse(world.GetProperty("sha256").GetString()!, $"The world image of '{mediaId}'")),
                width, height);
        }

        // An entry's own placement, refused by name when it lacks a value its kind needs: nothing falls back to the classic.
        JsonElement Placement(JsonElement? placement, string subject, params string[] names)
        {
            if (placement is not { ValueKind: JsonValueKind.Object } values)
                throw new InvalidOperationException($"Content pack '{packId}' states no placement for {subject}.");
            foreach (string name in names)
                if (!values.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                    throw new InvalidOperationException($"Content pack '{packId}' states no {name} in the placement of {subject}.");
            return values;
        }

        double Positive(JsonElement placement, string name, string subject)
        {
            double value = placement.GetProperty(name).GetDouble();
            if (!double.IsFinite(value) || value <= 0)
                throw new InvalidOperationException($"Content pack '{packId}' states {name} {value} for {subject}.");
            return value;
        }

        static DaggerfallArtFile File(JsonElement file, string publisher) =>
            new(file.GetProperty("path").GetString()!, DaggerfallContentHash.Parse(file.GetProperty("sha256").GetString()!, publisher));

        Vector3 Tint(JsonElement tint)
        {
            Vector3 value = new(tint[0].GetSingle(), tint[1].GetSingle(), tint[2].GetSingle());
            if (!float.IsFinite(value.X + value.Y + value.Z) || value.X < 0 || value.Y < 0 || value.Z < 0)
                throw new InvalidOperationException($"Content pack '{packId}' tints its ground cover by {value}.");
            return value;
        }

        static Vector2 Point(JsonElement point) => new(point.GetProperty("x").GetSingle(), point.GetProperty("y").GetSingle());

        static DaggerfallArtRect Rect(JsonElement rect) => new(rect.GetProperty("x").GetDouble(), rect.GetProperty("y").GetDouble(),
            rect.GetProperty("width").GetDouble(), rect.GetProperty("height").GetDouble());
    }
}
