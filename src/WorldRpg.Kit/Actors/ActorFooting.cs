using System.Numerics;
using RustyWorlds.Walking;

namespace WorldRpg.Kit.Actors;

/// <summary>
/// When ground is looked for beside an actor that no grid holds: only when it didn't walk there itself, as one that was thrown
/// or set down.
/// <para>
/// A route leads across places its grid doesn't hold, such as the lower part of a cell on a steep ramp or the corner between
/// two cells. The nearest good ground may lie behind it there, and one that backs off down a steep ramp turned back to it
/// again and again (#12956). So it goes straight on for its goal, and looks for ground after all if that leads back to no
/// grid in <see cref="LongestOff"/> steps.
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

    public Vector3? StandIn(in FootingAsk ask) => ask.For == FootingFor.Start && WalkedThere(ask.Walker.Id, ask.Near) ? null : footing.StandIn(ask);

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
