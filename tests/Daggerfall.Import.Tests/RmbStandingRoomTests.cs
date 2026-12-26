using Daggerfall.Import.Normalization;
using Daggerfall.Import.Normalized;
using Daggerfall.Import.Publication;
using Xunit;

namespace Daggerfall.Import.Tests;

/// <summary>Where people may start on a block's ground (#12892), on a block with one house of four thin walls.</summary>
public sealed class RmbStandingRoomTests
{
    private const float Side = 102.4F;

    /// <summary>A house from 20 to 30 m each way, with an opening 1.2 m wide in the middle of its near wall when it has a doorway.</summary>
    private static NormalizedMesh House(bool doorway, float low = 0F, float high = 4F)
    {
        NormalizedMeshBuilder mesh = new("material/collision", participatesInCollision: true);
        if (doorway)
        {
            Wall(20F, 20F, 24.4F, 20F);
            Wall(25.6F, 20F, 30F, 20F);
        }
        else Wall(20F, 20F, 30F, 20F);
        Wall(30F, 20F, 30F, 30F);
        Wall(30F, 30F, 20F, 30F);
        Wall(20F, 30F, 20F, 20F);
        return mesh.ToMesh("mesh/house", "artifact/house");

        void Wall(float x, float z, float toX, float toZ)
        {
            NormalizedVector3[] polygon = [new(x, low, -z), new(toX, low, -toZ), new(toX, high, -toZ), new(x, high, -z)];
            mesh.Add(polygon, [.. polygon.Select(_ => new NormalizedVector2(0F, 0F))], MeshGeometry.Normal(polygon));
        }
    }

    private static DaggerfallWorldBlockDoor Door(float height) => new("door/one", "model/one", "door/rmb-exterior", new(25F, height, -20F), NormalizedQuaternion.Identity)
    {
        CollisionBounds = new(new(-.6F, -1F, -.6F), new(.6F, 1F, .6F)),
    };

    [Fact]
    public void Nobody_starts_in_a_wall_or_right_against_one()
    {
        RmbStandingRoom room = new(Side, House(doorway: true), []);
        Assert.False(room.Holds(20F, 25F));
        Assert.False(room.Holds(19.8F, 25F));
        Assert.True(room.Holds(19.6F, 25F));
        Assert.True(room.Holds(60F, 60F));
    }

    [Fact]
    public void Nobody_starts_where_they_could_not_walk_out()
    {
        Assert.False(new RmbStandingRoom(Side, House(doorway: false), []).Holds(25F, 25F));
        Assert.True(new RmbStandingRoom(Side, House(doorway: true), []).Holds(25F, 25F));
        Assert.False(new RmbStandingRoom(Side, House(doorway: true), [Door(1F)]).Holds(25F, 25F));
        // A door up on the next floor shuts nobody in.
        Assert.True(new RmbStandingRoom(Side, House(doorway: true), [Door(4F)]).Holds(25F, 25F));
    }

    [Fact]
    public void What_one_steps_over_or_walks_under_is_in_nobodys_way()
    {
        Assert.True(new RmbStandingRoom(Side, House(doorway: false, high: .3F), []).Holds(20F, 25F));
        Assert.True(new RmbStandingRoom(Side, House(doorway: false, low: 2F), []).Holds(20F, 25F));
    }

    /// <summary>Two castles, one of them with shut houses, and a graveyard with a closed vault, which stood most of those who couldn't walk off.</summary>
    [CorpusTheory("BLOCKS.BSA", "ARCH3D.BSA", "FACTION.TXT", "PAL.PAL")]
    [InlineData("CASTAA03.RMB")]
    [InlineData("CASTAA08.RMB")]
    [InlineData("GRVEAS00.RMB")]
    public void A_block_offers_fewer_places_to_start_than_its_map_shows_clear(string name)
    {
        DungeonLogicalSourceSet sources = WorldBlockTests.Sources();
        WorldBlockNormalization block = new WorldBlockNormalizer(sources).RmbExterior(name);
        int offered = Convert.FromBase64String(block.Block.ClearGround!).Sum(bits => System.Numerics.BitOperations.PopCount(bits));
        // The walkers' grid keeps every clear cell: four of its own to each.
        int clear = EngineBinaryContent.ReadSpatial(block.Spatial!.Bytes.ToArray()).Cells.Length / 4;
        Assert.InRange(offered, clear / 2, clear - 1);
    }
}
