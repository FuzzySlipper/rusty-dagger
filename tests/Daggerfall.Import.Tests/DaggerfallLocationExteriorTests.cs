using Daggerfall.Import.Arena2;
using System.Buffers.Binary;
using Daggerfall.Import.Normalization;
using Daggerfall.Import.Normalized;
using Xunit;

namespace Daggerfall.Import.Tests;

public sealed class DaggerfallLocationExteriorTests
{
    [CorpusFact]
    public void Index_keyed_exterior_layout_preserves_duplicate_names_in_the_same_region()
    {
        BsaArchive maps = BsaArchive.Parse(File.ReadAllBytes(TestData.Corpus("MAPS.BSA")), "arena2/MAPS.BSA");
        MapsLocationRecord[] duplicates = MapsDecoder.DecodeRegionLocations(maps, 17)
            .GroupBy(location => location.Name, StringComparer.Ordinal)
            .First(group => group.Count() > 1)
            .ToArray();

        MapsExteriorLayout first = MapsDecoder.DecodeExteriorLayout(maps, 17, duplicates[0].Index);
        MapsExteriorLayout second = MapsDecoder.DecodeExteriorLayout(maps, 17, duplicates[1].Index);

        Assert.Equal(duplicates[0].Index, first.LocationIndex);
        Assert.Equal(duplicates[1].Index, second.LocationIndex);
        Assert.NotEqual(first.LocationIndex, second.LocationIndex);
        Assert.Equal(duplicates[0].Name, first.LocationName);
        Assert.Equal(duplicates[1].Name, second.LocationName);
    }

    [CorpusFact]
    public void Publishes_complete_exterior_metadata_for_every_real_location()
    {
        BsaArchive maps = BsaArchive.Parse(File.ReadAllBytes(TestData.Corpus("MAPS.BSA")), "arena2/MAPS.BSA");
        BsaArchive blocks = BsaArchive.Parse(File.ReadAllBytes(TestData.Corpus("BLOCKS.BSA")), "arena2/BLOCKS.BSA");

        BsaArchive models = BsaArchive.Parse(File.ReadAllBytes(TestData.Corpus("ARCH3D.BSA")), "arena2/ARCH3D.BSA");
        DaggerfallLocations locations = DaggerfallLocationBuilder.Build(maps, blocks, models);
        foreach (var group in locations.Dungeons.GroupBy(dungeon => dungeon.Region))
        {
            var raw = MapsDecoder.DecodeRegionDungeons(maps, group.Key).Where(value => value.State == MapsDungeonState.Read)
                .ToDictionary(value => value.Index);
            foreach (var dungeon in group)
                Assert.Equal(raw[dungeon.Index].Blocks.Select(value => (value.SourceName, (int)value.X, (int)value.Z)),
                    dungeon.BlockPlacements.Select(value => (value.SourceKey, value.X, value.Z)));
        }

        Assert.Equal(15251, locations.Locations.Count);
        Assert.Equal(15251, locations.Locations.Count(location => location.Exterior is not null));
        Assert.Equal(444274, locations.Locations.Sum(location => location.Exterior!.Buildings.Count));
        Assert.All(locations.Locations, location => Assert.Empty(location.Exterior!.MissingCityBuildings));
        DaggerfallLocationMap charing = Assert.Single(locations.Locations, location => location.Region == 17 && location.Index == 4);
        DaggerfallLocationBuilding[] reusedArmorer = [.. charing.Exterior!.Buildings.Where(building => building.SourceKey == "ARMRAL00.RMB" && building.BuildingIndex == 0)];
        Assert.Equal(2, reusedArmorer.Length);
        Assert.Equal((4, 3, 510, 15941, 16), (reusedArmorer[0].BlockX, reusedArmorer[0].BlockY, reusedArmorer[0].FactionId, reusedArmorer[0].NameSeed, reusedArmorer[0].Quality));
        Assert.Equal((3, 5, 510, 18089, 15), (reusedArmorer[1].BlockX, reusedArmorer[1].BlockY, reusedArmorer[1].FactionId, reusedArmorer[1].NameSeed, reusedArmorer[1].Quality));
        MapsExteriorLayout rawLayout = MapsDecoder.DecodeExteriorLayout(maps, charing.Region, charing.Index);
        Assert.Equal(rawLayout.Buildings.Select(value => (value.LocationId, value.Sector, (int)value.BuildingType)),
            charing.Exterior!.BuildingReferences.Select(value => (value.LocationId, value.Sector, value.BuildingType)));
        foreach (DaggerfallLocationBuilding building in charing.Exterior.Buildings)
        {
            Assert.True(blocks.TryGetByName(building.SourceKey, out BsaRecord? rawBlock));
            byte[] raw = blocks.GetPayload(rawBlock!).ToArray();
            int offset = 643 + building.BuildingIndex * 26 + 22;
            Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(offset)), building.SourceLocationId);
        }
        Assert.Equal(["arena2/MAPS.BSA", "arena2/BLOCKS.BSA", "arena2/ARCH3D.BSA"], locations.Sources);
        Assert.Contains(locations.Locations, value => value.Exterior!.PortTownAndUnknown > 0);
        Assert.Contains(locations.Locations, value => value.Exterior!.PortTownAndUnknown == 0);
        var pricedHouse = locations.Locations.SelectMany(value => value.Exterior!.Buildings)
            .First(value => value.BuildingType == 1 && value.ModelRadius > 0);
        Assert.True(models.TryGetByNumericId(uint.Parse(pricedHouse.ModelId!), out BsaRecord? model));
        // Classic DFMesh radius is the uint header at byte12 / 256, independent of mesh bounds.
        Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(models.GetPayload(model!).Span[12..]) / 256f, pricedHouse.ModelRadius);
        Assert.All(locations.Locations, location =>
        {
            DaggerfallLocationExterior exterior = Assert.IsType<DaggerfallLocationExterior>(location.Exterior);
            Assert.Equal(checked(exterior.Width * exterior.Height), exterior.Blocks.Count);
            Assert.InRange(exterior.MapPixelX, 0, 999);
            Assert.InRange(exterior.MapPixelY, 0, 499);
        });

        DaggerfallLocationMap hold = Assert.Single(locations.Locations, location => location.Region == 17 && location.Index == 179);
        DaggerfallLocationExterior holdExterior = Assert.IsType<DaggerfallLocationExterior>(hold.Exterior);
        Assert.Equal("Privateer's Hold", hold.Name);
        Assert.Equal(109, holdExterior.MapPixelX);
        Assert.Equal(158, holdExterior.MapPixelY);
        Assert.Equal(2, holdExterior.BlendClearance);
        Assert.Equal(72, holdExterior.TileOriginX);
        Assert.Equal(55, holdExterior.TileOriginY);
        Assert.True(holdExterior.UsesCustomLocationPosition);
        Assert.Equal(new DaggerfallLocationTerrainRect(70, 89, 53, 72), holdExterior.FlattenRect);
        Assert.NotEmpty(holdExterior.Blocks);
    }

    /// <summary>
    /// The ground plane is collision only, so it must lie where the terrain is drawn at its height: on the ground a
    /// location flattens, at both of its edges: its near and its far row and column. A generated tile left out of it
    /// must lie past the flattening, where the terrain keeps its own height and its own collider holds walkers (#11384:
    /// Daggerfall's outskirts stood people on a plane above it, and its east gate's last plane tile above a sloped one).
    /// </summary>
    [CorpusFact]
    public void Every_location_flattens_the_ground_plane_of_each_block_it_places_and_nothing_the_plane_leaves_out()
    {
        BsaArchive maps = BsaArchive.Parse(File.ReadAllBytes(TestData.Corpus("MAPS.BSA")), "arena2/MAPS.BSA");
        BsaArchive blocks = BsaArchive.Parse(File.ReadAllBytes(TestData.Corpus("BLOCKS.BSA")), "arena2/BLOCKS.BSA");
        DaggerfallLocations locations = DaggerfallLocationBuilder.Build(maps, blocks);
        Dictionary<string, RmbBlockContent> contents = new(StringComparer.Ordinal);
        List<string> wrong = [];
        int left = 0;
        foreach (DaggerfallLocationMap location in locations.Locations)
        {
            DaggerfallLocationExterior exterior = location.Exterior!;
            DaggerfallLocationTerrainRect flat = exterior.FlattenRect;
            foreach (DaggerfallLocationExteriorBlock block in exterior.Blocks)
            {
                if (!contents.TryGetValue(block.SourceName, out RmbBlockContent? content))
                    contents.Add(block.SourceName, content = RmbBlockContent.Read(blocks, block.SourceName));
                HashSet<RmbBlockGroundTile> plane = [.. content.Plane];
                foreach (RmbBlockGroundTile tile in content.Ground)
                {
                    // The terrain frame as DaggerfallLocationExteriorBuilder places a block's tiles.
                    int x = exterior.TileOriginX + (block.X * 16) + tile.Source.X, y = exterior.TileOriginY + (block.Y * 16) + (15 - tile.Source.Y);
                    // The rectangle flattens terrain vertices and a tile spans vertices x..x+1 and y..y+1, so a tile is
                    // drawn at the plane's height only when both edges are: the rectangle's far row and column slope.
                    bool flattened = Flat(x) && Flat(x + 1) && FlatY(y) && FlatY(y + 1);
                    bool Flat(int vertex) => vertex >= flat.MinX && vertex <= flat.MaxX;
                    bool FlatY(int vertex) => vertex >= flat.MinY && vertex <= flat.MaxY;
                    if (!plane.Contains(tile)) left++;
                    if (plane.Contains(tile) != flattened)
                        wrong.Add($"{location.Region}:{location.Index} '{location.Name}' {block.SourceName} tile ({tile.Source.X}, {tile.Source.Y}): plane {plane.Contains(tile)}, flattened {flattened}");
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} block tiles disagree, for example {string.Join("; ", wrong.Take(5))}");
        Assert.True(left > 0, "Some city wall blocks' outer generated tiles lie past every flattening.");
        Assert.All(contents["WALLAA00.RMB"].ClearOutdoorCells, cell => Assert.Contains(contents["WALLAA00.RMB"].Plane,
            tile => tile.Source.X == cell.X / 4 && tile.Source.Y == 15 - (cell.Z / 4)));
    }
}
