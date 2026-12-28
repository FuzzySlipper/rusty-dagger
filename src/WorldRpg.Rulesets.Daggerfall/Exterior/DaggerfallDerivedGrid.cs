using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Walking;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// A grid derived from live collision in a box about the player, as the wild grid (<see cref="DaggerfallWildNavigation"/>) and
/// the indoor grid (<see cref="DaggerfallIndoorNavigation"/>) both are: where its box lies, when collision was last looked at,
/// and how often it was derived. Rusty Worlds' <see cref="WalkGrid"/> holds the grid itself and is the only writer of what
/// closes on it. It is derived on Engine workers off the update; the grid there is answers until that is done.
/// </summary>
/// <param name="parts">Everything that closes cells or the ways between them on this grid.</param>
internal sealed class DaggerfallDerivedGrid(ISpatialService spatial, SpatialMovementSystem movement, ulong id, DaggerfallDerivedNavigationTuning tuning,
    params IGridCells[] parts)
{
    /// <summary>How far past a standing body's centre a point may lie above the floor and still stand on the grid, in metres.</summary>
    private const double CentreMargin = .25;

    private double _sinceSeconds;

    internal WalkGrid Grid { get; } = new(spatial, movement.Session, Config(spatial, movement.CurrentController, id, tuning), parts);

    internal DaggerfallDerivedNavigationTuning Tuning => tuning;

    /// <summary>The receipt of the derivation the grid holds now, with its cost; null before the first is installed.</summary>
    internal CollisionNavigationReplaceReceipt? Installed => Grid.Usable ? Grid.Installed : null;

    /// <summary>How many derivations were asked for since the grid was last cleared.</summary>
    internal int Derivations { get; private set; }

    /// <summary>Where the box the grid covers, or is being derived over, is centred, in the session's frame, or null when there is none.</summary>
    internal Vector3? Centre { get; private set; }

    /// <summary>
    /// Whether <see cref="DaggerfallDerivedNavigationTuning.RefreshSeconds"/> have passed since this was last asked with them
    /// passed, or since the grid was derived, and collision has changed since that derivation.
    /// </summary>
    internal bool Stale(double seconds)
    {
        _sinceSeconds += seconds;
        if (_sinceSeconds < tuning.RefreshSeconds) return false;
        _sinceSeconds = 0;
        return Grid.CollisionChanged;
    }

    /// <summary>Whether a point across the ground is as far from the box's middle as the box is let lie behind, or there is no box.</summary>
    internal bool Left(Vector3 feet) => Centre is not { } centre || Vector2.Distance(new(feet.X, feet.Z), new(centre.X, centre.Z)) >= tuning.MoveDistance;

    /// <summary>Asks for the grid over a box about <paramref name="feet"/>.</summary>
    internal void Derive(Vector3 feet)
    {
        // The vertical range snaps to whole reaches, so a box that follows the player keeps it while it walks level.
        float floor = MathF.Floor(feet.Y / tuning.VerticalReach) * tuning.VerticalReach;
        Grid.Derive(new Vector3(feet.X - tuning.Radius, floor - tuning.VerticalReach, feet.Z - tuning.Radius),
            new Vector3(feet.X + tuning.Radius, floor + 2 * tuning.VerticalReach, feet.Z + tuning.Radius), deferred: true);
        Centre = feet;
        _sinceSeconds = 0;
        Derivations++;
    }

    /// <summary>The world's origin has moved, so the same ground lies this much further on.</summary>
    internal void MoveOrigin(Vector3 by)
    {
        if (Centre is not { } centre) return;
        Centre = centre + by;
        Grid.MoveOrigin(by);
    }

    internal void Clear()
    {
        if (Grid.Usable || Grid.Pending) Grid.Clear();
        Centre = null;
        _sinceSeconds = 0;
        Derivations = 0;
    }

    private static CollisionNavigationConfig Config(ISpatialService spatial, CharacterControllerConfig character, ulong id, DaggerfallDerivedNavigationTuning tuning) =>
        // On a ramp or a hill one also stands on the lower and the higher part of a cell.
        WalkGrid.ForSlopes(spatial.DefaultCollisionNavigationConfig() with
        {
            GridId = id,
            CellSize = tuning.CellSize,
            MaximumCells = tuning.Cells,
            Character = character,
            // What a walker steps up it steps down again, or it would be stuck on every low platform and at the top of steep stairs.
            MaximumDrop = character.Surface.MaximumStepHeight,
            // A room or open ground is crossed on the diagonal too, not in a staircase of straight steps.
            DiagonalNeighbors = true,
            // A walker chases the player's centre, half its standing body above its feet: that point stands on the grid.
            SnapAbove = character.Shape.StandingHeight * .5 + character.Shape.ContactSkin + CentreMargin,
        });
}
