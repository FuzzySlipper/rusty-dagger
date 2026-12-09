using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallSpectreDriftTests
{
    private const long Spectre = 75;

    /// <summary>
    /// A protected spectre drifts round a ring about where it was first seen, flying, and lingers at each point: its activity
    /// rests moving while it drifts and idle while it lingers, so its body plays its drift and its hover (#11505).
    /// </summary>
    [Fact]
    public void A_spectre_drifts_round_its_ring_flying_and_rests_moving_while_it_drifts_and_idle_while_it_lingers()
    {
        using ActorsState actors = new();
        Vector3 home = new(10F, 2F, -4F);
        actors.CreateActor(Spectre, new EntityTypeId("lysandus"), TestSessions.HealthyMechanics(), new ActorPose(WorldPoint.From(home), 0F), "health",
            DaggerfallActorFactory.NonPlayerCapabilities);
        ActorState actor = actors.Get(Spectre);
        _ = CombatCollaborators.Targeting(actors, new Dictionary<long, DaggerfallActorDefinition>(), out SpatialMovementSystem spatial, out SpatialFake fake);
        // Navigation steps straight toward its goal by the step it is allowed.
        fake.NavigationResult = request =>
        {
            Vector3 way = request.Target - request.From;
            Vector3 next = way.Length() <= request.MaxStepUnits ? request.Target : request.From + Vector3.Normalize(way) * request.MaxStepUnits;
            return new(ReadOnlyMemory<PlanarNavCell>.Empty, ReadOnlyMemory<NavigationPathEdge>.Empty, NavigationPathOutcome.Reached, next,
                default, default, 0F, 0, 0, 0, 0, 0, false, default, default);
        };
        DaggerfallSpectreDriftTuning tuning = DaggerfallSpectreDriftTuning.Default;
        DaggerfallSpectreDrift drift = new(new ActorNavigationCoordinator(fake.Service, spatial.Session), tuning, id => id == Spectre);
        Assert.True(drift.Drifts(Spectre));
        Assert.False(drift.Drifts(Spectre + 1));

        List<ActorActivityKind> rests = [];
        float farthest = 0F;
        for (ulong step = 1; step <= 60 * 30; step++)
        {
            drift.Step(actor, ActorNavigationMode.Flying, 1, step, 1F / 60F);
            ActorActivityKind rest = actor.Activity.At(1, step).Kind;
            if (rests.Count == 0 || rests[^1] != rest) rests.Add(rest);
            Vector3 at = actor.Position.ToVector();
            Assert.InRange(at.Y, home.Y, home.Y + tuning.HeightMetres + .001F);
            farthest = MathF.Max(farthest, Vector3.Distance(at with { Y = home.Y }, home));
        }

        // It drifts away and back about its ring, never farther than across it, lingering between drifts.
        Assert.InRange(farthest, tuning.RadiusMetres, 2F * tuning.RadiusMetres + .01F);
        Assert.Contains(ActorActivityKind.Move, rests);
        Assert.True(rests.Count >= 3, $"rests {string.Join(", ", rests)}");
        Assert.All(rests.Zip(rests.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
        // It drifts above the floor where it was first seen: flight never reaches the floor itself.
        Assert.All(fake.NavigationRequests, request => Assert.Equal(home.Y + tuning.HeightMetres, request.Target.Y, 3));

        // The world's origin moves, and the spectre with it: its ring moves too, so it drifts on about the same place.
        Vector3 delta = new(-400F, -712F, 400F);
        actor.ApplyPose(new ActorPose(WorldPoint.From(actor.Position.ToVector() + delta), actor.HeadingYawRadians));
        drift.Rebase(delta);
        fake.NavigationRequests.Clear();
        for (ulong step = 60 * 30 + 1; step <= 60 * 50; step++) drift.Step(actor, ActorNavigationMode.Flying, 1, step, 1F / 60F);
        Assert.NotEmpty(fake.NavigationRequests);
        Assert.All(fake.NavigationRequests, request =>
            Assert.InRange(Vector3.Distance(request.Target, home + delta), 0F, 2F * tuning.RadiusMetres + tuning.HeightMetres + .01F));
    }

    [Fact]
    public void The_shipped_tuning_drifts_as_the_default_and_a_ring_of_one_point_is_refused()
    {
        DaggerfallTuning shipped = DaggerfallTuning.Read(TestContentFiles.ReadCopy(Path.Combine(TestData.RepositoryRoot,
            "content/worldrpg/tuning/daggerfall.defaults/payload.json")));
        Assert.Equal(DaggerfallSpectreDriftTuning.Default, shipped.SpectreDrift);
        Assert.Throws<ArgumentOutOfRangeException>(() => (shipped.SpectreDrift with { Points = 1 }).Validate());
    }
}
