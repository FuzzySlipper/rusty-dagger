using System.Numerics;
using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>
/// House doors seen to open and shut (#12769). A house's doors are faces of its mesh (<see cref="DaggerfallDoorFace"/>),
/// in material slots only its doors draw. While every door of a house is shut, the house draws them and there is nothing
/// here. While one is not, that placement alone draws a copy of its mesh with its door slots left out, and in their place
/// stand its doors' own leaves in the same textures and relief: each swung as far as its runtime door has, inward about
/// its left edge (every classic door texture has its hinges on the left, seen from outside), the shut ones flat in the wall.
/// Behind a door that is not shut is a gloom with no shape in it (<c>doorway.wgsl</c>), warmly lit while the town's windows are.
/// </summary>
internal sealed partial class DaggerfallSiteAppearance
{
    private const float DoorLeafThickness = .05F;
    // Deep enough for the leaf to stand open inside it.
    private const float DoorEntryDepth = 1.45F;
    private const float DoorSwingRadians = MathF.PI / 2F;
    // The glow's heart, as a share of the town's window light.
    private const float DoorEntryGlow = .16F;
    private static readonly Color DoorEntryGloom = Color.FromSrgb(.2F, .16F, .13F);

    // What each house's mesh binds, so that a copy without its doors binds the rest alike.
    private readonly Dictionary<Appearance, MeshMaterialBinding[]> meshBindings = [];
    // The houses with a door that is not shut, by the index of their mesh, with every door of each and how far
    // it has swung, none for a shut one; read again when a door moves.
    private readonly Dictionary<int, IReadOnlyList<(HouseDoor Door, float? Ajar)>> openHouses = [];
    private int? openHousesRevision;
    // Every house's doors, by the index of its mesh, sorted out the first time a door opens.
    private Dictionary<int, HouseDoor[]>? houseDoors;
    private readonly Dictionary<Appearance, Appearance> doorlessMeshes = [];
    private readonly Dictionary<(uint WorldMaterialSlot, Vector2 Shown), (Appearance Leaf, Appearance? Raised)> doorLeaves = [];
    private readonly List<IDisposable> houseDoorResources = [];
    private readonly Dictionary<Vector2, Appearance> doorEntries = [];
    private RenderResource? doorwayShader;
    private Material? doorHidden, doorEntryWalls, doorEntryVeils;

    /// <summary>One house door and the ordinals its leaf, the leaf's raised relief and its entry are drawn under, given the first time its house opens.</summary>
    private sealed class HouseDoor(DaggerfallRdbDoorDefinition definition, DaggerfallDoorFace face)
    {
        internal DaggerfallRdbDoorDefinition Definition { get; } = definition;
        internal DaggerfallDoorFace Face { get; } = face;
        internal (ulong Leaf, ulong Raised, ulong Entry)? Ordinals { get; set; }
        /// <summary>How much of its texture the door's face shows, from the top left.</summary>
        internal Vector2? Shown { get; set; }
    }

    private void ReadOpenHouses()
    {
        if (parts is null || openHousesRevision == parts.DoorRevision()) return;
        openHousesRevision = parts.DoorRevision();
        openHouses.Clear();
        Dictionary<DaggerfallRdbDoorId, float> ajar = parts.AjarDoors().ToDictionary(door => door.Id, door => door.Progress);
        if (ajar.Count == 0) return;
        houseDoors ??= inputs.Doors.Where(door => door.Face is not null).GroupBy(door => door.Face!.Mesh)
            .ToDictionary(house => house.Key, house => house.Select(door => new HouseDoor(door, door.Face!)).ToArray());
        foreach ((int mesh, HouseDoor[] doors) in houseDoors)
            if (doors.Any(door => ajar.ContainsKey(door.Definition.Id)))
                openHouses.Add(mesh, [.. doors.Select(door => (door, ajar.TryGetValue(door.Definition.Id, out float progress) ? progress : (float?)null))]);
    }

    /// <summary>The slots of a model's drawn mesh that its doors draw.</summary>
    private HashSet<uint> DoorSlots(ModelVisual model, bool refreshed, IEnumerable<HouseDoor> doors)
    {
        HashSet<uint> drawn = [.. doors.Select(door => door.Face.WorldMaterialSlot)];
        return [.. DrawnMesh(model, refreshed).Materials.Where(binding => drawn.Contains(binding.WorldMaterialSlot)).Select(binding => binding.MeshSlot)];
    }

    /// <summary>The published mesh a model draws now: its remodel's in refreshed art where it has one, else its classic one.</summary>
    private (string Path, ContentSha256 Sha256, IReadOnlyList<DaggerfallMeshMaterialBinding> Materials) DrawnMesh(ModelVisual model, bool refreshed) =>
        refreshed && model.Remodel is not null && inputs.Geometry.Remodels[model.ModelId!] is { } remodel
            ? (remodel.Path, remodel.Sha256, remodel.Materials)
            : (model.Mesh.Path, model.Mesh.Sha256, model.Mesh.Materials);

    /// <summary>A model's mesh, or the raised relief over it, with its door slots left out: made the first time a house of the model opens.</summary>
    private Appearance Doorless(Appearance whole, ModelVisual model, bool refreshed)
    {
        if (doorlessMeshes.TryGetValue(whole, out Appearance? known)) return known;
        int house = world.First(placed => placed.Model == model && openHouses.ContainsKey(placed.Index)).Index;
        HashSet<uint> doorSlots = DoorSlots(model, refreshed, openHouses[house].Select(entry => entry.Door));
        (string path, ContentSha256 sha256, _) = DrawnMesh(model, refreshed);
        Appearance created = appearance.CreateStaticMesh(content, path, sha256, worldAppearance.Tint);
        houseDoorResources.Add(created);
        appearance.UpdateStaticMeshMaterials(new StaticMeshMaterialUpdateRequest(created, meshBindings[whole]
            .Select(binding => doorSlots.Contains(binding.MaterialSlot) ? new MeshMaterialBinding(binding.MaterialSlot, DoorHidden()) : binding).ToArray()));
        doorlessMeshes.Add(whole, created);
        return created;
    }

    /// <summary>Draws the leaves of every open house's doors, and the entry behind each that is not shut.</summary>
    private void AppendHouseDoorFacts(List<AppearanceFact> facts, int slot, bool refreshed)
    {
        if (openHouses.Count == 0) return;
        bool raised = refreshed && exteriorExtrudeOverlaysBuilt && exteriorExtrudeEnabled && surfacesRelief.Strength > 0F;
        foreach ((int mesh, IReadOnlyList<(HouseDoor Door, float? Ajar)> doors) in openHouses)
        {
            foreach ((HouseDoor door, float? ajar) in doors)
            {
                DaggerfallRdbDoorDefinition definition = door.Definition;
                (ulong leafOrdinal, ulong raisedOrdinal, ulong entryOrdinal) = door.Ordinals ??=
                    (NextLocationVisualOrdinal(), NextLocationVisualOrdinal(), NextLocationVisualOrdinal());
                (Appearance leaf, Appearance? relief) = DoorLeaf(door.Face.WorldMaterialSlot, door.Shown ??= DoorFaceShown(world[mesh], definition, refreshed));
                Transform hung = Compose(worldAppearance.Transform, HungDoor(definition, ajar ?? 0F));
                facts.Add(new AppearanceFact(DaggerfallPresentationObjectIds.LocationVisual(slot, leafOrdinal), false, 0, hung, leaf,
                    worldAppearance.Visible, worldAppearance.Layer));
                if (raised && relief is not null)
                    facts.Add(new AppearanceFact(DaggerfallPresentationObjectIds.LocationVisual(slot, raisedOrdinal), false, 0, hung, relief,
                        worldAppearance.Visible, worldAppearance.Layer, ShadowCasting.None));
                if (ajar is null) continue;
                facts.Add(new AppearanceFact(DaggerfallPresentationObjectIds.LocationVisual(slot, entryOrdinal), false, 0,
                    Compose(worldAppearance.Transform, new Transform(definition.Position, definition.Rotation, Vector3.One)),
                    DoorEntry(DoorSize(definition)), worldAppearance.Visible, worldAppearance.Layer, ShadowCasting.None));
            }
        }
    }

    private static Vector3 DoorSize(DaggerfallRdbDoorDefinition door) => new(door.BoundsMax.X - door.BoundsMin.X, door.BoundsMax.Y - door.BoundsMin.Y, 1F);

    /// <summary>
    /// A leaf's pose about its hinge, the back of its left edge, so it swings clear of its frame: flat in the wall when shut, and
    /// square to it, inside the house, when open.
    /// </summary>
    internal static Transform HungDoor(DaggerfallRdbDoorDefinition door, float progress) => new(
        door.Position + Vector3.Transform(new Vector3(door.BoundsMin.X, (door.BoundsMin.Y + door.BoundsMax.Y) / 2F, -DoorLeafThickness), door.Rotation),
        Quaternion.Normalize(door.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, DoorSwingRadians * Math.Clamp(progress, 0F, 1F))),
        DoorSize(door));

    /// <summary>How much of its texture a door's face shows, read from the mesh its house draws.</summary>
    private Vector2 DoorFaceShown((ModelVisual Model, Transform Pose, int Index) house, DaggerfallRdbDoorDefinition door, bool refreshed)
    {
        (string path, ContentSha256 sha256, _) = DrawnMesh(house.Model, refreshed);
        Vector3 centre = Vector3.Transform(door.Position - house.Pose.Translation, Quaternion.Inverse(house.Pose.Rotation));
        return DaggerfallDoorFaceMesh.Shown(DaggerfallAdmittedBytes.Read(content, path, sha256),
            DoorSlots(house.Model, refreshed, houseDoors![house.Index]), centre, DoorSize(door).Y / 2F) ?? Vector2.One;
    }

    private (Appearance Leaf, Appearance? Raised) DoorLeaf(uint worldMaterialSlot, Vector2 shown)
    {
        if (doorLeaves.TryGetValue((worldMaterialSlot, shown), out var known)) return known;
        Material surface = materialsBySlot[worldMaterialSlot];
        Appearance leaf = DoorMesh(DaggerfallHouseDoorMesh.Leaf(shown, DoorLeafThickness), [new(0, surface)]);
        SurfaceMaterial drawn = surfaceMaterials.First(candidate => candidate.Material == surface);
        Appearance? raised = exteriorExtrudeShader is not null && HasAnyExteriorExtrude(drawn)
            ? DoorMesh(DaggerfallHouseDoorMesh.Face(shown, DoorLeafThickness), [new(0, GetOrCreateExteriorExtrudeMaterial(drawn, SurfaceSeason, surfacesRefreshed))])
            : null;
        doorLeaves.Add((worldMaterialSlot, shown), (leaf, raised));
        return (leaf, raised);
    }

    /// <summary>
    /// Draws the entries with <c>doorway.wgsl</c>, and makes their materials now, so that they are compiled before a door opens.
    /// </summary>
    internal void UseDoorwayShader(string path, ContentSha256 sha256)
    {
        if (disposed || doorEntryWalls is not null || !inputs.Doors.Any(door => door.Face is not null)) return;
        if (doorwayShader is null) ownedResources.Add(doorwayShader = appearance.OpenShader(content, path, sha256));
        MakeEntryMaterials();
    }

    private void MakeEntryMaterials()
    {
        houseDoorResources.Add(doorEntryWalls = appearance.CreateMaterial(EntryRequest(MaterialAlphaMode.Opaque)));
        houseDoorResources.Add(doorEntryVeils = appearance.CreateMaterial(EntryRequest(MaterialAlphaMode.Blend)));
    }

    private Appearance DoorEntry(Vector3 size)
    {
        Vector2 doorway = new(size.X, size.Y);
        if (doorEntries.TryGetValue(doorway, out Appearance? known)) return known;
        if (doorEntryWalls is null) MakeEntryMaterials();
        Appearance entry = DoorMesh(DaggerfallHouseDoorMesh.Entry(doorway, DoorEntryDepth), [new(0, doorEntryWalls!), new(1, doorEntryVeils!)]);
        doorEntries.Add(doorway, entry);
        return entry;
    }

    /// <summary>An entry's gloom: dark by day, and glowing with a share of the town's window light while that is lit.</summary>
    private MaterialRequest EntryRequest(MaterialAlphaMode alpha) => new MaterialRequest(DoorEntryGloom, default(RenderResourceReference), 1F,
        new Color(1F, 1F, 1F, 1F), windowColor, windowLevel * DoorEntryGlow, false) with
    {
        AlphaMode = alpha,
        Shader = doorwayShader is null ? default : new MaterialShader(new RenderResourceReference(doorwayShader), Vector4.Zero),
    };

    /// <summary>Lights the entries as the windows are lit now.</summary>
    private void ApplyDoorways()
    {
        if (doorEntryWalls is null || doorEntryVeils is null) return;
        appearance.UpdateMaterial(new MaterialUpdateRequest(doorEntryWalls, EntryRequest(MaterialAlphaMode.Opaque)));
        appearance.UpdateMaterial(new MaterialUpdateRequest(doorEntryVeils, EntryRequest(MaterialAlphaMode.Blend)));
    }

    /// <summary>What a left-out slot draws: nothing, its every texel cut out.</summary>
    private Material DoorHidden()
    {
        if (doorHidden is null)
            houseDoorResources.Add(doorHidden = appearance.CreateMaterial(new MaterialRequest(new Color(1F, 1F, 1F, 0F), default(RenderResourceReference), 1F,
                new Color(1F, 1F, 1F, 1F), Vector3.Zero, 0F, false) with { AlphaMode = MaterialAlphaMode.Mask, AlphaCutoff = .5F }));
        return doorHidden;
    }

    private Appearance DoorMesh(DaggerfallHouseDoorMesh data, MeshMaterialBinding[] bindings)
    {
        MeshResource mesh = appearance.CreateMeshResource(new MeshResourceCreateRequest(data.Positions, data.Normals, data.Uvs, data.Indices, data.Groups, bindings) with { ProductData = data.ProductData });
        houseDoorResources.Add(mesh);
        Appearance shown = appearance.CreateMeshAppearance(mesh);
        houseDoorResources.Add(shown);
        return shown;
    }

    private void TakeHouseDoorResources(List<IDisposable> retired)
    {
        retired.AddRange(houseDoorResources.AsEnumerable().Reverse());
        houseDoorResources.Clear();
        meshBindings.Clear();
        openHouses.Clear();
        openHousesRevision = null;
        houseDoors = null;
        doorlessMeshes.Clear();
        doorLeaves.Clear();
        doorEntries.Clear();
        doorHidden = doorEntryWalls = doorEntryVeils = null;
    }
}
