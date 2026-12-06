using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>
/// Walkers on a grid over the real Engine keep their bodies apart (#11461): a pack chasing one point closes in around
/// it, each body clear of the others, without jostling back and forth, and a pack queues through a doorway only one
/// fits through at a time rather than stalling in it.
/// </summary>
public sealed class WalkerSeparationTests
{
    private const ulong Grid = 2;

    /// <summary>How near the goal a walker stops to strike, as a foe does within its reach.</summary>
    private const float Reach = 1.5f;

    [Fact]
    public void A_pack_chasing_one_point_closes_in_around_it_each_body_clear_of_the_others_without_jostling()
    {
        Run(doorway: false, (navigation, walkers, room, _) =>
        {
            Vector3 goal = new(0, 0, -6);
            Vector3[] last = walkers.Select(walker => walker.Position.ToVector()).ToArray();
            Vector3?[] going = new Vector3?[walkers.Length];
            int[] reversals = new int[walkers.Length];
            float closest = float.MaxValue;
            for (int step = 0; step < 600; step++)
            {
                foreach (ActorState walker in walkers)
                    if (Planar(walker.Position.ToVector() - goal) > Reach)
                        navigation.Evaluate(walker, new ActorNavigationRequest(WorldPoint.From(goal), .05f, 4096, StepSeconds: 1f / 60f));
                for (int index = 0; index < walkers.Length; index++)
                {
                    Vector3 at = walkers[index].Position.ToVector(), moved = (at - last[index]) with { Y = 0 };
                    last[index] = at;
                    if (moved.Length() < .001f) continue;
                    // Past the first second, in which the pack eases out of the knot it started in, a walker that turns
                    // back on the way it was going is jostling.
                    if (step > 60 && going[index] is { } before && Vector3.Dot(Vector3.Normalize(moved), before) < 0f) reversals[index]++;
                    going[index] = Vector3.Normalize(moved);
                }
                if (step > 60) closest = MathF.Min(closest, Closest(walkers, room));
            }
            foreach (ActorState walker in walkers)
                Assert.True(Planar(walker.Position.ToVector() - goal) <= Reach + room,
                    $"Walker {walker.DurableId} stopped at {walker.Position}, outside the ring about the goal; room {room}, all at {string.Join(" ", walkers.Select(w => $"({w.Position.X:0.00},{w.Position.Z:0.00})"))}.");
            Assert.True(closest >= -.05f, $"Two bodies came {-closest:0.###} m into each other's room.");
            Assert.True(reversals.Max() <= 3, $"A walker turned back on its way {reversals.Max()} times: [{string.Join(", ", reversals)}].");
        });
    }

    [Fact]
    public void A_pack_queues_through_a_doorway_one_body_wide_and_every_walker_comes_through()
    {
        Run(doorway: true, (navigation, walkers, room, _) =>
        {
            Vector3 goal = new(0, 0, -8);
            int[] through = Enumerable.Repeat(-1, walkers.Length).ToArray();
            float closest = float.MaxValue;
            for (int step = 0; step < 900 && through.Contains(-1); step++)
            {
                for (int index = 0; index < walkers.Length; index++)
                {
                    Vector3 before = walkers[index].Position.ToVector();
                    if (Planar(before - goal) > Reach)
                        navigation.Evaluate(walkers[index], new ActorNavigationRequest(WorldPoint.From(goal), .05f, 4096, StepSeconds: 1f / 60f));
                    Vector3 after = walkers[index].Position.ToVector();
                    if (before.Z > 0f && after.Z <= 0f)
                        Assert.True(MathF.Abs(after.X) < DoorHalfWidth, $"Walker {walkers[index].DurableId} crossed the wall at {after}, not in the doorway.");
                    if (through[index] < 0 && after.Z < -1f) through[index] = step;
                }
                if (step > 60) closest = MathF.Min(closest, Closest(walkers, room));
            }
            Assert.DoesNotContain(-1, through);
            Assert.True(closest >= -.05f, $"Two bodies came {-closest:0.###} m into each other's room.");
        });
    }

    [Fact]
    public void A_pack_held_at_a_shut_door_never_stands_in_its_refused_cells_and_comes_through_once_it_opens()
    {
        Run(doorway: false, (navigation, walkers, room, floor) =>
        {
            // A shut door the width of the floor: the grid refuses its cells, though no collision stands there.
            Vector3 goal = new(0, 0, -8);
            HashSet<PlanarNavCell> shut = [];
            for (float x = -11.9f; x <= 11.9f; x += .25f)
                for (float z = -.4f; z <= .4f; z += .2f)
                    if (floor.Stand(new(x, 0, z)) is { Outcome: NavigationPathOutcome.Reached } here && !here.Path.IsEmpty) shut.Add(here.Path.Span[0]);
            floor.Spatial.ReplaceNavigationTraversal(new NavigationTraversalReplaceRequest(floor.Session,
                shut.Select(cell => new NavigationTraversalCell(cell, Allowed: false, TraversalCost: 1)).ToArray(), Grid));
            float closest = float.MaxValue;
            for (int step = 0; step < 600; step++)
            {
                foreach (ActorState walker in walkers)
                {
                    navigation.Evaluate(walker, new ActorNavigationRequest(WorldPoint.From(goal), .05f, 4096, StepSeconds: 1f / 60f));
                    Assert.True(floor.Stand(walker.Position.ToVector()).Outcome == NavigationPathOutcome.Reached,
                        $"Walker {walker.DurableId} stands at {walker.Position}, in a cell the shut door refuses, at step {step}.");
                }
                if (step > 60) closest = MathF.Min(closest, Closest(walkers, room));
            }
            Assert.All(walkers, walker => Assert.True(walker.Position.Z > 0f, $"Walker {walker.DurableId} came through the shut door to {walker.Position}."));
            Assert.True(closest >= -.05f, $"Two bodies came {-closest:0.###} m into each other's room at the shut door.");

            floor.Spatial.ClearNavigationTraversal(new NavigationTraversalClearRequest(floor.Session, Grid));
            for (int step = 0; step < 900 && walkers.Any(walker => walker.Position.Z > -1f); step++)
                foreach (ActorState walker in walkers)
                    if (Planar(walker.Position.ToVector() - goal) > Reach)
                        navigation.Evaluate(walker, new ActorNavigationRequest(WorldPoint.From(goal), .05f, 4096, StepSeconds: 1f / 60f));
            Assert.All(walkers, walker => Assert.True(walker.Position.Z < -1f, $"Walker {walker.DurableId} stayed at {walker.Position} once the door opened."));
        });
    }

    /// <summary>The floor's Engine: where the grid lets a walker stand, and its traversal overlay.</summary>
    private sealed record Floor(ISpatialService Spatial, SpatialSession Session)
    {
        internal NavigationStepResult Stand(Vector3 point) =>
            Spatial.EvaluateNavigationStep(new NavigationStepRequest(Session, point, point, 1f, 1, Grid));
    }

    private const float DoorHalfWidth = .7f, BodyRadius = .4f;

    /// <summary>How far the nearest two walkers stand outside each other's room: negative when they stand inside it.</summary>
    private static float Closest(ActorState[] walkers, float room)
    {
        float closest = float.MaxValue;
        for (int first = 0; first < walkers.Length; first++)
            for (int second = first + 1; second < walkers.Length; second++)
                closest = MathF.Min(closest, Planar(walkers[first].Position.ToVector() - walkers[second].Position.ToVector()) - room);
        return closest;
    }

    private static float Planar(Vector3 way) => new Vector2(way.X, way.Z).Length();

    /// <summary>
    /// Six walkers knotted together at z 6 (each within the others' bodies) on a floor 40 m square, its grid derived
    /// from its collision, and with <paramref name="doorway"/> a wall across z 0 with one gap 1.4 m wide. Each body
    /// reaches <see cref="BodyRadius"/> about its feet, wider than the capsule it walks in, as an authored body is; each
    /// walker's room is both bodies' radii, and the step leaves a tenth of a metre on top of that.
    /// </summary>
    private static void Run(bool doorway, Action<ActorNavigationCoordinator, ActorState[], float, Floor> test)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, new SpatialTuning(.5d, 8, 8, 1, new CharacterControllerTuning()));
            List<Vector3> vertices = [new(-20, 0, -20), new(-20, 0, 20), new(20, 0, 20), new(20, 0, -20)];
            List<Triangle> triangles = [new(0, 1, 2), new(0, 2, 3)];
            if (doorway)
            {
                Box(vertices, triangles, new(-12, 0, -.2f), new(-DoorHalfWidth, 3, .2f));
                Box(vertices, triangles, new(DoorHalfWidth, 0, -.2f), new(12, 3, .2f));
            }
            _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(system.Session,
                new[] { new StaticMeshAsset(1, 0, (uint)vertices.Count, 0, (uint)triangles.Count) }, vertices.ToArray(), triangles.ToArray(),
                new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
            _ = engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(system.Session,
                new Vector3(-12, -2, -12), new Vector3(12, 4, 12),
                engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Grid, CellSize = .5, Character = system.CurrentController }));
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), new StatsComponent(), "health");
            ActorState[] walkers = Enumerable.Range(0, 6).Select(index => actors.CreateActor(100 + index, new EntityTypeId("test"), Living(),
                new ActorPose(new WorldPoint(-.3f + index % 3 * .3f, 0, 6 + index / 3 * .3f), 0), "health")).ToArray();
            ActorNavigationCoordinator navigation = new(engine.Spatial, system.Session, actors.Store, system.CurrentController,
                _ => CharacterStepEnvironment.Empty, () => [Grid], crowd: () => actors.All, bodyRadius: _ => BodyRadius);
            test(navigation, walkers, BodyRadius * 2f, new Floor(engine.Spatial, system.Session));
        });
    }

    private static StatsComponent Living()
    {
        Stat maximum = new(100);
        StatsComponent stats = new();
        stats.AddStat(StatId.Parse("health-maximum"), maximum);
        stats.AddTrack(TrackId.Parse("health"), new Track(maximum, 100));
        return stats;
    }

    /// <summary>A closed box from <paramref name="min"/> to <paramref name="max"/>: its sides and its roof.</summary>
    private static void Box(List<Vector3> vertices, List<Triangle> triangles, Vector3 min, Vector3 max)
    {
        uint b = (uint)vertices.Count;
        vertices.AddRange([
            new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)]);
        uint[][] faces = [[0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7], [0, 1, 5], [0, 5, 4], [3, 7, 6], [3, 6, 2], [0, 4, 7], [0, 7, 3], [1, 2, 6], [1, 6, 5]];
        foreach (uint[] face in faces) triangles.Add(new(b + face[0], b + face[1], b + face[2]));
    }
}
