using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using Xunit.Abstractions;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The ways through Charing's gates, over the real Engine. By day the leaves stood open and the player walked out between
/// them, and nobody could follow: the town's own grid ended at each gatehouse (#12895).
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class CityGateWaysEngineTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    [Fact]
    public void Someone_follows_out_by_the_west_gate_while_it_is_open_and_nobody_gets_through_once_it_is_shut()
    {
        using Town town = new(output);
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
        using Town town = new(output);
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
        using Town town = new(output);
        DaggerfallCityGateDefinition west = town.Gates.MinBy(gate => gate.Pose.Translation.X)!;
        town.StandAt(west, outward);
        town.ToHour(23, steps: 1);
        float inside = town.WalkPlayer(west, outward: false), outside = town.WalkPlayer(west, outward: true);
        Assert.True(inside < -7F || outside > 7F, $"From {outward} m the player got to {inside} m, then to {outside} m.");
    }

    /// <summary>
    /// An orc that can't get to the player walks as near as it can and stands there. It glided there in its standing pose,
    /// as its state said that its way was blocked (#12901).
    /// </summary>
    [Fact]
    public void An_orc_is_drawn_walking_while_it_walks_and_standing_once_it_stands_wherever_it_cannot_go()
    {
        using Town town = new(output);
        DaggerfallCityGateDefinition west = town.Gates.MinBy(gate => gate.Pose.Translation.X)!;
        town.StandAt(west, outward: 0F);

        // Up on the gatehouse the player is in sight, and nothing leads there.
        float up = town.StandOn(west);
        Assert.True(up > 4F, $"The player stands {up} m up, which is no gatehouse roof.");
        long orc = town.Spawn("orc", west, outward: -14F);
        town.Provoke(orc);
        IReadOnlyCollection<EnemyBehaviorState> states = town.Drawn(orc, seconds: 8, "gatehouse", out float walked, out float stood);
        Assert.Contains(EnemyBehaviorState.Blocked, states);
        Assert.True(walked > .5F && stood > 2F, $"Below the gatehouse it walked for {walked} s and stood for {stood} s: this proves nothing.");

        // They slip out by the gate as it shuts, and it looks for them until it gives up.
        town.StandAt(west, outward: -12F, steps: 60);
        town.ToHour(23, steps: 0);
        town.StandAt(west, outward: 9F, steps: 0);
        states = town.Drawn(orc, seconds: 8, "shut gate", out walked, out stood);
        Assert.Contains(EnemyBehaviorState.Search, states);
        Assert.Contains(EnemyBehaviorState.Idle, states);
        Assert.True(walked > .3F && stood > 3F, $"At the shut gate it walked for {walked} s and stood for {stood} s: this proves nothing.");
    }

    /// <summary>Townspeople stroll a few steps at a time in any direction. An open gate is no reason to leave the town.</summary>
    [Fact]
    public void Nobody_strolls_through_an_open_gate()
    {
        using Town town = new(output);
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

    /// <summary>Someone who stands about steps aside for the player, and is drawn walking for as long as that lasts. They don't slide.</summary>
    [Fact]
    public void Someone_who_steps_aside_for_the_player_walks_there()
    {
        using Town town = new(output);
        DaggerfallCityGateDefinition west = town.Gates.MinBy(gate => gate.Pose.Translation.X)!;
        town.StandAt(west, outward: -90F);
        long person = town.GatherTownspeople(west, outward: -30F).First(one => town.Walks(one) is { Strolls: false, Walks: false });
        Vector3 stood = town.Where(person);
        town.PlayerTo(stood + new Vector3(.3F, 0F, 0F));
        int walked = 0;
        for (int step = 0; step < 240 && !town.Walks(person).Strolls; step++)
        {
            Vector3 before = town.Where(person);
            town.Run(1);
            float speed = Vector3.Distance(town.Where(person), before) * 60F;
            (bool strolls, bool walks) = town.Walks(person);
            if (strolls) break;
            Assert.Equal(speed > ActorSteps.LeastWalk, walks);
            if (walks) walked++;
        }
        Assert.True(walked > 10 && Vector3.Distance(town.Where(person), stood) > .3F, $"They walked aside for {walked} steps.");
        Assert.False(town.Walks(person).Walks);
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
        private readonly ITestOutputHelper _output;
        private ulong _step = 1_000_000;

        internal Town(ITestOutputHelper output)
        {
            _output = output;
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

        internal void StandAt(DaggerfallCityGateDefinition gate, float outward, int steps = 90)
        {
            // The world's origin may move with the player, and the ground about the gate comes after it.
            for (int again = 0; again < 2; again++)
            {
                Do(() => Session.State.PlayerControl.MoveTo(At(gate, outward) + new Vector3(0F, .9F, 0F)));
                Run(steps);
            }
        }

        /// <summary>Sets the player down on top of a gatehouse, and how high that is.</summary>
        internal float StandOn(DaggerfallCityGateDefinition gate)
        {
            Do(() => Session.State.PlayerControl.MoveTo(At(gate, 0F) + new Vector3(0F, 14F, 0F)));
            Run(150);
            return _host.Call(_ => Session.State.PlayerControl.Position!.Value.Y - At(gate, 0F).Y);
        }

        /// <summary>Whether someone is on a stroll, and whether they rest as one who moves.</summary>
        internal (bool Strolls, bool Walks) Walks(long person) => _host.Call(_ =>
        {
            ActorState actor = Session.State.Actors.Get(person);
            return (IWalkerCrowd.Walks(actor.Wander.State), actor.Activity.At(0, 0).Kind == ActorActivityKind.Move);
        });

        /// <summary>Puts the player somewhere at once.</summary>
        internal void PlayerTo(Vector3 feet) => Do(() => Session.State.PlayerControl.MoveTo(feet + new Vector3(0F, .6F, 0F)));

        internal void Provoke(long actor) => Do(() =>
        {
            // The player outlasts whatever it does.
            var health = Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
            health.Maximum.BaseValue = 1_000_000;
            health.SetCurrent(health.Maximum.Value, clamp: true);
            Session.EnemyBehavior.MakeHostile(actor);
            Session.EnemyBehavior.Provoke(actor, Session.Calendar.MinuteNumber);
        });

        /// <summary>Watches an enemy at what it decides, and holds what is drawn of it against what its body does. Its states, and how long it walked and stood.</summary>
        internal IReadOnlyCollection<EnemyBehaviorState> Drawn(long enemy, int seconds, string where, out float walked, out float stood)
        {
            HashSet<EnemyBehaviorState> states = [];
            int walks = 0, stands = 0, still = 0, moment = (int)MathF.Ceiling(DaggerfallEnemyBehaviorModule.StandSeconds * 60F) + 1;
            Vector3 before = Where(enemy);
            for (int step = 0; step < seconds * 60; step++)
            {
                Run(1);
                Vector3 now = Where(enemy);
                (EnemyBehaviorState state, ActorActivityKind drawn) = _host.Call(_ => (Session.EnemyBehavior.LastEvidence[enemy].State,
                    // No strike or flinch belongs to generation 0, so this is the rest beneath them.
                    Session.State.Actors.Get(enemy).Activity.At(0, 0).Kind));
                if (states.Add(state)) _output.WriteLine($"{where} {step}: {state} at {now}, drawn {drawn}");
                float went = Vector3.Distance(now with { Y = 0F }, before with { Y = 0F });
                before = now;
                // Further than any step: the world's origin moved.
                if (went > 1F) continue;
                // One that is shoved or slows down creeps: slower than this it stands, for the drawing as well.
                const float limit = DaggerfallEnemyBehaviorModule.StandSpeed / 60F;
                bool goes = went > limit * .98F;
                still = goes ? 0 : still + 1;
                if (goes)
                {
                    walks++;
                    Assert.True(went < limit * 1.02F || drawn == ActorActivityKind.Move, $"{where}: it walks at step {step}, {state}, drawn {drawn}.");
                }
                else if (still > moment)
                {
                    stands++;
                    Assert.True(drawn == ActorActivityKind.Idle, $"{where}: it has stood for {still} steps at step {step}, {state}, drawn {drawn}.");
                }
            }
            (walked, stood) = (walks / 60F, stands / 60F);
            _output.WriteLine($"{where}: walked {walked:0.0} s, stood {stood:0.0} s, states {string.Join(", ", states)}");
            return states;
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
            {
                Session.Steps.Step(actor, new ActorNavigationRequest(WorldPoint.From(At(gate, to)), 2.5F / 60F, 4096, ActorNavigationMode.Ground, 1F / 60F), ++_step);
                Session.Steps.WalkOn(_step, 1F / 60F, _ => false);
            }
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
