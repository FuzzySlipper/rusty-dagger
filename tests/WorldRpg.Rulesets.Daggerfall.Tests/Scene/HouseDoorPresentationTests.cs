using System.Numerics;
using System.Text;
using Daggerfall.Import.Normalization;
using Daggerfall.Import.Normalized;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A house's doors seen to open and shut (#12769): shut, the house's own mesh draws them; while one is not, that house alone
/// draws a copy without its door slots, with a leaf for each of its doors, hung and swung as its runtime door has, and a
/// gloom behind the open one.
/// </summary>
public sealed class HouseDoorPresentationTests
{
    private const string HashHex = "0000000000000001000000000000000200000000000000030000000000000004";
    private static readonly Transform House = new(new Vector3(10, 0, -20), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2F), Vector3.One);
    private static readonly Transform OtherHouse = new(new Vector3(40, 0, -20), Quaternion.Identity, Vector3.One);
    // The house's front door shows its whole texture; its side door a corner of it, as model 125's does. Both face local +Z.
    private static readonly Vector3 Front = new(2, 1.125F, 4), Side = new(-3, 1.125F, 4);
    private static readonly Vector2 Corner = new(.78125F, .703125F);

    private static DaggerfallRdbDoorDefinition Door(Transform house, Vector3 at, int mesh, int ordinal) =>
        new(new DaggerfallRdbDoorId("HOUSE.RMB", 0, 0, ordinal), house.Translation + Vector3.Transform(at, house.Rotation), house.Rotation,
            new Vector3(-.625F, -1.125F, -.625F), new Vector3(.625F, 1.125F, .625F), DaggerfallDoorKind.Normal)
        { LockSurface = DaggerfallLockInteractionSurface.Exterior, Face = new DaggerfallDoorFace(mesh, 1) };

    private static readonly DaggerfallRdbDoorDefinition FrontDoor = Door(House, Front, 0, 0), SideDoor = Door(House, Side, 0, 1), OtherDoor = Door(OtherHouse, Front, 1, 2);

    private static byte[] HouseMesh()
    {
        List<NormalizedVector3> positions = [], normals = [];
        List<NormalizedVector2> uvs = [];
        List<uint> indices = [];
        void Face(Vector3 centre, Vector2 half, Vector2 shown)
        {
            uint at = (uint)positions.Count;
            foreach ((float x, float y, float u, float v) in new[] { (-1F, -1F, 0F, shown.Y), (1F, -1F, shown.X, shown.Y), (1F, 1F, shown.X, 0F), (-1F, 1F, 0F, 0F) })
            {
                positions.Add(new(centre.X + (x * half.X), centre.Y + (y * half.Y), centre.Z));
                normals.Add(new(0, 0, 1));
                uvs.Add(new(u, v));
            }
            indices.AddRange([at, at + 1, at + 2, at, at + 2, at + 3]);
        }
        Face(new(0, 3, 4), new(5, 1), new(7, 2));
        Face(Front, new(.625F, 1.125F), Vector2.One);
        Face(Side, new(.625F, 1.125F), Corner);
        return StaticMeshBinary.Write(new("mesh/house", new(new(-5, 0, 4), new(5, 4, 4)), positions, normals, uvs, indices,
            [new(0, 0, 6), new(1, 6, 12)], [new("material/texture-12-1", 0), new("material/texture-74-0", 1)]));
    }

    private static readonly string ArtJson = """
        {"artReplacements": {"images": [],
          "surfaces": [{"replaces": {"archive": 74, "record": 0}, "path": "surfaces/texture-74-0.png", "sha256": "HASH", "width": 128, "height": 256}],
          "groundCover": {"shell": {"path": "cover/shell.png", "sha256": "HASH", "width": 96, "height": 96, "texelsPerMetre": 24},
            "tuft": {"path": "cover/tuft.png", "sha256": "HASH"}, "shader": {"path": "cover/shells.wgsl", "sha256": "HASH"}, "grass": {},
            "surfaceShader": {"path": "relief/relief.wgsl", "sha256": "HASH"},
            "relief": {"74-0": {"path": "relief/relief-74-0.png", "sha256": "HASH", "width": 128, "height": 256, "tallest": 1, "kind": "door", "sway": 0,
              "shade": [0.55, 0.55, 0.55], "glints": 0, "sinksUnderSnow": false, "depth": 0.03, "extrude": 0.062}}}}}
        """.Replace("HASH", HashHex, StringComparison.Ordinal);

    private sealed class Town
    {
        internal int Revision { get; private set; }
        internal List<(DaggerfallRdbDoorId, float)> Ajar { get; } = [];
        internal void Swing(params (DaggerfallRdbDoorDefinition Door, float Progress)[] doors)
        {
            Ajar.Clear();
            Ajar.AddRange(doors.Select(door => (door.Door.Id, door.Progress)));
            Revision++;
        }
    }

    private static (DaggerfallSiteAppearance Presentation, AppearanceFake Graphics) Compose(Town town, Func<bool> refreshed, List<string>? log = null)
    {
        List<string> releases = log ?? [];
        ContentFake content = MediaContent(releases);
        foreach (string path in new[] { "texture/texture-12-1.png", "texture/texture-74-0.png", "surfaces/texture-74-0.png", "relief/relief.wgsl", "relief/relief-74-0.png",
                     "shaders/exterior-extrude.wgsl", "shaders/doorway.wgsl" })
            content.Add(path, Hash);
        content.Add("mesh/house.rstatmsh", Hash, HouseMesh());
        DaggerfallMeshMaterialBinding[] slots = [new(0, 0), new(1, 1)];
        DaggerfallSiteProfile profile = new(new ProjectFacts(null, new Dictionary<long, AuthoredActor>()),
            new DaggerfallSiteGeometry(1, [new DaggerfallSiteSpatialPart("block", "spatial/block.rspatial", Hash)],
                [new DaggerfallSiteMesh("mesh/house.rstatmsh", Hash, House, slots) { ModelId = "125" }, new DaggerfallSiteMesh("mesh/house.rstatmsh", Hash, OtherHouse, slots) { ModelId = "125" }]),
            new AuthoredWorldAppearance(new Color(1, 1, 1, 1), new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), true, RenderLayer.Scene),
            new PlayerInitialLook(0, 0),
            [new NormalizedMaterial(0, "texture/texture-12-1.png", Hash, "material/texture-12-1"), new NormalizedMaterial(1, "texture/texture-74-0.png", Hash, "material/texture-74-0")],
            new Dictionary<long, NormalizedActorSprite>(), doors: [FrontDoor, SideDoor, OtherDoor], profileKind: DaggerfallWorldProfileKind.Exterior);
        AppearanceFake graphics = new(releases);
        DaggerfallLocationParts parts = new(() => town.Revision, () => [], () => town.Ajar, () => false, () => [], () => [],
            (string _, out Transform pose) => { pose = default; return false; });
        DaggerfallSiteAppearance presentation = new(content, graphics, profile, parts: parts, configure: site =>
        {
            site.UseSurfaceRelief(DaggerfallSurfaceReliefTuning.Default, () => (.6F, 1F));
            site.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service,
                DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes(ArtJson), "test.art"), refreshed);
        });
        return (presentation, graphics);
    }

    private static AppearanceFact[] Publish(DaggerfallSiteAppearance presentation, AppearanceFake graphics)
    {
        using var actors = EmptyActors();
        presentation.Publish(actors);
        return graphics.Snapshots[^1];
    }

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-4F, $"Expected {expected}, got {actual}.");

    [Fact]
    public void Only_a_house_with_a_door_not_shut_draws_leaves_and_it_goes_back_to_its_shared_mesh_when_they_shut()
    {
        Town town = new();
        var (presentation, graphics) = Compose(town, () => false);
        using DaggerfallSiteAppearance owned = presentation;
        AppearanceFact[] shut = Publish(presentation, graphics);
        Assert.Equal(2, shut.Length);
        Appearance whole = Assert.Single(shut.Select(fact => fact.Appearance).Distinct())!;
        Assert.Empty(graphics.MeshRequests);

        town.Swing((FrontDoor, .5F));
        AppearanceFact[] open = Publish(presentation, graphics);
        // The other house still draws the shared mesh; this one a copy in the same place that leaves out only its door slot.
        Assert.Equal(OtherHouse.Translation, Assert.Single(open, fact => fact.Appearance == whole).Transform.Translation);
        AppearanceFact house = Assert.Single(open, fact => fact.ObjectId == shut[0].ObjectId);
        MeshMaterialBinding[] left = graphics.StaticMeshMaterials[house.Appearance], had = graphics.StaticMeshMaterials[whole];
        Assert.Equal(had.Single(binding => binding.MaterialSlot == 0).Material, left.Single(binding => binding.MaterialSlot == 0).Material);
        MaterialRequest hidden = graphics.MaterialRequests[left.Single(binding => binding.MaterialSlot == 1).Material];
        Assert.Equal((MaterialAlphaMode.Mask, 0F), (hidden.AlphaMode, hidden.Color.A));
        // Two leaves, since both doors share the slot, and one entry behind the door that is open.
        Assert.Equal(2 + 2 + 1, open.Length);

        town.Swing();
        AppearanceFact[] again = Publish(presentation, graphics);
        Assert.Equal(shut.Select(fact => (fact.ObjectId, fact.Appearance)), again.Select(fact => (fact.ObjectId, fact.Appearance)));

        // The next opening draws what the first made.
        int meshes = graphics.MeshRequests.Count, copies = graphics.StaticMeshPaths.Count;
        town.Swing((FrontDoor, .1F));
        Publish(presentation, graphics);
        Assert.Equal((meshes, copies), (graphics.MeshRequests.Count, graphics.StaticMeshPaths.Count));
    }

    [Fact]
    public void A_leaf_hangs_in_its_doorway_shut_and_stands_inside_the_house_open_about_its_left_edge()
    {
        Vector3 At(float progress, Vector3 leaf)
        {
            Transform pose = DaggerfallSiteAppearance.HungDoor(FrontDoor, progress);
            // Back into the house's own frame, where the door faces +Z.
            return Vector3.Transform(pose.Translation + Vector3.Transform(leaf * pose.Scale, pose.Rotation) - House.Translation, Quaternion.Inverse(House.Rotation));
        }
        Vector3 bottomLeft = new(0, -.5F, .05F), topRight = new(1, .5F, .05F);
        Near(Front + new Vector3(-.625F, -1.125F, 0), At(0, bottomLeft));
        Near(Front + new Vector3(.625F, 1.125F, 0), At(0, topRight));
        // Open, the far edge is a door's width inside, and the leaf stands within its frame, its outer face to the doorway.
        Near(Front + new Vector3(-.575F, 1.125F, -1.3F), At(1, topRight));
        Assert.All(new[] { .25F, .5F, .75F, 1F }, progress => Assert.True(At(progress, topRight).Z < Front.Z));
    }

    [Fact]
    public void Each_leaf_shows_as_much_of_its_texture_as_its_face_did()
    {
        Town town = new();
        var (presentation, graphics) = Compose(town, () => false);
        using DaggerfallSiteAppearance owned = presentation;
        town.Swing((SideDoor, .5F));
        Publish(presentation, graphics);
        Vector2[] shown = [.. graphics.MeshRequests.Where(mesh => mesh.Groups.Length == 1)
            .Select(mesh => mesh.Uvs.ToArray().Aggregate(Vector2.Zero, Vector2.Max))];
        Assert.Equal([Vector2.One, Corner], shown);
    }

    [Fact]
    public void In_refreshed_art_the_raised_relief_leaves_the_house_and_follows_the_leaf()
    {
        Town town = new();
        bool refreshed = true;
        List<string> releases = [];
        var (presentation, graphics) = Compose(town, () => refreshed, releases);
        presentation.UpdateExteriorExtrude("shaders/exterior-extrude.wgsl", Hash, enabled: true, viewpoint: House.Translation);
        AppearanceFact[] shut = Publish(presentation, graphics);
        AppearanceFact overlay = Assert.Single(shut, fact => fact.ShadowCasting == ShadowCasting.None && fact.Transform.Translation == House.Translation);

        town.Swing((FrontDoor, .5F));
        AppearanceFact[] open = Publish(presentation, graphics);
        AppearanceFact cut = Assert.Single(open, fact => fact.ObjectId == overlay.ObjectId);
        Assert.NotEqual(overlay.Appearance, cut.Appearance);
        Assert.Equal(0F, graphics.MaterialRequests[graphics.StaticMeshMaterials[cut.Appearance].Single(binding => binding.MaterialSlot == 1).Material].Color.A);
        Transform hung = DaggerfallSiteAppearance.HungDoor(FrontDoor, .5F);
        // The leaf casts a shadow and its raised relief, on the same pose, none.
        Assert.Equal([ShadowCasting.Cast, ShadowCasting.None], open.Where(fact => fact.Transform.Translation == hung.Translation).Select(fact => fact.ShadowCasting));

        refreshed = false;
        Assert.Single(Publish(presentation, graphics), fact => fact.Transform.Translation == hung.Translation);
        presentation.Dispose();
        Assert.Equal(graphics.CreatedAppearances, graphics.DisposedAppearances);
    }

    [Fact]
    public void The_entry_is_lit_only_while_the_towns_windows_are()
    {
        Town town = new();
        var (presentation, graphics) = Compose(town, () => false);
        using DaggerfallSiteAppearance owned = presentation;
        presentation.UseDoorwayShader("shaders/doorway.wgsl", Hash);
        // Made before any door opens, so that they are compiled by then.
        int made = graphics.MaterialRequests.Count;
        town.Swing((FrontDoor, 1F));
        Publish(presentation, graphics);
        Assert.Equal(made + 1, graphics.MaterialRequests.Count);
        Material[] entry = [.. graphics.MeshRequests.Single(mesh => mesh.Groups.Length == 2).Bindings.ToArray().Select(binding => binding.Material)];
        Assert.Equal([MaterialAlphaMode.Opaque, MaterialAlphaMode.Blend], entry.Select(material => graphics.MaterialRequests[material].AlphaMode));
        Assert.All(entry, material => Assert.NotEqual(default, graphics.MaterialRequests[material].Shader));
        Assert.All(entry, material => Assert.Equal(0F, graphics.MaterialRequests[material].EmissionIntensity));

        presentation.UpdateWindowGlass(new Vector3(1, .7F, .3F), 2F, default);
        Assert.All(entry, material => Assert.InRange(graphics.MaterialUpdates.Last(update => update.Material == material).Replacement.EmissionIntensity, .01F, 1F));
    }

    [Fact]
    public void The_entrys_veils_hang_one_before_the_other_behind_the_shut_leaf_and_every_face_carries_what_its_shader_reads()
    {
        Vector2 doorway = new(1.25F, 2.25F);
        DaggerfallHouseDoorMesh entry = DaggerfallHouseDoorMesh.Entry(doorway, 1.45F);
        Assert.Equal(entry.Positions, entry.ProductData.Select(data => new Vector3(data.X, data.Y, data.Z)));
        Assert.All(entry.Normals, normal => Assert.Equal(Vector3.UnitZ, normal));
        Assert.All(entry.Uvs, uv => Assert.Equal(doorway / 2F, uv));
        MeshGroup walls = entry.Groups[0], veils = entry.Groups[1];
        Assert.All(entry.Indices[..(int)walls.Count], index => Assert.Equal(0F, entry.ProductData[index].W));
        Vector4[] hung = [.. entry.Indices[(int)veils.Start..].Select(index => entry.ProductData[index])];
        Assert.All(hung, veil => Assert.InRange(veil.W, .01F, .5F));
        // Drawn in the order they blend: the deepest first, all of them inside the entry and behind the leaf.
        Assert.Equal(hung.Select(veil => veil.Z).Order(), hung.Select(veil => veil.Z));
        Assert.All(hung, veil => Assert.InRange(veil.Z, -1.44F, -.051F));
    }
}
