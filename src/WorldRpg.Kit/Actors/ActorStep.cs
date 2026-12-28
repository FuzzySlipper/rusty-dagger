using System.Numerics;
using Rusty.Engine;

namespace WorldRpg.Kit.Actors;

/// <summary>What came of one step an actor asked for.</summary>
/// <param name="Outcome">What the Engine said of the way to its goal; for one that goes straight, whether its body got on.</param>
/// <param name="Goal">Where it was going.</param>
/// <param name="NextWaypoint">Where its route goes next, before it makes room for others; for one with no route, where it stands now.</param>
/// <param name="Grid">The navigation grid it went by; none, it went straight or needed no way: it stands, or goes the last bit to its place.</param>
/// <param name="Straight">Whether its body went straight for it by no grid, as one in the air or off every grid does.</param>
public readonly record struct ActorStep(NavigationPathOutcome Outcome, Vector3 Goal, Vector3 NextWaypoint, ulong? Grid, bool Straight = false);
