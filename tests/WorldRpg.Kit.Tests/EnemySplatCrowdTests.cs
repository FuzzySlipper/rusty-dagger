using System.Reflection;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Presentation;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>Splat enemies playing their activities' clips.</summary>
public sealed class EnemySplatCrowdTests
{
    /// <summary>
    /// A creature with only its own walk (#11348: the giant bat and Dragonling 040) strikes with that walk, played once, and
    /// rests in it looping: after the strike its rest loops again rather than holding the strike's last frame.
    /// </summary>
    [Fact]
    public void A_strike_that_falls_back_to_the_rest_clip_loops_it_again_when_the_strike_ends()
    {
        Recorder engine = Recorder.Create();
        using EnemySplatCrowd crowd = new(() => engine.Service);
        EnemySplatFigure figure = new("creature-003", new Appearance(new AppearanceHandle(1), static () => { }),
            "walk", "walk", "walk", "walk", "walk", "walk", "walk", "walk", .25F, 1F);
        void Show(ActorActivityKind kind, uint sequence)
        {
            crowd.Show(9, 9, figure, new ActorActivity(kind, sequence, 1, 0, 0, 0), defeated: false);
            crowd.Publishing();
            crowd.Settle();
        }

        Show(ActorActivityKind.Idle, 0);
        Show(ActorActivityKind.Strike, 1);
        Show(ActorActivityKind.Idle, 0);
        Show(ActorActivityKind.Idle, 0);

        Assert.Equal(["walk Repeat", "walk Once", "walk Repeat"], engine.Plays);
    }

    public class Recorder : DispatchProxy
    {
        internal List<string> Plays { get; } = [];
        internal IAnimationService Service { get; private set; } = null!;

        internal static Recorder Create()
        {
            IAnimationService service = Create<IAnimationService, Recorder>();
            Recorder recorder = (Recorder)(object)service;
            recorder.Service = service;
            return recorder;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case nameof(IAnimationService.CreateInstance):
                    return new AnimationInstance(new AnimationInstanceHandle(1), static () => { });
                case nameof(IAnimationService.SetPlayback):
                    AnimationPlaybackRequest play = (AnimationPlaybackRequest)args![0]!;
                    Plays.Add($"{play.Clip} {play.LoopMode}");
                    return null;
                default:
                    throw new NotSupportedException(method?.Name);
            }
        }
    }
}
