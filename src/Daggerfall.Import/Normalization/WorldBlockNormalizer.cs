using System.Globalization;
using System.Text;
using Daggerfall.Import.Arena2;
using Daggerfall.Import.Normalized;
using Daggerfall.Import.Publication;

namespace Daggerfall.Import.Normalization;

/// <summary>One block's published facts and its collision/navigation artifact, if it has static geometry.</summary>
public sealed record WorldBlockNormalization(DaggerfallWorldBlock Block, GeneratedSpatialArtifact? Spatial);

/// <summary>
/// Normalizes single RMB exteriors, RMB building interiors and RDB blocks in their own frames, from their
/// block-level content (<see cref="RmbBlockContent"/>, <see cref="RdbBlockContent"/>). A block's static meshes
/// are placements of the product-wide meshes; its collision and navigation are derived from those placements,
/// in the block's frame.
/// </summary>
public sealed class WorldBlockNormalizer
{
    /// <summary>The navigation and collision identities a block's spatial artifact states.</summary>
    private const string Root = "world-blocks";

    private readonly DungeonLogicalSourceSet sources;
    private readonly RmbFlatFacts flatFacts;
    private readonly BsaArchive blocks;
    private readonly BsaArchive arch;
    private readonly IReadOnlyDictionary<int, ClassicFaction> factions;
    private readonly IReadOnlyDictionary<(int, int), string> flatGenders;
    private readonly NavigationDerivationConfig navigation;
    private readonly Dictionary<string, Arch3dMesh?> meshes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Arch3dMesh> rmbMeshes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> unresolved = new(StringComparer.Ordinal);
    private readonly Dictionary<(ushort Archive, ushort Record), (int Width, int Height)> textures = [];

    /// <param name="sources">
    /// BLOCKS.BSA, ARCH3D.BSA, FACTION.TXT, FLATS.CFG (the genders of exterior people) and the texture leaves the
    /// blocks' billboards name.
    /// </param>
    /// <param name="navigation">The navigation derivation every block uses, so placed blocks share its grid.</param>
    public WorldBlockNormalizer(DungeonLogicalSourceSet sources, NavigationDerivationConfig? navigation = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        this.sources = sources;
        flatFacts = new(sources);
        flatGenders = StaticNpcNormalization.ReadGenders(sources);
        blocks = BsaArchive.Parse(sources.Require("BLOCKS.BSA").Bytes.Span, sources.Require("BLOCKS.BSA").Label);
        arch = BsaArchive.Parse(sources.Require("ARCH3D.BSA").Bytes.Span, sources.Require("ARCH3D.BSA").Label);
        factions = FactionReader.Read(Encoding.UTF8.GetString(sources.Require("FACTION.TXT").Bytes.Span), sources.Require("FACTION.TXT").Label)
            .ToDictionary(faction => faction.Id);
        this.navigation = navigation ?? NavigationDerivationConfig.ClassicDefault;
        this.navigation.Validate();
    }

    /// <summary>The block archive the blocks are read from.</summary>
    public BsaArchive Blocks => blocks;

    /// <summary>The publication key of an RMB exterior, an RMB interior and an RDB block.</summary>
    public static string RmbExteriorKey(string sourceKey) => $"rmb/{PublishedIds.Slug(sourceKey)}/exterior";

    /// <summary>The publication key of an authored variant of an RMB exterior (<see cref="RmbBlockContent.WithVariant"/>).</summary>
    public static string RmbExteriorVariantKey(string sourceKey, string variant) => $"rmb/{PublishedIds.Slug(sourceKey)}/exterior-variant-{PublishedIds.Slug(variant)}";

    public static string RmbInteriorKey(string sourceKey, int buildingIndex) => $"rmb/{PublishedIds.Slug(sourceKey)}/interior-{buildingIndex.ToString(CultureInfo.InvariantCulture)}";

    public static string RdbKey(string sourceKey) => $"rdb/{PublishedIds.Slug(sourceKey)}";

    /// <summary>Reads one RMB record's block-level content, for its exterior and the interiors it declares.</summary>
    internal RmbBlockContent ReadRmb(string sourceKey) => RmbBlockContent.Read(blocks, sourceKey);

    /// <summary>Normalizes one RMB block's exterior in its own frame.</summary>
    public WorldBlockNormalization RmbExterior(string sourceKey) => RmbExterior(ReadRmb(sourceKey));

    /// <summary>
    /// Normalizes an authored variant of an RMB exterior (<see cref="WorldBlockVariantRecipe"/>) as the base is normalized,
    /// so its collision and navigation are derived the same way and every placement it keeps keeps its id, and stamps it
    /// with the digest of the base block's published document (<see cref="DaggerfallWorldBlock.BaseDigest"/>).
    /// </summary>
    /// <remarks>
    /// A recipe that removes anything but one of the block's own models is refused, and so is one whose edits change how
    /// the placements it keeps are trimmed: the world media publication trims the source block's placements only, so a
    /// kept placement an added model covers, or one a removed model no longer covers, would draw a mesh cut for the base
    /// block. An added model an earlier placement covers is refused the same way, since no trimmed mesh of it is published.
    /// </remarks>
    public WorldBlockNormalization RmbExteriorVariant(WorldBlockVariantRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        recipe.Validate();
        string owner = $"Variant '{recipe.Variant}' of RMB block '{recipe.Block}'";
        RmbBlockContent source = ReadRmb(recipe.Block);
        Dictionary<string, int> own = source.ExteriorModels.Where(model => model.BuildingIndex is null)
            .ToDictionary(model => RmbPlacementTrims.PlacementId(source.SourceKey, null, model.Ordinal), model => model.Ordinal, StringComparer.Ordinal);
        HashSet<int> removed = [];
        foreach (string id in recipe.Remove)
            removed.Add(own.TryGetValue(id, out int ordinal) ? ordinal
                : throw new InvalidOperationException($"{owner} removes '{id}', which is not one of the block's own models; a building's models stay the base block's."));
        RmbBlockContent variant = source.WithVariant(recipe.Variant, removed,
            [.. recipe.Add.Select(model => RmbBlockContent.MiscPlacement(model.Model, model.Position, model.YawDegrees))]);

        HashSet<string> kept = [.. variant.ExteriorModels.Select(model => RmbPlacementTrims.PlacementId(source.SourceKey, model.BuildingIndex, model.Ordinal))];
        Dictionary<string, RmbPlacementTrim> before = RmbPlacementTrims.Read(source, RmbMesh, (_, _) => default)
            .Where(trim => kept.Contains(trim.PlacementId)).ToDictionary(trim => trim.PlacementId, StringComparer.Ordinal);
        Dictionary<string, RmbPlacementTrim> after = RmbPlacementTrims.Read(variant, RmbMesh, (_, _) => default)
            .ToDictionary(trim => trim.PlacementId, StringComparer.Ordinal);
        string[] changed = [.. before.Keys.Union(after.Keys)
            .Where(id => !before.TryGetValue(id, out RmbPlacementTrim? was) || !after.TryGetValue(id, out RmbPlacementTrim? now) || !SameFaces(was, now))
            .Order(StringComparer.Ordinal)];
        if (changed.Length != 0)
            throw new InvalidOperationException($"{owner} changes which faces of {string.Join(", ", changed)} an earlier "
                + "placement covers; the world media publication trims the source block's placements only, so move the edit clear of them.");

        ContentDigest baseDigest = ContentDigest.Compute(Arena2WorldBlocksPublication.DocumentBytes(RmbExterior(source).Block));
        WorldBlockNormalization normalized = RmbExterior(variant);
        return normalized with { Block = normalized.Block with { BaseDigest = baseDigest } };

        static bool SameFaces(RmbPlacementTrim was, RmbPlacementTrim now) => was.Faces.Count == now.Faces.Count
            && was.Faces.Zip(now.Faces).All(pair => pair.First.TextureArchive == pair.Second.TextureArchive && pair.First.TextureRecord == pair.Second.TextureRecord
                && pair.First.Polygon.SequenceEqual(pair.Second.Polygon));
    }

    internal WorldBlockNormalization RmbExterior(RmbBlockContent content)
    {
        string key = content.Variant is { } variant ? RmbExteriorVariantKey(content.SourceKey, variant) : RmbExteriorKey(content.SourceKey);
        var decoration = flatFacts.Read(content);
        string slug = PublishedIds.Slug(content.SourceKey);
        List<DaggerfallWorldBlockModel> models = [];
        List<DaggerfallWorldBlockDoor> doors = [];
        List<DaggerfallWorldBlockTransitionDoor> transitions = [];
        List<DaggerfallWorldBlockGate> gates = [];
        BlockGeometry geometry = new();
        int doorOrdinal = 0;
        // A placement whose faces an earlier one covers draws the world media's trimmed mesh of it instead of its
        // model's, and one they cover wholly draws nothing.
        Dictionary<string, string?> trimmed = RmbPlacementTrims.Read(content, RmbMesh, (_, _) => default)
            .ToDictionary(trim => trim.PlacementId, trim => trim.MeshArtifactId, StringComparer.Ordinal);
        foreach (RmbBlockModel model in content.ExteriorModels)
        {
            string id = RmbPlacementTrims.PlacementId(content.SourceKey, model.BuildingIndex, model.Ordinal);
            Arch3dMesh mesh = RmbMesh(model);
            DaggerfallWorldBlockModel placement = RmbModel(id, model);
            if (trimmed.TryGetValue(id, out string? trim)) placement = placement with { MeshArtifactId = trim };
            models.Add(placement);
            // A gate swaps its model by the time of day, so neither variant is static collision; its door planes
            // stay the block's doors.
            bool gate = RmbBlockContent.IsCityGate(model.ModelId);
            if (gate)
                gates.Add(new($"gate/{slug}/{gates.Count}", id, placement.Position, placement.Rotation,
                    RmbBlockContent.GateState(arch, RmbBlockContent.CityGateOpenModel), RmbBlockContent.GateState(arch, RmbBlockContent.CityGateClosedModel)));
            foreach ((Arch3dPlane plane, int planeIndex) in mesh.Planes.Select((plane, index) => (plane, index)).Where(value => value.plane.Points.Count >= 3))
            {
                List<NormalizedVector3> polygon = [.. plane.Points.Select(point => MeshGeometry.ToRightHanded(model.Frame.Place(Arena2SourceTransform.ToImportPoint(point))))];
                if (gate && !RmbBlockContent.IsBuildingDoor(plane.TextureArchive))
                {
                    geometry.AddMovable(polygon);
                    continue;
                }

                if (!RmbBlockContent.IsBuildingDoor(plane.TextureArchive))
                {
                    geometry.AddStatic(polygon);
                    if (RmbBlockContent.TransitionDoor(plane.TextureArchive, plane.TextureRecord) == DaggerfallWorldBlockTransitionKind.DungeonEntrance)
                        transitions.Add(TransitionDoor($"dungeon-entrance/{slug}/{transitions.Count}", id, DaggerfallWorldBlockTransitionKind.DungeonEntrance,
                            polygon, planeIndex, plane));
                    continue;
                }

                geometry.AddMovable(polygon);
                (NormalizedVector3 centre, NormalizedQuaternion rotation, NormalizedBounds bounds) = RmbBlockContent.Door(plane, polygon);
                doors.Add(new($"door/{slug}-rmb/{doorOrdinal++}", id, "door/rmb-exterior", centre, rotation)
                {
                    Plane = planeIndex,
                    Texture = new(plane.TextureArchive, plane.TextureRecord),
                    StartingLockValue = model.BuildingIndex is not null ? model.StartingLockValue : 0,
                    CollisionBounds = bounds,
                    BuildingIndex = model.BuildingIndex,
                });
            }
        }

        foreach (RmbBlockGroundTile tile in content.Plane)
            geometry.AddStatic([.. tile.Corners.Select(MeshGeometry.ToRightHanded)]);

        HashSet<(int X, int Z)> clear = [.. content.ClearOutdoorCells];
        (NormalizedBounds? blockBounds, DaggerfallWorldBlockSpatial? spatial, GeneratedSpatialArtifact? artifact) =
            Spatial(key, geometry, cells => OutdoorGround(cells, clear, gates));
        DaggerfallWorldBlock block = new(key, DaggerfallWorldBlockKind.RmbExterior, content.SourceKey, Ordinal(content.SourceKey), null, blockBounds, spatial, models)
        {
            Variant = content.Variant,
            Doors = doors,
            TransitionDoors = transitions,
            Gates = gates,
            Billboards = decoration.Billboards,
            Lights = decoration.Lights,
            StartMarker = FirstMarker(content.ExteriorFlats, RdbSourceClassification.StartMarkerRecord, "marker/start"),
            StartMarkers = [.. content.ExteriorFlats
                .Where(flat => flat.TextureArchive == RdbSourceClassification.EditorFlatArchive && flat.TextureRecord == RdbSourceClassification.StartMarkerRecord)
                .Select((flat, ordinal) => new NormalizedMarker($"marker/start/{ordinal}", MeshGeometry.ToRightHanded(flat.Point)))],
            EnterMarker = FirstMarker(content.ExteriorFlats, RdbSourceClassification.EnterMarkerRecord, "marker/enter"),
            StaticNpcs = [.. content.ExteriorFlats.Where(flat => flat.Source.FactionId != 0 && flat.TextureArchive != RdbSourceClassification.EditorFlatArchive)
                .Select(flat => StaticNpcNormalization.Exterior(flat, factions, flatGenders))],
            Buildings = [.. content.Summary.Buildings.Select(slot => new DaggerfallWorldBlockBuilding(
                slot.Index, slot.BuildingType, slot.FactionId, slot.Quality, slot.NameSeed, content.HasInterior(slot.Index)))],
            Ground = [.. content.Ground.Select(tile => new DaggerfallWorldBlockGroundTile(tile.Source.X, tile.Source.Y, tile.TextureRecord, tile.Source.Rotated, tile.Source.Flipped))],
            ClearGround = ClearGround(StartingPlaces(content, geometry, doors)),
            Population = [.. content.ExteriorPeople.Select(person =>
            {
                string id = RmbBlockContent.PopulationId(content.SourceKey, person.BuildingIndex, person.PersonIndex);
                return new NormalizedPopulationPlacement(id, MeshGeometry.ToRightHanded(person.Point),
                    person.Person.TextureArchive, person.Person.TextureRecord, person.Person.FactionId, person.Person.Flags)
                {
                    NameSeed = RmbBlockContent.StablePopulationSeed(id),
                    SourceBuildingType = person.Slot.BuildingType,
                    SourceBuildingFactionId = person.Slot.FactionId,
                };
            })],
        };
        return new(block, artifact);
    }

    /// <summary>Normalizes one RMB building's inside half in the frame the donor builds it in.</summary>
    public WorldBlockNormalization RmbInterior(string sourceKey, int buildingIndex) => RmbInterior(ReadRmb(sourceKey), buildingIndex);

    internal WorldBlockNormalization RmbInterior(RmbBlockContent content, int buildingIndex)
    {
        string key = RmbInteriorKey(content.SourceKey, buildingIndex);
        IReadOnlyList<RmbBlockModel> interiorModels = content.InteriorModels(buildingIndex, RmbMesh);
        RmbBuildingSlot slot = content.Summary.Buildings[buildingIndex];
        List<DaggerfallWorldBlockModel> models = [];
        List<NormalizedPropertyContainer> containers = [];
        List<DaggerfallWorldBlockTransitionDoor> exits = [];
        List<NormalizedLightPlacement> hearths = [];
        BlockGeometry geometry = new();
        foreach (RmbBlockModel model in interiorModels)
        {
            Arch3dMesh mesh = RmbMesh(model);
            string modelId = $"model/{model.Ordinal}";
            if (DaggerfallInteriorLightFacts.TryProjectHearth($"light-hearth/{PublishedIds.Slug(content.SourceKey)}/{model.Ordinal}", model.ModelId, model.Frame.Place,
                out NormalizedLightPlacement hearth)) hearths.Add(hearth);
            var mapVertices = mesh.Planes.Where(plane => plane.Points.Count >= 3)
                .SelectMany(plane => plane.Points).Select(point => MeshGeometry.ToRightHanded(model.Frame.Place(Arena2SourceTransform.ToImportPoint(point)))).ToArray();
            models.Add(RmbModel(modelId, model) with
            { Bounds = MeshGeometry.Bounds(mapVertices), SamplePoints = MeshGeometry.SelectSurfaceSamples(mapVertices) });
            NormalizedPropertyContainer? container = RmbPropertyContainerFacts.Read(model, slot.BuildingType);
            List<NormalizedVector3> interactionPoints = [];
            foreach ((Arch3dPlane plane, int planeIndex) in mesh.Planes.Select((plane, index) => (plane, index)).Where(value => value.plane.Points.Count >= 3))
            {
                List<NormalizedVector3> polygon = [.. plane.Points.Select(point => MeshGeometry.ToRightHanded(model.Frame.Place(Arena2SourceTransform.ToImportPoint(point))))];
                geometry.AddStatic(polygon);
                // Inside a building, a building door plane leads back out (PlayerActivate's TransitionExterior).
                if (RmbBlockContent.TransitionDoor(plane.TextureArchive, plane.TextureRecord) == DaggerfallWorldBlockTransitionKind.BuildingExit)
                    exits.Add(TransitionDoor($"exit/{exits.Count}", modelId, DaggerfallWorldBlockTransitionKind.BuildingExit, polygon, planeIndex, plane));
                if (container is not null && RmbBlockContent.InteractionPoint(polygon, MeshGeometry.Normal(polygon)) is { } point)
                    interactionPoints.Add(point);
            }

            if (container is not null) containers.Add(container with { InteractionPoints = interactionPoints });
        }

        IReadOnlyList<RmbBlockFlat> flats = content.InteriorFlats(buildingIndex);
        var decoration = flatFacts.Read(content, buildingIndex);
        (NormalizedBounds? blockBounds, DaggerfallWorldBlockSpatial? spatial, GeneratedSpatialArtifact? artifact) = Spatial(key, geometry, null);
        DaggerfallWorldBlock block = new(key, DaggerfallWorldBlockKind.RmbInterior, content.SourceKey, Ordinal(content.SourceKey), buildingIndex, blockBounds, spatial, models)
        {
            InteriorBuilding = new(slot.Index, slot.BuildingType, slot.FactionId, slot.Quality, slot.NameSeed, true)
            { EntryFrame = content.InteriorEntryFrame(buildingIndex) with { Doors = [.. exits.Select(door => new NormalizedBuildingEntryDoor(door.Position, door.Normal))] } },
            TransitionDoors = exits,
            Billboards = decoration.Billboards,
            Lights = [.. decoration.Lights, .. hearths],
            StartMarker = FirstMarker(flats, RdbSourceClassification.StartMarkerRecord, "marker/start"),
            EnterMarker = FirstMarker(flats, RdbSourceClassification.EnterMarkerRecord, "marker/enter"),
            QuestMarkers = [.. flats
                .Select(flat => (flat, Kind: QuestMarkerNormalization.KindOf(flat.TextureArchive, flat.TextureRecord)))
                .Where(value => value.Kind is not null)
                .Select(value => new DaggerfallWorldBlockQuestMarker($"quest/{value.flat.Ordinal}", value.Kind!.Value, MeshGeometry.ToRightHanded(value.flat.Point), value.flat.Ordinal))],
            StaticNpcs = [.. content.Placements.Buildings[buildingIndex].Interior.People.Select((person, ordinal) => new DaggerfallWorldBlockStaticNpc($"person/{ordinal}",
                MeshGeometry.ToRightHanded(Arena2SourceTransform.ToRmbImportPoint(person.X, person.Y, person.Z)),
                person.TextureArchive, person.TextureRecord, person.FactionId,
                RmbBlockContent.StaticNpcRace(person.FactionId, factions),
                (person.Flags & 32) != 0 ? "Female" : "Male",
                person.SourceOffset))],
            PropertyContainers = containers,
        };
        return new(block, artifact);
    }

    /// <summary>Normalizes one RDB block in its own frame, before any location's texture table or start block.</summary>
    public WorldBlockNormalization Rdb(string sourceKey)
    {
        RdbBlockContent content = RdbBlockContent.Read(blocks, sourceKey);
        string key = RdbKey(sourceKey);
        string scope = PublishedIds.Slug(sourceKey);
        Arena2ImportPoint origin = new(0F, 0F, 0F);
        List<DaggerfallWorldBlockModel> models = [];
        List<DaggerfallWorldBlockDoor> doors = [];
        List<DaggerfallWorldBlockTransitionDoor> exits = [];
        List<NormalizedLightPlacement> lamps = [];
        BlockGeometry geometry = new();
        foreach (RdbBlockModel model in content.Models)
        {
            string id = $"model/{scope}/{model.Index}";
            if (!model.ActionModel && !model.ActionDoor && DaggerfallInteriorLightFacts.TryProjectHearth($"light-hearth/{scope}/{model.Index}", model.Source.ModelId,
                point => model.Place(model.Rotate(point), origin), out NormalizedLightPlacement hearth)) lamps.Add(hearth);
            string? doorId = model.ActionDoor ? $"door/{scope}/{model.Index}" : null;
            Arch3dMesh? mesh = RdbMesh(model.Source.ModelId);
            bool movable = model.ActionModel || model.ActionDoor;
            // The facts a placing location needs without the mesh bytes: a static placement's extent and map
            // samples in the block's frame, and a moving placement's model-local extent and, for an action
            // model, its model-local collision.
            List<NormalizedVector3> placed = [];
            List<NormalizedVector3> local = [];
            NormalizedMeshBuilder? collision = model.ActionModel ? new("material/collision", participatesInCollision: true) : null;
            foreach (Arch3dPlane plane in mesh?.Planes.Where(plane => plane.Points.Count >= 3) ?? [])
            {
                List<NormalizedVector3> localPolygon = [.. plane.Points.Select(point => MeshGeometry.ToRightHanded(Arena2SourceTransform.ToImportPoint(point)))];
                placed.AddRange(plane.Points.Select(point =>
                    MeshGeometry.ToRightHanded(model.Place(model.Rotate(Arena2SourceTransform.ToImportPoint(point)), origin))));
                local.AddRange(localPolygon);
                collision?.Add(localPolygon, [.. localPolygon.Select(_ => new NormalizedVector2(0F, 0F))], MeshGeometry.Normal(localPolygon));
            }

            NormalizedMesh? collisionMesh = collision is not null && local.Count != 0 ? collision.ToMesh("mesh/collision", "artifact/collision") : null;
            models.Add(new(id, model.Source.ModelId, mesh is null ? null : MeshArtifactId(model.Source.ModelId),
                MeshGeometry.ToRightHanded(model.Point), model.Rotation)
            {
                UnresolvedReason = mesh is null ? unresolved[model.Source.ModelId] : null,
                Action = model.ActionModel
                    ? new($"action/{scope}/model-{model.Index}", model.Source.Description, model.Source.ModelIndex, model.Source.SoundIndex)
                    : null,
                DoorId = doorId,
                Bounds = !movable && placed.Count != 0 ? MeshGeometry.Bounds(placed) : null,
                SamplePoints = !movable && placed.Count != 0 ? MeshGeometry.SelectSurfaceSamples(placed) : null,
                LocalBounds = movable && local.Count != 0 ? MeshGeometry.Bounds(local) : null,
                Collision = collisionMesh is null ? null : new(collisionMesh.Vertices, collisionMesh.Triangles),
            });
            if (doorId is not null)
                doors.Add(new(doorId, id, $"door/model-{PublishedIds.Slug(model.Source.ModelId)}", MeshGeometry.ToRightHanded(model.Point), model.Rotation)
                {
                    Kind = model.SpecialDoorAction ? "special" : "normal",
                    StartingLockValue = model.StartingLockValue,
                    Action = model.Source.Action is { } action ? new(action.Axis, action.Duration, action.Magnitude, action.NextObjectOffset, action.Flags) : null,
                });
            if (mesh is null) continue;
            foreach ((Arch3dPlane plane, int planeIndex) in mesh.Planes.Select((plane, index) => (plane, index)).Where(value => value.plane.Points.Count >= 3))
            {
                List<NormalizedVector3> polygon = [.. plane.Points.Select(point =>
                    MeshGeometry.ToRightHanded(model.Place(model.Rotate(Arena2SourceTransform.ToImportPoint(point)), origin)))];
                if (movable)
                {
                    geometry.AddMovable(polygon);
                    continue;
                }

                geometry.AddStatic(polygon);
                if (RmbBlockContent.TransitionDoor(plane.TextureArchive, plane.TextureRecord) == DaggerfallWorldBlockTransitionKind.DungeonExit)
                    exits.Add(TransitionDoor($"dungeon-exit/{scope}/{exits.Count}", id, DaggerfallWorldBlockTransitionKind.DungeonExit, polygon, planeIndex, plane));
            }
        }

        List<NormalizedBillboardPlacement> billboards = [];
        foreach (RdbBlockFlat flat in content.Flats.Where(flat => flat.Kind == RdbFlatKind.Billboard && !StaticNpcNormalization.IsDungeonNpc(flat.Source.TextureArchive)))
        {
            NormalizedVector3 position = MeshGeometry.ToRightHanded(flat.Point);
            (int width, int height) = TextureExtent(flat.Source.TextureArchive, flat.Source.TextureRecord);
            bool sheds = DaggerfallInteriorLightFacts.TryProject($"light-flat/{scope}/{flat.Index}", flat.Source, position, RdbBlockContent.ToMetres(height),
                out NormalizedLightPlacement light);
            if (sheds) lamps.Add(light);
            billboards.Add(new($"billboard/{scope}/{flat.Index}", $"sprite/texture-{flat.Source.TextureArchive}-{flat.Source.TextureRecord}", position,
                new(RdbBlockContent.ToMetres(width), RdbBlockContent.ToMetres(height)))
            { Lamp = DaggerfallInteriorLightFacts.BurningLamp(flat.Source.TextureArchive, flat.Source.TextureRecord), Light = sheds ? light.Id : null });
        }
        (IReadOnlyList<NormalizedLightPlacement> lights, IReadOnlyDictionary<string, string> lampLights) = DaggerfallInteriorLightFacts.OnePerLamp(
            [.. content.Lights.Select(light =>
                new NormalizedLightPlacement($"light/{scope}/{light.Index}", MeshGeometry.ToRightHanded(light.Point), light.Range, 1F, new(1F, 1F, 1F)))], lamps);
        billboards = [.. billboards.Select(flat => flat.Light is { } own ? flat with { Light = lampLights.GetValueOrDefault(own) } : flat)];

        RdbBlockFlat? start = content.Flats.FirstOrDefault(flat => flat.Kind == RdbFlatKind.StartMarker);
        RdbBlockFlat? enter = content.Flats.FirstOrDefault(flat => flat.Kind == RdbFlatKind.EnterMarker);
        (NormalizedBounds? blockBounds, DaggerfallWorldBlockSpatial? spatial, GeneratedSpatialArtifact? artifact) = Spatial(key, geometry, null);
        DaggerfallWorldBlock block = new(key, DaggerfallWorldBlockKind.Rdb, sourceKey, content.SourceOrdinal, null, blockBounds, spatial, models)
        {
            SourceWarnings = content.Warnings,
            Doors = doors,
            TransitionDoors = exits,
            StartMarker = start is null ? null : new("marker/start", MeshGeometry.ToRightHanded(start.Point)),
            EnterMarker = enter is null ? null : new("marker/enter", MeshGeometry.ToRightHanded(enter.Point)),
            QuestMarkers = [.. content.Flats.Where(flat => flat.Kind == RdbFlatKind.QuestMarker)
                .Select(flat => new DaggerfallWorldBlockQuestMarker($"quest/{scope}/{flat.Index}",
                    QuestMarkerNormalization.KindOf(flat.Source.TextureArchive, flat.Source.TextureRecord)!.Value, MeshGeometry.ToRightHanded(flat.Point), flat.Index))],
            Lights = lights,
            Billboards = billboards,
            StaticNpcs = [.. content.Flats.Where(flat => flat.Kind == RdbFlatKind.Billboard && StaticNpcNormalization.IsDungeonNpc(flat.Source.TextureArchive))
                .Select(flat => StaticNpcNormalization.Dungeon(flat, factions))],
            Actors = [.. content.Flats.Where(flat => flat.Kind == RdbFlatKind.FixedMobile)
                .Select(flat => flat.ActorPlacement($"actor/{scope}/{flat.Index}", MeshGeometry.ToRightHanded(flat.Point)))],
            Treasures = [.. content.Flats.Where(flat => flat.Kind == RdbFlatKind.Treasure)
                .Select(flat => new NormalizedMarker($"treasure/{scope}/{flat.Index}", MeshGeometry.ToRightHanded(flat.Point)))],
            RandomEnemies = [.. content.Flats.Where(flat => flat.Kind == RdbFlatKind.RandomEnemy)
                .Select(flat => flat.RandomEnemyPlacement(scope, MeshGeometry.ToRightHanded(flat.Point), content.WaterLevel))],
            Actions = content.Actions(scope, MeshGeometry.ToRightHanded),
            WaterVolumes = blockBounds is { } waterBounds ? DungeonWaterNormalization.Read($"water/{scope}/volume", content.WaterLevel, waterBounds.Minimum.Y) : [],
            WaterLevel = content.WaterLevel is int level ? Arena2SourceTransform.ToImportPoint(0, level, 0).YMetres : null,
            AmbientZone = content.AmbientZone,
        };
        return new(block, artifact);
    }

    private static DaggerfallWorldBlockModel RmbModel(string id, RmbBlockModel model) => new(
        id,
        model.ModelId,
        MeshArtifactId(model.ModelId),
        MeshGeometry.ToRightHanded(model.Frame.Place(new(0F, 0F, 0F))),
        NormalizedQuaternion.From(Arena2SourceTransform.ToRightHandedYaw(model.Frame.ParentYawDegrees + model.Frame.ModelYawDegrees)))
    {
        BuildingIndex = model.BuildingIndex,
    };

    private static DaggerfallWorldBlockTransitionDoor TransitionDoor(string id, string modelId, DaggerfallWorldBlockTransitionKind kind,
        IReadOnlyList<NormalizedVector3> polygon, int planeIndex, Arch3dPlane plane)
    {
        (NormalizedVector3 centre, NormalizedVector3 normal) = RmbBlockContent.DoorPlane(polygon);
        return new(id, modelId, kind, centre, normal, MeshGeometry.Bounds(polygon), planeIndex, new(plane.TextureArchive, plane.TextureRecord));
    }

    private static string MeshArtifactId(string modelId) =>
        GeometryPublicationBuilder.MeshArtifactId(uint.Parse(modelId, NumberStyles.None, CultureInfo.InvariantCulture));

    private static NormalizedMarker? FirstMarker(IEnumerable<RmbBlockFlat> flats, ushort record, string id) =>
        flats.FirstOrDefault(flat => flat.TextureArchive == RdbSourceClassification.EditorFlatArchive && flat.TextureRecord == record) is { } marker
            ? new(id, MeshGeometry.ToRightHanded(marker.Point))
            : null;

    private int Ordinal(string sourceKey) => blocks.TryGetByName(sourceKey, out BsaRecord? record) && record is not null
        ? record.Ordinal
        : throw new InvalidOperationException($"BLOCKS.BSA is missing requested block '{sourceKey}'.");

    /// <summary>The clear automap cells people may start on: those with room for someone in the middle, and a way out from there.</summary>
    private static IReadOnlyList<(int X, int Z)> StartingPlaces(RmbBlockContent content, BlockGeometry geometry, IEnumerable<DaggerfallWorldBlockDoor> doors)
    {
        if (content.ClearOutdoorCells.Count == 0 || geometry.Static.Vertices.Count == 0) return content.ClearOutdoorCells;
        RmbStandingRoom room = new(RmbBlockContent.AutomapSide * RmbBlockContent.AutomapCellMetres, geometry.Static.ToMesh("mesh/standing-room", "artifact/standing-room"), doors);
        return [.. content.ClearOutdoorCells.Where(cell => room.Holds(Middle(cell.X), Middle(cell.Z)))];
        static float Middle(int cell) => (cell + 0.5F) * RmbBlockContent.AutomapCellMetres;
    }

    /// <summary>The 64-by-64 clear automap grid as base64 bits, cell (x, z) at bit x + 64 z.</summary>
    private static string ClearGround(IReadOnlyList<(int X, int Z)> cells)
    {
        byte[] bits = new byte[RmbBlockContent.AutomapSide * RmbBlockContent.AutomapSide / 8];
        foreach ((int x, int z) in cells)
        {
            int index = x + (RmbBlockContent.AutomapSide * z);
            bits[index / 8] |= (byte)(1 << (index % 8));
        }

        return Convert.ToBase64String(bits);
    }

    /// <summary>The derived cells people walk outdoors: the block's clear automap cells, and the ways through its gates.</summary>
    private IEnumerable<NormalizedNavigationCell> OutdoorGround(IReadOnlyList<NormalizedNavigationCell> cells, IReadOnlySet<(int X, int Z)> clear,
        IReadOnlyList<DaggerfallWorldBlockGate> gates)
    {
        NormalizedNavigationCell[] plane = [.. cells.Where(RmbBlockContent.IsOutdoorGroundPlane)];
        HashSet<(int Column, int Row)> ground = [.. plane.Select(cell => (cell.Column, cell.Row))];
        HashSet<(int Column, int Row)> walked = [.. ground.Where(cell => RmbBlockContent.IsClearOutdoorCell(cell.Column, cell.Row, navigation.CellSize, clear))];
        RmbGateway.Open(gates, ground, walked, navigation);
        return plane.Where(cell => walked.Contains((cell.Column, cell.Row)));
    }

    /// <summary>
    /// The block's bounds and its collision/navigation artifact, derived from its static geometry with the
    /// navigation config; an exterior admits only its clear outdoor ground and the ways through its gates. A block with no static
    /// geometry has no artifact.
    /// </summary>
    private (NormalizedBounds?, DaggerfallWorldBlockSpatial?, GeneratedSpatialArtifact?) Spatial(
        string key, BlockGeometry geometry, Func<IReadOnlyList<NormalizedNavigationCell>, IEnumerable<NormalizedNavigationCell>>? admitted)
    {
        if (geometry.All.Count == 0) return (null, null, null);
        NormalizedBounds bounds = MeshGeometry.Bounds(geometry.All);
        if (geometry.Static.Vertices.Count == 0) return (bounds, null, null);
        string artifactId = $"artifact/{Root}/{key}/collision-navigation";
        string staticMeshArtifactId = $"artifact/{Root}/{key}";
        NormalizedMesh[] staticMeshes = [geometry.Static.ToMesh($"mesh/{Root}/{key}/collision", staticMeshArtifactId)];
        NormalizedNavigationSurface surface = OfflineNavigationDeriver.Derive($"navigation/{Root}/{key}", artifactId, staticMeshes, navigation);
        if (admitted is not null) surface = surface with { Cells = [.. admitted(surface.Cells)] };
        string relativePath = $"{key}{SpatialArtifactBinary.Extension}";
        GeneratedSpatialArtifact artifact = new(artifactId, relativePath,
            CollisionNavigationArtifact.Serialize(staticMeshArtifactId, bounds, staticMeshes, surface), []);
        return (bounds, new(relativePath, artifact.ContentDigest, artifact.Bytes.Length, surface.Id, staticMeshArtifactId), artifact);
    }

    /// <summary>Decodes an RMB placement's mesh once, refusing a model number the archive does not serve.</summary>
    private Arch3dMesh RmbMesh(RmbBlockModel model) => RmbMesh(model.ModelId, model.Identity);

    private Arch3dMesh RmbMesh(string modelId, string identity)
    {
        if (rmbMeshes.TryGetValue(modelId, out Arch3dMesh? cached)) return cached;
        Arch3dMesh mesh = RmbBlockContent.Mesh(arch, modelId, identity);
        rmbMeshes.Add(modelId, mesh);
        return mesh;
    }

    /// <summary>Decodes an RDB model's mesh, recording rather than throwing when the archive cannot serve it.</summary>
    private Arch3dMesh? RdbMesh(string modelId)
    {
        if (meshes.TryGetValue(modelId, out Arch3dMesh? cached)) return cached;
        Arch3dMesh? mesh = null;
        if (!uint.TryParse(modelId, NumberStyles.None, CultureInfo.InvariantCulture, out uint recordId)
            || !arch.TryGetByNumericId(recordId, out BsaRecord? record) || record is null)
            unresolved[modelId] = $"ARCH3D.BSA carries no numeric model '{modelId}'";
        else
        {
            try
            {
                mesh = Arch3dDecoder.Decode(arch.GetPayload(record).Span, arch.Source, recordId);
                if (!mesh.Planes.Any(plane => plane.Points.Count >= 3))
                {
                    unresolved[modelId] = $"ARCH3D.BSA model '{modelId}' declares no drawable plane";
                    mesh = null;
                }
            }
            catch (Arena2FormatException error)
            {
                unresolved[modelId] = $"ARCH3D.BSA model '{modelId}' at record {record.Ordinal} could not be decoded: {error.Message}";
            }
        }

        meshes[modelId] = mesh;
        return mesh;
    }

    private (int Width, int Height) TextureExtent(ushort archiveId, ushort recordId)
    {
        if (textures.TryGetValue((archiveId, recordId), out (int Width, int Height) extent)) return extent;
        string leaf = $"TEXTURE.{archiveId:000}";
        DungeonLogicalSource source = sources.Require(leaf);
        TextureArchive archive = TextureArchive.Parse(source.Bytes.Span, source.Label);
        TextureRecordInfo info = archive.GetRecordInfo(recordId);
        IndexedTextureFrame frame = archive.DecodeFrame(recordId, 0);
        if (info.Width <= 0 || info.Height <= 0 || frame.Width != info.Width || frame.Height != info.Height)
            throw new InvalidOperationException($"Texture '{leaf}' record {recordId} has an invalid decoded extent.");
        extent = (info.Width, info.Height);
        textures.Add((archiveId, recordId), extent);
        return extent;
    }

    /// <summary>A block's placed geometry: the static part collides and navigates; doors and action models move.</summary>
    private sealed class BlockGeometry
    {
        private readonly List<NormalizedVector3> all = [];

        /// <summary>Collision has no material; the static part is one collision mesh with no texture coordinates.</summary>
        public NormalizedMeshBuilder Static { get; } = new("material/collision", participatesInCollision: true);

        public IReadOnlyList<NormalizedVector3> All => all;

        public void AddStatic(IReadOnlyList<NormalizedVector3> polygon)
        {
            Static.Add(polygon, [.. polygon.Select(_ => new NormalizedVector2(0F, 0F))], MeshGeometry.Normal(polygon));
            all.AddRange(polygon);
        }

        public void AddMovable(IReadOnlyList<NormalizedVector3> polygon) => all.AddRange(polygon);
    }
}
