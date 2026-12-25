using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using RustyWorlds.Walking;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using Xunit;
using Xunit.Abstractions;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A pack of orcs set on the player in Privateer's Hold, over the real Engine, take turns in the player's melee circle
/// (#11470): no more close in to strike than fit round the player where their strikes, measured from body to body, reach, and
/// the rest stand outside the circle, facing the fight, until one of those gives up its slot.
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class MeleeCircleSessionEngineTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    /// <summary>Open floor in the room east of the rats' door.</summary>
    private static readonly Vector3 OpenFloor = new(31F, 12.8F, -10F);

    [Fact]
    public void A_pack_of_orcs_takes_turns_in_the_players_circle_and_the_rest_wait_outside_it_facing_the_fight()
    {
        AssembledWorld world = Shared.Value;
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = host.Call(engine =>
        {
            AssembledWorldRun started = world.StartInHold(engine, files);
            // The Engine's own sight, so each orc sees the player at its true distance.
            started.SeeThrough(engine.Perception);
            return started;
        });
        try
        {
            DaggerfallSession session = run.Session;
            ulong player = host.Call(_ => (ulong)session.State.Actors.Player.DurableId);
            long[] pack = host.Call(_ =>
            {
                session.State.PlayerControl.MoveTo(OpenFloor);
                // The player stands and takes it, so the fight goes on for as long as the test watches.
                var health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
                health.Maximum.BaseValue = 1_000_000;
                health.SetCurrent(health.Maximum.Value, clamp: true);
                // The hold's own population waits far off, so only the pack fights the player.
                foreach (ActorState other in session.State.Actors.All.Where(actor => actor.DurableId != (long)player))
                    other.ApplyPose(new(WorldPoint.From(OpenFloor + new Vector3(0, 0, 400)), 0));
                // Five round the player and two behind them, all in the room: its south wall is 3 m from the player.
                return Enumerable.Range(0, 7).Select(index =>
                {
                    float angle = (index < 5 ? index : index - 4.5F) * MathF.Tau / 7;
                    Vector3 at = OpenFloor + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * (index < 5 ? 4F : 6F);
                    long id = session.SpawnActor("orc", new ActorPose(WorldPoint.From(at), ActorHeading.Yaw(OpenFloor - at)));
                    session.EnemyBehavior.MakeHostile(id);
                    session.EnemyBehavior.Provoke(id, session.Calendar.MinuteNumber);
                    return id;
                }).ToArray();
            });

            MeleeCircle circle = session.EnemyBehavior.MeleeCircle;
            int most = 0;
            for (int step = 0; step < 6 * 60; step++)
            {
                host.Call(_ => run.Step());
                most = Math.Max(most, host.Call(_ => circle.HoldersOf(player).Count));
            }

            host.Call(_ =>
            {
                Vector3 at = session.State.PlayerControl.Position!.Value.ToVector();
                long[] holders = [.. circle.HoldersOf(player).Select(id => (long)id)], waiting = [.. circle.WaitingFor(player).Select(id => (long)id)];
                foreach (long id in pack)
                {
                    ActorState orc = session.State.Actors.Get(id);
                    Vector2 off = new(orc.Position.X - at.X, orc.Position.Z - at.Z);
                    output.WriteLine($"orc {id}: {session.EnemyBehavior.LastEvidence[id].State}, {off.Length():F2} m off, "
                        + (holders.Contains(id) ? "holds a slot" : waiting.Contains(id) ? "waiting" : "neither"));
                }
                // An orc is almost a metre either side of its feet, and its strike is measured from its body's front: four
                // fit round the player there, and their bodies keep apart.
                Assert.True(most <= 4, $"{most} held slots where four orcs fit.");
                Assert.Equal(4, holders.Length);
                Assert.Equal(3, waiting.Length);
                Vector3[] striking = [.. holders.Select(id => session.State.Actors.Get(id).Position.ToVector())];
                for (int first = 0; first < striking.Length; first++)
                    for (int second = first + 1; second < striking.Length; second++)
                    {
                        Vector3 apart = striking[first] - striking[second];
                        Assert.True(new Vector2(apart.X, apart.Z).Length() > 1.9F, "Two orcs holding slots stand in each other's bodies.");
                    }
                foreach (long id in waiting)
                {
                    ActorState orc = session.State.Actors.Get(id);
                    Vector3 toward = at - orc.Position.ToVector();
                    // Outside the circle, with no swing, turned to the fight.
                    Assert.True(new Vector2(toward.X, toward.Z).Length() > 1.5F, $"Waiting orc {id} stands inside the circle.");
                    Assert.NotEqual(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[id].State);
                    Assert.True(Vector3.Dot(ActorHeading.Forward(orc.Pose.HeadingYawRadians), Vector3.Normalize(toward with { Y = 0 })) > .7F,
                        $"Waiting orc {id} looks away from the fight.");
                }
            });
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>
    /// A person-class foe reaches 2 m and strikes at three quarters of it, measured from its body's front: its slot stands
    /// where that measure is within reach, so once there it swings rather than standing in its slot unable to (#11470).
    /// </summary>
    [Theory]
    [InlineData("encounter-warrior")]
    [InlineData("encounter-knight")]
    public void A_person_in_its_slot_strikes_the_player(string foe)
    {
        AssembledWorld world = Shared.Value;
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = host.Call(engine =>
        {
            AssembledWorldRun started = world.StartInHold(engine, files);
            started.SeeThrough(engine.Perception);
            return started;
        });
        try
        {
            DaggerfallSession session = run.Session;
            ulong player = host.Call(_ => (ulong)session.State.Actors.Player.DurableId);
            long id = host.Call(_ =>
            {
                session.State.PlayerControl.MoveTo(OpenFloor);
                var health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
                health.Maximum.BaseValue = 1_000_000;
                health.SetCurrent(health.Maximum.Value, clamp: true);
                foreach (ActorState other in session.State.Actors.All.Where(actor => actor.DurableId != (long)player))
                    other.ApplyPose(new(WorldPoint.From(OpenFloor + new Vector3(0, 0, 400)), 0));
                Vector3 at = OpenFloor + new Vector3(4F, 0, 0);
                long spawned = session.SpawnActor(foe, new ActorPose(WorldPoint.From(at), ActorHeading.Yaw(OpenFloor - at)));
                session.EnemyBehavior.MakeHostile(spawned);
                session.EnemyBehavior.Provoke(spawned, session.Calendar.MinuteNumber);
                return spawned;
            });

            MeleeCircle circle = session.EnemyBehavior.MeleeCircle;
            bool held = false, struck = false;
            for (int step = 0; step < 6 * 60 && !struck; step++)
            {
                host.Call(_ => run.Step());
                host.Call(_ =>
                {
                    held |= circle.HoldersOf(player).Contains((ulong)id);
                    struck |= session.EnemyBehavior.LastEvidence[id].State == EnemyBehaviorState.Attack;
                });
            }
            host.Call(_ =>
            {
                Vector3 off = session.State.Actors.Get(id).Position.ToVector() - session.State.PlayerControl.Position!.Value.ToVector();
                output.WriteLine($"{foe}: {session.EnemyBehavior.LastEvidence[id].State}, {new Vector2(off.X, off.Z).Length():F2} m off");
            });
            Assert.True(held, $"The {foe} never took a slot.");
            Assert.True(struck, $"The {foe} held its slot and never struck.");
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }
}
