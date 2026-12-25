using RustyWorlds.Walking;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The active site's doors as Rusty Worlds' walking reads them: each one's collider as it stands shut, and whether it is shut.
/// One that swings changes nothing here until it is open or shut. A door that stands askew is still one upright box, because
/// that box is what stops a body here.
/// </summary>
internal sealed class DaggerfallWalkDoors(Func<DaggerfallDoorRuntime> doors) : IDoors
{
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
        Door[] now = [.. runtime.All.Select(door => new Door(door.Entity.Value, door.ClosedBounds.Min, door.ClosedBounds.Max, door.Motion == DaggerfallDoorMotion.Closed))];
        if (now.AsSpan().SequenceEqual(_all)) return;
        _all = now;
        _revision++;
    }
}
