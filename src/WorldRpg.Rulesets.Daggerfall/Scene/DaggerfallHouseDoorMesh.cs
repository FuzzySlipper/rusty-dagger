using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>The meshes of an open house door, a unit wide and a unit tall so one serves every door's size, facing local +Z out of the house.</summary>
internal readonly record struct DaggerfallHouseDoorMesh(Vector3[] Positions, Vector3[] Normals, Vector2[] Uvs, uint[] Indices, MeshGroup[] Groups)
{
    /// <summary>A leaf about its hinge, the back of its left edge: its face, its back and its four edges, all in the door's texture.</summary>
    internal static DaggerfallHouseDoorMesh Leaf(Vector2 shown, float thickness)
    {
        // An edge draws the strip of the texture beside it.
        float strip = .04F;
        Vector2 far = shown, near = Vector2.Zero;
        return Build([[
            FrontFace(shown, thickness),
            new(new(1, -.5F, 0), new(0, -.5F, 0), new(0, .5F, 0), new(1, .5F, 0), -Vector3.UnitZ, new(far.X, far.Y), new(0, far.Y), near, new(far.X, 0)),
            new(new(1, -.5F, thickness), new(1, -.5F, 0), new(1, .5F, 0), new(1, .5F, thickness), Vector3.UnitX,
                new(far.X, far.Y), new(far.X * (1 - strip), far.Y), new(far.X * (1 - strip), 0), new(far.X, 0)),
            new(new(0, -.5F, 0), new(0, -.5F, thickness), new(0, .5F, thickness), new(0, .5F, 0), -Vector3.UnitX,
                new(far.X * strip, far.Y), new(0, far.Y), near, new(far.X * strip, 0)),
            new(new(0, .5F, thickness), new(1, .5F, thickness), new(1, .5F, 0), new(0, .5F, 0), Vector3.UnitY,
                near, new(far.X, 0), new(far.X, far.Y * strip), new(0, far.Y * strip)),
        ]]);
    }

    /// <summary>A leaf's face alone, for the relief raised over it.</summary>
    internal static DaggerfallHouseDoorMesh Face(Vector2 shown, float thickness) => Build([[FrontFace(shown, thickness)]]);

    /// <summary>The entry behind a doorway, seen from outside: its floor, ceiling and side walls, then its back.</summary>
    internal static DaggerfallHouseDoorMesh Entry(float depth)
    {
        const float h = .5F;
        Vector2 z = Vector2.Zero;
        return Build([
            [
                new(new(-h, -h, 0), new(h, -h, 0), new(h, -h, -depth), new(-h, -h, -depth), Vector3.UnitY, z, z, z, z),
                new(new(-h, h, -depth), new(h, h, -depth), new(h, h, 0), new(-h, h, 0), -Vector3.UnitY, z, z, z, z),
                new(new(-h, -h, 0), new(-h, -h, -depth), new(-h, h, -depth), new(-h, h, 0), Vector3.UnitX, z, z, z, z),
                new(new(h, -h, -depth), new(h, -h, 0), new(h, h, 0), new(h, h, -depth), -Vector3.UnitX, z, z, z, z),
            ],
            [new(new(-h, -h, -depth), new(h, -h, -depth), new(h, h, -depth), new(-h, h, -depth), Vector3.UnitZ, z, z, z, z)],
        ]);
    }

    private static Quad FrontFace(Vector2 shown, float thickness) => new(new(0, -.5F, thickness), new(1, -.5F, thickness), new(1, .5F, thickness), new(0, .5F, thickness),
        Vector3.UnitZ, new(0, shown.Y), shown, new(shown.X, 0), Vector2.Zero);

    /// <summary>One face, counter-clockwise about its normal.</summary>
    private readonly record struct Quad(Vector3 A, Vector3 B, Vector3 C, Vector3 D, Vector3 Normal, Vector2 UvA, Vector2 UvB, Vector2 UvC, Vector2 UvD);

    /// <summary>The groups' faces, each group in the material slot of its place in the list.</summary>
    private static DaggerfallHouseDoorMesh Build(Quad[][] groups)
    {
        List<Vector3> positions = [], normals = [];
        List<Vector2> uvs = [];
        List<uint> indices = [];
        List<MeshGroup> drawn = [];
        foreach (Quad[] group in groups)
        {
            uint start = (uint)indices.Count;
            foreach (Quad quad in group)
            {
                uint at = (uint)positions.Count;
                positions.AddRange([quad.A, quad.B, quad.C, quad.D]);
                normals.AddRange([quad.Normal, quad.Normal, quad.Normal, quad.Normal]);
                uvs.AddRange([quad.UvA, quad.UvB, quad.UvC, quad.UvD]);
                indices.AddRange([at, at + 1, at + 2, at, at + 2, at + 3]);
            }
            drawn.Add(new MeshGroup((uint)drawn.Count, start, (uint)indices.Count - start));
        }
        return new([.. positions], [.. normals], [.. uvs], [.. indices], [.. drawn]);
    }
}

/// <summary>Reads a door's face out of the published static mesh its house draws.</summary>
internal static class DaggerfallDoorFaceMesh
{
    /// <summary>
    /// How much of its texture the door face centred at <paramref name="centre"/>, in the mesh's frame, shows from the top
    /// left: whole for most, a corner of it for a few classic models. Null where no face of <paramref name="slots"/> is there.
    /// </summary>
    internal static Vector2? Shown(ReadOnlySpan<byte> mesh, IReadOnlySet<uint> slots, Vector3 centre, float reach)
    {
        // The Engine's binary static mesh: its magic, its descriptor's length, the descriptor, then the streams it names.
        if (!mesh.StartsWith("RSTATMSH"u8)) throw new InvalidDataException("A house's mesh is no binary static mesh.");
        const int Head = 12;
        int descriptorBytes = BinaryPrimitives.ReadInt32LittleEndian(mesh[8..]);
        ReadOnlySpan<byte> streams = mesh[(Head + descriptorBytes)..];
        using JsonDocument descriptor = JsonDocument.Parse(mesh.Slice(Head, descriptorBytes).ToArray());
        JsonElement payload = descriptor.RootElement.GetProperty("payload"), source = payload.GetProperty("source");
        int positions = source.GetProperty("positionsByteOffset").GetInt32(), uvs = source.GetProperty("uvsByteOffset").GetInt32(),
            indices = source.GetProperty("indicesByteOffset").GetInt32();
        Vector2? shown = null;
        foreach (JsonElement group in payload.GetProperty("groups").EnumerateArray())
        {
            if (!slots.Contains(group.GetProperty("materialSlot").GetUInt32())) continue;
            int start = group.GetProperty("start").GetInt32(), count = group.GetProperty("count").GetInt32();
            for (int triangle = start; triangle + 2 < start + count; triangle += 3)
            {
                Vector3 middle = Vector3.Zero;
                Vector2 most = Vector2.Zero;
                for (int corner = 0; corner < 3; corner++)
                {
                    int vertex = BinaryPrimitives.ReadInt32LittleEndian(streams[(indices + ((triangle + corner) * 4))..]);
                    middle += new Vector3(Single(streams, positions + (vertex * 12)), Single(streams, positions + (vertex * 12) + 4), Single(streams, positions + (vertex * 12) + 8)) / 3F;
                    most = Vector2.Max(most, new Vector2(Single(streams, uvs + (vertex * 8)), Single(streams, uvs + (vertex * 8) + 4)));
                }
                // Each half of the face has its middle a sixth of the door's size from the door's own; a neighbouring door's is farther.
                if (Vector3.Distance(middle, centre) < reach / 2F) shown = Vector2.Max(shown ?? Vector2.Zero, most);
            }
        }
        return shown;
    }

    private static float Single(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadSingleLittleEndian(bytes[at..]);
}
