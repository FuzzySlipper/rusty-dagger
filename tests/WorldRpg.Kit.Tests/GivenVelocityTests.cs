using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Testing;
using WorldRpg.Kit.Controls;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>What the real Engine's motion says a body was given, through one ride: standing on something moving, stepping off it and landing.</summary>
public sealed class GivenVelocityTests
{
    private const float Step = 1f / 60f;
    private const float LiftSpeed = 3f;

    private static readonly CharacterObstacle Ground = new(1, At(Vector3.Zero), new(-10, -1, -30), new(60, 0, 30), true, Vector3.Zero, Vector3.Zero);

    [Fact]
    public void A_moving_lift_gives_its_rider_nothing_until_it_steps_off_and_the_ground_takes_that_back()
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem system = new(engine.Spatial, engine.Content, null,
                new(.5d, 8, 8, 1, new CharacterControllerTuning(RecoveryMaximumDistance: 1f)));
            CharacterShapeConfig shape = system.CurrentController.Shape;
            float centre = (system.StanceHeight(CharacterStance.Standing) * .5f) + shape.ContactSkin + shape.ClearancePadding;
            PlayerControlState player = new(new WorldPoint(0, 1 + centre, 0), 0, 0);
            int steps = 0;
            void Move(Vector2 intent = default)
            {
                CharacterObstacle lift = new(2, At(new(LiftSpeed * Step * steps++, 1, 0)), new(-2, -.25f, -2), new(2, 0, 2), true, new(LiftSpeed, 0, 0), Vector3.Zero);
                Assert.NotNull(system.Step(player, new(Step) { PlanarIntent = intent }, new(default, new[] { Ground, lift })));
            }

            for (int step = 0; step < 60; step++) Move();
            Assert.True(player.Motion.Grounded);
            Assert.InRange(player.Position!.Value.X, 2.5f, 3.5f);
            Assert.InRange(player.Motion.SupportPointVelocity.X, LiftSpeed - .1f, LiftSpeed + .1f);
            Assert.Equal(Vector3.Zero, player.Motion.Given());

            for (int step = 0; step < 300 && player.Motion.Grounded; step++) Move(new(0, 1));
            Assert.False(player.Motion.Grounded);
            for (int step = 0; step < 5; step++) Move();
            Assert.False(player.Motion.Grounded);
            Assert.True(player.Motion.Given().X > 1f, $"Nothing was brought from the lift: {player.Motion.Given()}.");

            for (int step = 0; step < 300 && !player.Motion.Grounded; step++) Move();
            Assert.True(player.Motion.Grounded);
            Assert.InRange(player.Position!.Value.Y, centre - .05f, centre + .05f);
            for (int step = 0; step < 120; step++) Move();
            Assert.Equal(Vector3.Zero, player.Motion.Given());
            Assert.True(new Vector2(player.Motion.ControlledVelocity.X, player.Motion.ControlledVelocity.Z).Length() < .01f);
        });
    }

    private static Transform At(Vector3 position) => new(position, Quaternion.Identity, Vector3.One);
}
