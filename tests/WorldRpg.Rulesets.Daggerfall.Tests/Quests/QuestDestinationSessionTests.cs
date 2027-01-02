using System.Numerics;
using System.Text.Json.Nodes;
using Rusty.Engine;
using Rusty.Engine.Entities;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A quest's person, foe and item queued for a place no pack publishes wait, across a save taken before the
/// player gets there, and appear at the place's quest markers when its assembled profile loads: a remote
/// building and a remote dungeon chosen from the catalog by the source Place rules, reached by ordinary travel
/// and entry, and a permanent main-quest place reached by quest teleport.
/// </summary>
public sealed class QuestDestinationSessionTests
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld(Definitions()));

    [Fact]
    public void Remote_building_realizes_its_queued_person_foe_and_item_when_entered_after_restore()
    {
        AssembledWorld world = Shared.Value;
        using AssembledWorldRun start = world.Start(PrivateersHold);
        DaggerfallQuestResourceBinding place = Begin(start, "remote-building");
        Assert.Equal(DaggerfallWorldProfileKind.Interior, place.PlaceSelection!.Kind);
        DaggerfallSiteId site = place.Places[0].Require();
        DaggerfallSiteBuildingId building = new(place.Building!.BlockX, place.Building.BlockY, place.Building.Index);
        DaggerfallWorldProfileKey exterior = DaggerfallWorldProfileIds.Exterior(site), interior = DaggerfallWorldProfileIds.Interior(site, building);

        using AssembledWorldRun run = world.Restore(start.Session.CaptureSave(), site, building);
        AssertPending(run);
        run.Travel(world.Definitions.Locations.Records.Single(record => record.Id == site));
        Assert.Equal(exterior, run.Session.Sites.ActiveProfile);
        run.Step();
        AssertPending(run);

        // In through the building's own door, which its block locks: the player picks it first.
        DaggerfallRdbDoorDefinition door = world.Profiles.Require(exterior).Doors.Single(candidate => candidate.ExteriorBuilding == building);
        run.Session.Sites.Projection.Doors.Unlock(door.Id, DaggerfallDoorOperationSource.Player);
        DaggerfallDoorView live = run.Session.Sites.Projection.Doors.Read(door.Id);
        Assert.False(live.IsLocked);
        run.Use(live.Pose.Translation, live.Entity);
        Assert.Equal(interior, run.Session.Sites.ActiveProfile);
        run.Step();
        AssertRealized(run, world.Profiles.Require(interior));
    }

    [Fact]
    public void Remote_dungeon_realizes_its_queued_person_foe_and_item_when_entered_after_restore()
    {
        AssembledWorld world = Shared.Value;
        using AssembledWorldRun start = world.Start(PrivateersHold);
        DaggerfallQuestResourceBinding place = Begin(start, "remote-dungeon");
        Assert.Equal(DaggerfallWorldProfileKind.Dungeon, place.PlaceSelection!.Kind);
        DaggerfallSiteId site = place.Places[0].Require();
        DaggerfallWorldProfileKey exterior = DaggerfallWorldProfileIds.Exterior(site), dungeon = DaggerfallWorldProfileIds.Dungeon(site);

        using AssembledWorldRun run = world.Restore(start.Session.CaptureSave(), site);
        AssertPending(run);
        run.Travel(world.Definitions.Locations.Records.Single(record => record.Id == site));
        Assert.Equal(exterior, run.Session.Sites.ActiveProfile);
        run.Step();
        AssertPending(run);

        // In through the location's source dungeon entrance.
        DaggerfallSitePortal entrance = world.Profiles.Require(exterior).Portals.First(portal => portal.DestinationLogicalProfile == dungeon.LogicalId);
        (DaggerfallSitePortal Portal, DurableIdentityReference _, EntityId Entity) live = run.Session.Sites.Projection.Portals.All.Single(value => value.Portal.Id == entrance.Id);
        run.Use(live.Portal, live.Entity);
        Assert.Equal(dungeon, run.Session.Sites.ActiveProfile);
        run.Step();
        AssertRealized(run, world.Profiles.Require(dungeon));
    }

    [Fact]
    public void Permanent_castle_is_reached_by_quest_teleport_and_realizes_its_queued_person_foe_and_item_after_restore()
    {
        AssembledWorld world = Shared.Value;
        using AssembledWorldRun start = world.Start(PrivateersHold);
        DaggerfallQuestResourceBinding place = Begin(start, "permanent");
        DaggerfallSiteId site = place.Places[0].Require();
        // Place _daggerfall_ permanent DaggerfallCastle2 (S0000008): the castle beneath the city of Daggerfall.
        Assert.Equal("Daggerfall", world.Definitions.Locations.Records.Single(record => record.Id == site).Name);
        Assert.Equal(DaggerfallWorldProfileKind.Dungeon, place.PlaceSelection!.Kind);
        DaggerfallWorldProfileKey dungeon = DaggerfallWorldProfileIds.Dungeon(site);

        using AssembledWorldRun run = world.Restore(start.Session.CaptureSave(), site);
        AssertPending(run);
        // The quest's teleport runs in the first admitted update and lands on the castle's first spawn marker;
        // the queued resources are realized as the castle loads.
        run.Step();
        Assert.Equal(dungeon, run.Session.Sites.ActiveProfile);
        DaggerfallSiteProfile castle = world.Profiles.Require(dungeon);
        // The first spawn marker of the castle's own block layout, which is not the first in the profile's grid order.
        DaggerfallSiteMarker first = DaggerfallQuestPlacements.SourceOrder(castle,
            world.Definitions.Locations.Records.Single(record => record.Id == site), DaggerfallSiteMarkerKind.QuestSpawn)[0];
        Assert.NotEqual(castle.QuestMarkers.First(marker => marker.Kind == DaggerfallSiteMarkerKind.QuestSpawn), first);
        Assert.Equal(first.Position, run.Session.State.PlayerControl.Position);
        run.Step();
        AssertRealized(run, castle);
    }

    /// <summary>Starts the quest, letting the source Place rules choose its destination, and queues its person, foe and item there.</summary>
    private static DaggerfallQuestResourceBinding Begin(AssembledWorldRun run, string quest)
    {
        var instance = run.Session.State.Quests.Start(new(quest, quest + ".txt", quest, DaggerfallQuestLifecycle.Active, null, [], []));
        foreach (string symbol in new[] { "enemy", "gift", "person" })
            run.Session.State.Quests.RequestPlacement(instance.InstanceId, "place-" + symbol, symbol, "destination");
        return instance.Resources.Single(resource => resource.Symbol == "destination").Binding;
    }

    private static void AssertPending(AssembledWorldRun run)
    {
        DaggerfallQuestInstanceSave quest = Assert.Single(run.Session.State.Quests.Capture().Instances);
        Assert.Equal(3, quest.Placements.Length);
        Assert.All(quest.Placements, placement => Assert.Null(placement.Applied));
    }

    /// <summary>
    /// Each queued resource stands at the place's quest marker, in the world owner its kind belongs to. The foe,
    /// queued first, chooses a spawn marker; the item and the person, given no marker index, join the marker the
    /// place already selected (GetSiteMarker).
    /// </summary>
    private static void AssertRealized(AssembledWorldRun run, DaggerfallSiteProfile profile)
    {
        DaggerfallQuestInstanceSave quest = Assert.Single(run.Session.State.Quests.Capture().Instances);
        Assert.All(quest.Placements, placement =>
        {
            Assert.Equal(profile.ProfileKey, placement.Applied!.Profile);
            Assert.Contains(profile.QuestMarkers, marker => marker.Id == placement.Applied.MarkerId);
        });
        DaggerfallSiteMarker At(string symbol) => profile.QuestMarkers.Single(marker => marker.Id == quest.Placements.Single(value => value.ResourceSymbol == symbol).Applied!.MarkerId);
        DaggerfallQuestResourceBinding Bound(string symbol) => quest.Resources.Single(resource => resource.Symbol == symbol).Binding;

        Assert.Equal(DaggerfallSiteMarkerKind.QuestSpawn, At("enemy").Kind);
        Assert.Equal(At("enemy"), At("gift"));
        Assert.Equal(At("enemy"), At("person"));

        Vector3 foeMarker = run.Session.Exterior.ProfileToLocal(At("enemy").Position).ToVector();
        Assert.True(run.Session.State.Actors.TryGet(Assert.Single(Bound("enemy").ActorIds), out var foe));
        Assert.True(Vector2.Distance(new(foe!.Position.X, foe.Position.Z), new(foeMarker.X, foeMarker.Z)) < 1e-3F);
        Assert.Equal("ground", run.Session.State.ItemInstances.RequireUnique(Assert.Single(Bound("gift").UniqueItemIds)).Owner.Scope);
        Assert.Equal(DaggerfallNpcPresence.Active, run.Session.State.Npcs.Require(Assert.Single(Bound("person").ActorIds)).Presence);
    }

    /// <summary>
    /// The shipped definitions with three quests, each holding a source Place declaration (a remote tavern from
    /// C0B00Y01, a remote dungeon from K0C00Y07, and Daggerfall's castle from S0000008, whose quest teleports the
    /// player there) and a source person, foe and item to place at it.
    /// </summary>
    private static DaggerfallDefinitions Definitions()
    {
        JsonArray root = TestPayload.QuestRecords();
        foreach ((string quest, string scope, string target, bool teleport) in new[]
        {
            ("remote-building", "remote", "tavern", false),
            ("remote-dungeon", "remote", "dungeon", false),
            ("permanent", "permanent", "DaggerfallCastle2", true),
        })
        {
            JsonArray parts =
            [
                new JsonObject { ["name"] = "destination", ["kind"] = "place", ["atFirst"] = true, ["shared"] = false, ["mayLack"] = false, ["canBeLost"] = false, ["on"] = new JsonArray(), ["sourceSpelling"] = "_destination_", ["target"] = target, ["placeScope"] = scope, ["sites"] = new JsonArray(target) },
                new JsonObject { ["name"] = "enemy", ["kind"] = "foe", ["atFirst"] = true, ["shared"] = false, ["mayLack"] = false, ["canBeLost"] = false, ["on"] = new JsonArray(), ["sourceSpelling"] = "_enemy_", ["target"] = "giant_rat", ["foe"] = new JsonObject { ["count"] = 1 } },
                new JsonObject { ["name"] = "gift", ["kind"] = "item", ["atFirst"] = true, ["shared"] = false, ["mayLack"] = false, ["canBeLost"] = false, ["on"] = new JsonArray(), ["sourceSpelling"] = "_gift_", ["target"] = "item", ["item"] = new JsonObject { ["artifact"] = false, ["class"] = 4, ["subclass"] = 3 } },
                new JsonObject { ["name"] = "person", ["kind"] = "person", ["atFirst"] = true, ["shared"] = false, ["mayLack"] = false, ["canBeLost"] = false, ["on"] = new JsonArray(), ["sourceSpelling"] = "_person_", ["person"] = new JsonObject { ["named"] = "Queen_Akorithi", ["gender"] = "Female", ["atHome"] = false } },
            ];
            JsonArray actions = teleport
                ? [new JsonObject { ["kind"] = "teleport-place", ["targets"] = new JsonArray("destination") }]
                : [];
            root.Add(new JsonObject
            {
                ["format"] = DaggerfallWorldsQuestDocument.CurrentFormat,
                ["name"] = quest, ["displayName"] = "", ["sourceFile"] = quest + ".txt",
                ["ends"] = new JsonArray("completed"), ["nothingEnd"] = "completed",
                ["parts"] = parts, ["limits"] = new JsonArray(),
                ["waits"] = new JsonArray(new JsonObject { ["name"] = "begin", ["atFirst"] = true, ["on"] = new JsonArray(), ["repeats"] = false, ["retriggers"] = false, ["when"] = new JsonArray(), ["actions"] = actions }),
                ["reminders"] = new JsonArray(), ["globals"] = new JsonArray(), ["messages"] = new JsonArray(),
            });
        }
        return TestPayload.WithQuests(root);
    }
}
