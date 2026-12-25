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
/// is shut in; that a grid finds it out is tested with the grid (<see cref="DaggerfallWildNavigationTests"/>).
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
        // They come through the door: nobody appears before it.
        Assert.True(street.Outward(person) < 0F);

        street.StepUntil(() => !street.Population.IsEmerging(person));
        // The door is shut again behind them before they choose where to go next, so they don't go straight back in.
        Assert.Equal(DaggerfallDoorMotion.Closed, street.Doors.Read(street.Door.Id).Motion);
        Assert.True(street.Outward(person) > DaggerfallSourcePopulation.EmergeArrivalMeters);
        Assert.Null(street.Actor(person).Wander.Route);
        Assert.Equal(DaggerfallNpcPresence.Active, street.Npcs.Require(person).Presence);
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
        private ulong _step;

        internal Street(int shutIn, bool knows = true, float metresOut = -4F, (float Outward, float Aside)? nearest = null)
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
            _stage = new CivilianStage(town, people);
            DaggerfallSiteProfile profile = new(_stage.Profile.Project, _stage.Profile.Geometry, _stage.Profile.WorldAppearance, _stage.Profile.InitialLook,
                _stage.Profile.Materials, _stage.Profile.ActorSprites, _stage.Profile.MobileSprites, _stage.Profile.Audio, _stage.Profile.ClassicPresentation,
                _stage.Profile.Site, doors: [Door], profileKind: DaggerfallWorldProfileKind.Exterior, logicalProfileId: _stage.Profile.ProfileKey.LogicalId,
                billboardSprites: _stage.Profile.BillboardSprites, population: people);
            Doors = new DaggerfallDoorRuntime(_stage.Actors.Entities, RandomMinimum.Create(), [Door], profile.ProfileKey.LogicalId);
            PlayerControlState player = new(WorldPoint.From(_plane + (_outward * 14F)), yawRadians: 0F, pitchRadians: 0F);
            Population = new(_stage.Npcs, _stage.Actors, player, TestPayload.Definitions, DaggerfallCivilianWanderTuning.Classic, _stage.Civilians,
                () => profile, () => profile.ProfileKey, () => _stage.Appearance, () => true, () => true, point => point, point => point, _ => town,
                () => true, () => false, _ => false, Walk, _ => { },
                isPlacementScheduledOutdoors: (_, _, _, _) => Outdoors,
                openResidentDoor: (at, building) => Doors.TryOpenForResident(at, building, autoCloseSeconds: 1F),
                wayTo: (from, _) => !knows ? default : Vector3.Dot(from.ToVector() - _plane, _outward) > 0F && nearest is null ? new(true, null)
                    : new(false, WorldPoint.From(_plane + (_outward * (nearest?.Outward ?? -1F)) + (aside * (nearest?.Aside ?? 0F)))),
                ownShare: id => id == Person(0) ? .25F : .75F, residentDoorOpen: (at, building) => Doors.OpenForResident(at, building));
            Population.ReconcileImmediate();
        }

        internal bool Outdoors { get; set; } = true;
        internal DaggerfallRdbDoorDefinition Door { get; }
        internal DaggerfallDoorRuntime Doors { get; }
        internal DaggerfallSourcePopulation Population { get; }
        internal DaggerfallNpcRegistry Npcs => _stage.Npcs;

        internal long Person(int index) => Npcs.All.Single(npc => npc.StableKey == $"population/shut-in/{index:000}").DurableId;
        internal ActorState Actor(long person) => _stage.Actors.Get(person);

        /// <summary>How far before the house someone stands, in metres; less than none is inside it.</summary>
        internal float Outward(long person) => Vector3.Dot(Actor(person).Position.ToVector() - _plane, _outward);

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

        private static void Walk(ActorState actor, WorldRpg.Kit.Ai.WanderPolicy policy, ulong step, float seconds)
        {
            if (actor.Wander.Route is not { Count: > 0 } route) return;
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
