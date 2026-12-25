using System.Numerics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// People who stand inside a shut house with no way out, as those do whom a town's block maps put on clear ground inside one:
/// they open its door and come out, each at a time of their own, and at dusk they are home where they are. The tests say who
/// is shut in; that a grid finds it out is tested with the grid (<see cref="DaggerfallWildNavigationTests"/>). Whoever comes
/// out or goes in crosses the doorway straight, and gives way to whoever stands in it.
/// </summary>
public sealed class PeopleShutInHousesTests
{
    private const float Seconds = .1F;

    [Fact]
    public void Someone_shut_in_opens_the_door_comes_out_and_walks_on()
    {
        using Street street = new(shutIn: 1);
        long person = street.Person(0);
        Assert.True(street.Outward(person) < 0F);

        int opened = street.StepUntil(() => street.Doors.Read(street.Door.Id).Motion != DaggerfallDoorMotion.Closed);
        Assert.InRange(opened * Seconds, 0F, DaggerfallSourcePopulation.ShutInLookSeconds);
        Assert.True(street.Population.IsEmerging(person));
        // They come through the door: nobody appears before it. They go straight out from right behind its middle, for the
        // grid may not lead through it.
        Assert.True(street.Outward(person) < 0F);
        Assert.InRange(MathF.Abs(street.Aside(person)), 0F, .01F);
        Assert.True(street.Actor(person).Wander.Straight);

        street.StepUntil(() => !street.Population.IsEmerging(person));
        // The door is shut again behind them before they choose where to go next, so they don't go straight back in.
        Assert.Equal(DaggerfallDoorMotion.Closed, street.Doors.Read(street.Door.Id).Motion);
        Assert.True(street.Outward(person) > DaggerfallSourcePopulation.EmergeArrivalMeters);
        Assert.Null(street.Actor(person).Wander.Route);
        Assert.False(street.Actor(person).Wander.Straight);
        Assert.Equal(DaggerfallNpcPresence.Active, street.Npcs.Require(person).Presence);
    }

    [Theory]
    [InlineData(-.2F)]
    [InlineData(-.85F)]
    public void Someone_right_behind_the_door_where_the_grid_tells_nothing_of_them_comes_out_too(float metresOut)
    {
        using Street street = new(shutIn: 1, metresOut: metresOut, closedBehind: 1.5F);
        long person = street.Person(0);
        street.StepUntil(() => street.Population.IsEmerging(person));
        street.StepUntil(() => !street.Population.IsEmerging(person));
        Assert.True(street.Outward(person) > DaggerfallSourcePopulation.EmergeArrivalMeters);
        Assert.Equal(1, street.Opened);
    }

    [Fact]
    public void A_gate_officer_shut_in_comes_through_the_door_before_they_go_to_their_post()
    {
        using Street street = new(shutIn: 1, metresOut: -1F, post: 9F);
        long officer = street.Person(0);
        street.StepUntil(() => street.Population.IsEmerging(officer));
        // The town is looked over again and again while they are on their way out.
        street.StepUntil(() =>
        {
            street.Population.Reconcile(immediate: false);
            return !street.Population.IsEmerging(officer);
        });
        Assert.True(street.Outward(officer) > DaggerfallSourcePopulation.EmergeArrivalMeters);
        Assert.Equal(1, street.Opened);
        street.StepUntil(() => street.Outward(officer) > 8.9F);
        Assert.Equal(1, street.Opened);
    }

    [Fact]
    public void Two_shut_in_do_not_come_out_together()
    {
        using Street street = new(shutIn: 2);
        long one = street.Person(0), other = street.Person(1);
        int first = street.StepUntil(() => street.Population.IsEmerging(one) || street.Population.IsEmerging(other));
        Assert.True(street.Population.IsEmerging(one) != street.Population.IsEmerging(other));
        int second = street.StepUntil(() => street.Outward(one) > 0F && street.Outward(other) > 0F);
        Assert.InRange((first + second) * Seconds, 0F, DaggerfallSourcePopulation.ShutInLookSeconds);
    }

    [Fact]
    public void Someone_still_shut_in_at_dusk_is_home_and_opens_nothing()
    {
        using Street street = new(shutIn: 1);
        long person = street.Person(0);
        WorldPoint stood = street.Actor(person).Position;
        street.Outdoors = false;
        street.Population.Reconcile(immediate: false);
        Assert.Equal(DaggerfallNpcPresence.Hidden, street.Npcs.Require(person).Presence);
        Assert.False(street.Population.IsRetiring(person));
        Assert.Equal(stood, street.Actor(person).Position);
        Assert.Equal(DaggerfallDoorMotion.Closed, street.Doors.Read(street.Door.Id).Motion);
    }

    [Fact]
    public void Someone_called_in_goes_straight_through_the_door_once_they_have_opened_it()
    {
        using Street street = new(shutIn: 1, metresOut: 4F);
        long person = street.Person(0);
        street.Outdoors = false;
        street.Population.Reconcile(immediate: false);
        Assert.False(street.Actor(person).Wander.Straight);
        street.StepUntil(() => street.Population.IsCrossingDoor(person));
        Assert.NotEqual(DaggerfallDoorMotion.Closed, street.Doors.Read(street.Door.Id).Motion);
        Assert.InRange(street.Outward(person), .1F, 1.4F);
        Assert.True(street.Actor(person).Wander.Straight);
        street.StepUntil(() => street.Npcs.Require(person).Presence == DaggerfallNpcPresence.Hidden);
        Assert.True(street.Outward(person) < 0F);
    }

    [Fact]
    public void Someone_who_went_in_and_is_out_again_with_nobody_near_stands_before_the_door()
    {
        using Street street = new(shutIn: 1, metresOut: 4F);
        long person = street.Person(0);
        street.Outdoors = false;
        street.Population.Reconcile(immediate: false);
        street.StepUntil(() => street.Npcs.Require(person).Presence == DaggerfallNpcPresence.Hidden);
        Assert.True(street.Outward(person) < 0F);
        street.PlayerStands(60F);
        street.Outdoors = true;
        street.Population.Reconcile(immediate: false);
        Assert.Equal(DaggerfallNpcPresence.Active, street.Npcs.Require(person).Presence);
        Assert.False(street.Population.IsEmerging(person));
        Assert.Equal(DaggerfallSourcePopulation.EmergeStepOutMeters, street.Outward(person), .01F);
    }

    [Fact]
    public void One_who_has_gone_in_does_not_stand_in_the_way_of_the_next()
    {
        using Street street = new(shutIn: 2, metresOut: 4F);
        street.Outdoors = false;
        street.Population.Reconcile(immediate: false);
        bool In(int index) => street.Npcs.Require(street.Person(index)).Presence == DaggerfallNpcPresence.Hidden;
        street.StepUntil(() => In(0) || In(1));
        int second = street.StepUntil(() => In(0) && In(1));
        // At once, not only after trying again.
        Assert.InRange(second * Seconds, 0F, DaggerfallSourcePopulation.DoorCrossingRetrySeconds);
    }

    [Fact]
    public void Someone_going_in_waits_for_the_player_in_the_doorway()
    {
        using Street street = new(shutIn: 1, metresOut: 4F);
        long person = street.Person(0);
        street.Outdoors = false;
        street.Population.Reconcile(immediate: false);
        street.StepUntil(() => street.Population.IsCrossingDoor(person));
        street.PlayerStands(-.1F);
        street.Step(50);
        Assert.Equal(DaggerfallNpcPresence.Active, street.Npcs.Require(person).Presence);
        Assert.True(street.Outward(person) > .3F);
        street.PlayerStands(14F);
        street.StepUntil(() => street.Npcs.Require(person).Presence == DaggerfallNpcPresence.Hidden);
    }

    [Fact]
    public void Someone_who_cannot_get_out_goes_back_in_and_leaves_the_door_alone_till_the_next_day()
    {
        using Street street = Blocked(out long person);
        // Not on that day, though the way is clear again.
        street.PlayerStands(14F);
        street.Step(3000);
        Assert.Equal(1, street.Opened);
        street.Today++;
        street.StepUntil(() => street.Population.IsEmerging(person));
        street.StepUntil(() => !street.Population.IsEmerging(person));
        Assert.True(street.Outward(person) > DaggerfallSourcePopulation.EmergeArrivalMeters);
        Assert.Equal(2, street.Opened);
    }

    [Fact]
    public void Someone_who_could_not_get_out_tries_again_on_the_next_visit_to_the_town()
    {
        using Street street = Blocked(out long person);
        street.PlayerStands(14F);
        street.Loaded = false;
        street.Step(1);
        street.Loaded = true;
        street.StepUntil(() => street.Population.IsEmerging(person));
        street.StepUntil(() => !street.Population.IsEmerging(person));
        Assert.True(street.Outward(person) > DaggerfallSourcePopulation.EmergeArrivalMeters);
    }

    /// <summary>Someone who opened their door, found the player in it, and went back in.</summary>
    private static Street Blocked(out long shutIn)
    {
        Street street = new(shutIn: 1);
        long person = shutIn = street.Person(0);
        street.PlayerStands(.3F);
        street.StepUntil(() => street.Population.IsEmerging(person));
        float furthest = float.MinValue;
        int took = street.StepUntil(() =>
        {
            furthest = MathF.Max(furthest, street.Outward(person));
            return !street.Population.IsEmerging(person);
        });
        // They never came nearer the player than two bodies' room.
        Assert.InRange(furthest, -.7F, 0F);
        // They try for as long as the door stands open, and no longer than the time allowed.
        Assert.InRange(took * Seconds, 1F, DaggerfallSourcePopulation.EmergeTimeoutSeconds + 1F);
        Assert.True(street.Outward(person) < -.3F);
        Assert.False(street.Actor(person).Wander.Straight);
        Assert.Equal(1, street.Opened);
        return street;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Someone_with_a_way_or_of_whom_nothing_is_known_opens_nothing(bool outdoors)
    {
        using Street street = new(shutIn: 1, knows: false, metresOut: outdoors ? 1.5F : -2F);
        street.Step(1300);
        Assert.Equal(DaggerfallDoorMotion.Closed, street.Doors.Read(street.Door.Id).Motion);
        Assert.False(street.Population.IsEmerging(street.Person(0)));
    }

    [Fact]
    public void Someone_kept_from_the_street_but_not_by_this_door_opens_nothing()
    {
        // As near as they get is before the house, or off beside its door, not right behind it.
        foreach ((float outward, float aside) in new[] { (1F, 0F), (-1F, 4F), (-6F, 0F) })
        {
            using Street street = new(shutIn: 1, nearest: (outward, aside));
            street.Step(1300);
            Assert.Equal(DaggerfallDoorMotion.Closed, street.Doors.Read(street.Door.Id).Motion);
        }
    }

    /// <summary>One house of Charing with its door shut, and people inside it or before it.</summary>
    private sealed class Street : IDisposable
    {
        private readonly CivilianStage _stage;
        private readonly Vector3 _plane, _outward;
        private readonly PlayerControlState _player;
        private readonly bool _walled;
        private ulong _step;

        internal Street(int shutIn, bool knows = true, float metresOut = -4F, (float Outward, float Aside)? nearest = null, float closedBehind = 0F, float? post = null)
        {
            DaggerfallSiteRecord town = TestPayload.Definitions.Locations.Records.Single(site => site.Id == Charing && site.Exterior is not null);
            Door = Assembled(DaggerfallWorldProfileIds.Exterior(Charing)).Doors
                .First(door => door.ExteriorBuilding is not null && door.Kind == DaggerfallDoorKind.Normal);
            Vector3 outward = Vector3.Transform(Vector3.UnitZ, Door.Rotation);
            _outward = Vector3.Normalize(outward with { Y = 0F });
            _plane = Door.Position + new Vector3(0F, Door.BoundsMin.Y, 0F);
            Vector3 aside = new(_outward.Z, 0F, -_outward.X);
            DaggerfallPopulationPlacement[] people = [.. Enumerable.Range(0, shutIn).Select(index =>
                new DaggerfallPopulationPlacement($"population/shut-in/{index:000}", WorldPoint.From(_plane + (_outward * metresOut) + (aside * index)), 210, 4, 0, 0, (ushort)(2003 + index)))];
            _walled = post is not null;
            // A gate officer's place is their post. The first of them is one, and stands in the house all the same.
            if (post is { } far)
                people[0] = people[0] with { Position = WorldPoint.From(_plane + (_outward * far)), IsGuard = true, GuardPost = DaggerfallGuardPostKind.WalledCityGateOfficer };
            _stage = new CivilianStage(town, people);
            DaggerfallSiteProfile profile = new(_stage.Profile.Project, _stage.Profile.Geometry, _stage.Profile.WorldAppearance, _stage.Profile.InitialLook,
                _stage.Profile.Materials, _stage.Profile.ActorSprites, _stage.Profile.MobileSprites, _stage.Profile.Audio, _stage.Profile.ClassicPresentation,
                _stage.Profile.Site, doors: [Door], profileKind: DaggerfallWorldProfileKind.Exterior, logicalProfileId: _stage.Profile.ProfileKey.LogicalId,
                billboardSprites: _stage.Profile.BillboardSprites, population: people);
            Doors = new DaggerfallDoorRuntime(_stage.Actors.Entities, RandomMinimum.Create(), [Door], profile.ProfileKey.LogicalId);
            _player = new(WorldPoint.From(_plane + (_outward * 14F)), yawRadians: 0F, pitchRadians: 0F);
            Population = new(_stage.Npcs, _stage.Actors, _player, TestPayload.Definitions, DaggerfallCivilianWanderTuning.Classic, _stage.Civilians,
                () => profile, () => profile.ProfileKey, () => _stage.Appearance, () => Loaded, () => true, point => point, point => point, _ => town,
                () => true, () => false, _ => false, Walk, _ => { },
                isPlacementScheduledOutdoors: (_, _, _, _) => Outdoors,
                openResidentDoor: (at, building) =>
                {
                    if (Doors.ResidentDoorway(at, building) == DaggerfallResidentDoorway.Shut) Opened++;
                    return Doors.TryOpenForResident(at, building, autoCloseSeconds: 1F);
                },
                wayTo: (from, _) => !knows || OutwardOf(from) is <= 0F and var behind && behind > -closedBehind ? default : OutwardOf(from) > 0F && nearest is null ? new(true, null)
                    : new(false, WorldPoint.From(_plane + (_outward * (nearest?.Outward ?? -1F)) + (aside * (nearest?.Aside ?? 1.3F)))),
                ownShare: id => id == Person(0) ? .25F : .75F, residentDoorway: (at, building) => Doors.ResidentDoorway(at, building), today: () => Today);
            Population.ReconcileImmediate();
            if (post is not null) Actor(Person(0)).ApplyPose(new ActorPose(WorldPoint.From(_plane + (_outward * metresOut)), 0F));
        }

        internal bool Outdoors { get; set; } = true;
        internal bool Loaded { get; set; } = true;
        internal long Today { get; set; } = 7;

        /// <summary>How often a shut door was opened.</summary>
        internal int Opened { get; private set; }

        internal void PlayerStands(float metresOut) => _player.MoveTo(_plane + (_outward * metresOut));

        internal DaggerfallRdbDoorDefinition Door { get; }
        internal DaggerfallDoorRuntime Doors { get; }
        internal DaggerfallSourcePopulation Population { get; }
        internal DaggerfallNpcRegistry Npcs => _stage.Npcs;

        internal long Person(int index) => Npcs.All.Single(npc => npc.StableKey == $"population/shut-in/{index:000}").DurableId;
        internal ActorState Actor(long person) => _stage.Actors.Get(person);

        /// <summary>How far before the house someone stands, in metres; less than none is inside it.</summary>
        internal float Outward(long person) => OutwardOf(Actor(person).Position);

        private float OutwardOf(WorldPoint at) => Vector3.Dot(at.ToVector() - _plane, _outward);

        /// <summary>How far beside the middle of the door someone stands, in metres.</summary>
        internal float Aside(long person) => Vector3.Dot(Actor(person).Position.ToVector() - _plane, new(_outward.Z, 0F, -_outward.X));

        internal void Step(int steps)
        {
            for (int step = 0; step < steps; step++)
            {
                Population.Step(++_step, Seconds);
                Doors.Advance(Seconds);
            }
        }

        /// <summary>Steps until something has come about, and says in how many steps.</summary>
        internal int StepUntil(Func<bool> done)
        {
            for (int step = 1; step <= 1300; step++)
            {
                Step(1);
                if (done()) return step;
            }
            throw new Xunit.Sdk.XunitException("It never came about.");
        }

        private void Walk(ActorState actor, WorldRpg.Kit.Ai.WanderPolicy policy, ulong step, float seconds)
        {
            if (actor.Wander.Route is not { Count: > 0 } route) return;
            // The house has walls: nobody walks out of it to a post but through the door.
            if (_walled && !actor.Wander.Straight && OutwardOf(actor.Position) < 0F) return;
            Vector3 way = (route[0].ToVector() - actor.Position.ToVector()) with { Y = 0F };
            if (way.Length() < .001F) return;
            actor.ApplyPose(new ActorPose(WorldPoint.From(actor.Position.ToVector() + (Vector3.Normalize(way) * MathF.Min(way.Length(), 3F * seconds))), ActorHeading.Yaw(way)));
        }

        public void Dispose()
        {
            Doors.Dispose();
            _stage.Dispose();
        }
    }
}
