using System.Numerics;
using Daggerfall.Import.Normalized;

namespace Daggerfall.Import.Normalization;

/// <summary>What stands in a walker's way, seen from above: the outline of each triangle's part between two heights.</summary>
internal static class Footprints
{
    /// <summary>The outlines of the triangles that reach between two heights over the ground plane; a wall's is a line there and back.</summary>
    internal static IEnumerable<Vector2[]> Between(IReadOnlyList<NormalizedVector3> vertices, IReadOnlyList<NormalizedTriangle> triangles, float low, float high)
    {
        foreach (NormalizedTriangle triangle in triangles)
        {
            Vector3[] part = Above(Above([At(triangle.FirstVertex), At(triangle.SecondVertex), At(triangle.ThirdVertex)], 1F, low), -1F, -high);
            if (part.Length != 0) yield return [.. part.Select(corner => new Vector2(corner.X, corner.Z))];
        }

        Vector3 At(int vertex) => new(vertices[vertex].X, vertices[vertex].Y, vertices[vertex].Z);
    }

    /// <summary>How far a spot lies from an outline; 0 within it.</summary>
    internal static float Distance(Vector2 at, Vector2[] outline)
    {
        float nearest = float.MaxValue;
        bool left = false, right = false;
        for (int i = 0; i < outline.Length; i++)
        {
            Vector2 from = outline[i], along = outline[(i + 1) % outline.Length] - from, off = at - from;
            float length = along.LengthSquared();
            // Cutting at a corner leaves the same corner twice.
            if (length < 1e-9F)
            {
                nearest = MathF.Min(nearest, off.Length());
                continue;
            }

            nearest = MathF.Min(nearest, Vector2.Distance(off, along * Math.Clamp(Vector2.Dot(off, along) / length, 0F, 1F)));
            float side = (along.X * off.Y) - (along.Y * off.X);
            left |= side >= 0F;
            right |= side <= 0F;
        }

        return left && right ? nearest : 0F;
    }

    /// <summary>The part of a polygon whose height times <paramref name="sign"/> is at least a bound.</summary>
    private static Vector3[] Above(Vector3[] polygon, float sign, float bound)
    {
        List<Vector3> kept = [];
        for (int i = 0; i < polygon.Length; i++)
        {
            Vector3 one = polygon[i], next = polygon[(i + 1) % polygon.Length];
            float over = (one.Y * sign) - bound, nextOver = (next.Y * sign) - bound;
            if (over >= 0F) kept.Add(one);
            if ((over >= 0F) != (nextOver >= 0F)) kept.Add(Vector3.Lerp(one, next, over / (over - nextOver)));
        }

        return [.. kept];
    }
}
