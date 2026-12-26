using System.Numerics;
using RustyWorlds.Walking;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The active site's doors as Rusty Worlds' walking reads them: each one's collider as it stands shut, and whether it is shut.
/// One that swings changes nothing here until it is open or shut. A door that stands askew is still one upright box, because
/// that box is what stops a body here. A house's street door is a flat leaf in its wall: its collider is as deep as it is
/// wide, for the player's use, and would push those who come home off their own doorstep.
/// </summary>
internal sealed class DaggerfallWalkDoors(Func<DaggerfallDoorRuntime> doors) : IDoors
{
    /// <summary>How thick a house's street door is to those who walk, in metres.</summary>
    internal const float StreetDoorDepthMeters = .1F;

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

    private void Read()
    {
        DaggerfallDoorRuntime runtime = doors();
        if (_read == runtime && _readAt == runtime.Revision) return;
        (_read, _readAt) = (runtime, runtime.Revision);
        Door[] now = [.. runtime.All.Select(Leaf)];
        if (now.AsSpan().SequenceEqual(_all)) return;
        _all = now;
        _revision++;
    }

    private static Door Leaf(DaggerfallDoorView door)
    {
        bool shut = door.Motion == DaggerfallDoorMotion.Closed;
        if (door.StreetLeaf is not var (middle, width, height, turn)) return new(door.Entity.Value, door.ClosedBounds.Min, door.ClosedBounds.Max, shut);
        Vector3 half = new Vector3(width, height, StreetDoorDepthMeters) / 2F;
        return new(door.Entity.Value, middle - half, middle + half, shut, turn);
    }
}
