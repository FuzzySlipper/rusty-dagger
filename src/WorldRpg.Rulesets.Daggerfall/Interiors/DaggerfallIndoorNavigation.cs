using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The indoor grid: navigation the Engine derives from live collision in a box about the player in a dungeon or a
/// building, tried before the site's composed grid (<see cref="Grids"/>). The composed grid is baked block by block from
/// floors alone, so two rooms whose floors meet under a thin wall are neighbouring cells, and a walker posed along that
/// link passes through the wall; the Engine checks each link of a derived grid with the walker's body. The composed grid
/// still carries a walker outside the box. Shut doors are not collision the Engine derives from: each one's cells are
/// refused on the grid's traversal overlay while it stands shut (<see cref="Update"/>), so no walker's route passes it and
/// no sound reaches through it (<see cref="SoundReaches"/>). The grid is derived on Engine workers off the update, again
/// once the player has gone far enough from the box's middle, or after a while once collision has changed since, and
/// cleared outdoors.
/// </summary>
internal sealed class DaggerfallIndoorNavigation(ISpatialService spatial, SpatialMovementSystem movement, DaggerfallDerivedNavigationTuning tuning,
    Func<DaggerfallDoorRuntime> doors)
{
    /// <summary>The indoor grid's id, beside the site's composed grid and the wild grid.</summary>
    internal const ulong GridId = 3;

    /// <summary>How far past a standing body's centre a point may lie above the floor and still stand on the grid, in metres.</summary>
    private const double CentreMargin = .25;

    /// <summary>
    /// How far either side of a shut door's middle its cells are sought, in metres, so a door standing on the edge between
    /// two cells shuts both.
    /// </summary>
    private const float DoorPlaneSlack = .02F;

    /// <summary>How far apart the points sought along a door's width are, and how far in from its jambs the first lies, in metres.</summary>
    private const float DoorSampleSpacing = .2F, DoorJamb = .1F;

    /// <summary>How high above a door's foot its cells are sought, in metres: the door's foot stands a hair above its floor.</summary>
    private const float DoorFootLift = .05F;

    /// <summary>The most cells a sound route may visit: every cell within a stealth check's reach of the listener.</summary>
    internal const uint SoundVisited = 8192;

    private Vector3? _centre;
    private double _sinceSeconds;
    private bool _pending;
    private bool _published;
    private ulong _collisionRevision;
    private int? _doorRevision;
    // Each door's cells on the installed grid, found once it installs, before any is refused.
    private readonly Dictionary<DaggerfallRdbDoorId, PlanarNavCell[]> _doorCells = [];
    private readonly List<ulong> _grids = [];

    /// <summary>The receipt of the derivation the grid holds now, with its cost; null before the first is installed.</summary>
    internal CollisionNavigationReplaceReceipt? Installed { get; private set; }

    /// <summary>How many derivations were asked for since the player came indoors.</summary>
    internal int Derivations { get; private set; }

    /// <summary>Whether a derivation is running or waiting to install.</summary>
    internal bool Pending => _pending;

    /// <summary>Where the box the grid covers is centred, in the session's frame, or null when there is none.</summary>
    internal Vector3? Centre => _centre;

    /// <summary>How many cells the shut doors refuse now.</summary>
    internal int RefusedCells { get; private set; }

    internal DaggerfallDerivedNavigationTuning Tuning => tuning;

    /// <summary>
    /// The grids a walker's step tries in order: the indoor grid where there is one, then <paramref name="others"/> (the
    /// site's composed grid, and outdoors the wild grid).
    /// </summary>
    internal IReadOnlyList<ulong> Grids(IReadOnlyList<ulong> others)
    {
        if (!_published) return others;
        _grids.Clear();
        _grids.Add(GridId);
        _grids.AddRange(others);
        return _grids;
    }

    /// <summary>
    /// One admitted update: outdoors the grid is cleared; indoors a finished derivation is taken up and its doors found,
    /// another asked for once the player has gone <see cref="DaggerfallDerivedNavigationTuning.MoveDistance"/> from the
    /// box's middle, or once <see cref="DaggerfallDerivedNavigationTuning.RefreshSeconds"/> have passed and collision has
    /// changed since, and the shut doors' cells are refused again whenever a door has moved.
    /// </summary>
    internal void Update(WorldPoint? player, bool indoors, double seconds)
    {
        if (!indoors || player is not WorldPoint at)
        {
            Clear();
            return;
        }
        if (_pending)
        {
            CollisionNavigationReadout readout = spatial.ReadCollisionNavigation(new CollisionNavigationReadRequest(movement.Session, GridId));
            if (!readout.Pending)
            {
                _pending = false;
                if (!readout.Refused)
                {
                    Installed = readout.Installed;
                    _published = true;
                    FindDoors();
                }
            }
        }
        Vector3 feet = at.ToVector();
        _sinceSeconds += seconds;
        bool moved = _centre is not { } centre || Vector2.Distance(new(feet.X, feet.Z), new(centre.X, centre.Z)) >= tuning.MoveDistance
            || MathF.Abs(feet.Y - centre.Y) >= tuning.VerticalReach;
        if (!_pending && (moved || Stale())) Derive(feet);
        if (_published) ShutDoors();
    }

    /// <summary>
    /// Whether sound carries from <paramref name="from"/> to <paramref name="to"/> within <paramref name="metres"/> along
    /// the indoor grid: around walls and through open doorways, never through a shut door. Where there is no indoor grid,
    /// or either end stands on none of it (a flyer high above its floor, a point beyond the box), nothing here says
    /// otherwise and it carries.
    /// </summary>
    internal bool SoundReaches(Vector3 from, Vector3 to, double metres)
    {
        if (!_published || Installed is null) return true;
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

    /// <summary>Whether the refresh is due and collision has changed since the last derivation.</summary>
    private bool Stale()
    {
        if (_sinceSeconds < tuning.RefreshSeconds) return false;
        _sinceSeconds = 0;
        return CollisionRevision != _collisionRevision;
    }

    private ulong CollisionRevision => spatial.ReadProjection(new(movement.Session)).CollisionRevision;

    private void Derive(Vector3 feet)
    {
        // The vertical range snaps to whole reaches, so a box that follows the player keeps it while it walks level.
        float floor = MathF.Floor(feet.Y / tuning.VerticalReach) * tuning.VerticalReach;
        Vector3 min = new(feet.X - tuning.Radius, floor - tuning.VerticalReach, feet.Z - tuning.Radius);
        Vector3 max = new(feet.X + tuning.Radius, floor + 2 * tuning.VerticalReach, feet.Z + tuning.Radius);
        CharacterControllerConfig character = movement.CurrentController;
        CollisionNavigationConfig config = spatial.DefaultCollisionNavigationConfig() with
        {
            GridId = GridId,
            CellSize = tuning.CellSize,
            MaximumCells = tuning.Cells,
            Character = character,
            // A room is crossed on the diagonal too, not in a staircase of straight steps.
            DiagonalNeighbors = true,
            // A walker chases the player's centre, half its standing body above its feet: that point stands on the grid.
            SnapAbove = character.Shape.StandingHeight * .5 + character.Shape.ContactSkin + CentreMargin,
        };
        _ = spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(movement.Session, min, max, config, Deferred: true));
        _pending = true;
        _collisionRevision = CollisionRevision;
        _centre = feet;
        _sinceSeconds = 0;
        Derivations++;
    }

    /// <summary>
    /// Each door's cells on the grid just installed, which refuses none yet: the cells points across its middle stand
    /// in, from jamb to jamb at its foot, as it stands shut, so a grid installed while a door stands open still finds
    /// the doorway rather than the swung leaf. A door the box does not reach has none.
    /// </summary>
    private void FindDoors()
    {
        _doorCells.Clear();
        _doorRevision = null;
        spatial.ClearNavigationTraversal(new NavigationTraversalClearRequest(movement.Session, GridId));
        foreach (DaggerfallDoorView door in doors().All)
        {
            (Vector3 low, Vector3 high) = door.ClosedBounds;
            Vector3 extent = high - low;
            // A shut door is a slab: its thin side faces the rooms it parts, its width runs along the wall.
            bool thinAlongX = extent.X <= extent.Z;
            float middle = thinAlongX ? (low.X + high.X) * .5F : (low.Z + high.Z) * .5F;
            float from = (thinAlongX ? low.Z : low.X) + DoorJamb, to = (thinAlongX ? high.Z : high.X) - DoorJamb;
            HashSet<PlanarNavCell> cells = [];
            for (float along = from; along <= to + 1e-4F; along += DoorSampleSpacing)
                foreach (float side in new[] { -DoorPlaneSlack, DoorPlaneSlack })
                {
                    Vector3 point = thinAlongX ? new(middle + side, low.Y + DoorFootLift, along) : new(along, low.Y + DoorFootLift, middle + side);
                    NavigationStepResult here = spatial.EvaluateNavigationStep(new NavigationStepRequest(movement.Session, point, point, 1F, 1, GridId));
                    if (here.Outcome == NavigationPathOutcome.Reached && !here.Path.IsEmpty) cells.Add(here.Path.Span[0]);
                }
            if (cells.Count > 0) _doorCells[door.Id] = [.. cells];
        }
    }

    /// <summary>Refuses the cells of every door standing shut, and only those, whenever a door has moved since they were last refused.</summary>
    private void ShutDoors()
    {
        DaggerfallDoorRuntime runtime = doors();
        if (_doorRevision == runtime.Revision) return;
        _doorRevision = runtime.Revision;
        NavigationTraversalCell[] refused = [.. runtime.All
            .Where(door => door.Motion == DaggerfallDoorMotion.Closed && _doorCells.ContainsKey(door.Id))
            .SelectMany(door => _doorCells[door.Id]).Distinct()
            .Select(cell => new NavigationTraversalCell(cell, Allowed: false, TraversalCost: 1))];
        RefusedCells = refused.Length;
        if (refused.Length == 0) spatial.ClearNavigationTraversal(new NavigationTraversalClearRequest(movement.Session, GridId));
        else spatial.ReplaceNavigationTraversal(new NavigationTraversalReplaceRequest(movement.Session, refused, GridId));
    }

    private void Clear()
    {
        if (_published || _pending) spatial.ClearNavigation(new NavigationClearRequest(movement.Session, GridId));
        _published = _pending = false;
        _centre = null;
        _sinceSeconds = 0;
        _doorCells.Clear();
        _doorRevision = null;
        Installed = null;
        Derivations = 0;
        RefusedCells = 0;
    }
}
