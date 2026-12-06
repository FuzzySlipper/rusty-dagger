using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>
/// A pack of melee walkers pursuing one target over the real Engine, taking turns in its melee circle (#11470). On open
/// ground four close in and strike while the rest stand on the waiting ring outside the circle, facing the fight, and
/// keep pace when it moves. In a corridor one fights and the rest line up behind it, none squeezing past the target.
/// </summary>
public sealed class MeleeCirclePackTests
{
    private const ulong Grid = 2;
    private const double Reach = 1.5;
    private const float Body = .4f, TargetBody = .25f;
    private static readonly MeleeCircleTuning Tuning = new(Slots: 4, Gap: .1f, WaitMargin: .5f, Approach: 2f, KeepPace: .75f, PatienceSeconds: 4f);

    /// <summary>Where the circle's ring stands and where its waiting ring does, for these bodies.</summary>
    private const float Ring = 1.35f, Waiting = Ring + 2 * Body + .1f + .5f;

    [Fact]
    public void On_open_ground_four_strike_and_the_rest_wait_outside_the_circle_facing_it_and_keep_pace_without_jostling()
    {
        Run(corridor: false, pack =>
        {
            pack.Steps(360);
            Settled(pack, out ActorState[] holders, out ActorState[] waiters);
            Assert.Equal(4, holders.Length);
            Assert.Equal(pack.Walkers.Length - 4, waiters.Length);
            foreach (ActorState holder in holders)
                Assert.True(pack.Distance(holder) <= Reach + .05f, $"Holder {holder.DurableId} stands {pack.Distance(holder):0.00} m off, beyond its reach: {pack.Describe()}");
            foreach (ActorState waiter in waiters)
            {
                Assert.True(pack.Distance(waiter) >= Ring + Body - .05f, $"Waiter {waiter.DurableId} stands {pack.Distance(waiter):0.00} m off, inside the circle.");
                Assert.True(pack.Facing(waiter) > .9f, $"Waiter {waiter.DurableId} does not face the fight.");
            }
            // Standing, no one shuffles: a second's steps move no waiter.
            Vector3[] before = [.. waiters.Select(waiter => waiter.Position.ToVector())];
            pack.Steps(60);
            for (int index = 0; index < waiters.Length; index++)
                Assert.True(Vector3.Distance(before[index], waiters[index].Position.ToVector()) < .01f, $"Waiter {waiters[index].DurableId} shuffled while it waited.");
            Assert.All(pack.Walkers, walker => Assert.True(pack.Reversals[walker] <= 4, $"Walker {walker.DurableId} turned back {pack.Reversals[walker]} times."));

            // The fight moves off 3 m: the waiters keep pace, still outside the circle.
            for (int step = 0; step < 180; step++)
            {
                pack.Target += new Vector3(-3f / 180f, 0, 0);
                pack.Steps(1);
            }
            pack.Steps(180);
            Settled(pack, out _, out waiters);
            foreach (ActorState waiter in waiters)
                Assert.True(pack.Distance(waiter) >= Ring + Body - .05f && pack.Distance(waiter) <= Waiting + Tuning.KeepPace + .3f,
                    $"Waiter {waiter.DurableId} stands {pack.Distance(waiter):0.00} m off after the fight moved, not on the waiting ring.");
        });
    }

    [Fact]
    public void In_a_corridor_one_strikes_and_the_rest_line_up_behind_it_none_squeezing_past_the_target()
    {
        Run(corridor: true, pack =>
        {
            pack.Steps(480);
            Settled(pack, out ActorState[] holders, out ActorState[] waiters);
            Assert.Single(holders);
            Assert.All(pack.Walkers, walker => Assert.True(walker.Position.X > pack.Target.X,
                $"Walker {walker.DurableId} got past the target to {walker.Position}."));
            foreach (ActorState waiter in waiters)
                Assert.True(pack.Distance(waiter) >= Ring + Body - .05f, $"Waiter {waiter.DurableId} stands {pack.Distance(waiter):0.00} m off, inside the circle.");
        });
    }

    /// <summary>Who holds a slot and who waits, every walker being one or the other once the pack has closed in.</summary>
    private static void Settled(Pack pack, out ActorState[] holders, out ActorState[] waiters)
    {
        holders = [.. pack.Walkers.Where(walker => pack.Circle.Holds(walker.DurableId, 1))];
        waiters = [.. pack.Walkers.Where(walker => pack.Last[walker] == PursuitState.Wait)];
        Assert.True(pack.Walkers.Length == holders.Length + waiters.Length, $"Not every walker holds a slot or waits: {pack.Describe()}");
    }

    private sealed class Pack(PursuitCoordinator<TestFact> pursuit, MeleeCircle circle, ActorState[] walkers)
    {
        internal ActorState[] Walkers { get; } = walkers;
        internal MeleeCircle Circle { get; } = circle;
        internal Vector3 Target { get; set; }
        internal Dictionary<ActorState, PursuitState> Last { get; } = [];
        internal Dictionary<ActorState, int> Reversals { get; } = walkers.ToDictionary(walker => walker, _ => 0);
        private readonly Dictionary<ActorState, PursuitMemoryComponent> _memories = walkers.ToDictionary(walker => walker, _ => new PursuitMemoryComponent());
        private readonly Dictionary<ActorState, Vector3> _going = [];
        private ulong _step;

        internal void Steps(int count)
        {
            for (int index = 0; index < count; index++)
            {
                _step++;
                foreach (ActorState walker in Walkers)
                {
                    Vector3 before = walker.Position.ToVector();
                    Last[walker] = pursuit.Update(walker, _memories[walker], new PursuitTarget(1, WorldPoint.From(Target)), new PursuitTuning(64, -1, 4, 8192),
                        new PursuitPerceptionOptions(0, 64), 1, _step, 1f / 60f, new FactBuffer<TestFact>(), new PursuitPolicy(EmitTargetLost: false) { MeleeSlot = true }).Current;
                    Vector3 moved = (walker.Position.ToVector() - before) with { Y = 0 };
                    if (moved.Length() < .002f) continue;
                    // Past the first two seconds, in which the pack closes in, a walker that turns back on its way is jostling.
                    if (_step > 120 && _going.TryGetValue(walker, out Vector3 going) && Vector3.Dot(Vector3.Normalize(moved), going) < -.5f) Reversals[walker]++;
                    _going[walker] = Vector3.Normalize(moved);
                }
            }
        }

        internal string Describe() => string.Join("; ", Walkers.Select(walker =>
            $"{walker.DurableId} {Last[walker]}{(Circle.Holds(walker.DurableId, 1) ? " holds" : "")} at ({walker.Position.X:0.00},{walker.Position.Z:0.00}) {Distance(walker):0.00} m"));

        internal float Distance(ActorState walker) => new Vector2(walker.Position.X - Target.X, walker.Position.Z - Target.Z).Length();

        internal float Facing(ActorState walker)
        {
            Vector3 toward = (Target - walker.Position.ToVector()) with { Y = 0 };
            return Vector3.Dot(ActorHeading.Forward(walker.HeadingYawRadians), Vector3.Normalize(toward));
        }
    }

    /// <summary>
    /// Eight walkers 6 to 9 m east of a target at the origin on a floor 40 m square, its grid derived from its collision;
    /// with <paramref name="corridor"/>, walls along x at z ±0.8 make a corridor 1.6 m wide from end to end, room for
    /// one body abreast at the target.
    /// </summary>
    private static void Run(bool corridor, Action<Pack> test)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, new SpatialTuning(.5d, 8, 8, 1, new CharacterControllerTuning()));
            List<Vector3> vertices = [new(-20, 0, -20), new(-20, 0, 20), new(20, 0, 20), new(20, 0, -20)];
            List<Triangle> triangles = [new(0, 1, 2), new(0, 2, 3)];
            if (corridor)
            {
                Box(vertices, triangles, new(-15, 0, -1.2f), new(15, 3, -.8f));
                Box(vertices, triangles, new(-15, 0, .8f), new(15, 3, 1.2f));
            }
            _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(system.Session,
                new[] { new StaticMeshAsset(1, 0, (uint)vertices.Count, 0, (uint)triangles.Count) }, vertices.ToArray(), triangles.ToArray(),
                new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
            _ = engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(system.Session,
                new Vector3(-14, -2, -14), new Vector3(14, 4, 14),
                engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = Grid, CellSize = .25, Character = system.CurrentController }));
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), Living(), "health");
            ActorState[] walkers = [.. Enumerable.Range(0, 8).Select(index => actors.CreateActor(100 + index, new EntityTypeId("test"), Living(),
                new ActorPose(new WorldPoint(6f + index / 2 * 1f, 0, corridor ? (index % 2 - .5f) * .5f : (index % 2 - .5f) * 2.5f), 0), "health"))];
            ActorNavigationCoordinator navigation = new(engine.Spatial, system.Session, actors.Store, system.CurrentController,
                _ => CharacterStepEnvironment.Empty, () => [Grid], crowd: () => actors.All, bodyRadius: _ => Body);
            MeleeCircle circle = new(Tuning, (target, place, radius) =>
                navigation.Reaches(target.Feet, place, radius, actors.Entities.Resolve(ActorsState.Identity(target.Id))));
            PursuitCoordinator<TestFact> pursuit = new(engine.Perception, system, navigation, new Reaching(Reach),
                circle: circle, bodyRadius: id => id == 1 ? TargetBody : Body);
            test(new Pack(pursuit, circle, walkers) { Target = Vector3.Zero });
        });
    }

    private sealed record TestFact : IWorldRpgFact;

    /// <summary>Every walker's strike reaches <paramref name="reach"/> and is always ready.</summary>
    private sealed class Reaching(double reach) : IAttackCapabilities<TestFact>
    {
        public double? ReachOf(long actorId) => reach;
        public bool IsReady(long actorId, ulong generation, ulong step) => true;
        public void TryPlayerMelee(PlayerControlState player, LookReceipt look, ulong generation, ulong step, double delta, FactBuffer<TestFact> facts) { }
        public bool TryBeginEnemyAttack(long attacker, long target, ulong generation, ulong step, double delta, FactBuffer<TestFact> facts, string? action = null) => true;
        public void InterruptPendingAttack(long attacker, ulong generation) { }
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
