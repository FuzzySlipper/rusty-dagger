using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>A body drawn on a skeleton blocks activation sight with its parts, not the box around them (#11349).</summary>
public sealed class ActivationSightBodyTests
{
    private const long Bat = 20;

    [Fact]
    public void A_winged_body_blocks_sight_with_each_wing_so_a_target_seen_between_them_stays_in_sight()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(DaggerfallActorIdentity.PlayerEntityId, new EntityTypeId("player"), TestSessions.HealthyMechanics(), "health", DaggerfallActorFactory.PlayerCapabilities);
        actors.CreateActor(Bat, new EntityTypeId("bat"), TestSessions.HealthyMechanics(), new ActorPose(new WorldPoint(0f, 0f, 5f), 0f), "health", DaggerfallActorFactory.NonPlayerCapabilities);
        // Two raised wings, a metre apart, with the air between them open.
        PosedActorBody wings = new(
        [
            new PosedBodyPart(1, "wing_L", SpatialShape.Box(new Vector3(.05f, .5f, .1f), Vector3.Zero), SpatialPose.At(new Vector3(-.5f, 1.5f, 5f))),
            new PosedBodyPart(2, "wing_R", SpatialShape.Box(new Vector3(.05f, .5f, .1f), Vector3.Zero), SpatialPose.At(new Vector3(.5f, 1.5f, 5f))),
        ], new Vector3(-.55f, 1f, 4.9f), new Vector3(.55f, 2f, 5.1f));
        DaggerfallActivationSight sight = new(() => null!, new DaggerfallNpcRegistry(), actors, new Dictionary<long, DaggerfallActorDefinition>(),
            new Bodies(Bat, wings));

        SpatialEntityCollider[] blockers = sight.ActorOccluders().ToArray();
        Assert.Equal(2, blockers.Length);
        Assert.All(blockers, blocker => Assert.Equal((ulong)Bat, blocker.Entity));
        // Looking from the eye at a target beyond, through the gap: no blocker stands on the line. Through a wing: one does.
        Vector3 eye = new(0f, 1.5f, 0f);
        Assert.DoesNotContain(blockers, blocker => Crosses(eye, new Vector3(0f, 1.5f, 10f), blocker));
        Assert.Contains(blockers, blocker => Crosses(eye, new Vector3(-1f, 1.5f, 10f), blocker));
    }

    private static bool Crosses(Vector3 from, Vector3 to, SpatialEntityCollider box)
    {
        Vector3 direction = to - from;
        double near = 0d, far = 1d;
        for (int axis = 0; axis < 3; axis++)
        {
            double o = from[axis], d = direction[axis], lo = box.Min[axis], hi = box.Max[axis];
            if (Math.Abs(d) < 1e-9) { if (o < lo || o > hi) return false; continue; }
            double a = (lo - o) / d, b = (hi - o) / d;
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
        }
        return near <= far;
    }

    private sealed class Bodies(long actor, PosedActorBody body) : IPosedActorBodies
    {
        public PosedActorBody? Posed(long id) => id == actor ? body : null;
    }
}
