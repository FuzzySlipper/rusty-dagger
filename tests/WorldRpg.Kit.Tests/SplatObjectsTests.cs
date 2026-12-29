using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Presentation;
using Xunit;
using static WorldRpg.Kit.Tests.SplatCrowdTests;

namespace WorldRpg.Kit.Tests;

/// <summary>
/// An object that passes from one figure to another between two snapshots (#13099). The people of a place come to have the
/// numbers of the animals of one just gone, which another crowd draws, and the Engine lets an object have one instance.
/// </summary>
public sealed class SplatObjectsTests
{
    private const ulong Object = 40;

    [Fact]
    public void An_object_passes_from_one_crowd_to_the_other_and_back_with_one_instance_at_a_time()
    {
        AnimationRecorder engine = AnimationRecorder.Create();
        SplatObjects objects = new(() => engine.Service);
        using SplatCrowd people = new(objects, _ => 0, 0F);
        using EnemySplatCrowd animals = new(objects);
        SplatFigure woman = Figure("455", 1);
        people.Use(woman);
        void Snapshot(Action show)
        {
            show();
            people.Publishing();
            animals.Publishing();
            people.Settle();
            animals.Settle();
        }

        Snapshot(() => animals.Show(Object, 0, Horse, Resting, defeated: false));
        Snapshot(() => people.Show(Object, 7, 1.7F, walking: false));
        Assert.False(animals.Drawn(0));
        Snapshot(() => people.Show(Object, 7, 1.7F, walking: false));
        Snapshot(() => animals.Show(Object, 0, Horse, Resting, defeated: false));
        Assert.True(animals.Drawn(0));
        Snapshot(() => { });

        Assert.Equal(["instance 1 of 2 on 40", "replace 1 with instance 2 of 1 on 40", "replace 2 with instance 3 of 2 on 40", "release 3"],
            engine.Calls.Where(call => call.Contains("instance", StringComparison.Ordinal) || call.StartsWith("release", StringComparison.Ordinal)));
    }

    [Fact]
    public void Another_walker_given_an_object_walks_by_its_own_seed()
    {
        AnimationRecorder engine = AnimationRecorder.Create();
        using SplatCrowd crowd = new(new(() => engine.Service), actor => (int)actor, .06F);
        SplatFigure figure = Figure("385", 1);
        crowd.Use(figure);
        foreach (long actor in new[] { 1L, 2L })
        {
            engine.Calls.Clear();
            crowd.Show(Object, actor, 1.7F, walking: false);
            crowd.Publishing();
            crowd.Settle();
            SplatGait gait = figure.Gait((int)actor, .06F);
            Assert.Contains($"speed {gait.Rate:0.##}", Assert.Single(engine.Calls, call => call.StartsWith("play", StringComparison.Ordinal)));
            Assert.EndsWith($"at {gait.Phase:0.##}", engine.Calls.Single(call => call.StartsWith("play", StringComparison.Ordinal)));
        }
    }

    private static readonly ActorActivity Resting = new(ActorActivityKind.Idle, 0, 1, 0, 0, 0);

    private static EnemySplatFigure Horse { get; } = new("creature-202", new Appearance(new AppearanceHandle(2), static () => { }),
        "idle", "idle", "idle", "idle", "idle", "idle", "idle", "idle", .25F, 1F);
}
