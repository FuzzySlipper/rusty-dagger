using System.Numerics;
using RustyWorlds.Walking;

namespace WorldRpg.Kit.Actors;

/// <summary>
/// Ground beside a goal nobody can stand on, only for a walker that goes to someone: they may stand right against a wall. To
/// a spot nobody can stand on, such as a place to run to or a townsperson's next waypoint, there is no way, and whoever
/// picked it picks another.
/// </summary>
/// <param name="footing">What finds the ground.</param>
public sealed class FootingForSomeone(IFooting footing) : IFooting
{
    /// <summary>Whether the walker whose step is found next goes to someone.</summary>
    internal bool ToSomeone { get; set; }

    public Vector3? StandIn(in FootingAsk ask) => ask.For == FootingFor.Goal && !ToSomeone ? null : footing.StandIn(ask);

    public bool SetDown(in Walker walker, Vector3 floor, Vector3 at, ulong step) => footing.SetDown(walker, floor, at, step);

    public void Forget(ulong walker) => footing.Forget(walker);
}
