using System.Numerics;
using Daggerfall.Import.Normalized;

namespace Daggerfall.Import.Normalization;

/// <summary>
/// The way through a city gate that stands open. The automap marks the gatehouse as built on, its mouths but roughly, so
/// a town's clear cells end at its walls. In the gatehouse the ground cells count instead that join the clear ground
/// before either mouth, wherever someone has room beside its walls and its open leaves. What shuts the way at night is
/// the runtime's.
/// </summary>
internal static class RmbGateway
{
    /// <summary>How much farther than half a cell from everything a cell's middle lies, in metres, so that rounding lets no wall slip between two.</summary>
    private const float Margin = 0.05F;

    /// <summary>Changes the clear cells of a block's ground, where its gatehouses stand, to the ways through them.</summary>
    /// <param name="ground">The block's derived cells on its ground plane.</param>
    /// <param name="clear">Those its clear automap cells hold.</param>
    internal static void Open(IEnumerable<DaggerfallWorldBlockGate> gates, IReadOnlySet<(int Column, int Row)> ground,
        HashSet<(int Column, int Row)> clear, NavigationDerivationConfig config)
    {
        foreach (DaggerfallWorldBlockGate gate in gates)
        {
            NormalizedBounds house = gate.Open.LocalBounds;
            Vector2[][] standing = [.. Footprints.Between(gate.Open.Collision.Vertices, gate.Open.Collision.Triangles, config.SupportProbeDrop, config.RequiredHeadroom)];
            HashSet<(int Column, int Row)> inside = [], room = [];
            foreach ((int Column, int Row) cell in ground)
            {
                Vector2 at = Local(cell, gate, config.CellSize);
                if (at.X < house.Minimum.X || at.X > house.Maximum.X) continue;
                if (at.Y >= house.Minimum.Z && at.Y <= house.Maximum.Z) inside.Add(cell);
                else if (!clear.Contains(cell) || at.Y < house.Minimum.Z - config.CellSize || at.Y > house.Maximum.Z + config.CellSize) continue;
                if (standing.All(outline => Footprints.Distance(at, outline) > (config.CellSize / 2F) + Margin)) room.Add(cell);
            }

            HashSet<(int Column, int Row)> reached = [.. room.Except(inside)];
            Queue<(int Column, int Row)> next = new(reached);
            while (next.TryDequeue(out (int Column, int Row) cell))
                foreach ((int Column, int Row) beside in Beside(cell))
                    if (room.Contains(beside) && reached.Add(beside)) next.Enqueue(beside);
            clear.ExceptWith(inside);
            clear.UnionWith(reached);
        }
    }

    private static IEnumerable<(int Column, int Row)> Beside((int Column, int Row) cell) =>
        [(cell.Column - 1, cell.Row), (cell.Column + 1, cell.Row), (cell.Column, cell.Row - 1), (cell.Column, cell.Row + 1)];

    /// <summary>A cell's middle in the gate's own frame, from above.</summary>
    private static Vector2 Local((int Column, int Row) cell, DaggerfallWorldBlockGate gate, float cellSize)
    {
        Vector3 local = Vector3.Transform(new Vector3(((cell.Column + 0.5F) * cellSize) - gate.Position.X, 0F, ((cell.Row + 0.5F) * cellSize) - gate.Position.Z),
            Quaternion.Conjugate(gate.Rotation.ToQuaternion()));
        return new(local.X, local.Z);
    }
}
