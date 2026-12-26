using System.Numerics;
using RustyWorlds.Walking;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>What Rusty Worlds' walking is told of the doors.</summary>
public sealed class DaggerfallWalkDoorsTests
{
    [Fact]
    public void A_street_door_is_a_flat_leaf_to_walkers_and_keeps_its_deep_collider_for_the_player()
    {
        DaggerfallSiteProfile town = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallRdbDoorDefinition[] street = [.. town.Doors.Where(door => door.ExteriorBuilding is not null)];
        Assert.NotEmpty(street);
        Check(street, town, (definition, view, door) =>
        {
            Assert.Equal(DaggerfallWalkDoors.StreetDoorDepthMeters, door.Max.Z - door.Min.Z, 3);
            Assert.Equal(definition.BoundsMax.X - definition.BoundsMin.X, door.Max.X - door.Min.X, 3);
            // Its turn takes X along the doorway, and no box of it stands out to a body on the doorstep.
            Vector3 outward = Vector3.Transform(Vector3.UnitZ, definition.Rotation), across = Vector3.Transform(Vector3.UnitX, definition.Rotation);
            Assert.InRange(Vector3.Distance(across, new(MathF.Cos(door.Turn), 0F, MathF.Sin(door.Turn))), 0F, .001F);
            Vector3 doorstep = definition.Position + (outward * .75F);
            foreach ((Vector3 min, Vector3 max) in door.Upright())
                Assert.True(Vector3.Distance(doorstep, Vector3.Clamp(doorstep, min, max)) > .5F, $"{definition.Id} stands out over its doorstep.");
            // What the player looks at and runs into stays as deep as it is wide.
            Assert.Equal(view.ClosedBounds, view.Bounds);
            Assert.True(view.Bounds.Max.X - view.Bounds.Min.X >= definition.BoundsMax.Z - definition.BoundsMin.Z - .001F);
            Assert.True(view.Bounds.Max.Z - view.Bounds.Min.Z >= definition.BoundsMax.Z - definition.BoundsMin.Z - .001F);
        });
    }

    [Fact]
    public void A_dungeon_door_is_to_walkers_what_its_collider_is()
    {
        DaggerfallSiteProfile hold = Assembled(DaggerfallWorldProfileIds.Dungeon(PrivateersHold));
        Assert.NotEmpty(hold.Doors);
        Check([.. hold.Doors], hold, (definition, view, door) =>
        {
            Assert.Equal(view.ClosedBounds, (door.Min, door.Max));
            Assert.Equal(0F, door.Turn);
            // Its source model is a leaf, so it has no such depth to begin with.
            Vector3 size = definition.BoundsMax - definition.BoundsMin;
            Assert.True(MathF.Min(size.X, size.Z) < .4F, $"{definition.Id} is {size}.");
        });
    }

    private static void Check(DaggerfallRdbDoorDefinition[] definitions, DaggerfallSiteProfile site, Action<DaggerfallRdbDoorDefinition, DaggerfallDoorView, Door> check)
    {
        using EntityDirectory entities = new();
        using DaggerfallDoorRuntime runtime = new(entities, RandomMinimum.Create(), definitions, site.ProfileKey.LogicalId);
        IReadOnlyList<Door> all = new DaggerfallWalkDoors(() => runtime).All;
        Assert.Equal(definitions.Length, all.Count);
        foreach (DaggerfallRdbDoorDefinition definition in definitions)
        {
            DaggerfallDoorView view = runtime.Read(definition.Id);
            check(definition, view, all.Single(door => door.Key == view.Entity.Value));
        }
    }
}
