using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Tests.Support;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The donor's bounded pool of wandering townsfolk an assembled exterior places on its clear ground: the people of the
/// location's own region, never another region's.
/// </summary>
public sealed class DaggerfallExteriorPopulationTests
{
    /// <summary>Every automap cell of every block of <paramref name="site"/>, as clear ground.</summary>
    private static (int X, int Z)[] AllClear(DaggerfallSiteRecord site) =>
        [.. site.Exterior!.Blocks.SelectMany(block => Enumerable.Range(0, 64 * 64).Select(cell => (block.X * 64 + cell % 64, block.Y * 64 + cell / 64)))];

    private static DaggerfallSiteRecord Town(int region, string name) =>
        TestPayload.Definitions.Locations.Records.Single(site => site.Id.Region == region && site.Name == name && site.Exterior is not null);

    [Theory]
    [InlineData(17, "Daggerfall")]
    [InlineData(20, "Sentinel")]
    [InlineData(16, "Wrothgaria")]
    public void A_town_places_the_people_of_its_own_region(int region, string name)
    {
        DaggerfallSiteRecord town = Town(region, name);
        DaggerfallFactionDefinition people = Assert.Single(TestPayload.Definitions.Factions.Factions.Values,
            faction => faction.Type == 15 && faction.Region == region && faction.Sprites.Count != 0);

        IReadOnlyList<DaggerfallPopulationPlacement> placed = DaggerfallExteriorPopulation.Create(TestPayload.Definitions, town, AllClear(town));

        Assert.NotEmpty(placed);
        Assert.All(placed, placement =>
        {
            Assert.Equal(people.Id, placement.FactionId);
            Assert.Contains((placement.BillboardArchive << 7) | placement.BillboardRecord, people.Sprites);
        });
    }

    [Fact]
    public void A_region_without_its_own_people_has_no_wandering_townsfolk_rather_than_another_regions()
    {
        // Region 31 (the player's ships) has no people faction of its own.
        Assert.DoesNotContain(TestPayload.Definitions.Factions.Factions.Values, faction => faction.Type == 15 && faction.Region == 31);
        DaggerfallSiteRecord site = TestPayload.Definitions.Locations.Records.First(site => site.Id.Region == 31 && site.Exterior is { Blocks.Count: > 0 });

        Assert.Empty(DaggerfallExteriorPopulation.Create(TestPayload.Definitions, site, AllClear(site)));
    }

    [Fact]
    public void Everyone_stands_on_one_of_the_clear_cells_they_were_given()
    {
        DaggerfallSiteRecord town = Town(17, "Daggerfall");
        // Clear ground at the near edge of each block only, so that turning its rows round shows.
        HashSet<(int X, int Z)> clear = [.. AllClear(town).Where(cell => cell.Z % 64 < 20)];

        IReadOnlyList<DaggerfallPopulationPlacement> placed = DaggerfallExteriorPopulation.Create(TestPayload.Definitions, town, clear);

        Assert.NotEmpty(placed);
        Assert.All(placed, placement => Assert.Contains(((int)MathF.Floor(placement.Position.X / 1.6F), (int)MathF.Floor(-placement.Position.Z / 1.6F)), clear));
    }

    /// <summary>
    /// One in ten townspeople once started inside a house or a wall, since the rows of each block's clear ground were turned
    /// round (#12890). In Charing one of them stood in the front wall of the palace and never got out.
    /// </summary>
    [Fact]
    public void Everyone_in_Charing_starts_on_ground_its_navigation_walks()
    {
        AssembledWorld world = new();
        DaggerfallSiteProfile town = world.Profiles.Require(DaggerfallWorldProfileIds.Exterior(TestSessions.Charing));
        HashSet<(int X, int Z)> walked = [];
        using (DaggerfallDataRoot blocks = world.WorldBlocks.Open())
            foreach (DaggerfallSiteSpatialPart part in town.Geometry.Spatial)
            {
                EngineBinaryContent.SpatialArtifact artifact = EngineBinaryContent.ReadSpatial(blocks.ReadBytes(part.Path[(DaggerfallWorldBlocks.Root.Length + 1)..]).Span);
                foreach (EngineBinaryContent.SpatialCell cell in artifact.Cells.Where(cell => cell.Walkable))
                    walked.Add(Cell((cell.Column + part.ColumnOffset + .5) * artifact.Config[0], (cell.Row + part.RowOffset + .5) * artifact.Config[0]));
            }

        Assert.NotEmpty(town.Population);
        Assert.All(town.Population, placement => Assert.Contains(Cell(placement.Position.X, placement.Position.Z), walked));

        // The town's map has a cell to every 1.6 m.
        static (int X, int Z) Cell(double x, double z) => ((int)Math.Floor(x / 1.6), (int)Math.Floor(z / 1.6));
    }

    /// <summary>
    /// A city gate's leaves are not on the map the clear cells are read from: the officer posted at each gate once stood with
    /// his back in the open leaf (#12890). His post is by the gate still, before the gatehouse on the town's side.
    /// </summary>
    [Theory]
    [InlineData("Charing")]
    [InlineData("Kirkcart Wood")]
    [InlineData("Daggerfall")]
    public void Nobody_is_posted_or_starts_in_a_gatehouse(string name)
    {
        AssembledWorld world = new();
        DaggerfallSiteProfile town = world.Profiles.Require(DaggerfallWorldProfileIds.Exterior(Town(17, name).Id));

        Assert.NotEmpty(town.CityGates);
        Assert.All(town.Population, placement => Assert.False(town.CityGates.Any(gate => gate.Covers(placement.Position.ToVector(), .3F)), placement.Id));
        DaggerfallPopulationPlacement[] officers = [.. town.Population.Where(placement => placement.GuardPost == DaggerfallGuardPostKind.WalledCityGateOfficer)];
        Assert.Equal(town.CityGates.Count, officers.Length);
        WorldPoint middle = new(officers.Average(officer => officer.GatePostAnchor!.Value.X), 0F, officers.Average(officer => officer.GatePostAnchor!.Value.Z));
        Assert.All(officers, officer =>
        {
            Assert.InRange(officer.Position.HorizontalDistanceTo(officer.GatePostAnchor!.Value), 0F, 8F);
            Assert.True(officer.Position.HorizontalDistanceTo(middle) < officer.GatePostAnchor!.Value.HorizontalDistanceTo(middle), officer.Id);
        });
    }
}
