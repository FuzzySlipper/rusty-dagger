using System.Numerics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Which door someone makes for who is called home (#12840). Some houses have a second door on an upper floor or a rampart,
/// and nobody gets to it from the street. The tests say which doors there is a way to; that the grid finds it out in a real
/// town is tested in <see cref="PeopleGoHomeEngineTests"/>.
/// </summary>
public sealed class HomeDoorChoiceTests
{
    // How far off each door is over the ground, and how high: two of the house they live in, and one of the neighbours'.
    private static readonly Vector3 Near = new(6F, 0F, 0F), Neighbours = new(10F, 0F, 0F), Far = new(14F, 0F, 0F);

    [Fact]
    public void They_go_home_by_the_nearest_of_their_own_doors() => Assert.Equal(Near, DoorChosen(cutOff: [], untold: []));

    [Fact]
    public void They_go_home_by_a_farther_door_of_the_house_when_there_is_no_way_to_the_nearest() =>
        Assert.Equal(Far, DoorChosen(cutOff: [Near], untold: []));

    /// <summary>They are home all the same: who is found in a house at night goes by who lives there, not by the door used.</summary>
    [Fact]
    public void They_go_in_at_the_neighbours_at_once_when_there_is_no_way_to_any_door_of_their_own() =>
        Assert.Equal(Neighbours, DoorChosen(cutOff: [Near, Far], untold: []));

    [Fact]
    public void A_door_with_a_way_to_it_comes_before_a_nearer_one_of_which_nothing_is_known() =>
        Assert.Equal(Far, DoorChosen(cutOff: [], untold: [Near]));

    [Fact]
    public void A_door_of_their_own_of_which_nothing_is_known_comes_before_the_neighbours() =>
        Assert.Equal(Far, DoorChosen(cutOff: [Near], untold: [Far]));

    [Fact]
    public void Someone_with_no_way_to_any_door_still_makes_for_the_nearest_of_their_own() =>
        Assert.Equal(Near, DoorChosen(cutOff: [Near, Neighbours, Far], untold: []));

    [Fact]
    public void Nobody_takes_a_door_overhead_for_the_nearest() =>
        Assert.Equal(Far, DoorChosen(cutOff: [], untold: [Near, Neighbours, Far], nearHeight: 13F));

    private static Vector3 DoorChosen(Vector3[] cutOff, Vector3[] untold, float nearHeight = 0F)
    {
        DaggerfallSiteRecord town = TestPayload.Definitions.Locations.Records.Single(site => site.Id == Charing && site.Exterior is not null);
        DaggerfallRdbDoorDefinition door = Assembled(DaggerfallWorldProfileIds.Exterior(Charing)).Doors
            .First(door => door.ExteriorBuilding is not null && door.Kind == DaggerfallDoorKind.Normal);
        DaggerfallSiteBuildingId home = new(1, 1, 1), neighbours = new(1, 1, 2);
        Vector3 stands = new(20F, 0F, 20F);
        DaggerfallRdbDoorDefinition Door(short id, Vector3 off, DaggerfallSiteBuildingId building, float height = 0F) => door with
        {
            Id = door.Id with { ModelIndex = id },
            Position = stands + off + new Vector3(0F, height - door.BoundsMin.Y, 0F),
            // They face whoever stands there.
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2F),
            ExteriorBuilding = building,
        };
        DaggerfallRdbDoorDefinition[] doors = [Door(1, Near, home, nearHeight), Door(2, Neighbours, neighbours), Door(3, Far, home)];
        DaggerfallPopulationPlacement[] people = [new("population/going-home/000", WorldPoint.From(stands), 210, 4, 0, 0, 2003)];
        using CivilianStage stage = new(town, people);
        DaggerfallSiteProfile profile = new(stage.Profile.Project, stage.Profile.Geometry, stage.Profile.WorldAppearance, stage.Profile.InitialLook,
            stage.Profile.Materials, stage.Profile.ActorSprites, stage.Profile.MobileSprites, stage.Profile.Audio, stage.Profile.ClassicPresentation,
            stage.Profile.Site, doors: doors, profileKind: DaggerfallWorldProfileKind.Exterior, logicalProfileId: stage.Profile.ProfileKey.LogicalId,
            billboardSprites: stage.Profile.BillboardSprites, population: people);
        bool outdoors = true;
        PlayerControlState player = new(WorldPoint.From(stands + new Vector3(0F, 0F, 12F)), yawRadians: 0F, pitchRadians: 0F);
        DaggerfallSourcePopulation population = new(stage.Npcs, stage.Actors, player, TestPayload.Definitions, DaggerfallCivilianWanderTuning.Classic, stage.Civilians,
            () => profile, () => profile.ProfileKey, () => stage.Appearance, () => true, () => true, point => point, point => point, _ => town,
            () => true, () => false, _ => false, (_, _, _, _) => { }, _ => { },
            isPlacementScheduledOutdoors: (_, _, _, _) => outdoors,
            resolveShelterBuilding: (_, _) => home,
            wayTo: (_, to) => untold.Any(off => Before(off, to)) ? default : cutOff.Any(off => Before(off, to)) ? new(false, WorldPoint.From(stands)) : new(true, null));
        population.ReconcileImmediate();
        long person = stage.Npcs.All.Single(npc => npc.StableKey == people[0].Id).DurableId;
        outdoors = false;
        population.Reconcile(immediate: false);
        Assert.True(population.TryGetRetiringDoorGeometry(person, out WorldPoint plane, out Vector3 _));
        Vector3 chosen = (plane.ToVector() - stands) with { Y = 0F };
        return new[] { Near, Neighbours, Far }.Single(off => Vector3.Distance(off, chosen) < .1F);

        // The way to a door is asked to some spots before it, up to 2.4 m out.
        bool Before(Vector3 off, WorldPoint to) => off == new[] { Near, Neighbours, Far }.MinBy(other => MathF.Abs(stands.X + other.X - to.X));
    }
}
