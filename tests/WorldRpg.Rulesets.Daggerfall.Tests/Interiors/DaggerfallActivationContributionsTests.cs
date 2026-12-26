using System.Numerics;
using Rusty.Engine.Entities;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The activation contribution owners built without the session, each over its own inputs: a door, a portal, a pile
/// and a body, with what they reach beyond themselves (the lock, the crossing, the loot windows) recorded.
/// </summary>
public sealed class DaggerfallActivationContributionsTests
{
    private static readonly DaggerfallRdbDoorId DoorId = new("S0000007.RDB", 1, 1, 3);

    [Fact]
    public void A_locked_door_is_reported_standing_picked_crouched_or_bashed_and_its_actions_follow_a_started_motion()
    {
        using EntityDirectory entities = new();
        using DaggerfallDoorRuntime doors = new(entities, RandomMinimum.Create(), [new DaggerfallRdbDoorDefinition(DoorId, new Vector3(2, 0, -4),
            Quaternion.Identity, new Vector3(-.5F, 0, -.1F), new Vector3(.5F, 2, .1F), DaggerfallDoorKind.Normal, StartingLockValue: 4)], "dungeon");
        List<DaggerfallRdbDoorId> triggered = [];
        List<DaggerfallDoorForce> forced = [];
        DaggerfallDoorActivationOwner owner = new(doors, triggered.Add,
            (_, force) => { forced.Add(force); return new(false, "The lock resists your pick."); },
            _ => null, (_, _) => null, _ => null, _ => null, _ => "A hard lock.", _ => { }, _ => false);
        DaggerfallActivationTarget target = Assert.Single(owner.DoorTargets());
        Assert.Equal(DaggerfallActivationTargetKind.Door, target.Kind);
        Assert.Null(target.Label);

        // The prompt says how hard the lock looks, as Information did, and that crouching picks it.
        Assert.Equal(new DaggerfallUsePrompt("Locked:", "A hard lock. Crouch to pick the lock."), owner.PromptAction(new(false, target)));
        Assert.Equal(new DaggerfallUsePrompt("Pick the lock of", "A hard lock."), owner.PromptAction(new(true, target)));
        // Standing, use only reports the lock and spends no pick.
        Assert.Equal(new DaggerfallActivationOutcome(false, "The door is locked."), owner.ActivateDoor(new(false, target)));
        Assert.Empty(forced);
        Assert.Equal(new DaggerfallActivationOutcome(false, "The lock resists your pick."), owner.ActivateDoor(new(true, target)));
        Assert.Equal([DaggerfallDoorForce.Pick], forced);
        Assert.Equal(new DaggerfallActivationOutcome(false, "The lock resists your pick."), owner.BashDoor(target));
        Assert.Equal([DaggerfallDoorForce.Pick, DaggerfallDoorForce.Bash], forced);
        Assert.Empty(triggered);

        DaggerfallRdbDoorId openId = DoorId with { ModelIndex = 4 };
        using EntityDirectory openEntities = new();
        using DaggerfallDoorRuntime open = new(openEntities, RandomMinimum.Create(), [new DaggerfallRdbDoorDefinition(openId, new Vector3(2, 0, -4),
            Quaternion.Identity, new Vector3(-.5F, 0, -.1F), new Vector3(.5F, 2, .1F), DaggerfallDoorKind.Normal)], "dungeon");
        DaggerfallDoorActivationOwner unlocked = new(open, triggered.Add, (_, _) => throw new InvalidOperationException("Nothing is forced."),
            _ => null, (_, _) => null, _ => null, _ => null, _ => "No lock.", _ => { }, _ => false);
        DaggerfallActivationTarget door = Assert.Single(unlocked.DoorTargets());
        // Crouched, use on a door with no lock to pick does the ordinary thing.
        Assert.Equal(new DaggerfallUsePrompt("Open"), unlocked.PromptAction(new(false, door)));
        Assert.Equal(new DaggerfallUsePrompt("Open"), unlocked.PromptAction(new(true, door)));
        Assert.Equal(new DaggerfallActivationOutcome(true, "The door begins to open."), unlocked.ActivateDoor(new(true, door)));
        Assert.Equal([openId], triggered);
    }

    [Fact]
    public void A_portal_passes_through_the_crossing_standing_or_crouched()
    {
        using EntityDirectory entities = new();
        DaggerfallWorldProfileKey here = new(new DaggerfallSiteId(1, 2), DaggerfallWorldProfileKind.Dungeon, "dungeon");
        DaggerfallSitePortal exit = new("exit", new WorldPoint(4f, 0f, 4f), 1.5f, "outside");
        using DaggerfallSitePortalRuntime portals = new(entities, here, [exit]);
        DaggerfallWorldProfileKey outside = new(new DaggerfallSiteId(1, 2), DaggerfallWorldProfileKind.Exterior, "outside");
        List<(DaggerfallWorldProfileKey, DaggerfallSitePortal)> crossed = [];
        bool passes = true;
        DaggerfallPortalActivationOwner owner = new(portals, logical => logical == "outside" ? outside : throw new InvalidOperationException($"No profile '{logical}'."),
            (destination, portal) => { crossed.Add((destination, portal)); return passes; });
        DaggerfallActivationTarget target = Assert.Single(owner.PortalTargets());
        Assert.Equal("entrance", target.Label);

        Assert.Equal(new DaggerfallActivationOutcome(true, "You pass through the entrance."), owner.ActivatePortal(new(false, target)));
        Assert.Equal(new DaggerfallActivationOutcome(true, "You pass through the entrance."), owner.ActivatePortal(new(true, target)));
        Assert.Equal([(outside, exit), (outside, exit)], crossed);
        passes = false;
        Assert.Equal(new DaggerfallActivationOutcome(false, "The entrance cannot be used."), owner.ActivatePortal(new(false, target)));
    }

    [Fact]
    public void A_pile_and_a_body_open_through_their_loot_window_standing_or_crouched()
    {
        DaggerfallWorldProfileKey here = new(new DaggerfallSiteId(1, 2), DaggerfallWorldProfileKind.Dungeon, "dungeon");
        DaggerfallGroundContainer pile = new(here, 7, new EntityId(70), new WorldPoint(1f, 0f, 1f));
        List<long> opened = [];
        DaggerfallGroundActivationOwner ground = new(() => [pile], container => container.Position,
            id => { opened.Add(id); return new(true, "Dropped items."); });
        DaggerfallActivationTarget heap = Assert.Single(ground.ContainerTargets());
        Assert.Equal(Vector3.UnitY, heap.SurfaceNormal);
        Assert.Equal(new DaggerfallActivationOutcome(true, "Dropped items."), ground.ActivateContainer(new(false, heap)));
        Assert.Equal(new DaggerfallActivationOutcome(true, "Dropped items."), ground.ActivateContainer(new(true, heap)));
        Assert.Equal([7L, 7L], opened);

        using SocietyStage stage = new();
        long body = stage.Civilian();
        DaggerfallCorpseActivationOwner corpses = new(() => [body], id => $"body {id}", stage.Actors,
            actor => actor.Position, id => { opened.Add(id); return new(false, "Nothing to take."); });
        DaggerfallActivationTarget remains = Assert.Single(corpses.CorpseTargets());
        Assert.Equal(DaggerfallActivationTargetKind.Corpse, remains.Kind);
        // The prompt names whose remains they are, as Information did.
        Assert.Equal($"the remains of body {body}", remains.Label);
        Assert.Equal(new DaggerfallActivationOutcome(false, "Nothing to take."), corpses.ActivateCorpse(new(false, remains)));
        Assert.Equal([7L, 7L, body], opened);
    }

    [Fact]
    public void A_body_or_a_person_with_no_known_sprite_is_sighted_where_it_stands()
    {
        using SocietyStage stage = new();
        long person = stage.Civilian();
        DaggerfallActivationSight sight = new(() => CombatCollaborators.Profile.Value, stage.Npcs, stage.Actors, stage.ActorDefinitions);
        ActorState actor = stage.Actors.Get(person);
        Assert.Equal(actor.Position, sight.Corpse(actor));
        Assert.Null(sight.PersonHeight(424242));
    }
}
