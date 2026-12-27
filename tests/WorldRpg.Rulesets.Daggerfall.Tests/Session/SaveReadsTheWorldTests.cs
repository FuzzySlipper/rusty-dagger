using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using Xunit.Abstractions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A save reads the neighbouring towns where they stand. What it writes is what letting each of them go first and saving
/// after would write, and the game goes on as it would have without it.
/// </summary>
public sealed class SaveReadsTheWorldTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());
    private static DaggerfallSiteRecord City(AssembledWorld world) =>
        world.Nearby(record => record.Kind == DaggerfallSiteKind.TownCity && record.Exterior is not null);

    [Theory]
    [InlineData(11)]
    [InlineData(23)]
    public void In_a_town_by_day_and_by_night(int hour)
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = City(world);
        using AssembledWorldRun run = world.Start(city.Id);
        run.Travel(city);
        run.AdvanceToHour(hour);
        run.Walk(40);
        Same(run, neighbours: true);
    }

    [Fact]
    public void On_the_road_beside_a_town()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = City(world);
        HashSet<(int, int)> taken = [.. world.Definitions.Locations.Records.Select(record => (record.MapPixelX, record.MapPixelY))];
        (int x, int y) = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Select(by => (city.MapPixelX + by.Item1, city.MapPixelY + by.Item2)).First(pixel => !taken.Contains(pixel));
        using AssembledWorldRun run = world.Start(city.Id);
        run.Enter(x, y);
        run.Walk(40);
        Assert.Null(run.Session.Exterior.LocationAtPlayer());
        Same(run, neighbours: true);
    }

    [Fact]
    public void With_a_neighbour_the_player_has_changed()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = City(world);
        using AssembledWorldRun run = world.Start(city.Id);
        run.Travel(city);
        run.AdvanceToHour(11);
        run.Walk(10);
        DaggerfallSession session = run.Session;
        long[] people = [.. session.State.Actors.All.Where(actor => !actor.IsDefeated
                && session.State.Npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc) && npc!.Profile is { } at && session.Exterior.HoldsResidentLocation(at))
            .Select(actor => actor.DurableId).Order()];
        output.WriteLine($"{people.Length} people stand in the neighbours.");
        Assert.True(people.Length >= 4);

        // One is dead, one is hurt and robbed, one is under a spell, one is roused against the player.
        Assert.True(session.Commands<IDeveloperActorCommands>().Kill(people[0].ToString(CultureInfo.InvariantCulture)).Succeeded);
        run.Step();
        Assert.True(session.Corpses.ContainsKey(people[0]));
        Assert.True(session.State.Actors.Get(people[0]).IsDefeated);
        Track health = session.State.Actors.Get(people[1]).Stats.GetTrack(TrackId.Parse("health"));
        health.SetCurrent(health.Current - 1, clamp: true);
        DaggerfallItemDefinition gold = world.Definitions.RequireItem(new("gold-piece"));
        InventoryStackId coins = InventoryStackId.Parse("test.neighbour.gold");
        session.State.ActorInventories.InventoryFor(people[1])!.Grant(new InventoryGrant(new InventoryItemId(gold.Id.Value), coins, 40));
        session.State.ItemInstances.RegisterDefaultStack(DaggerfallItemOwner.Actor(people[1]),
            new InventoryStack(coins, ItemDefinitionId.Parse(gold.Id.Value), 40), gold);
        DaggerfallSpellEffectDefinition fortify = new("fortify", 9, 0, 10, 0, 1, 0, 0, 1, 12, 12, 0, 0, 1);
        Assert.Equal(DaggerfallEffectAdmissionOutcome.Started, session.State.Effects.Start(new("neighbour-fortify", DaggerfallFortifyEffects.Key(0), "fortify",
            DaggerfallActorIdentity.PlayerEntityId, people[2], "fortify", "Magic", null, 1, 10,
            JsonSerializer.SerializeToElement(new DaggerfallCastEffectState(fortify, 1, 12, 100), DaggerfallMagicJson.Default.DaggerfallCastEffectState))));
        session.State.Actors.Get(people[3]).Actor.Get<DaggerfallEnemyPerceptionMemory>().SetForcedHostile(true);
        // And the player leaves something on the ground.
        session.PublishInitial();
        InventoryStack carried = session.State.Inventory.Read().Stacks[0];
        run.Submit(new { action = "inventory-drop", revision = run.Scripted!.PublishedNested("inventory", "revision"), item = $"stack:{carried.Id.Value}", amount = 1 });
        run.Step();

        DaggerfallSavePayload saved = Same(run, neighbours: true);
        foreach (long changed in people.Take(4)) Assert.Contains(saved.ActorLedger, entry => entry.DurableId == changed);
        Assert.Contains(saved.GroundContainers, pile => pile.TreasurePlacement is null && pile.PropertyPlacement is null);
        // Each is written once: as a neighbour's, never among the active site's own.
        Assert.DoesNotContain(saved.Corpses, corpse => corpse.ActorId == people[0]);
        Assert.DoesNotContain(saved.ActorInventories, inventory => people.Take(4).Contains(inventory.EntityId));
        Assert.DoesNotContain(saved.ActiveEffects, effect => effect.TargetId == people[2]);
    }

    [Fact]
    public void With_doors_opened_and_broken_in_a_neighbour()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = City(world);
        using AssembledWorldRun run = world.Start(city.Id);
        run.Travel(city);
        run.AdvanceToHour(11);
        DaggerfallDoorRuntime doors = NeighboursDoors(run.Session).First(held => held.All.Count(door => door.Kind == DaggerfallDoorKind.Normal) >= 3);
        DaggerfallRdbDoorId[] ids = [.. doors.All.Where(door => door.Kind == DaggerfallDoorKind.Normal).Take(3).Select(door => door.Id)];
        foreach (DaggerfallRdbDoorId id in ids)
        {
            _ = doors.Unlock(id, DaggerfallDoorOperationSource.Player);
            if (id != ids[0]) Assert.Equal(DaggerfallDoorOperationResult.Started, doors.Lock(id, DaggerfallDoorOperationSource.Player, 1));
        }
        // One is opened, one is beaten in, and one has kept a lockpick out.
        Assert.Equal(DaggerfallDoorOperationResult.Started, doors.Open(ids[0], DaggerfallDoorOperationSource.Player));
        Assert.Equal(DaggerfallDoorOperationResult.Started, doors.Bash(ids[1], strength: 100, toolForce: 100, out _));
        doors.SetFailedLockpickingSkill(ids[2], 12);
        run.Step();
        DaggerfallDoorSave[] changed = [.. doors.Capture().Where(door => ids.Any(id => id.SourceKey == door.SourceKey && id.ModelIndex == door.ModelIndex && id.BlockX == door.BlockX && id.BlockZ == door.BlockZ))];
        Assert.Contains(changed, door => door.BashAttempts > 0);
        Assert.Contains(changed, door => door.FailedLockpickingSkill == 12);
        Assert.Contains(changed, door => door is { BashAttempts: 0, FailedLockpickingSkill: null } && door.Motion != DaggerfallDoorMotion.Closed);

        DaggerfallSavePayload saved = Same(run, neighbours: true);

        DaggerfallDoorSave[] written = [.. saved.SiteDeltas.SelectMany(site => site.Doors)];
        Assert.All(changed, door => Assert.Contains(door, written));
    }

    /// <summary>The doors of the towns standing beside the active one, which only the exterior itself reaches.</summary>
    private static IEnumerable<DaggerfallDoorRuntime> NeighboursDoors(DaggerfallSession session)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Collections.IDictionary residents = (System.Collections.IDictionary)typeof(DaggerfallExteriorWorld).GetField("_residentExteriorLocations", hidden)!.GetValue(session.Exterior)!;
        return residents.Values.Cast<object>().Select(resident => ((DaggerfallSiteProjection)resident.GetType().GetProperty("Projection", hidden)!.GetValue(resident)!).Doors);
    }

    [Fact]
    public void In_a_dungeon_with_a_door_opened()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord site = world.Nearby(record => record.Kind is DaggerfallSiteKind.DungeonLabyrinth or DaggerfallSiteKind.DungeonKeep or DaggerfallSiteKind.DungeonRuin
            && record.Exterior is not null && record.DungeonBlocks.Count != 0
            && world.Profiles.Require(DaggerfallWorldProfileIds.Exterior(record.Id)).Portals.Count != 0);
        using AssembledWorldRun run = world.Start(site.Id);
        run.Travel(site);
        string dungeon = DaggerfallWorldProfileIds.Dungeon(site.Id).LogicalId;
        (DaggerfallSitePortal Portal, DurableIdentityReference _, EntityId Entity) door =
            run.Session.Sites.Projection.Portals.All.First(value => value.Portal.DestinationLogicalProfile == dungeon);
        run.Use(door.Portal, door.Entity);
        run.Walk(20);
        Assert.Equal(DaggerfallWorldProfileKind.Dungeon, run.Session.Sites.ActiveProfile.Kind);
        if (run.Session.Sites.Projection.Inputs.Doors.FirstOrDefault(candidate => candidate.StartingLockValue == 0) is { } shut)
            run.Session.Sites.Projection.Doors.Open(shut.Id, DaggerfallDoorOperationSource.Player);
        run.Step();
        Same(run, neighbours: false);
    }

    [Fact]
    public void In_a_house()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = City(world);
        DaggerfallWorldProfileKey house = city.Exterior!.Buildings.Keys.Select(building => DaggerfallWorldProfileIds.Interior(city.Id, building)).First(world.Profiles.Contains);
        DaggerfallSiteBuildingId inside = city.Exterior.Buildings.Keys.First(building => DaggerfallWorldProfileIds.Interior(city.Id, building) == house);
        using AssembledWorldRun run = world.Start(city.Id, inside);
        run.Travel(city);
        run.AdvanceToHour(11);
        Assert.True(run.Session.TryTransitionTo(house));
        run.Step();
        Assert.Equal(DaggerfallWorldProfileKind.Interior, run.Session.Sites.ActiveProfile.Kind);
        Same(run, neighbours: false);
    }

    /// <summary>Two games alike but for one that saves over and over go on alike.</summary>
    [Fact]
    public void The_game_goes_on_as_it_would_have_without_the_save()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord city = City(world);
        string[] ends = [.. new[] { false, true }.Select(saves =>
        {
            using AssembledWorldRun run = world.Start(city.Id);
            run.Travel(city);
            run.Session.AdvanceElapsedTime(3600);
            for (int step = 0; step < 90; step++)
            {
                run.Step();
                if (saves && step % 15 == 0) _ = run.Session.CaptureSave();
            }
            return Text(run) + "\n" + string.Join('\n', run.Session.State.Actors.All.OrderBy(actor => actor.DurableId)
                .Select(actor => $"{actor.DurableId} {actor.Position} {actor.HeadingYawRadians} {actor.IsDefeated}"));
        })];
        Alike(ends[0], ends[1]);
    }

    private DaggerfallSavePayload Same(AssembledWorldRun run, bool neighbours)
    {
        Assert.Equal(neighbours, run.Session.Exterior.ResidentLocationKeys.Count > 0);
        string read = Text(run);
        Alike(read, Text(run));
        run.Session.Exterior.RetireResidentExteriorLocations(capture: true);
        Assert.Empty(run.Session.Exterior.ResidentLocationKeys);
        Alike(Text(run), read);
        output.WriteLine($"{read.Length} characters.");
        return DaggerfallSavePayload.Read(new(DaggerfallRuleset.Identity, Encoding.UTF8.GetBytes(read)));
    }

    private static string Text(AssembledWorldRun run) => Encoding.UTF8.GetString(run.Session.CaptureSave().Bytes.Span);

    private static void Alike(string expected, string actual)
    {
        if (expected == actual) return;
        int at = expected.Zip(actual).TakeWhile(pair => pair.First == pair.Second).Count();
        string Near(string text) => text[Math.Max(0, at - 250)..Math.Min(text.Length, at + 250)];
        Assert.Fail($"The saves part at {at} of {expected.Length} and {actual.Length}:\n{Near(expected)}\n---\n{Near(actual)}");
    }
}
