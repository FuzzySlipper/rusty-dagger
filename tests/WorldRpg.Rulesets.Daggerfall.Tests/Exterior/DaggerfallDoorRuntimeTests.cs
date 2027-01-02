using System.Numerics;
using System.Reflection;
using Rusty.Engine;
using Rusty.Engine.Entities;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallDoorRuntimeTests
{
    [Fact]
    public void Rebasing_an_opening_door_retains_its_shifted_anchor_through_close()
    {
        using EntityDirectory store = new();
        using EntityDirectory controlStore = new();
        using DaggerfallDoorRuntime doors = new(store, Random(1), [Door()], "shifted");
        using DaggerfallDoorRuntime control = new(controlStore, Random(1), [Door()], "control");
        DaggerfallRdbDoorId id = Door().Id;
        doors.Open(id, DaggerfallDoorOperationSource.Player);
        control.Open(id, DaggerfallDoorOperationSource.Player);
        doors.Advance(.5);
        control.Advance(.5);
        Vector3 delta = new(-1000, -2, 40);
        doors.Rebase(delta);
        Assert.Equal(control.Read(id).Pose.Translation + delta, doors.Read(id).Pose.Translation);
        doors.Advance(1);
        control.Advance(1);
        Assert.Equal(control.Read(id).Pose.Translation + delta, doors.Read(id).Pose.Translation);
        Assert.Equal(control.Read(id).Pose.Rotation, doors.Read(id).Pose.Rotation);
        doors.Close(id, DaggerfallDoorOperationSource.Player);
        control.Close(id, DaggerfallDoorOperationSource.Player);
        doors.Advance(1.5);
        control.Advance(1.5);
        Assert.Equal(control.Read(id).Pose.Translation + delta, doors.Read(id).Pose.Translation);
        Assert.Equal(DaggerfallDoorMotion.Closed, doors.Read(id).Motion);
    }

    [Fact]
    public void Linked_action_flags_mutate_the_persistent_door_owner_in_graph_order()
    {
        using EntityDirectory store = new();
        using DaggerfallDoorRuntime doors = new(store, Random(1), [Door(startingLock: 4)], "test");
        DaggerfallRdbDoorId id = Door().Id;
        string sourceId = DaggerfallDungeonActionGraph.DoorSourceId(id);
        DaggerfallDungeonActionDefinition[] actions =
        [
            Action("lock", 1, DaggerfallDungeonActionFlag.LockDoor, sourceId),
            Action("unlock", 2, DaggerfallDungeonActionFlag.UnlockDoor, sourceId),
            Action("open", 3, DaggerfallDungeonActionFlag.OpenDoor, sourceId),
            Action("close", 4, DaggerfallDungeonActionFlag.CloseDoor, sourceId),
        ];
        DaggerfallDungeonActionGraph graph = new("site", actions,
            new DaggerfallVariableStore(new Dictionary<string, int>()).Write,
            executeFamilyAction: action => DaggerfallDungeonDoorActions.Execute(action, doors));

        Assert.Equal(DaggerfallDungeonActionOutcome.Applied, graph.Trigger("unlock", DaggerfallDungeonActionEvent.Direct).Executions.Single().Outcome);
        Assert.Equal(0, doors.Read(id).LockValue);
        Assert.Equal(DaggerfallDungeonActionOutcome.Applied, graph.Trigger("lock", DaggerfallDungeonActionEvent.Direct).Executions.Single().Outcome);
        Assert.Equal(16, doors.Read(id).LockValue);
        Assert.Equal(DaggerfallDungeonActionOutcome.Applied, graph.Trigger("open", DaggerfallDungeonActionEvent.Direct).Executions.Single().Outcome);
        Assert.Equal(DaggerfallDoorMotion.Opening, doors.Read(id).Motion);
        Assert.Equal(0, doors.Read(id).LockValue);
        doors.Advance(1.5d);
        Assert.Equal(DaggerfallDungeonActionOutcome.Applied, graph.Trigger("close", DaggerfallDungeonActionEvent.Direct).Executions.Single().Outcome);
        DaggerfallDoorSave saved = Assert.Single(doors.Capture());
        Assert.Equal(DaggerfallDoorMotion.Closing, saved.Motion);
        Assert.Equal(4, saved.LockValue);

        using EntityDirectory restoredStore = new();
        using DaggerfallDoorRuntime restoredDoors = new(restoredStore, Random(1), [Door(startingLock: 4)], "test", [saved]);
        Assert.Equal(saved, Assert.Single(restoredDoors.Capture()));
    }

    [Fact]
    public void Linked_door_action_rejects_missing_or_special_lock_target()
    {
        using EntityDirectory store = new();
        DaggerfallRdbDoorDefinition special = Door() with { Kind = DaggerfallDoorKind.Special };
        using DaggerfallDoorRuntime doors = new(store, Random(1), [special], "test");
        string sourceId = DaggerfallDungeonActionGraph.DoorSourceId(special.Id);
        DaggerfallDungeonActionExecution missing = DaggerfallDungeonDoorActions.Execute(
            Action("missing", 1, DaggerfallDungeonActionFlag.OpenDoor, "door/missing-rdb/0/0/0"), doors)!;
        DaggerfallDungeonActionExecution rejected = DaggerfallDungeonDoorActions.Execute(
            Action("lock", 2, DaggerfallDungeonActionFlag.LockDoor, sourceId), doors)!;
        Assert.Equal(DaggerfallDungeonActionOutcome.MissingTarget, missing.Outcome);
        Assert.Equal(DaggerfallDungeonActionOutcome.RejectedOperation, rejected.Outcome);
        Assert.Equal(0, doors.Read(special.Id).LockValue);
    }

    private static DaggerfallDungeonActionDefinition Action(string id, int offset, DaggerfallDungeonActionFlag flag, string doorId)
        => new(id, offset, (uint)DaggerfallDungeonTriggerFlag.Direct, (byte)flag, 0, 0, 0, 0, null, doorId);

    [Fact]
    public void Lock_open_conflicts_and_motion_keep_collision_and_pose_on_one_projection()
    {
        using EntityDirectory store = new();
        using DaggerfallDoorRuntime doors = new(store, Random(1), [Door(startingLock: 4)], "test");
        DaggerfallRdbDoorId id = Door().Id;

        Assert.Equal(DaggerfallDoorOperationResult.Locked, doors.Open(id, DaggerfallDoorOperationSource.Player));
        Assert.Equal(DaggerfallDoorOperationResult.Started, doors.Open(id, DaggerfallDoorOperationSource.DungeonAction));
        DaggerfallDoorView started = doors.Read(id);
        Assert.Equal(0, started.LockValue);
        Assert.Equal(DaggerfallDoorMotion.Opening, started.Motion);
        Assert.False(started.CollisionEnabled);
        Assert.Single(doors.CharacterEnvironment().Obstacles.Span.ToArray(), obstacle => !obstacle.CollisionEnabled);

        doors.Advance(.75d);
        DaggerfallDoorView moving = doors.Read(id);
        Assert.Equal(.5F, moving.Progress);
        Assert.NotEqual(started.Pose.Rotation, moving.Pose.Rotation);
        Assert.False(moving.CollisionEnabled);
        Assert.Equal(DaggerfallDoorOperationResult.AlreadyOpen, doors.Open(id, DaggerfallDoorOperationSource.Player));

        doors.Advance(.75d);
        Assert.Equal(DaggerfallDoorMotion.Open, doors.Read(id).Motion);
        Assert.Equal(DaggerfallDoorOperationResult.Started, doors.Close(id, DaggerfallDoorOperationSource.DungeonAction));
        Assert.Equal(4, doors.Read(id).LockValue);
        doors.Advance(1.5d);
        DaggerfallDoorView closed = doors.Read(id);
        Assert.Equal(DaggerfallDoorMotion.Closed, closed.Motion);
        Assert.True(closed.CollisionEnabled);
        Assert.True(doors.CharacterEnvironment().Obstacles.Span[0].CollisionEnabled);
    }

    [Fact]
    public void Reload_mid_motion_and_unload_after_bash_preserve_the_same_normalized_door_state()
    {
        DaggerfallRdbDoorId id = Door().Id;
        DaggerfallDoorSave[] saved;
        using (EntityDirectory originalStore = new())
        using (DaggerfallDoorRuntime original = new(originalStore, Random(1), [Door()], "test"))
        {
            Assert.Equal(DaggerfallDoorOperationResult.Started, original.Open(id, DaggerfallDoorOperationSource.Player));
            original.Advance(.75d);
            saved = original.Capture();
        }

        using (EntityDirectory restoredStore = new())
        using (DaggerfallDoorRuntime restored = new(restoredStore, Random(1), [Door()], "test", saved))
        {
            DaggerfallDoorView moving = restored.Read(id);
            Assert.Equal(DaggerfallDoorMotion.Opening, moving.Motion);
            Assert.Equal(.5F, moving.Progress);
            Assert.False(moving.CollisionEnabled);
            restored.Advance(.75d);
            Assert.Equal(DaggerfallDoorMotion.Open, restored.Read(id).Motion);
        }

        using (EntityDirectory bashedStore = new())
        using (DaggerfallDoorRuntime bashed = new(bashedStore, Random(1), [Door()], "test"))
        {
            Assert.Equal(DaggerfallDoorOperationResult.Started, bashed.Bash(id));
            DaggerfallDoorSave afterBash = Assert.Single(bashed.Capture());
            Assert.Equal(DaggerfallDoorMotion.Opening, afterBash.Motion);
            Assert.Equal(0, afterBash.LockValue);
            Assert.Equal(1UL, afterBash.BashAttempts);
        }
    }

    [Fact]
    public void Special_doors_refuse_player_spell_and_bash_but_accept_linked_actions()
    {
        using EntityDirectory store = new();
        DaggerfallRdbDoorDefinition special = Door() with { Kind = DaggerfallDoorKind.Special };
        using DaggerfallDoorRuntime doors = new(store, Random(1), [special], "test");

        Assert.Equal(DaggerfallDoorOperationResult.SpecialDoor, doors.Open(special.Id, DaggerfallDoorOperationSource.Player));
        Assert.Equal(DaggerfallDoorOperationResult.SpecialDoor, doors.Open(special.Id, DaggerfallDoorOperationSource.Spell));
        Assert.Equal(DaggerfallDoorOperationResult.SpecialDoor, doors.Bash(special.Id));
        Assert.Equal(DaggerfallDoorOperationResult.Started, doors.Open(special.Id, DaggerfallDoorOperationSource.DungeonAction));
        doors.Advance(1.5d);
        Assert.Equal(DaggerfallDoorMotion.Open, doors.Read(special.Id).Motion);
        Assert.Equal(DaggerfallDoorOperationResult.Started, doors.Close(special.Id, DaggerfallDoorOperationSource.DungeonAction));
    }

    [Fact]
    public void Exterior_surface_drives_canonical_lockpick_retry_and_bash_callers()
    {
        DaggerfallRdbDoorDefinition definition = Door(startingLock: 4) with
        {
            LockSurface = DaggerfallLockInteractionSurface.Exterior,
        };
        DaggerfallRdbDoorId id = definition.Id;
        using EntityDirectory store = new();
        using DaggerfallDoorRuntime doors = new(store, Random(10), [definition], "exterior");

        DaggerfallLockInteractionSurface surface = doors.InteractionSurface(id);
        DaggerfallLockInteractionDecision failed = DaggerfallLockInteractionPolicy.EvaluateLockpick(
            doors.Read(id), surface, playerLevel: 1, lockpickingSkill: 30, previousFailedSkill: null, roll: 10);
        Assert.Equal(DaggerfallLockInteractionSurface.Exterior, failed.Surface);
        Assert.Equal(10, failed.Chance);
        Assert.Equal(DaggerfallLockInteractionStatus.Failed, failed.Status);
        Assert.True(failed.RecordsSkillUse);
        Assert.True(failed.EmitsNoise);
        Assert.True(failed.ReportsBreakingAndEntering);
        Assert.Equal(DaggerfallDoorOperationResult.LockpickFailed, doors.ApplyLockInteraction(id, failed));

        DaggerfallLockInteractionDecision duplicate = DaggerfallLockInteractionPolicy.EvaluateLockpick(
            doors.Read(id), surface, playerLevel: 1, lockpickingSkill: 30,
            previousFailedSkill: doors.FailedLockpickingSkill(id), roll: null);
        Assert.Equal(DaggerfallLockInteractionStatus.DuplicateAttempt, duplicate.Status);
        Assert.False(duplicate.RecordsSkillUse);
        Assert.False(duplicate.EmitsNoise);

        DaggerfallRdbDoorDefinition successDefinition = definition with { Id = definition.Id with { ModelIndex = 5 } };
        using EntityDirectory successStore = new();
        using DaggerfallDoorRuntime successDoors = new(successStore, Random(9), [successDefinition], "exterior");
        DaggerfallLockInteractionDecision success = DaggerfallLockInteractionPolicy.EvaluateLockpick(
            successDoors.Read(successDefinition.Id), successDoors.InteractionSurface(successDefinition.Id),
            playerLevel: 1, lockpickingSkill: 30, previousFailedSkill: null, roll: 9);
        Assert.Equal(DaggerfallLockInteractionStatus.Applied, success.Status);
        Assert.True(success.RecordsSkillUse);
        Assert.Equal(DaggerfallDoorOperationResult.Started, successDoors.ApplyLockInteraction(successDefinition.Id, success));
        Assert.Equal(0, successDoors.Read(successDefinition.Id).LockValue);

        DaggerfallLockInteractionDecision alreadyUnlocked = DaggerfallLockInteractionPolicy.EvaluateLockpick(
            RuntimeView(definition with { StartingLockValue = 0 }, lockValue: 0), surface,
            playerLevel: 1, lockpickingSkill: 30, previousFailedSkill: null, roll: null);
        Assert.Equal(DaggerfallLockInteractionStatus.AlreadyUnlocked, alreadyUnlocked.Status);
        Assert.False(alreadyUnlocked.RecordsSkillUse);

        DaggerfallRdbDoorDefinition specialDefinition = definition with { Kind = DaggerfallDoorKind.Special, StartingLockValue = 0 };
        DaggerfallLockInteractionDecision specialLockpick = DaggerfallLockInteractionPolicy.EvaluateLockpick(
            RuntimeView(specialDefinition, lockValue: 0), specialDefinition.LockSurface,
            playerLevel: 1, lockpickingSkill: 30, previousFailedSkill: null, roll: null);
        DaggerfallLockInteractionDecision specialBash = DaggerfallLockInteractionPolicy.EvaluateBash(
            RuntimeView(specialDefinition, lockValue: 0), specialDefinition.LockSurface,
            strength: 50, toolForce: 0, roll: null);
        Assert.Equal(DaggerfallLockInteractionStatus.SpecialDoor, specialLockpick.Status);
        Assert.Equal(DaggerfallLockInteractionStatus.SpecialDoor, specialBash.Status);

        DaggerfallRdbDoorDefinition bashDefinition = definition with { Id = definition.Id with { ModelIndex = 4 } };
        using EntityDirectory bashStore = new();
        using DaggerfallDoorRuntime bashDoors = new(bashStore, Random(21), [bashDefinition], "exterior");
        DaggerfallDoorOperationResult bash = bashDoors.Bash(bashDefinition.Id, strength: 50, toolForce: 0, out DaggerfallLockInteractionDecision bashDecision);
        Assert.Equal(DaggerfallDoorOperationResult.Started, bash);
        Assert.Equal(DaggerfallLockInteractionSurface.Exterior, bashDecision.Surface);
        Assert.Equal(21, bashDecision.Chance);
        Assert.Equal(21, bashDecision.Roll);
        Assert.True(bashDecision.EmitsNoise);
        Assert.True(bashDecision.ReportsBreakingAndEntering);
    }

    [Fact]
    public void Exterior_open_keeps_the_level_gate_for_skeleton_key_and_survives_reload()
    {
        DaggerfallRdbDoorDefinition definition = Door(startingLock: 4) with
        {
            LockSurface = DaggerfallLockInteractionSurface.Exterior,
        };
        DaggerfallRdbDoorId id = definition.Id;
        DaggerfallDoorSave[] saved;
        using (EntityDirectory store = new())
        using (DaggerfallDoorRuntime doors = new(store, Random(1), [definition], "exterior"))
        {
            Assert.Equal(DaggerfallDoorOperationResult.Locked, doors.OpenByMagic(id, actorLevel: 3, skeletonKey: true));
            Assert.Equal(4, doors.Read(id).LockValue);
            Assert.Equal(DaggerfallDoorOperationResult.Started, doors.OpenByMagic(id, actorLevel: 4, skeletonKey: true));
            Assert.Equal(0, doors.Read(id).LockValue);
            saved = doors.Capture();
        }

        using EntityDirectory restoredStore = new();
        using DaggerfallDoorRuntime restored = new(restoredStore, Random(1), [definition], "exterior", saved);
        Assert.Equal(saved, restored.Capture());
        Assert.Equal(DaggerfallDoorMotion.Opening, restored.Read(id).Motion);
    }

    [Fact]
    public void Lockpick_mutation_retains_failed_skill_until_a_later_success_and_save_reload()
    {
        DaggerfallRdbDoorId id = Door(startingLock: 4).Id;
        DaggerfallLockInteractionDecision failed = DaggerfallLockInteractionPolicy.EvaluateLockpick(
            RuntimeView(Door(startingLock: 4), lockValue: 4),
            DaggerfallLockInteractionSurface.Interior,
            playerLevel: 5,
            lockpickingSkill: 30,
            previousFailedSkill: null,
            roll: 36);

        using EntityDirectory store = new();
        using DaggerfallDoorRuntime doors = new(store, Random(1), [Door(startingLock: 4)], "test");
        Assert.Equal(DaggerfallDoorOperationResult.LockpickFailed, doors.ApplyLockInteraction(id, failed));
        Assert.Equal(30, doors.FailedLockpickingSkill(id));
        DaggerfallDoorSave saved = Assert.Single(doors.Capture());
        Assert.Equal(30, saved.FailedLockpickingSkill);

        DaggerfallDoorView current = doors.Read(id);
        DaggerfallLockInteractionDecision success = DaggerfallLockInteractionPolicy.EvaluateLockpick(
            current,
            DaggerfallLockInteractionSurface.Interior,
            playerLevel: 5,
            lockpickingSkill: 31,
            previousFailedSkill: doors.FailedLockpickingSkill(id),
            roll: 36);
        Assert.Equal(DaggerfallDoorOperationResult.Started, doors.ApplyLockInteraction(id, success));
        Assert.Equal(0, doors.Read(id).LockValue);
        Assert.Null(doors.FailedLockpickingSkill(id));
        Assert.Equal(DaggerfallDoorMotion.Opening, doors.Read(id).Motion);

        using EntityDirectory restoredStore = new();
        using DaggerfallDoorRuntime restored = new(restoredStore, Random(1), [Door(startingLock: 4)], "test", [saved]);
        Assert.Equal(30, restored.FailedLockpickingSkill(id));
    }

    [Fact]
    public void A_door_s_obstacle_follows_it_opening_closing_and_rebasing()
    {
        using EntityDirectory store = new();
        DaggerfallRdbDoorDefinition other = Door() with { Id = new DaggerfallRdbDoorId("S0000007.RDB", 1, 1, 4), Position = new Vector3(9, 0, -4) };
        using DaggerfallDoorRuntime doors = new(store, Random(1), [Door(), other], "obstacles");
        DaggerfallRdbDoorId id = Door().Id;
        CharacterObstacle Obstacle(DaggerfallRdbDoorId door) =>
            Assert.Single(doors.CharacterEnvironment().Obstacles.ToArray(), obstacle => obstacle.Entity == doors.Read(door).Entity.Value);

        Assert.All(doors.CharacterEnvironment().Obstacles.ToArray(), obstacle => Assert.True(obstacle.CollisionEnabled));
        doors.Open(id, DaggerfallDoorOperationSource.Player);
        Assert.False(Obstacle(id).CollisionEnabled);
        Assert.True(Obstacle(other.Id).CollisionEnabled);
        doors.Advance(.5);
        Assert.Equal(doors.Read(id).Pose.Rotation, Obstacle(id).Transform.Rotation);
        doors.Advance(2);
        doors.Close(id, DaggerfallDoorOperationSource.Player);
        doors.Advance(2);
        Assert.True(Obstacle(id).CollisionEnabled);
        doors.Rebase(new Vector3(10, 0, 0));
        Assert.Equal(Door().Position + new Vector3(10, 0, 0), Obstacle(id).Transform.Translation);
    }

    [Fact]
    public void Near_keeps_the_doors_within_reach_across_the_ground_in_source_order()
    {
        using EntityDirectory store = new();
        DaggerfallRdbDoorDefinition far = Door() with { Id = new DaggerfallRdbDoorId("S0000007.RDB", 1, 1, 4), Position = new Vector3(40, 0, -4) };
        DaggerfallRdbDoorDefinition above = Door() with { Id = new DaggerfallRdbDoorId("S0000007.RDB", 1, 1, 2), Position = new Vector3(2, 30, -3) };
        using DaggerfallDoorRuntime doors = new(store, Random(1), [far, Door(), above], "near");

        Assert.Equal([above.Id, Door().Id, far.Id], doors.All.Select(door => door.Id));
        Assert.Equal([above.Id, Door().Id], doors.Near(new WorldPoint(2, 0, -4), 2).Select(door => door.Id));
        Assert.Empty(doors.Near(new WorldPoint(20, 0, -4), 2));
    }

    [Fact]
    public void A_door_is_ajar_from_its_first_moment_opening_until_it_has_shut()
    {
        using EntityDirectory store = new();
        using DaggerfallDoorRuntime doors = new(store, Random(1), [Door()], "test");
        DaggerfallRdbDoorId id = Door().Id;
        Assert.Empty(doors.Ajar);
        doors.Open(id, DaggerfallDoorOperationSource.Player);
        Assert.Equal((id, 0F), Assert.Single(doors.Ajar));
        doors.Advance(1.5);
        Assert.Equal((id, 1F), Assert.Single(doors.Ajar));
        doors.Close(id, DaggerfallDoorOperationSource.Player);
        doors.Advance(.75);
        Assert.Equal((id, .5F), Assert.Single(doors.Ajar));
        doors.Advance(.75);
        Assert.Empty(doors.Ajar);
    }

    [Fact]
    public void An_enemy_opens_a_door_from_anywhere_along_its_leaf()
    {
        using EntityDirectory store = new();
        using DaggerfallDoorRuntime doors = new(store, Random(1), [Door()], "test");
        DaggerfallDoorView door = doors.Read(Door().Id);
        (Vector3 min, Vector3 max) = door.ClosedBounds;
        Vector3 hinge = door.Pose.Translation;
        // The corner of the leaf that is farthest from its hinge, and a place a little short of an enemy's reach beyond it.
        Vector3 edge = new(MathF.Abs(min.X - hinge.X) > MathF.Abs(max.X - hinge.X) ? min.X : max.X, hinge.Y,
            MathF.Abs(min.Z - hinge.Z) > MathF.Abs(max.Z - hinge.Z) ? min.Z : max.Z);
        Vector3 beyond = Vector3.Normalize((edge - hinge) with { Y = 0F });
        Assert.True(Vector3.Distance(edge + beyond * 1.7F, hinge) > 1.75F);
        Assert.False(doors.TryOpenForEnemy(WorldPoint.From(edge + beyond * 1.8F)));
        Assert.Equal(DaggerfallDoorMotion.Closed, doors.Read(door.Id).Motion);
        Assert.True(doors.TryOpenForEnemy(WorldPoint.From(edge + beyond * 1.7F)));
        Assert.Equal(DaggerfallDoorMotion.Opening, doors.Read(door.Id).Motion);
    }

    [Fact]
    public void A_45_degree_shut_door_uses_turned_leaf_and_segmented_obstacles_under_one_entity()
    {
        using EntityDirectory store = new();
        DaggerfallRdbDoorDefinition angled = new(
            new DaggerfallRdbDoorId("S0000999.RDB", 0, 0, 45),
            new Vector3(10F, 0F, -10F),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, 3F * MathF.PI / 4F), // 135 degrees
            new Vector3(-.6F, 0F, -.075F),
            new Vector3(.6F, 2.2F, .075F),
            DaggerfallDoorKind.Normal);
        DaggerfallRdbDoorDefinition straight = Door();
        using DaggerfallDoorRuntime doors = new(store, Random(1), [angled, straight], "angled");

        DaggerfallDoorView view = doors.Read(angled.Id);
        DaggerfallDoorView straightView = doors.Read(straight.Id);
        // Straight door keeps 1 exact box; 45-degree door carries its real turn and segments cleanly under one entity.
        CharacterObstacle[] straightObstacles = doors.CharacterEnvironment().Obstacles.ToArray().Where(o => o.Entity == straightView.Entity.Value).ToArray();
        CharacterObstacle[] angledObstacles = doors.CharacterEnvironment().Obstacles.ToArray().Where(o => o.Entity == view.Entity.Value).ToArray();
        Assert.Single(straightObstacles);
        Assert.True(angledObstacles.Length >= 6, $"Expected segmented leaf boxes for 45-degree door, got {angledObstacles.Length}.");
        Assert.All(angledObstacles, obstacle => Assert.True(obstacle.CollisionEnabled));
        Assert.Equal(angledObstacles.Length, doors.ShutOccluders().ToArray().Count(c => c.Entity == view.Entity.Value));

        // WalkDoors hands the real turn to Rusty Worlds' walking.
        DaggerfallWalkDoors walkDoors = new(() => doors);
        RustyWorlds.Walking.Door walkLeaf = Assert.Single(walkDoors.All, d => d.Key == view.Entity.Value);
        Assert.True(walkLeaf.Shut);
        Assert.InRange(MathF.Abs(MathF.IEEERemainder(walkLeaf.Turn, MathF.PI / 2F)), .7F, .85F);

        // The empty air corner of the old upright AABB (+0.35, -0.35 perpendicular to a 135-deg leaf whose along-axis is (-0.707, -0.707))
        // is clear of every segment, while the leaf centre itself is inside at least one segment.
        Vector3 centre = new(10F, 1F, -10F);
        Vector3 airCorner = new(10.35F, 1F, -10.35F);
        Assert.Contains(angledObstacles, o => Inside(o, centre));
        Assert.DoesNotContain(angledObstacles, o => Inside(o, airCorner));

        static bool Inside(CharacterObstacle o, Vector3 p)
        {
            Vector3 min = o.Transform.Translation + o.BoundsMin, max = o.Transform.Translation + o.BoundsMax;
            return p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y && p.Z >= min.Z && p.Z <= max.Z;
        }
    }

    [Fact]
    public void An_open_dungeon_door_leaf_is_solid_when_open_non_solid_while_swinging_and_street_doors_stay_triggers()
    {
        using EntityDirectory store = new();
        DaggerfallRdbDoorDefinition dungeon = Door();
        DaggerfallRdbDoorDefinition street = new(
            new DaggerfallRdbDoorId("CUSTAA00.RMB", 0, 0, 7),
            new Vector3(12F, 0F, -4F),
            Quaternion.Identity,
            new Vector3(-.5F, 0F, -.1F),
            new Vector3(.5F, 2F, .1F),
            DaggerfallDoorKind.Normal)
        {
            LockSurface = DaggerfallLockInteractionSurface.Exterior,
            ExteriorBuilding = new WorldRpg.Rulesets.Daggerfall.Content.DaggerfallSiteBuildingId(0, 0, 1),
        };
        using DaggerfallDoorRuntime doors = new(store, Random(1), [dungeon, street], "open-leaves");
        DaggerfallOpenDoorLeaves openLeaves = new(() => doors);

        Assert.Equal(0, openLeaves.OpenCount);
        Assert.True(doors.Read(dungeon.Id).CollisionEnabled);
        Assert.True(doors.Read(street.Id).CollisionEnabled);

        // Opening: swinging doors stay non-solid so nobody is trapped mid-swing, and are omitted from sight occluders.
        doors.Open(dungeon.Id, DaggerfallDoorOperationSource.Player);
        doors.Open(street.Id, DaggerfallDoorOperationSource.Player);
        Assert.False(doors.Read(dungeon.Id).CollisionEnabled);
        Assert.False(doors.Read(street.Id).CollisionEnabled);
        Assert.Equal(0, openLeaves.OpenCount);
        Assert.Empty(doors.ShutOccluders().ToArray());

        // Fully open: dungeon leaf becomes solid (reported to DaggerfallOpenDoorLeaves and sight occluders at its open pose);
        // street door remains an open trigger excluded from both.
        doors.Advance(2.0);
        Assert.Equal(DaggerfallDoorMotion.Open, doors.Read(dungeon.Id).Motion);
        Assert.Equal(DaggerfallDoorMotion.Open, doors.Read(street.Id).Motion);
        Assert.True(doors.Read(dungeon.Id).CollisionEnabled);
        Assert.False(doors.Read(street.Id).CollisionEnabled);
        Assert.Equal(1, openLeaves.OpenCount);
        SpatialEntityCollider openOccluder = Assert.Single(doors.ShutOccluders().ToArray());
        Assert.Equal(doors.Read(dungeon.Id).Entity.Value, openOccluder.Entity);

        // Closing: becomes non-solid while swinging, then solid again when shut.
        doors.Close(dungeon.Id, DaggerfallDoorOperationSource.Player);
        Assert.False(doors.Read(dungeon.Id).CollisionEnabled);
        Assert.Equal(0, openLeaves.OpenCount);
        Assert.Empty(doors.ShutOccluders().ToArray());
        doors.Advance(2.0);
        Assert.True(doors.Read(dungeon.Id).CollisionEnabled);
        Assert.Equal(0, openLeaves.OpenCount);
        Assert.Contains(doors.ShutOccluders().ToArray(), c => c.Entity == doors.Read(dungeon.Id).Entity.Value);
    }

    private static DaggerfallRdbDoorDefinition Door(int startingLock = 0) => new(
        new DaggerfallRdbDoorId("S0000007.RDB", 1, 1, 3), new Vector3(2, 0, -4), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2F),
        new Vector3(-.5F, 0, -.1F), new Vector3(.5F, 2, .1F), DaggerfallDoorKind.Normal, startingLock);

    private static DaggerfallDoorView RuntimeView(DaggerfallRdbDoorDefinition definition, int lockValue) => new(
        definition.Id,
        new EntityId(1),
        new Transform(definition.Position, Quaternion.Identity, Vector3.One),
        DaggerfallDoorMotion.Closed,
        0F,
        lockValue,
        true,
        definition.Kind);

    private static IRandomService Random(int value)
    {
        IRandomService service = DispatchProxy.Create<IRandomService, RandomProxy>();
        ((RandomProxy)(object)service).Value = value;
        return service;
    }

    private class RandomProxy : DispatchProxy
    {
        internal int Value { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name == nameof(IRandomService.DrawKeyed)
            ? new KeyedRngReceipt(Value)
            : throw new NotSupportedException(method?.Name);
    }
}
