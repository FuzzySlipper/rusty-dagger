using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Between;
using RustyWorlds.Walking;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The wild grid: navigation the Engine derives from live collision (the streamed ground's heightfield, rocks, trees and
/// buildings alike) in a box about the player outdoors, so a walker past a location's own navigation paths around what
/// stands in its way. It stands beside the location's composed grid on its own id (rusty-engine #10942): a walker's step
/// tries the location's grid first and this one after (<see cref="Grids"/>). It is derived again once the player has gone
/// far enough from the box's middle, or after a while once collision has changed since (the ground streams in behind the
/// player), and cleared indoors. While the player stands on the location's own grid, which carries the walkers about it
/// there, one is derived only when a walker near the player stands off every grid the walkers have
/// (<see cref="WalkerOffEveryGrid"/>). A shut house door closes the ways through it here as one does indoors
/// (<see cref="DaggerfallIndoorNavigation"/>), or a route would lead people through its leaf.
/// </summary>
internal sealed class DaggerfallWildNavigation(ISpatialService spatial, SpatialMovementSystem movement, DaggerfallDerivedNavigationTuning tuning,
    ShutDoors doors)
{
    /// <summary>The wild grid's id, beside a location's composed grid on its own.</summary>
    internal const ulong GridId = 2;

    /// <summary>How many cells are looked through for a way out of somewhere (<see cref="WayTo"/>): more than any house holds.</summary>
    private const uint WayOutCells = 8192;

    /// <summary>The body a wall stands in the way of (<see cref="WayTo"/>).</summary>
    private static readonly BodySize Person = new(.3F, 1.8F);

    private readonly DaggerfallDerivedGrid _derived = new(spatial, movement, GridId, tuning, doors);
    private bool _onComposition;
    private Vector3? _player, _wanted;
    private WalkGround? _ground;
    private readonly ulong[] _both = new ulong[2], _composition = new ulong[1];

    /// <summary>The grid itself, for ground near someone who stands off it.</summary>
    internal WalkGrid Grid => _derived.Grid;

    /// <inheritdoc cref="DaggerfallDerivedGrid.Installed"/>
    internal CollisionNavigationReplaceReceipt? Installed => _derived.Installed;

    /// <summary>How many derivations were asked for since the player went outdoors.</summary>
    internal int Derivations => _derived.Derivations;

    /// <summary>Whether a derivation is running or waiting to install.</summary>
    internal bool Pending => _derived.Grid.Pending;

    /// <inheritdoc cref="DaggerfallDerivedGrid.Centre"/>
    internal Vector3? Centre => _derived.Centre;

    internal DaggerfallDerivedNavigationTuning Tuning => tuning;

    /// <summary>Whether the grid is derived at all, for a developer comparing its cost; never saved.</summary>
    internal bool Enabled { get; set; } = true;

    /// <summary>The grids a walker's step tries in order: the location's own, then the wild grid where there is one.</summary>
    internal IReadOnlyList<ulong> Grids(ulong composition)
    {
        _both[0] = _composition[0] = composition;
        _both[1] = GridId;
        return _derived.Grid.Usable ? _both : _composition;
    }

    /// <summary>
    /// One admitted update: indoors the grid is cleared; outdoors a finished derivation is taken up, and another asked
    /// for once the player has gone <see cref="DaggerfallDerivedNavigationTuning.MoveDistance"/> from the box's middle, or
    /// once <see cref="DaggerfallDerivedNavigationTuning.RefreshSeconds"/> have passed and collision has changed since. While
    /// the player stands on the <paramref name="composition"/> grid, one is asked for when a walker within the radius
    /// stood off every grid since the last update outside the box the grid has, if any, and the one it has is refreshed
    /// as outside.
    /// </summary>
    internal void Update(WorldPoint? player, bool outdoors, double seconds, ulong composition)
    {
        if (!outdoors || !Enabled || player is not WorldPoint feet)
        {
            Clear();
            return;
        }
        _derived.Grid.Update();
        if (Pending) return;
        Vector3 at = feet.ToVector();
        _player = at;
        Vector3? wanted = _wanted;
        _wanted = null;
        if (_onComposition && !OnComposition(at, composition))
        {
            _onComposition = false;
            _derived.Derive(at);
            return;
        }
        bool stale = _derived.Stale(seconds);
        if (!_onComposition)
        {
            if (!_derived.Left(at) && !stale) return;
            if (!OnComposition(at, composition))
            {
                _derived.Derive(at);
                return;
            }
            _onComposition = true;
        }
        // On the location's grid: derived for a walker no grid takes beyond the box there is, and the one there is
        // refreshed as collision changes, as outside.
        if ((wanted is { } walker && !Covers(walker)) || (_derived.Grid.Usable && stale)) _derived.Derive(at);
    }

    /// <summary>
    /// A walker stood at <paramref name="at"/> off every grid and walked straight: one within the radius of the player
    /// asks for the wild grid about the player even while the player stands on the location's grid.
    /// </summary>
    internal void WalkerOffEveryGrid(Vector3 at)
    {
        if (_player is { } player && Vector2.Distance(new(at.X, at.Z), new(player.X, player.Z)) <= tuning.Radius) _wanted = at;
    }

    /// <summary>Whether the box the grid has, or is being derived over, reaches a point (a cell in from its edge).</summary>
    private bool Covers(Vector3 point) => (_derived.Grid.Usable || Pending) && Centre is { } centre
        && MathF.Abs(point.X - centre.X) < tuning.Radius - tuning.CellSize && MathF.Abs(point.Z - centre.Z) < tuning.Radius - tuning.CellSize;

    /// <summary>
    /// Whether someone on foot has a way to a place, and how near they get when they have none. It goes by the wild grid alone,
    /// which is made from the walls themselves: a town's own grid leads through some of its houses' walls. Neither is said when
    /// it can't be told: no wild grid is there, one is being derived, it holds either end's ground not at all, or they stand
    /// against a wall and the cell they are counted on lies across it.
    /// </summary>
    internal WayOut WayTo(WorldPoint from, WorldPoint to)
    {
        if (!_derived.Grid.Usable || Pending) return default;
        Vector3 at = from.ToVector();
        _ground ??= new WalkGround(new Barriers(spatial, movement.Session, doors));
        NavigationWaypointReadout way = _ground.Ask(GridId, at, to.ToVector(), 1F, WayOutCells);
        if (way.Outcome == NavigationPathOutcome.Reached) return new(true, null);
        if (way.Outcome != NavigationPathOutcome.NoPath || !way.NearestPresent) return default;
        NavigationWaypointReadout nearer = _ground.Ask(GridId, at, way.Nearest, 1F, WayOutCells);
        return nearer.Outcome == NavigationPathOutcome.Reached && !_ground.Walled(Person, at, nearer.NextWaypoint)
            ? new(false, WorldPoint.From(way.Nearest)) : default;
    }

    /// <summary>Whether the player stands on the location's own grid.</summary>
    private bool OnComposition(Vector3 feet, ulong composition) => spatial.EvaluateNavigationStep(new NavigationStepRequest(movement.Session,
        feet, feet, 1F, 1, composition)).Outcome is not (NavigationPathOutcome.StartNotWalkable or NavigationPathOutcome.GoalNotWalkable
        or NavigationPathOutcome.ProjectionUnavailable);

    /// <summary>
    /// The world's origin has moved, so the same ground, and everyone on it, lies this much further on. It moves by whole
    /// metres, which are whole cells here, so the Engine keeps every column it has and the grid is there at once.
    /// </summary>
    internal void MoveOrigin(Vector3 by)
    {
        _player += by;
        _wanted += by;
        _derived.MoveOrigin(by);
    }

    private void Clear()
    {
        _onComposition = false;
        _player = _wanted = null;
        _derived.Clear();
    }
}
