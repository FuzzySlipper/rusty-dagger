using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The ways through Charing's gates, over the real Engine. By day the leaves stood open and the player walked out between
/// them, and nobody could follow: the town's own grid ended at each gatehouse (#12895).
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class CityGateWaysEngineTests
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    [Fact]
    public void Someone_follows_out_by_the_west_gate_while_it_is_open_and_nobody_gets_through_once_it_is_shut()
    {
        using Town town = new();
        Assert.Equal(4, town.Gates.Count);
        DaggerfallCityGateDefinition west = town.Gates.MinBy(gate => gate.Pose.Translation.X)!;
        town.StandAt(west, outward: 9F);
        Assert.All(town.Gates, gate => Assert.Equal(NavigationPathOutcome.Reached, town.Way(gate)));
        long follower = town.Spawn("orc", west, outward: -10F);
        Assert.InRange(town.Follow(follower, west, to: 8F, seconds: 15), 7F, 9F);
        Assert.InRange(town.Follow(follower, west, to: -10F, seconds: 15), -11F, -9F);

        town.ToHour(23);
        Assert.All(town.Gates, gate => Assert.NotEqual(NavigationPathOutcome.Reached, town.Way(gate)));
        Assert.InRange(town.Follow(follower, west, to: 8F, seconds: 15), -11F, 0F);

        town.ToHour(12);
        Assert.All(town.Gates, gate => Assert.Equal(NavigationPathOutcome.Reached, town.Way(gate)));
        Assert.InRange(town.Follow(follower, west, to: 8F, seconds: 15), 7F, 9F);
    }

    /// <summary>The gate shuts at once, on whoever is in it: they walk on to the side they stand on, and one in the leaves themselves comes out on either.</summary>
    [Theory]
    [InlineData(-3F)]
    [InlineData(0F)]
    [InlineData(3F)]
    [InlineData(3.6F)]
    [InlineData(-3.6F)]
    public void Someone_a_gate_shuts_on_walks_on_out_of_it(float outward)
    {
        using Town town = new();
        DaggerfallCityGateDefinition west = town.Gates.MinBy(gate => gate.Pose.Translation.X)!;
        town.StandAt(west, outward: 9F);
        long caught = town.Spawn("orc", west, outward);
        town.ToHour(23, steps: 1);
        float inside = town.Follow(caught, west, to: -10F, seconds: 15);
        float outside = town.Follow(caught, west, to: 8F, seconds: 15);
        // One way is open and the shut leaves close the other.
        Assert.True((inside < -9F) != (outside > 7F), $"From {outward} m it got to {inside} m, then to {outside} m.");
    }

    [Theory]
    [InlineData(-3F)]
    [InlineData(3.4F)]
    [InlineData(-3.4F)]
    public void The_player_a_gate_shuts_on_can_walk_out_of_it(float outward)
    {
        using Town town = new();
        DaggerfallCityGateDefinition west = town.Gates.MinBy(gate => gate.Pose.Translation.X)!;
        town.StandAt(west, outward);
        town.ToHour(23, steps: 1);
        float inside = town.WalkPlayer(west, outward: false), outside = town.WalkPlayer(west, outward: true);
        Assert.True(inside < -7F || outside > 7F, $"From {outward} m the player got to {inside} m, then to {outside} m.");
    }

    /// <summary>Townspeople stroll a few steps at a time in any direction. An open gate is no reason to leave the town.</summary>
    [Fact]
    public void Nobody_strolls_through_an_open_gate()
    {
        using Town town = new();
        DaggerfallCityGateDefinition west = town.Gates.MinBy(gate => gate.Pose.Translation.X)!;
        // Most people are about in the middle of the town.
        town.StandAt(west, outward: -90F);
        long[] people = town.GatherTownspeople(west, outward: -6F);
        Assert.True(people.Length > 5, $"Only {people.Length} people are about.");
        Dictionary<long, Vector3> stood = people.ToDictionary(person => person, town.Where);
        for (int second = 0; second < 90; second++)
        {
            town.Run(60);
            Assert.All(people, person => Assert.InRange(town.Outward(person, west), -200F, -4.7F));
        }
        // They did stroll: hardly anyone is where they were put.
        Assert.True(people.Count(person => Vector3.Distance(town.Where(person), stood[person]) > .5F) > people.Length / 2, "They only stood there.");
    }

    /// <summary>Charing at noon.</summary>
    private sealed class Town : IDisposable
    {
        /// <summary>The middle of the way between a gate's leaves, across it, in its own frame.</summary>
        private const float Middle = -3.2F;

        private static readonly DaggerfallWorldProfileKey Key = DaggerfallWorldProfileIds.Exterior(Charing);
        private readonly EngineTestHost _host;
        private readonly AssembledWorldRun _run;
        private readonly Vector3 _centre;
        private readonly ulong _grid;
        private ulong _step = 1_000_000;

        internal Town()
        {
            AssembledWorld world = Shared.Value;
            Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, Charing);
            _host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
            _run = _host.Call(engine =>
            {
                AssembledWorldRun started = world.StartInHold(engine, files);
                started.SeeThrough(engine.Perception);
                return started;
            });
            Gates = world.Profiles.Require(Key).CityGates;
            _grid = world.Profiles.Require(Key).Geometry.NavigationGridId;
            _centre = Gates.Aggregate(Vector3.Zero, (sum, gate) => sum + gate.Pose.Translation) / Gates.Count;
            Do(() => Assert.True(Session.TryTransitionTo(Key)));
            Settle();
            ToHour(12);
        }

        internal IReadOnlyList<DaggerfallCityGateDefinition> Gates { get; }

        private DaggerfallSession Session => _run.Session;

        /// <summary>A spot in the middle of a gate's way, so far out of the town from it.</summary>
        private Vector3 At(DaggerfallCityGateDefinition gate, float outward) => Session.Exterior.ExteriorProfileFrameTranslation(Key)
            + gate.Pose.Translation + Vector3.Transform(new Vector3(Middle, 0F, outward * Out(gate)), gate.Pose.Rotation);

        /// <summary>Which way along its own axis a gate leads out of the town.</summary>
        private float Out(DaggerfallCityGateDefinition gate) =>
            -MathF.Sign(Vector3.Transform(_centre - gate.Pose.Translation, Quaternion.Conjugate(gate.Pose.Rotation)).Z);

        private float Outward(DaggerfallCityGateDefinition gate, Vector3 at) => Vector3.Dot(at - At(gate, 0F), Vector3.Normalize(At(gate, 1F) - At(gate, 0F)));

        internal void StandAt(DaggerfallCityGateDefinition gate, float outward)
        {
            // The world's origin may move with the player, and the ground about the gate comes after it.
            for (int again = 0; again < 2; again++)
            {
                Do(() => Session.State.PlayerControl.MoveTo(At(gate, outward) + new Vector3(0F, .9F, 0F)));
                Run(90);
            }
        }

        /// <summary>What the town's own grid says of the way from before a gate to behind it.</summary>
        internal NavigationPathOutcome Way(DaggerfallCityGateDefinition gate) => _host.Call(engine => engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session.Spatial.Session, At(gate, -6.4F), At(gate, 6.4F), 1F, 4096, _grid)).Outcome);

        internal long Spawn(string kind, DaggerfallCityGateDefinition gate, float outward) =>
            _host.Call(_ => Session.SpawnActor(kind, new ActorPose(WorldPoint.From(At(gate, outward)), 0F)));

        /// <summary>Someone goes after somebody on the other side of a gate, and how far out of the town they end.</summary>
        internal float Follow(long walker, DaggerfallCityGateDefinition gate, float to, int seconds) => _host.Call(_ =>
        {
            ActorState actor = Session.State.Actors.Get(walker);
            for (int step = 0; step < seconds * 60; step++)
                Session.Steps.Step(actor, new ActorNavigationRequest(WorldPoint.From(At(gate, to)), 2.5F / 60F, 4096, ActorNavigationMode.Ground, 1F / 60F), ++_step);
            return Outward(gate, actor.Position.ToVector());
        });

        internal void ToHour(int hour, int steps = 30)
        {
            Do(() =>
            {
                _run.AdvanceToHour(hour);
                Session.LocalWeather.State.Force(DaggerfallWeatherKind.Sunny);
                Session.ResetScheduleWeatherBaseline();
            });
            Run(steps);
        }

        /// <summary>The player walks one way along a gate's way for some seconds, and how far out of the town they end.</summary>
        internal float WalkPlayer(DaggerfallCityGateDefinition gate, bool outward) => _host.Call(_ =>
        {
            Session.State.PlayerControl.YawRadians = ActorHeading.Yaw(At(gate, outward ? 1F : -1F) - At(gate, 0F));
            _run.Walk(300);
            return Outward(gate, Session.State.PlayerControl.Position!.Value.ToVector());
        });

        /// <summary>Sets everyone who is about before a gate, side by side across the way. The player stays where these people belong: away from there they would go home.</summary>
        internal long[] GatherTownspeople(DaggerfallCityGateDefinition gate, float outward) => _host.Call(_ =>
        {
            long[] people = [.. Session.State.Actors.All.Where(actor => actor.Actor.Has<WanderMemoryComponent>()
                && Session.State.Npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc) && DaggerfallCivilians.IsSourcePopulation(npc!) && npc!.Role != "guard"
                && npc.Presence == DaggerfallNpcPresence.Active).Select(actor => actor.DurableId).Order()];
            Vector3 across = Vector3.Transform(Vector3.UnitX, gate.Pose.Rotation);
            for (int i = 0; i < people.Length; i++)
                Session.State.Actors.Get(people[i]).ApplyPose(new ActorPose(WorldPoint.From(At(gate, outward - (i / 6)) + (across * ((i % 6) - 2.5F))), 0F));
            return people;
        });

        internal Vector3 Where(long person) => _host.Call(_ => Session.State.Actors.Get(person).Position.ToVector());

        internal float Outward(long person, DaggerfallCityGateDefinition gate) => _host.Call(_ => Outward(gate, Session.State.Actors.Get(person).Position.ToVector()));

        private void Do(Action act) => _host.Call(_ => act());

        internal void Run(int steps)
        {
            for (int step = 0; step < steps; step++)
            {
                Do(_run.Step);
                Settle();
            }
        }

        private void Settle()
        {
            while (_host.Call(engine => new[] { DaggerfallWildNavigation.GridId, DaggerfallIndoorNavigation.GridId }
                .Any(grid => engine.Spatial.ReadCollisionNavigation(new CollisionNavigationReadRequest(Session.Spatial.Session, grid)).Pending))) Thread.Sleep(1);
            while (!_host.Call(_ => Session.AwaitArrivalGround().Done)) Thread.Sleep(2);
        }

        public void Dispose()
        {
            _host.Call(_ => _run.Dispose());
            _host.Dispose();
        }
    }
}
