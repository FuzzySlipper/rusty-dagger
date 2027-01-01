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
/// Wiring checks that <see cref="SpatialMovementSystem"/> and <see cref="ActorMotor"/> delegate
/// <c>unresolved-character-controller-penetration</c> to Rusty Worlds <see cref="RustyWorlds.Places.BodyRecovery"/>.
/// Generic recovery rules (slabs, merged walls, ceilings, closed volumes, trails) are covered in Rusty Worlds itself.
/// </summary>
public sealed class SpatialMovementSystemRecoveryTests
{
    private static readonly SpatialTuning Tuning = new(.5d, 8, 8, 1, new CharacterControllerTuning(RecoveryMaximumDistance: .2f));
    private const float StandingCentre = .93f;
    private static readonly CharacterObstacle Floor = Box(1, new(-5, -1, -5), new(5, 0, 5));
    // Overhead beam whose penetration exceeds the Engine's 0.2 m recovery limit while within BodyRecovery's 1.25 m reach.
    private static readonly CharacterObstacle Beam = Box(2, new(-.25f, 1.2f, -.25f), new(.25f, 1.5f, .25f));

    [Fact]
    public void Player_and_actor_wedged_in_penetration_recover_through_Worlds_BodyRecovery()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, Tuning);
            CharacterStepEnvironment environment = new(default, new[] { Floor, Beam });
            PlayerControlState player = new(new WorldPoint(0, StandingCentre, 0), 0, 0);

            Assert.Null(system.Step(player, new ProductUpdateState(1f / 60f), environment));
            Assert.False(system.IsHeldInCollision);
            Vector3 stood = player.Position!.Value.ToVector();
            Assert.InRange(new Vector2(stood.X, stood.Z).Length(), .5f, 1.25f);
            Assert.NotNull(system.Step(player, new ProductUpdateState(1f / 60f) { PlanarIntent = new Vector2(0, 1) }, environment));

            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), new StatsComponent(), "health");
            ActorState actor = actors.CreateActor(42, new EntityTypeId("test"), new StatsComponent(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health");
            ActorMotor motor = new(engine.Spatial, system.Session, system.CurrentController, _ => environment);

            Assert.Equal(NavigationPathOutcome.StartBlocked, motor.Step(actor,
                new ActorNavigationRequest(new WorldPoint(0, 0, 1), .1f, 1, ActorNavigationMode.Flying)).Outcome);
            Vector3 feet = actor.Position.ToVector();
            Assert.InRange(new Vector2(feet.X, feet.Z).Length(), .5f, 1.25f);
            Assert.Equal(NavigationPathOutcome.Reached, motor.Step(actor,
                new ActorNavigationRequest(new WorldPoint(feet.X, feet.Y, feet.Z + 1), .1f, 1, ActorNavigationMode.Flying)).Outcome);
        });
    }

    [Fact]
    public void Deeply_buried_player_is_held_without_faulting()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null, Tuning);
            CharacterStepEnvironment environment = new(default, new[] { Floor, Box(2, new(-5, 0, -5), new(5, 5, 5)) });
            WorldPoint buried = new(0, StandingCentre, 0);
            PlayerControlState player = new(buried, 0, 0);

            for (int step = 0; step < 3; step++)
                Assert.Null(system.Step(player, new ProductUpdateState(1f / 60f) { PlanarIntent = new Vector2(0, 1) }, environment));

            Assert.Equal(buried, player.Position);
            Assert.True(system.IsHeldInCollision);
        });
    }

    private static CharacterObstacle Box(ulong entity, Vector3 min, Vector3 max) =>
        new(entity, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), min, max, true, Vector3.Zero, Vector3.Zero);
}
