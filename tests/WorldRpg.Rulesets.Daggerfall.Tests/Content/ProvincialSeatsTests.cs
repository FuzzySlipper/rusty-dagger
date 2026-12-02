using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The provinces' capital seats are content (<c>world/provincial-seats.json</c>, #11156), so the reader never reads a
/// location's detail for them. This checks against the details what the reader cannot: that each seat is a building of
/// its block where a court can be held.
/// </summary>
public sealed class ProvincialSeatsTests
{
    [Fact]
    public void Each_provincial_seat_is_a_building_of_its_block_with_room_to_hold_court()
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        Assert.NotEmpty(definitions.ProvincialSeats);
        foreach ((int region, DaggerfallProvincialSeat seat) in definitions.ProvincialSeats)
        {
            Assert.Equal(region, seat.Site.Id.Region);
            DaggerfallSiteBlock block = Assert.Single(seat.Site.Exterior!.Blocks,
                placed => string.Equals(placed.SourceName, seat.Block, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(seat.Site.Exterior.Buildings.Keys,
                building => building.BlockX == block.X && building.BlockY == block.Y && building.Index == seat.BuildingIndex);
            Assert.True(definitions.People.TryGetRmbInteriorSlots(seat.Block, seat.BuildingIndex, out DaggerfallPeopleBuildingSlots? slots));
            Assert.Contains(slots!.Slots, slot => slot.Interaction == "full-dialogue" && slot.SpawnerId != "town-clutter-person");
        }
    }

    [Fact]
    public void Every_noble_house_holds_court_at_its_province_s_seat()
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        foreach (DaggerfallProvincialNobleHouse house in definitions.ProvincialNobility.ByRegion.Values)
        {
            if (!definitions.ProvincialSeats.TryGetValue(house.Region, out DaggerfallProvincialSeat? seat))
            {
                Assert.Null(house.SeatSite);
                continue;
            }
            Assert.Equal(seat.Site.Id, house.SeatSite);
            Assert.Equal(seat.Block, house.SeatBlock);
            Assert.Equal(seat.BuildingIndex, house.SeatBuildingIndex);
        }
    }
}
