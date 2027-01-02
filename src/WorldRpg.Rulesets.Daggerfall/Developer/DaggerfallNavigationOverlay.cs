using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The <c>navigation</c> overlay set: the grid walkers path on about the player, as the Engine's spatial map reads it.
/// Each walkable cell is a green mark at its floor, a cell the traversal overlay refuses (a shut door's) a red one; a
/// link between two neighbouring cells that static collision crosses at body height is a red bar, since a walker posed
/// along it goes through a wall. Each door is marked open (green) or shut (red) with whether the grid lets a walker
/// through it; each enemy that stepped by the grid draws the path it follows in cyan. The cell layer is read again once
/// the player has moved half a cell, a door has moved, or the grid has been published again; nothing here changes play.
/// </summary>
internal sealed class DaggerfallNavigationOverlay(ISpatialService engine, SpatialMovementSystem spatial, DaggerfallSiteCrossing sites,
    ActorsState actors, DaggerfallEnemyBehaviorModule enemyBehavior)
{
    /// <summary>How far about the player the grid is read and drawn, in metres.</summary>
    internal const float Radius = 12F;
    /// <summary>How far above and below the player's feet a floor is read, in metres.</summary>
    private const float Band = 3F;
    /// <summary>The heights above the floor a link is checked for collision at: a rat's back and a standing body's chest.</summary>
    private static readonly float[] LinkHeights = [.3F, 1.2F];
    /// <summary>How far above a path cell's floor its line is drawn, and how far down a floor is looked for.</summary>
    private const float PathLift = .15F, FloorSearch = 4F;
    /// <summary>How far either side of a door the grid is asked to carry a walker through it, in metres.</summary>
    private const float DoorReach = 1.2F;

    /// <summary>The most cells a path drawn here may look through.</summary>
    private const uint PathVisited = 8192;

    private readonly List<OverlayItem> _cells = [];
    private (Vector3 Feet, int Doors, ulong Navigation)? _read;

    internal void Draw(List<OverlayItem> items, Vector3 feet)
    {
        if (engine.ReadNavigationGrids(new NavigationGridsRequest(spatial.Session)).ToArray().FirstOrDefault(grid => grid.Latest) is not { CellSize: > 0 } grid)
        {
            items.Add(OverlayItem.Label(OverlayPlace.World, feet + Vector3.UnitY * 2F, "no navigation grid", Ink.Refused, onTop: true));
            return;
        }
        DaggerfallDoorRuntime doors = sites.Projection.Doors;
        if (_read is not { } read || Vector2.Distance(new(read.Feet.X, read.Feet.Z), new(feet.X, feet.Z)) >= grid.CellSize * .5
            || MathF.Abs(read.Feet.Y - feet.Y) >= 1F || read.Doors != doors.Revision || read.Navigation != grid.NavigationRevision)
        {
            ReadCells(feet, grid);
            _read = (feet, doors.Revision, grid.NavigationRevision);
        }
        items.AddRange(_cells);
        DrawDoors(items, feet, doors, grid.GridId);
        DrawPaths(items, feet, (float)grid.CellSize);
    }

    /// <summary>
    /// The cells about the player from one spatial map read, a map cell to a grid column, and each link to the east or
    /// south neighbour whose floor is within a step that static collision crosses at body height and the grid joins
    /// directly all the same.
    /// </summary>
    private void ReadCells(Vector3 feet, NavigationGridInfo grid)
    {
        _cells.Clear();
        double size = grid.CellSize;
        uint across = (uint)Math.Ceiling(2 * Radius / size);
        Vector3 origin = new((float)(Math.Floor((feet.X - Radius) / size) * size), feet.Y, (float)(Math.Floor((feet.Z - Radius) / size) * size));
        SpatialMapCell[] cells = engine.ReadMap(new SpatialMapRequest(spatial.Session, origin, size, across, across,
            feet.Y + LinkHeights[0], feet.Y + LinkHeights[^1], feet.Y - Band, feet.Y + Band, ReadOnlyMemory<SpatialEntityCollider>.Empty)).Cells.ToArray();
        float step = spatial.CurrentController.Surface.MaximumStepHeight + .05F;
        int walkable = 0, refused = 0, crossing = 0;
        for (int row = 0; row < across; row++)
        for (int column = 0; column < across; column++)
        {
            if (Floor(column, row) is not { } at) continue;
            bool allowed = cells[row * across + column].NavigationAllowedSamples > 0;
            _cells.Add(OverlayItem.Marker(OverlayPlace.World, at, allowed ? .12F : .3F, allowed ? Ink.Ready : Ink.Refused, onTop: !allowed));
            if (allowed) walkable++; else refused++;
            foreach ((int nextColumn, int nextRow) in new[] { (column + 1, row), (column, row + 1) })
            {
                if (nextColumn >= across || nextRow >= across || Floor(nextColumn, nextRow) is not { } next || MathF.Abs(next.Y - at.Y) > step) continue;
                if (!CrossesCollision(at, next) || !Linked(grid.GridId, at, next)) continue;
                crossing++;
                Vector3 lift = Vector3.UnitY * PathLift;
                _cells.Add(OverlayItem.Segment(OverlayPlace.World, at + lift, next + lift, Ink.Refused, onTop: true));
            }
        }
        _cells.Add(OverlayItem.Label(OverlayPlace.World, feet + Vector3.UnitY * 2.2F,
            $"grid {grid.GridId} · {walkable} walkable · {refused} refused · {crossing} links through walls", Ink.Query, onTop: true));

        // The floor nearest the player's of a map cell the grid holds, at the cell's middle.
        Vector3? Floor(int column, int row)
        {
            SpatialMapCell cell = cells[row * across + column];
            if (cell.NavigationSamples == 0) return null;
            double y = Math.Abs(cell.MinimumSupportY - feet.Y) <= Math.Abs(cell.MaximumSupportY - feet.Y) ? cell.MinimumSupportY : cell.MaximumSupportY;
            return new((float)(origin.X + (column + .5) * size), (float)y, (float)(origin.Z + (row + .5) * size));
        }
    }

    /// <summary>
    /// Whether the grid joins two neighbouring floors directly, not around what stands between them: its route from one
    /// to the other is reached in at most two cells.
    /// </summary>
    private bool Linked(ulong grid, Vector3 first, Vector3 second)
    {
        NavigationStepResult route = engine.EvaluateNavigationStep(new NavigationStepRequest(spatial.Session, first, second, 1F, LinkVisited, grid));
        return route.Outcome == NavigationPathOutcome.Reached && route.Path.Length <= 2;
    }

    /// <summary>How many cells the check that the grid joins two neighbours directly may visit.</summary>
    private const uint LinkVisited = 8;

    /// <summary>Whether the scene's static collision stands between two neighbouring floors at any of the body heights.</summary>
    private bool CrossesCollision(Vector3 first, Vector3 second)
    {
        foreach (float height in LinkHeights)
        {
            Vector3 start = first with { Y = MathF.Max(first.Y, second.Y) + height }, end = second with { Y = start.Y };
            Vector3 way = end - start;
            if (spatial.CastRay(start, Vector3.Normalize(way), way.Length()) is { Present: true }) return true;
        }
        return false;
    }

    /// <summary>
    /// Each door near the player, open or shut, and whether the grid carries a walker from one side of it to the other:
    /// through a shut door it should not.
    /// </summary>
    private void DrawDoors(List<OverlayItem> items, Vector3 feet, DaggerfallDoorRuntime doors, ulong grid)
    {
        foreach (DaggerfallDoorView door in doors.All)
        {
            RustyWorlds.Walking.Door leaf = door.ClosedLeaf;
            Vector3 centre = (leaf.Min + leaf.Max) * .5F, extent = leaf.Max - leaf.Min;
            if (Vector2.Distance(new(centre.X, centre.Z), new(feet.X, feet.Z)) > Radius) continue;
            bool shut = door.Motion == DaggerfallDoorMotion.Closed;
            // A shut door is a slab: its thin side faces the rooms it parts, turned by ClosedLeaf.Turn.
            Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -leaf.Turn);
            Vector3 normal = Vector3.Transform(extent.X <= extent.Z ? Vector3.UnitX : Vector3.UnitZ, rotation);
            Vector3 floor = centre with { Y = leaf.Min.Y };
            Vector3 near = floor - normal * DoorReach, far = floor + normal * DoorReach;
            NavigationStepResult through = engine.EvaluateNavigationStep(new NavigationStepRequest(spatial.Session, near, far, DoorReach * 4, 256, grid));
            bool passes = through.Outcome == NavigationPathOutcome.Reached;
            Color color = shut ? Ink.Refused : Ink.Ready;
            items.Add(OverlayItem.WireBox(OverlayPlace.World, centre, extent * .5F, rotation, color, onTop: true));
            if (door.Motion == DaggerfallDoorMotion.Open && door.StreetLeaf is null)
            {
                RustyWorlds.Walking.Door open = door.CurrentLeaf;
                items.Add(OverlayItem.WireBox(OverlayPlace.World, (open.Min + open.Max) * .5F, (open.Max - open.Min) * .5F,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, -open.Turn), Ink.Unfocused, onTop: true));
            }
            items.Add(OverlayItem.Segment(OverlayPlace.World, near + Vector3.UnitY * PathLift, far + Vector3.UnitY * PathLift,
                passes ? shut ? Ink.Refused : Ink.Ready : Ink.Unfocused, onTop: true));
            items.Add(OverlayItem.Label(OverlayPlace.World, centre + Vector3.UnitY * (extent.Y * .5F + .3F),
                $"door {(shut ? "shut" : "open")} · grid {(passes ? "passes" : $"stops ({through.Outcome})")}", color, onTop: true));
        }
    }

    /// <summary>
    /// The path each enemy near the player has before it on the grid it last stepped by, through its cells' middles at their
    /// floors. A step says only where it goes next, so the whole path is asked for here. The Engine
    /// names a path's cells, not where they stand: the next waypoint it gave places the grid's columns, and a short ray
    /// from a step above the cell before finds each one's floor.
    /// </summary>
    private void DrawPaths(List<OverlayItem> items, Vector3 feet, float size)
    {
        foreach ((long id, EnemyBehaviorEvidence evidence) in enemyBehavior.LastEvidence)
        {
            if (evidence.Navigation is not { Grid: ulong grid } last || !actors.TryGet(id, out ActorState? actor) || actor.IsDefeated) continue;
            Vector3 at = actor.Position.ToVector();
            if (Vector2.Distance(new(at.X, at.Z), new(feet.X, feet.Z)) > Radius) continue;
            NavigationStepResult step = engine.EvaluateNavigationStep(new NavigationStepRequest(spatial.Session, at, last.Goal, size, PathVisited, grid));
            if (step.Path.IsEmpty) continue;
            PlanarNavCell[] path = step.Path.ToArray();
            (double nextX, double nextZ) = PlaytestRouteTurn.Centre(step.NextPathCell, size);
            Vector2 offset = new(step.NextWaypoint.X - (float)nextX, step.NextWaypoint.Z - (float)nextZ);
            Vector3 lift = Vector3.UnitY * PathLift, previous = at;
            foreach (PlanarNavCell cell in path)
            {
                (double x, double z) = PlaytestRouteTurn.Centre(cell, size);
                Vector3 centre = new((float)x + offset.X, previous.Y, (float)z + offset.Y);
                SpatialHit floor = spatial.CastRay(centre + Vector3.UnitY * 1F, -Vector3.UnitY, FloorSearch);
                if (floor.Present && !floor.StartSolid) centre.Y = floor.Point.Y;
                items.Add(OverlayItem.Segment(OverlayPlace.World, previous + lift, centre + lift, Ink.Query, onTop: true));
                previous = centre;
            }
            items.Add(OverlayItem.Marker(OverlayPlace.World, step.NextWaypoint + lift, .2F, Ink.Query, onTop: true));
            items.Add(OverlayItem.Label(OverlayPlace.World, at + Vector3.UnitY * .6F, $"{last.Outcome} · {path.Length} cells · {evidence.Route}",
                Ink.Query, onTop: true));
        }
    }
}
