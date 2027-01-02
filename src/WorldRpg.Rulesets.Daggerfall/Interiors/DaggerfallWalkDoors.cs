using System.Numerics;
using RustyWorlds.Walking;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The active site's doors as Rusty Worlds' walking reads them: each one's turned leaf as it stands shut, and whether it is shut.
/// One that swings changes nothing here until it is open or shut. A 45°-rotated dungeon door keeps its real turn so it closes
/// only its thin leaf rather than a square AABB; a house's street door uses its thin <see cref="StreetDoorDepthMeters"/> depth.
/// </summary>
internal sealed class DaggerfallWalkDoors(Func<DaggerfallDoorRuntime> doors) : IDoors
{
    /// <summary>How thick a house's street door is to those who walk, in metres.</summary>
    internal const float StreetDoorDepthMeters = DaggerfallDoorRuntime.StreetDoorDepthMeters;

    private DaggerfallDoorRuntime? _read;
    private int _readAt;
    private ulong _revision;
    private Door[] _all = [];

    public ulong Revision
    {
        get
        {
            Read();
            return _revision;
        }
    }

    public IReadOnlyList<Door> All
    {
        get
        {
            Read();
            return _all;
        }
    }

    /// <summary>How many doors currently stand shut.</summary>
    internal int ShutCount
    {
        get
        {
            Read();
            int count = 0;
            for (int i = 0; i < _all.Length; i++) if (_all[i].Shut) count++;
            return count;
        }
    }

    private void Read()
    {
        DaggerfallDoorRuntime runtime = doors();
        if (_read == runtime && _readAt == runtime.Revision) return;
        (_read, _readAt) = (runtime, runtime.Revision);
        Door[] now = [.. runtime.All.Select(static door => door.ClosedLeaf)];
        if (now.AsSpan().SequenceEqual(_all)) return;
        _all = now;
        _revision++;
    }
}

/// <summary>
/// Fully open dungeon/interior door leaves handed to the indoor navigation grid as non-door solid obstacles, so walkers stay
/// clear of an open leaf just as the player's body does without treating the doorway as shut or blocking sound through it.
/// Swinging leaves (Opening/Closing) and street building doors are excluded so nobody is trapped mid-swing or on a doorstep.
/// </summary>
internal sealed class DaggerfallOpenDoorLeaves(Func<DaggerfallDoorRuntime> doors) : IGridCells
{
    private DaggerfallDoorRuntime? _read;
    private int _readAt;
    private ulong _revision;
    private Door[] _openLeaves = [];

    public ulong Revision
    {
        get
        {
            Read();
            return _revision;
        }
    }

    /// <summary>How many open dungeon/interior leaves are currently handed to the indoor grid as solid obstacles.</summary>
    internal int OpenCount
    {
        get
        {
            Read();
            return _openLeaves.Length;
        }
    }

    public void AddTo(GridCells cells)
    {
        Read();
        foreach (Door leaf in _openLeaves)
            cells.Solid(leaf.Min, leaf.Max, leaf.Turn);
    }

    private void Read()
    {
        DaggerfallDoorRuntime runtime = doors();
        if (_read == runtime && _readAt == runtime.Revision) return;
        (_read, _readAt) = (runtime, runtime.Revision);
        Door[] now = [.. runtime.All
            .Where(static door => door.Motion == DaggerfallDoorMotion.Open && door.StreetLeaf is null)
            .Select(static door => door.CurrentLeaf)];
        if (now.AsSpan().SequenceEqual(_openLeaves)) return;
        _openLeaves = now;
        _revision++;
    }
}
