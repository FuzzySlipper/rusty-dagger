using System.Numerics;
using RustyWorlds.Walking;

namespace WorldRpg.Kit.Actors;

/// <summary>
/// When ground is looked for beside an actor that no grid holds, or beside its goal.
/// <para>
/// Beside a goal only for one that goes to someone: they may stand right against a wall. To a spot nobody can stand on, such
/// as a place to run to or a townsperson's next waypoint, there is no way, and whoever picked it picks another.
/// </para>
/// <para>
/// Beside the actor only when it didn't walk there itself, as one that was thrown or set down. A route leads across places
/// its grid doesn't hold, such as the lower part of a cell on a steep ramp or the corner between two cells. The nearest good
/// ground may lie behind it there, and it would turn back again and again. So it goes straight on for its goal, and looks for
/// ground after all if that leads back to no grid in <see cref="LongestOff"/> steps.
/// </para>
/// </summary>
/// <param name="footing">What finds the ground.</param>
public sealed class ActorFooting(IFooting footing) : IFooting
{
    /// <summary>How many steps one that walked off its grid goes straight on before ground is looked for.</summary>
    private const int LongestOff = 120;

    /// <summary>How far from where its last step ended an actor may stand and still have walked there, in metres.</summary>
    private const float Moved = .01f;

    private readonly Dictionary<ulong, (Vector3 Feet, int Off)> _walked = [];

    /// <summary>Whether the walker whose step is found next goes to someone.</summary>
    internal bool ToSomeone { get; set; }

    public Vector3? StandIn(in FootingAsk ask) => (ask.For == FootingFor.Goal ? !ToSomeone : WalkedThere(ask.Walker.Id, ask.Near)) ? null : footing.StandIn(ask);

    public bool SetDown(in Walker walker, Vector3 floor, Vector3 at, ulong step) => footing.SetDown(walker, floor, at, step);

    public void Forget(ulong walker)
    {
        _walked.Remove(walker);
        footing.Forget(walker);
    }

    /// <summary>A step of a walker has ended here: along a grid, or straight on off every one.</summary>
    public void Ended(ulong walker, Vector3 feet, bool onGrid)
    {
        if (onGrid) _walked[walker] = (feet, 0);
        else if (_walked.TryGetValue(walker, out (Vector3 Feet, int Off) last)) _walked[walker] = (feet, last.Off + 1);
    }

    /// <summary>The world's origin has moved, and everyone with it.</summary>
    public void MoveOrigin(Vector3 by)
    {
        foreach ((ulong walker, (Vector3 feet, int off)) in _walked.ToArray()) _walked[walker] = (feet + by, off);
    }

    /// <summary>Whether a walker off every grid walked there from one, and not long ago. If not, it hasn't until a grid holds it again.</summary>
    private bool WalkedThere(ulong walker, Vector3 feet)
    {
        if (!_walked.TryGetValue(walker, out (Vector3 Feet, int Off) last)) return false;
        if (last.Off < LongestOff && Vector3.DistanceSquared(last.Feet, feet) <= Moved * Moved) return true;
        _walked.Remove(walker);
        return false;
    }
}
