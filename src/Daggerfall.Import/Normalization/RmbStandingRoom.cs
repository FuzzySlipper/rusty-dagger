using System.Numerics;
using Daggerfall.Import.Normalized;

namespace Daggerfall.Import.Normalization;

/// <summary>
/// Where on a block's ground a person has room, and can walk from there to the block's edge with every house door shut.
/// The automap a block's clear cells come from is a coarse picture: some of its clear cells hold a wall, or lie in a
/// house or a closed yard, and whoever started on one stood there for good (#12892).
/// </summary>
internal sealed class RmbStandingRoom
{
    /// <summary>Metres between the spots looked at. The block's side is a whole number of them.</summary>
    private const float Step = 0.2F;

    /// <summary>A person's half width, and the heights between which something is in their way: they step over what is lower.</summary>
    private const float Radius = 0.28F, StepHeight = 0.4F, Height = 1.8F;

    private readonly int _side;
    private readonly bool[] _reached;

    internal RmbStandingRoom(float blockSide, NormalizedMesh ground, IEnumerable<DaggerfallWorldBlockDoor> doors)
    {
        _side = (int)MathF.Round(blockSide / Step) + 1;
        bool[] taken = new bool[_side * _side];
        foreach (Vector2[] outline in Footprints.Between(ground.Vertices, ground.Triangles, StepHeight, Height)) Take(taken, outline);
        foreach (DaggerfallWorldBlockDoor door in doors)
            if (Leaf(door) is { } leaf) Take(taken, leaf);
        _reached = FromTheEdge(taken);
    }

    /// <summary>Whether someone at a spot, in metres from the block's left and near edges, has room and a way out.</summary>
    internal bool Holds(float x, float z) => _reached[((int)MathF.Round(z / Step) * _side) + (int)MathF.Round(x / Step)];

    private void Take(bool[] taken, Vector2[] outline)
    {
        // The block's frame runs from its near edge to -Z.
        (int firstX, int lastX) = Spots(outline.Min(at => at.X), outline.Max(at => at.X));
        (int firstZ, int lastZ) = Spots(-outline.Max(at => at.Y), -outline.Min(at => at.Y));
        for (int z = firstZ; z <= lastZ; z++)
        for (int x = firstX; x <= lastX; x++)
            taken[(z * _side) + x] |= Footprints.Distance(new(x * Step, -z * Step), outline) < Radius;
    }

    private (int First, int Last) Spots(float from, float to) =>
        (Math.Max(0, (int)MathF.Floor((from - Radius) / Step)), Math.Min(_side - 1, (int)MathF.Ceiling((to + Radius) / Step)));

    /// <summary>A shut door from above, when it stands where people walk.</summary>
    private static Vector2[]? Leaf(DaggerfallWorldBlockDoor door)
    {
        if (door.CollisionBounds is not { } bounds || door.Position.Y + bounds.Maximum.Y <= StepHeight || door.Position.Y + bounds.Minimum.Y >= Height) return null;
        Vector3 middle = new(door.Position.X, 0F, door.Position.Z), across = Vector3.Transform(Vector3.UnitX, door.Rotation.ToQuaternion());
        return [.. new[] { middle + (across * bounds.Minimum.X), middle + (across * bounds.Maximum.X) }.Select(end => new Vector2(end.X, end.Z))];
    }

    private bool[] FromTheEdge(bool[] taken)
    {
        bool[] reached = new bool[taken.Length];
        Queue<int> next = new();
        for (int i = 0; i < _side; i++)
        {
            Reach(i, 0);
            Reach(i, _side - 1);
            Reach(0, i);
            Reach(_side - 1, i);
        }

        while (next.TryDequeue(out int at))
        {
            (int z, int x) = Math.DivRem(at, _side);
            Reach(x - 1, z);
            Reach(x + 1, z);
            Reach(x, z - 1);
            Reach(x, z + 1);
        }

        return reached;

        void Reach(int x, int z)
        {
            int at = (z * _side) + x;
            if (x < 0 || x >= _side || z < 0 || z >= _side || taken[at] || reached[at]) return;
            reached[at] = true;
            next.Enqueue(at);
        }
    }
}
