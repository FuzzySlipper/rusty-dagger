using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using Xunit;
using Xunit.Abstractions;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Privateer's Hold over the real Engine, before its first step: its markers stand about a metre above the floor, and
/// an idle foe is never stepped, so one left at its marker floated until it noticed the player (#11459). Every walker
/// stands on its floor and every hovering flyer at its hover above it from the start. A restored game keeps each saved
/// actor's pose: a spawned flyer saved perched on the floor, or lying dead there, reloads where it was saved.
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class SpawnGroundingEngineTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    [Fact]
    public void The_holds_foes_stand_on_their_floor_or_hover_over_it_before_their_first_step()
    {
        AssembledWorld world = Shared.Value;
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun run = host.Call(engine => world.StartInHold(engine, files));
        try
        {
            DaggerfallSession session = run.Session;
            int walkers = 0, flyers = 0;
            host.Call(_ =>
            {
                foreach (ActorState actor in session.State.Actors.All)
                {
                    if (actor.DurableId == session.State.Actors.Player.DurableId
                        || !session.Roster.Definitions.TryGetValue(actor.DurableId, out var definition)
                        || world.Definitions.StandsAboveFloor(definition) is not float above) continue;
                    Vector3 at = actor.Position.ToVector();
                    SpatialHit floor = session.Spatial.CastRay(at + Vector3.UnitY * .2F, -Vector3.UnitY, 3F + above);
                    if (!floor.Present) continue;
                    output.WriteLine($"{definition.Id.Value} {actor.DurableId}: {at.Y - floor.Point.Y:F3} m over its floor, {above} wanted.");
                    Assert.True(MathF.Abs(at.Y - floor.Point.Y - above) < .02F,
                        $"{definition.Id.Value} {actor.DurableId} stands {at.Y - floor.Point.Y:F3} m over its floor at {at}, not {above}.");
                    if (above > 0) flyers++; else walkers++;
                }
            });
            Assert.True(walkers >= 10 && flyers >= 3, $"The hold placed {walkers} walkers and {flyers} hovering flyers over a floor.");
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    /// <summary>Open floor in the room east of the rats' door.</summary>
    private static readonly Vector3 OpenFloor = new(31F, 12.8F, -10F);

    [Fact]
    public void A_restored_spawned_flyer_keeps_its_saved_height_alive_or_defeated()
    {
        AssembledWorld world = Shared.Value;
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        RulesetSavePayload save;
        // Put on the floor after its last step and saved at once, before anything moves it.
        Dictionary<long, float> savedHeights = [];
        using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files }))
        {
            AssembledWorldRun run = host.Call(engine => world.StartInHold(engine, files));
            try
            {
                DaggerfallSession session = run.Session;
                string flyer = host.Call(_ => session.Roster.Definitions.Values
                    .First(definition => world.Definitions.StandsAboveFloor(definition) is > 0F).Id.Value);
                long perched = host.Call(_ => session.SpawnActor(flyer, new ActorPose(WorldPoint.From(OpenFloor + new Vector3(1.5F, 0, 0)), 0F)));
                long dead = host.Call(_ => session.SpawnActor(flyer, new ActorPose(WorldPoint.From(OpenFloor - new Vector3(1.5F, 0, 0)), 0F)));
                host.Call(_ => session.State.Actors.Get(dead).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0, clamp: true));
                for (int step = 0; step < 3; step++) host.Call(_ => run.Step());
                host.Call(_ =>
                {
                    foreach (long id in new[] { perched, dead })
                    {
                        ActorState actor = session.State.Actors.Get(id);
                        Vector3 at = actor.Position.ToVector();
                        SpatialHit floor = session.Spatial.CastRay(at + Vector3.UnitY * .2F, -Vector3.UnitY, 5F);
                        Assert.True(floor.Present, $"No floor under the spawned {flyer} at {at}.");
                        actor.ApplyPose(new ActorPose(new WorldPoint(at.X, floor.Point.Y, at.Z), actor.Pose.HeadingYawRadians));
                        savedHeights[id] = floor.Point.Y;
                    }
                    Assert.True(session.State.Actors.Get(dead).IsDefeated, "The second flyer should be dead when saved.");
                });
                save = host.Call(_ => session.CaptureSave());
            }
            finally
            {
                host.Call(_ => run.Dispose());
            }
        }

        using EngineTestHost resumedHost = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        AssembledWorldRun resumed = resumedHost.Call(engine => world.Restore(engine, files, save));
        try
        {
            resumedHost.Call(_ =>
            {
                foreach ((long id, float height) in savedHeights)
                {
                    float at = resumed.Session.State.Actors.Get(id).Position.Y;
                    output.WriteLine($"Flyer {id}: saved at y {height:F3}, restored at y {at:F3}.");
                    Assert.True(MathF.Abs(at - height) < .01F, $"Flyer {id} was saved at y {height:F3} and restored at y {at:F3}.");
                }
            });
        }
        finally
        {
            resumedHost.Call(_ => resumed.Dispose());
        }
    }
}
