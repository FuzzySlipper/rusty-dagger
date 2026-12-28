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
/// Charing's people at one of its street doors, over the real Engine. Whoever came to this one from the south-east once stood
/// beside it for good (#12831): the door's collider, as deep as it is wide, pushed them back off their own doorstep.
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class PeopleGoHomeEngineTests
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    [Fact]
    public void Someone_called_in_by_a_storm_gets_through_their_door_from_either_side_and_comes_out_of_it_after()
    {
        using Town town = new();
        long resident = town.CallIn(aside: -5F, outward: 3F);
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Hidden, seconds: 15, "They didn't get in from the south-east.");
        Assert.InRange(town.Of(resident).Outward, -1F, .5F);

        town.Weather(DaggerfallWeatherKind.Sunny);
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Active && !town.Session.Population.IsEmerging(resident), seconds: 15, "They didn't come out.");
        Assert.InRange(town.Of(resident).Outward, 1F, 4F);

        Assert.Equal(resident, town.CallIn(aside: 5F, outward: 3F, resident));
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Hidden, seconds: 15, "They didn't get in from the west.");
        Assert.InRange(town.Of(resident).Outward, -1F, .5F);
    }

    /// <summary>
    /// The town has no floor behind this door, only its cellar's 3 m down, so no way leads inside. Whoever came to it once
    /// stood before the open door for 4 s and left for another one (#12842).
    /// </summary>
    [Theory]
    [InlineData(1, 2, 0, 1, 1F)]
    [InlineData(1, 2, 0, 1, -1F)]
    // Up on terraces, where the town has no walkers' grid of its own, and the one about the player has no cell in the opening.
    [InlineData(3, 4, 0, 0, 1F)]
    [InlineData(3, 4, 0, 0, -1F)]
    [InlineData(2, 2, 0, 1, .7F)]
    [InlineData(2, 2, 0, 1, -.7F)]
    public void Someone_goes_in_at_a_door_with_no_floor_behind_it(byte blockX, byte blockY, byte building, int model, float aside)
    {
        using Town town = new(new(blockX, blockY, building), model, playerOutward: 5F);
        long resident = town.CallIn(aside, outward: 3F);
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Hidden, seconds: 8, "They didn't get in.");
        (float outward, float off) = town.Of(resident);
        Assert.InRange(outward, -.5F, .55F);
        Assert.InRange(MathF.Abs(off), 0F, town.HalfWidth);
    }

    /// <summary>
    /// This house has a door to the street and others high above it, and over the ground one of those is nearer to where they
    /// stand. Whoever lives there was sent to that one, and stood below it for 45 s (#12840). They come out at the street again too.
    /// </summary>
    [Fact]
    public void Someone_goes_home_by_the_street_door_though_one_overhead_is_nearer()
    {
        DaggerfallSiteBuildingId house = new(2, 2, 0);
        (float aside, float outward) = (11.5F, 36.8F);
        using Town town = new(house, model: 0, playerOutward: 5F);
        Assert.True(town.NearestDoorHeight(house, aside, outward) > 2F, "The nearest of its doors is not overhead.");
        long resident = town.CallIn(aside, outward);
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Hidden, seconds: 60, "They didn't get in.");
        Assert.InRange(town.Of(resident).Outward, -1F, .55F);

        town.Weather(DaggerfallWeatherKind.Sunny);
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Active && !town.Session.Population.IsEmerging(resident), seconds: 15, "They didn't come out.");
        Assert.InRange(town.Height(resident), -1F, 1F);
    }

    /// <summary>
    /// The door is 7 m off, but the way there goes round a corner and is longer than the first 64 cells of the town's grid a
    /// search looks at. Whoever was called in there took it for no way and stood for good (#12917).
    /// </summary>
    [Fact]
    public void Someone_goes_home_by_a_way_much_longer_than_the_door_is_far()
    {
        using Town town = new(new(3, 1, 13), model: 15, playerOutward: 6F);
        long resident = town.CallIn(aside: -5.2F, outward: 4.23F);
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Hidden, seconds: 40, "They didn't get in.");
        Assert.InRange(town.Of(resident).Outward, -1F, .55F);
    }

    /// <summary>
    /// Beside each of these doors the frame lies on the edge between two cells of the town's grid. Whoever came to it from one
    /// side was sent from the one cell to the other and back, and stood there or gave up (#12831). They get in from both.
    /// </summary>
    [Theory]
    [InlineData(4, 1, 16, 20, -5.2F, 3F)]
    [InlineData(4, 1, 16, 20, 1.7F, 2.2F)]
    // Further to this side they live behind the next door along.
    [InlineData(1, 3, 0, 0, -2F, 3F)]
    [InlineData(1, 3, 0, 0, 5.2F, 3F)]
    [InlineData(4, 3, 9, 15, -5.2F, 3F)]
    [InlineData(4, 3, 9, 15, 1.6F, 1.7F)]
    [InlineData(4, 2, 2, 3, -5.2F, 3F)]
    [InlineData(4, 2, 2, 3, 5.2F, 3F)]
    public void Someone_gets_in_beside_a_door_frame_between_two_cells_from_either_side(byte blockX, byte blockY, byte building, int model, float aside, float outward)
    {
        using Town town = new(new(blockX, blockY, building), model, playerOutward: 8F);
        long resident = town.CallIn(aside, outward);
        town.StepUntil(() => town.Presence(resident) == DaggerfallNpcPresence.Hidden, seconds: 12, "They didn't get in.");
        Assert.InRange(town.Of(resident).Outward, -1F, .55F);
    }

    /// <summary>
    /// The leaf is thin, and still nobody walks through it, from the street or from right behind it: at a walk, in the
    /// fastest lunge the tuning gives a creature, or at almost three times that.
    /// </summary>
    [Theory]
    [InlineData("orc")]
    [InlineData("rat")]
    [InlineData(null)]
    public void Nobody_walks_through_a_street_door_that_is_shut(string? creature)
    {
        using Town town = new();
        long walker = creature is null ? town.Walkers()[0] : town.Spawn(creature);
        foreach (float metresPerSecond in new[] { 1.3F, 4.8F, 14F })
            foreach (float from in new[] { 3F, -.6F })
            {
                town.Place(walker, aside: .1F, outward: from);
                WorldPoint goal = town.At(aside: 0F, outward: -MathF.Sign(from) * 2F);
                for (int step = 0; step < 180; step++)
                {
                    (float Outward, float Aside) before = town.Of(walker);
                    town.Do(() =>
                    {
                        ulong now = town.NextStep();
                        town.Session.Steps.Step(town.Session.State.Actors.Get(walker),
                            new ActorNavigationRequest(goal, metresPerSecond / 60F, 4096, ActorNavigationMode.Ground, 1F / 60F) { ToSomeone = true }, now);
                        town.Session.Steps.WalkOn(now, 1F / 60F, _ => false);
                    });
                    (float Outward, float Aside) after = town.Of(walker);
                    if (MathF.Sign(before.Outward) == MathF.Sign(after.Outward)) continue;
                    // Round the leaf is another matter; the wall there is not what this is about.
                    float share = before.Outward / (before.Outward - after.Outward), aside = before.Aside + (share * (after.Aside - before.Aside));
                    Assert.True(MathF.Abs(aside) > town.HalfWidth, $"At {metresPerSecond} m/s it went from {before} to {after}, through the shut door.");
                }
            }
    }

    /// <summary>Charing at noon with the player before one of its doors, looking at it.</summary>
    private sealed class Town : IDisposable
    {
        private static readonly DaggerfallWorldProfileKey Key = DaggerfallWorldProfileIds.Exterior(Charing);
        private readonly EngineTestHost _host;
        private readonly AssembledWorldRun _run;
        private readonly DaggerfallRdbDoorDefinition _door;
        private ulong _step = 1_000_000;

        internal Town() : this(new(1, 3, 19), model: 25, playerOutward: 8F) { }

        internal Town(DaggerfallSiteBuildingId building, int model, float playerOutward)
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
            _door = world.Profiles.Require(Key).Doors.Single(door => door.ExteriorBuilding == building && door.Id.ModelIndex == model);
            Do(() => Assert.True(Session.TryTransitionTo(Key)));
            Settle();
            Do(() => _run.AdvanceToHour(12));
            Weather(DaggerfallWeatherKind.Sunny);
            for (int again = 0; again < 2; again++)
            {
                // The world's origin may move with the player, and the ground about the door comes after it.
                Do(() =>
                {
                    Session.State.PlayerControl.MoveTo(At(aside: 0F, outward: playerOutward).ToVector() + new Vector3(0F, .6F, 0F));
                    Session.State.PlayerControl.YawRadians = ActorHeading.Yaw(-Outward);
                });
                for (int step = 0; step < 90; step++) Step();
            }
        }

        internal DaggerfallSession Session => _run.Session;
        internal float HalfWidth => _door.BoundsMax.X;

        private Vector3 Outward => Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, _door.Rotation) with { Y = 0F });
        private Vector3 Aside => new(Outward.Z, 0F, -Outward.X);
        private Vector3 Sill => Session.Exterior.ExteriorProfileFrameTranslation(Key) + _door.Position + new Vector3(0F, _door.BoundsMin.Y, 0F);

        internal WorldPoint At(float aside, float outward) => WorldPoint.From(Sill + (Outward * outward) + (Aside * aside));

        internal void Do(Action act) => _host.Call(_ => act());
        internal ulong NextStep() => ++_step;

        /// <summary>How far before the door and how far to its side someone stands, in metres.</summary>
        internal (float Outward, float Aside) Of(long person) => _host.Call(_ =>
        {
            Vector3 off = Session.State.Actors.Get(person).Position.ToVector() - Sill;
            return (Vector3.Dot(off, Outward), Vector3.Dot(off, Aside));
        });

        /// <summary>How far above this door's sill someone stands, in metres.</summary>
        internal float Height(long person) => _host.Call(_ => Session.State.Actors.Get(person).Position.Y - Sill.Y);

        /// <summary>How far above this door's sill that door of a house lies which is nearest to a spot over the ground.</summary>
        internal float NearestDoorHeight(DaggerfallSiteBuildingId building, float aside, float outward)
        {
            Vector3 spot = _door.Position + (Outward * outward) + (Aside * aside);
            DaggerfallRdbDoorDefinition nearest = Shared.Value.Profiles.Require(Key).Doors.Where(door => door.ExteriorBuilding == building)
                .MinBy(door => ((door.Position - spot) with { Y = 0F }).Length())!;
            return nearest.Position.Y + nearest.BoundsMin.Y - _door.Position.Y - _door.BoundsMin.Y;
        }

        internal DaggerfallNpcPresence Presence(long person) => _host.Call(_ => Session.State.Npcs.Require(person).Presence);

        internal void Weather(DaggerfallWeatherKind kind) => Do(() =>
        {
            Session.LocalWeather.State.Force(kind);
            Session.ResetScheduleWeatherBaseline();
        });

        internal long[] Walkers() => _host.Call(_ => Session.State.Actors.All.Where(actor => actor.Actor.Has<WanderMemoryComponent>()
            && Session.State.Npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc) && DaggerfallCivilians.IsSourcePopulation(npc!) && npc!.Role != "guard"
            && npc.Presence == DaggerfallNpcPresence.Active).Select(actor => actor.DurableId).Order().ToArray());

        internal long Spawn(string kind) => _host.Call(_ => Session.SpawnActor(kind, new ActorPose(At(0F, 3F), 0F)));

        internal void Place(long person, float aside, float outward) =>
            Do(() => Session.State.Actors.Get(person).ApplyPose(new ActorPose(At(aside, outward), ActorHeading.Yaw(-Outward))));

        /// <summary>A storm calls everyone in from one spot. Whoever lives behind the door is let go on, and the others are sent off.</summary>
        internal long CallIn(float aside, float outward, long? whom = null)
        {
            long[] people = whom is { } one ? [one] : Walkers();
            foreach (long person in people) Place(person, aside, outward);
            Weather(DaggerfallWeatherKind.Thunder);
            return _host.Call(_ =>
            {
                Session.Population.Reconcile(immediate: false);
                long resident = people.First(person => Session.Population.TryGetRetiringDoorGeometry(person, out WorldPoint door, out Vector3 _) && door.HorizontalDistanceTo(At(0F, 0F)) < .5F);
                foreach (long other in people.Where(person => person != resident))
                    Session.State.Actors.Get(other).ApplyPose(new ActorPose(WorldPoint.From(Sill + new Vector3(0F, 0F, 400F)), 0F));
                return resident;
            });
        }

        internal void StepUntil(Func<bool> done, int seconds, string otherwise)
        {
            for (int step = 0; step < seconds * 60; step++)
            {
                Step();
                if (done()) return;
            }
            Assert.Fail(otherwise);
        }

        private void Step()
        {
            Do(_run.Step);
            Settle();
        }

        /// <summary>Waits for the grids the Engine derives beside the step and for the ground, so each run takes them up at the same step.</summary>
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
