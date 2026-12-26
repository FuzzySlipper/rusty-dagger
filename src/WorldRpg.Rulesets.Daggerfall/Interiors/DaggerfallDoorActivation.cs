using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Activation contribution for the same persistent RDB owner used by semantic actions.</summary>
internal sealed class DaggerfallDoorActivationOwner : IDaggerfallDoorActivationOwner
{
    private readonly DaggerfallDoorRuntime _doors;
    private readonly IReadOnlyDictionary<DaggerfallRdbDoorId, DurableIdentityReference> _identities;
    private readonly Func<DaggerfallRdbDoorId, DaggerfallBuildingDoor?> _buildingDoor;
    private readonly Func<DaggerfallRdbDoorId, string?> _buildingName;
    private readonly Func<DaggerfallDoorView, string> _lockDifficulty;
    private readonly Action<DaggerfallRdbDoorId> _discoverBuilding;
    private readonly Func<DaggerfallRdbDoorId, bool> _goingIn;

    internal DaggerfallDoorActivationOwner(
        DaggerfallDoorRuntime doors,
        Action<DaggerfallRdbDoorId> triggerDungeonActions,
        Func<DaggerfallRdbDoorId, DaggerfallDoorForce, DaggerfallActivationOutcome> activateForce,
        Func<DaggerfallRdbDoorId, DaggerfallActivationOutcome?> activateMagic,
        Func<DaggerfallRdbDoorId, DaggerfallDoorForce?, DaggerfallActivationOutcome?> enterExteriorBuilding,
        Func<DaggerfallRdbDoorId, DaggerfallBuildingDoor?> buildingDoor,
        Func<DaggerfallRdbDoorId, string?> buildingName,
        Func<DaggerfallDoorView, string> lockDifficulty,
        Action<DaggerfallRdbDoorId> discoverBuilding,
        Func<DaggerfallRdbDoorId, bool> goingIn)
    {
        _goingIn = goingIn;
        _lockDifficulty = lockDifficulty;
        _discoverBuilding = discoverBuilding;
        _buildingDoor = buildingDoor ?? throw new ArgumentNullException(nameof(buildingDoor));
        _buildingName = buildingName ?? throw new ArgumentNullException(nameof(buildingName));
        _doors = doors ?? throw new ArgumentNullException(nameof(doors));
        _triggerDungeonActions = triggerDungeonActions ?? throw new ArgumentNullException(nameof(triggerDungeonActions));
        _activateForce = activateForce ?? throw new ArgumentNullException(nameof(activateForce));
        _activateMagic = activateMagic ?? throw new ArgumentNullException(nameof(activateMagic));
        _enterExteriorBuilding = enterExteriorBuilding ?? throw new ArgumentNullException(nameof(enterExteriorBuilding));
        Dictionary<DaggerfallRdbDoorId, DurableIdentityReference> identities = [];
        HashSet<DurableIdentityReference> assigned = [];
        foreach (DaggerfallDoorView door in _doors.All)
        {
            DurableIdentityReference identity = _doors.IdentityOf(door.Id);
            if (!assigned.Add(identity))
                throw new InvalidOperationException($"RDB door identity hash collision for '{door.Id}'.");
            identities.Add(door.Id, identity);
        }
        _identities = identities;
    }

    private readonly Action<DaggerfallRdbDoorId> _triggerDungeonActions;
    private readonly Func<DaggerfallRdbDoorId, DaggerfallDoorForce, DaggerfallActivationOutcome> _activateForce;
    private readonly Func<DaggerfallRdbDoorId, DaggerfallActivationOutcome?> _activateMagic;
    private readonly Func<DaggerfallRdbDoorId, DaggerfallDoorForce?, DaggerfallActivationOutcome?> _enterExteriorBuilding;

    public IEnumerable<DaggerfallActivationTarget> DoorTargets(DaggerfallActivationReach? reach = null)
    {
        foreach (DaggerfallDoorView door in reach is { } within ? _doors.Near(within.From, within.Distance) : _doors.All)
        {
            yield return new(
                DaggerfallActivationTargetKind.Door,
                _identities[door.Id],
                door.Entity,
                door.Entity.Value,
                new WorldPoint(door.Pose.Translation.X, door.Pose.Translation.Y, door.Pose.Translation.Z),
                Precedence: 3,
                Label: Label(door.Id));
        }
    }

    /// <summary>
    /// What ActivateDoor would do now, read without doing it: a crouched use picks a locked lock, a plain use only
    /// reports it, and otherwise use enters a building's entrance or opens a shut door and closes an open one. The
    /// detail says what Information used to: a shut shop's hours and how hard the lock looks.
    /// </summary>
    public DaggerfallUsePrompt? PromptAction(DaggerfallActivationSelection selection)
    {
        DaggerfallRdbDoorId id = IdOf(selection.Target);
        DaggerfallDoorView door = _doors.Read(id);
        bool building = _doors.ExteriorBuildingOf(id) is not null;
        bool open = door.Motion is DaggerfallDoorMotion.Open or DaggerfallDoorMotion.Opening;
        // A building's entrance takes its lock from the building's entry rule when used (a shop
        // locked after hours), so the prompt reads that rule rather than the lock the door last had.
        DaggerfallBuildingDoor? entrance = _buildingDoor(id);
        if (entrance is not null) door = door with { LockValue = entrance.Entry.LockValue, IsLocked = !entrance.Entry.Unlocked };
        string? closed = entrance?.ClosedNotice;
        if (!door.IsLocked)
            return new(building ? "Enter" : open ? "Close" : "Open", closed);
        string detail = closed is null ? _lockDifficulty(door) : $"{closed} {_lockDifficulty(door)}";
        return selection.Covert ? new("Pick the lock of", detail) : new("Locked:", $"{detail} Crouch to pick the lock.");
    }

    /// <summary>The prompt has named this door's building, which discovers it as using its door would.</summary>
    internal void DiscoverNamed(DaggerfallActivationTarget target)
    {
        DaggerfallRdbDoorId id = IdOf(target);
        if (target.Label is not null && _buildingDoor(id) is not null) _discoverBuilding(id);
    }

    /// <summary>Uses a door: a crouched use picks it when it is locked; otherwise it opens, closes, enters or reports the lock.</summary>
    public DaggerfallActivationOutcome ActivateDoor(DaggerfallActivationSelection selection)
    {
        DaggerfallRdbDoorId id = IdOf(selection.Target);
        return Activate(id, selection.Covert ? DaggerfallDoorForce.Pick : null);
    }

    /// <summary>A swing bashes the door, with the same lock, crime and entry rules a forced lock has.</summary>
    internal DaggerfallActivationOutcome BashDoor(DaggerfallActivationTarget target) => Activate(IdOf(target), DaggerfallDoorForce.Bash);

    private DaggerfallRdbDoorId IdOf(DaggerfallActivationTarget target) => _identities.Single(pair => pair.Value == target.Identity).Key;

    // Pick is asked for by every crouched use, and taken only on a locked door; a bash is always one.
    private DaggerfallActivationOutcome Activate(DaggerfallRdbDoorId id, DaggerfallDoorForce? force)
    {
        if (_goingIn(id)) return new(true, "The door swings open.");
        // A building's entrance is as its building's entry rule says at this moment (PlayerActivate
        // judges BuildingIsUnlocked on every click), not as an earlier visit left it.
        DaggerfallBuildingDoor? building = _buildingDoor(id);
        if (building is not null)
        {
            _discoverBuilding(id);
            _doors.ApplyBuildingEntry(id, building.Entry.LockValue, !building.Entry.Unlocked);
        }
        DaggerfallDoorView door = _doors.Read(id);
        if (_activateMagic(id) is { } magic)
        {
            if (magic.Applied) _triggerDungeonActions(id);
            if (CanEnter(id) && _enterExteriorBuilding(id, door.IsLocked ? DaggerfallDoorForce.Pick : null) is { } entered) return entered;
            return magic;
        }
        if (force == DaggerfallDoorForce.Bash || force == DaggerfallDoorForce.Pick && door.IsLocked)
        {
            DaggerfallActivationOutcome forced = _activateForce(id, force.Value);
            if (forced.Applied) _triggerDungeonActions(id);
            if (forced.Applied && _doors.ExteriorBuildingOf(id) is not null)
            {
                if (!CanEnter(id)) _ = _doors.Open(id, DaggerfallDoorOperationSource.Player);
                if (CanEnter(id) && _enterExteriorBuilding(id, force) is { } entered) return entered;
            }
            return forced;
        }

        if (_doors.ExteriorBuildingOf(id) is not null)
        {
            DaggerfallDoorOperationResult opened = _doors.Open(id, DaggerfallDoorOperationSource.Player);
            if (opened == DaggerfallDoorOperationResult.Started) _triggerDungeonActions(id);
            if (CanEnter(id) && _enterExteriorBuilding(id, null) is { } entered) return entered;
            return new(false, opened == DaggerfallDoorOperationResult.Locked && building is not null
                ? building.LockedMessage + " " + _lockDifficulty(door) : Message(opened, door.Motion));
        }

        DaggerfallDoorOperationResult result = door.Motion is DaggerfallDoorMotion.Open or DaggerfallDoorMotion.Opening
            ? _doors.Close(id, DaggerfallDoorOperationSource.Player)
            : _doors.Open(id, DaggerfallDoorOperationSource.Player);
        if (result == DaggerfallDoorOperationResult.Started)
            _triggerDungeonActions(id);
        return new(result == DaggerfallDoorOperationResult.Started, Message(result, door.Motion));
    }

    private bool CanEnter(DaggerfallRdbDoorId id)
    {
        DaggerfallDoorView door = _doors.Read(id);
        return !door.IsLocked && door.Motion is DaggerfallDoorMotion.Open or DaggerfallDoorMotion.Opening;
    }

    private string? Label(DaggerfallRdbDoorId id)
    {
        if (_doors.ExteriorBuildingOf(id) is null) return null;
        return _buildingName(id);
    }

    private static string Message(DaggerfallDoorOperationResult result, DaggerfallDoorMotion before) => result switch
    {
        DaggerfallDoorOperationResult.Started when before is DaggerfallDoorMotion.Open or DaggerfallDoorMotion.Opening => "The door begins to close.",
        DaggerfallDoorOperationResult.Started => "The door begins to open.",
        DaggerfallDoorOperationResult.AlreadyOpen => "The door is already open.",
        DaggerfallDoorOperationResult.AlreadyClosed => "The door is already closed.",
        DaggerfallDoorOperationResult.Locked => "The door is locked.",
        DaggerfallDoorOperationResult.MagicallyHeld => "Magic holds the door fast.",
        DaggerfallDoorOperationResult.SpecialDoor => "This door only responds to its mechanism.",
        DaggerfallDoorOperationResult.BashFailed => "The door resists your blow.",
        DaggerfallDoorOperationResult.LockpickFailed => "The lock resists your pick.",
        DaggerfallDoorOperationResult.AlreadyLocked => "The door is already locked.",
        DaggerfallDoorOperationResult.AlreadyUnlocked => "The door is already unlocked.",
        _ => "The door cannot be moved.",
    };

}
