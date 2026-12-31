using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Between;
using RustyWorlds.Walking;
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
        // Nothing stands in its way: its body goes where and as fast as it is told.
        fake.StepResult = (request, receipt) =>
        {
            CharacterControllerCommand command = request.Command;
            Vector3 way = ActorHeading.Forward(command.HeadingYawRadians) * command.PlanarIntent.Y + Vector3.UnitY * command.Movement.VerticalIntent;
            Vector3 gone = way * command.Movement.Speed * command.StepSeconds;
            return receipt with { Transform = receipt.Transform with { Translation = request.Position + gone }, Displacement = gone, Motion = request.Motion };
        };
        DaggerfallSpectreDriftTuning tuning = DaggerfallSpectreDriftTuning.Default;
        // Rusty Worlds is asked for each step, and can hold one back.
        bool held = false;
        List<Vector3> asked = [];
        ActorSteps steps = new(new Wayfinder(new WalkGround(new Barriers(fake.Service, spatial.Session)), new WalkRules
            {
                MayStep = (_, to) =>
                {
                    asked.Add(to);
                    return !held;
                },
            }),
            new ActorCrowd(actors.Live, _ => new BodySize(.3F, 1.8F)),
            new ActorMotor(fake.Service, spatial.Session, spatial.CurrentController, _ => CharacterStepEnvironment.Empty), (_, _) => []);
        DaggerfallSpectreDrift drift = new(steps, tuning, id => id == Spectre);
        Assert.True(drift.Drifts(Spectre));
        Assert.False(drift.Drifts(Spectre + 1));

        List<ActorActivityKind> rests = [];
        float farthest = 0F;
        bool up = false;
        for (ulong step = 1; step <= 60 * 30; step++)
        {
            drift.Step(actor, ActorNavigationMode.Flying, 1, step, 1F / 60F);
            ActorActivityKind rest = actor.Activity.At(1, step).Kind;
            if (rests.Count == 0 || rests[^1] != rest) rests.Add(rest);
            Vector3 at = actor.Position.ToVector();
            Assert.InRange(at.Y, home.Y, home.Y + tuning.HeightMetres + .001F);
            // Once it is up it stays there: flight never reaches the floor itself.
            up |= at.Y >= home.Y + tuning.HeightMetres - .1F;
            if (up) Assert.InRange(at.Y, home.Y + tuning.HeightMetres - .1F, home.Y + tuning.HeightMetres + .001F);
            farthest = MathF.Max(farthest, Vector3.Distance(at with { Y = home.Y }, home));
        }

        // It drifts away and back about its ring, never farther than across it, lingering between drifts.
        Assert.InRange(farthest, tuning.RadiusMetres, 2F * tuning.RadiusMetres + .01F);
        Assert.Contains(ActorActivityKind.Move, rests);
        Assert.True(rests.Count >= 3, $"rests {string.Join(", ", rests)}");
        Assert.All(rests.Zip(rests.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
        Assert.True(up);
        Assert.Empty(fake.NavigationRequests); // It asks for no route.

        // The world's origin moves, and the spectre with it: its ring moves too, so it drifts on about the same place.
        Vector3 delta = new(-400F, -712F, 400F);
        actor.ApplyPose(new ActorPose(WorldPoint.From(actor.Position.ToVector() + delta), actor.HeadingYawRadians));
        drift.Rebase(delta);
        for (ulong step = 60 * 30 + 1; step <= 60 * 50; step++)
        {
            drift.Step(actor, ActorNavigationMode.Flying, 1, step, 1F / 60F);
            Assert.InRange(Vector3.Distance(actor.Position.ToVector(), home + delta), 0F, 2F * tuning.RadiusMetres + tuning.HeightMetres + .01F);
        }

        // Every step it took was one Worlds let it take: where it is told to stay, it stays.
        Assert.True(asked.Count > 60 * 10, $"Rusty Worlds was asked for {asked.Count} steps.");
        held = true;
        int before = asked.Count;
        Vector3 stood = actor.Position.ToVector();
        for (ulong step = 60 * 50 + 1; step <= 60 * 60; step++) drift.Step(actor, ActorNavigationMode.Flying, 1, step, 1F / 60F);
        Assert.True(asked.Count > before);
        Assert.Equal(stood, actor.Position.ToVector());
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
