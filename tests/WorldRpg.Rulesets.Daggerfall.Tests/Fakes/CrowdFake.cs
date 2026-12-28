using System.Numerics;
using System.Reflection;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// An Engine crowd over fake ground, which has no grids to find a way on: whoever goes somewhere walks straight there at
/// full speed from the first step. Nobody goes round anybody, and nobody walks into anybody either.
/// </summary>
internal class CrowdFake : DispatchProxy
{
    private readonly Dictionary<ulong, CrowdBody> _bodies = [];
    private readonly Dictionary<ulong, CrowdGoal> _goals = [];
    private readonly Dictionary<ulong, CrowdWalker> _walkers = [];

    /// <summary>How often everyone has walked on.</summary>
    internal int Steps { get; private set; }

    internal static ICrowdService Create() => Create<ICrowdService, CrowdFake>();

    protected override object? Invoke(MethodInfo? method, object?[]? arguments)
    {
        switch (method?.Name)
        {
            case nameof(ICrowdService.Create): return new Crowd(new CrowdHandle(1), () => { });
            case nameof(ICrowdService.SetBodies): Set((CrowdBodiesRequest)arguments![0]!); return null;
            case nameof(ICrowdService.SetGoals):
                foreach (CrowdGoal goal in ((CrowdGoalsRequest)arguments![0]!).Goals.Span) _goals[goal.Id] = goal;
                return null;
            case nameof(ICrowdService.Place):
                foreach (CrowdPlace place in ((CrowdPlacesRequest)arguments![0]!).Places.Span)
                    _walkers[place.Id] = _walkers[place.Id] with { Position = place.Position, Velocity = place.Velocity };
                return null;
            case nameof(ICrowdService.Step): Step(((CrowdStepRequest)arguments![0]!).Seconds); return null;
            case nameof(ICrowdService.ReadWalkers): return new ReadOnlyMemory<CrowdWalker>([.. _walkers.Values]);
            default: throw new NotSupportedException(method?.Name);
        }
    }

    private void Set(CrowdBodiesRequest request)
    {
        foreach (CrowdBody body in request.Bodies.Span)
        {
            _bodies[body.Id] = body;
            if (!_walkers.ContainsKey(body.Id)) _walkers[body.Id] = default(CrowdWalker) with { Id = body.Id, Position = body.Position };
        }
        foreach (ulong gone in request.Removed.Span)
        {
            _bodies.Remove(gone);
            _goals.Remove(gone);
            _walkers.Remove(gone);
        }
    }

    private void Step(float seconds)
    {
        Steps++;
        foreach ((ulong id, CrowdBody body) in _bodies)
        {
            if (body.Mover == CrowdMover.Product) continue;
            CrowdWalker walker = _walkers[id];
            Vector3 way = _goals.TryGetValue(id, out CrowdGoal goal) && goal.Aim == CrowdAim.Go ? goal.Point - walker.Position : Vector3.Zero;
            float far = way.Length();
            Vector3 velocity = far <= goal.Distance ? Vector3.Zero : way / far * MathF.Min(body.Speed, far / seconds);
            Vector3 next = walker.Position + velocity * seconds;
            if (Bumps(id, body.Radius, walker.Position, next)) (velocity, next) = (Vector3.Zero, walker.Position);
            _walkers[id] = walker with
            {
                Position = body.Mover == CrowdMover.Crowd ? next : walker.Position,
                Velocity = velocity,
                State = velocity == Vector3.Zero ? CrowdState.Stands : CrowdState.Walks,
            };
        }
    }

    private bool Bumps(ulong id, float radius, Vector3 from, Vector3 to) => _bodies.Values.Any(other => other.Id != id
        && Vector3.Distance(_walkers[other.Id].Position, to) is var near && near < radius + other.Radius && near < Vector3.Distance(_walkers[other.Id].Position, from));
}
