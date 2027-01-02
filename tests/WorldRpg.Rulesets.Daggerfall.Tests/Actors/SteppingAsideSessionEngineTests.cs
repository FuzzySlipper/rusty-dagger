using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using Xunit.Abstractions;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Somebody who fights and has nobody to go after stands in the rats' door in Privateer's Hold, over the real Engine, and a rat
/// wants through to the player (#13020).
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class SteppingAsideSessionEngineTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());
    private static readonly Vector3 Door = new(25.5F, 12.8F, -9.6F);

    [Fact]
    public void One_who_steps_aside_is_drawn_walking_for_as_long_as_they_do_and_standing_afterwards()
    {
        using Doorway door = new();
        int longest = 0, running = 0;
        uint walk = 0;
        for (int step = 0; step < 600; step++)
        {
            (float moved, ActorActivity drawn) = door.Step();
            bool walks = moved > ActorSteps.LeastWalk / 60F;
            Assert.Equal(walks ? ActorActivityKind.Move : ActorActivityKind.Idle, drawn.Kind);
            // One walk, not one begun anew in each step.
            if (walks && running > 0) Assert.Equal(walk, drawn.Sequence);
            (running, walk) = (walks ? running + 1 : 0, drawn.Sequence);
            longest = Math.Max(longest, running);
        }
        output.WriteLine($"At most {longest} steps aside on end.");
        Assert.True(longest > 5, $"They stepped aside for {longest} steps on end: this proves nothing.");
        Assert.Equal(0, running);
    }

    [Fact]
    public void One_who_is_still_in_a_blow_holds_their_ground_until_it_is_over()
    {
        using Doorway door = new();
        const int blow = 180;
        door.Strike(blow);
        for (int step = 0; step < blow - 1; step++) Assert.Equal(0F, door.Step().Moved);
        float after = 0F;
        for (int step = 0; step < 420; step++) after += door.Step().Moved;
        output.WriteLine($"{after:F2} m once the blow was over.");
        Assert.True(after > .1F, "Nobody pressed them: this proves nothing.");
    }

    private sealed class Doorway : IDisposable
    {
        private readonly EngineTestHost _host;
        private readonly AssembledWorldRun _run;
        private readonly ActorState _stands;

        internal Doorway()
        {
            AssembledWorld world = Shared.Value;
            Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
            _host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
            _run = _host.Call(engine =>
            {
                AssembledWorldRun started = world.StartInHold(engine, files);
                started.SeeThrough(engine.Perception);
                return started;
            });
            DaggerfallSession session = _run.Session;
            _host.Call(_ =>
            {
                session.State.PlayerControl.MoveTo(Door - Vector3.UnitX * 6F);
                Track health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
                health.Maximum.BaseValue = 1_000_000;
                health.SetCurrent(health.Maximum.Value, clamp: true);
                foreach (ActorState other in session.State.Actors.All.Where(actor => actor.DurableId != session.State.Actors.Player.DurableId))
                    other.ApplyPose(new(WorldPoint.From(Door + new Vector3(0, 0, 400)), 0));
                session.Sites.Projection.Doors.Open(session.Sites.Projection.Doors.All.Single(door => door.Id.ToString().EndsWith(":109", StringComparison.Ordinal)).Id,
                    DaggerfallDoorOperationSource.Player);
            });
            // The door swings open, and the grid takes it up.
            for (int step = 0; step < 120; step++) Advance();
            _stands = _host.Call(_ =>
            {
                long stands = session.SpawnActor("encounter-warrior", new ActorPose(WorldPoint.From(Door), 0F));
                session.EnemyBehavior.Overrides.SetPassive(stands, true);
                Vector3 behind = Door + Vector3.UnitX * 3F;
                // Use an intelligent melee pursuer (orc) that pushes straight through the doorway; beasts circle around blocked lanes.
                long comes = session.SpawnActor("orc", new ActorPose(WorldPoint.From(behind), ActorHeading.Yaw(Door - behind)));
                session.EnemyBehavior.MakeHostile(comes);
                session.EnemyBehavior.Provoke(comes, session.Calendar.MinuteNumber);
                return session.State.Actors.Get(stands);
            });
        }

        /// <summary>One step: how far the one in the door went in it, and what they are drawn doing at its end.</summary>
        internal (float Moved, ActorActivity Drawn) Step()
        {
            Vector3 before = _host.Call(_ => _stands.Position.ToVector());
            Advance();
            return _host.Call(_ =>
            {
                Vector3 went = _stands.Position.ToVector() - before;
                return (new Vector2(went.X, went.Z).Length(), _run.Doing(_stands));
            });
        }

        internal void Strike(int steps)
        {
            Step();
            _host.Call(_ =>
            {
                ActorActivity now = _run.Doing(_stands);
                _stands.Activity.Start(ActorActivityKind.Strike, OuterUpdate(121).Generation, 122, (ulong)steps);
                return now;
            });
        }

        private void Advance()
        {
            _host.Call(_ => _run.Step());
            while (_run.Session.IndoorNavigation.Pending && _host.Call(engine => engine.Spatial.ReadCollisionNavigation(
                new CollisionNavigationReadRequest(_run.Session.Spatial.Session, DaggerfallIndoorNavigation.GridId)).Pending)) Thread.Sleep(1);
        }

        public void Dispose()
        {
            _host.Call(_ => _run.Dispose());
            _host.Dispose();
        }
    }
}
