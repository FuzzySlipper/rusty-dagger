using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Walking;
using WorldRpg.Kit;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The indoor grid: navigation the Engine derives from live collision in a box about the player in a dungeon or a
/// building, tried before the site's composed grid (<see cref="Grids"/>). The composed grid is baked block by block from
/// floors alone, so two rooms whose floors meet under a thin wall are neighbouring cells, and a walker posed along that
/// link passes through the wall; the Engine checks each link of a derived grid with the walker's body. The composed grid
/// still carries a walker outside the box, or where the indoor grid has no ground near. Shut doors are not collision the Engine derives from: while one stands shut
/// the Engine closes on the grid what a wall of its shape would (<see cref="ShutDoors"/>), so no walker's route passes it and no
/// sound reaches through it (<see cref="SoundReaches"/>). The grid is derived again once the player has gone far enough from the box's
/// middle, or after a while once collision has changed since, and cleared outdoors.
/// </summary>
internal sealed class DaggerfallIndoorNavigation(ISpatialService spatial, SpatialMovementSystem movement, DaggerfallDerivedNavigationTuning tuning,
    ShutDoors doors, DaggerfallOpenDoorLeaves? openLeaves = null, Func<int>? shutDoorCount = null)
{
    /// <summary>The indoor grid's id, beside the site's composed grid and the wild grid.</summary>
    internal const ulong GridId = 3;

    /// <summary>The most cells a sound route may visit: every cell within a stealth check's reach of the listener.</summary>
    internal const uint SoundVisited = 8192;

    private readonly DaggerfallDerivedGrid _derived = openLeaves is null
        ? new(spatial, movement, GridId, tuning, doors)
        : new(spatial, movement, GridId, tuning, doors, openLeaves);
    private readonly List<ulong> _grids = [];
    private static readonly ulong[] Alone = [GridId];

    /// <summary>The grid itself, for ground near someone who stands off it.</summary>
    internal WalkGrid Grid => _derived.Grid;

    /// <inheritdoc cref="DaggerfallDerivedGrid.Installed"/>
    internal CollisionNavigationReplaceReceipt? Installed => _derived.Installed;

    /// <summary>How many derivations were asked for since the player came indoors.</summary>
    internal int Derivations => _derived.Derivations;

    /// <summary>Whether a derivation is running or waiting to install.</summary>
    internal bool Pending => _derived.Grid.Pending;

    /// <inheritdoc cref="DaggerfallDerivedGrid.Centre"/>
    internal Vector3? Centre => _derived.Centre;

    /// <summary>How many doors stand shut on the grid now.</summary>
    internal int DoorsShut => !_derived.Grid.Usable || _derived.Grid.Solids == 0 ? 0
        : shutDoorCount is not null ? shutDoorCount() : _derived.Grid.Solids;

    /// <summary>How many open dungeon/interior door leaves are held solid on the grid now.</summary>
    internal int OpenLeavesSolid => _derived.Grid.Usable && openLeaves is not null ? openLeaves.OpenCount : 0;

    internal DaggerfallDerivedNavigationTuning Tuning => tuning;

    /// <summary>
    /// The grids a walker's step toward a point tries: the indoor grid alone while it knows the ground at both ends. One pressed
    /// into a corner may stand where it has no cell, and the composed grid may have one there with a link through the wall, so
    /// ground near on the same side of every wall is enough: the walker goes by that.
    /// </summary>
    internal IReadOnlyList<ulong> Grids(IReadOnlyList<ulong> others, Walker walker, Vector3 toward, WalkGround ground, IFooting footing)
    {
        return Knows(walker.Feet) && Knows(toward) ? Alone : Grids(others);

        bool Knows(Vector3 at) => _derived.Grid.Covers(at)
            && (ground.Holds(GridId, at) || footing.StandIn(new(GridId, walker, at, at, FootingFor.Start)) is not null);
    }

    /// <summary>
    /// The grids a step tries in order: the indoor grid where there is one, then <paramref name="others"/> (the
    /// site's composed grid, and outdoors the wild grid).
    /// </summary>
    internal IReadOnlyList<ulong> Grids(IReadOnlyList<ulong> others)
    {
        if (!_derived.Grid.Usable) return others;
        _grids.Clear();
        _grids.Add(GridId);
        _grids.AddRange(others);
        return _grids;
    }

    /// <summary>
    /// One admitted update: outdoors the grid is cleared; indoors a finished derivation is taken up, the shut doors
    /// are handed in again if one has opened or shut, and another derivation is asked for once the player has gone
    /// <see cref="DaggerfallDerivedNavigationTuning.MoveDistance"/> from the box's middle, or once
    /// <see cref="DaggerfallDerivedNavigationTuning.RefreshSeconds"/> have passed and collision has changed since.
    /// </summary>
    internal void Update(WorldPoint? player, bool indoors, double seconds)
    {
        if (!indoors || player is not WorldPoint at)
        {
            _derived.Clear();
            return;
        }
        _derived.Grid.Update();
        Vector3 feet = at.ToVector();
        bool stale = _derived.Stale(seconds), moved = _derived.Left(feet) || MathF.Abs(feet.Y - _derived.Centre!.Value.Y) >= tuning.VerticalReach;
        if (!Pending && (moved || stale)) _derived.Derive(feet);
    }

    /// <summary>
    /// Whether sound carries from <paramref name="from"/> to <paramref name="to"/> within <paramref name="metres"/> along
    /// the indoor grid: around walls and through open doorways, never through a shut door. Where there is no indoor grid,
    /// or either end stands on none of it (a flyer high above its floor, a point beyond the box), nothing here says
    /// otherwise and it carries.
    /// </summary>
    internal bool SoundReaches(Vector3 from, Vector3 to, double metres)
    {
        if (!_derived.Grid.Usable) return true;
        NavigationStepResult route = spatial.EvaluateNavigationStep(new NavigationStepRequest(movement.Session, from, to, 1F, SoundVisited, GridId));
        return route.Outcome switch
        {
            NavigationPathOutcome.Reached => Length(route.Path.Span) <= metres,
            NavigationPathOutcome.StartNotWalkable or NavigationPathOutcome.GoalNotWalkable or NavigationPathOutcome.ProjectionUnavailable => true,
            _ => false,
        };
    }

    /// <summary>How far a route runs through its cells' middles, in metres, its diagonal steps the longer.</summary>
    private double Length(ReadOnlySpan<PlanarNavCell> path)
    {
        double metres = 0;
        for (int index = 1; index < path.Length; index++)
        {
            (double x0, double z0) = PlaytestRouteTurn.Centre(path[index - 1], tuning.CellSize);
            (double x1, double z1) = PlaytestRouteTurn.Centre(path[index], tuning.CellSize);
            metres += Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
        }
        return metres;
    }
}
