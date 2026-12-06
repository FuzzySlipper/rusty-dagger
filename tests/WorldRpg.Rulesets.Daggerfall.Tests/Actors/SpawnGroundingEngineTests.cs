using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Testing;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using Xunit;
using Xunit.Abstractions;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Privateer's Hold over the real Engine, before its first step: its markers stand about a metre above the floor, and
/// an idle foe is never stepped, so one left at its marker floated until it noticed the player (#11459). Every walker
/// stands on its floor and every hovering flyer at its hover above it from the start.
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
}
