using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Handling;
using RustyWorlds.Walking;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using System.Runtime.CompilerServices;

namespace WorldRpg.Rulesets.Daggerfall.World;

internal enum DaggerfallDoorMotion { Closed, Opening, Open, Closing }
internal enum DaggerfallDoorOperationSource { Player, Spell, DungeonAction }
internal enum DaggerfallDoorOperationResult
{
    Started,
    AlreadyOpen,
    AlreadyClosed,
    AlreadyLocked,
    AlreadyUnlocked,
    Locked,
    MagicallyHeld,
    SpecialDoor,
    BashFailed,
    LockpickFailed,
}

/// <summary>Current meaningful door state; progress belongs to the selected terminal state and survives unload.</summary>
internal sealed record DaggerfallDoorSave(
    string SourceKey,
    int BlockX,
    int BlockZ,
    int ModelIndex,
    DaggerfallDoorMotion Motion,
    float Progress,
    int LockValue,
    ulong BashAttempts,
    int? FailedLockpickingSkill = null)
{
    [System.Text.Json.Serialization.JsonRequired] public bool IsLocked { get; init; } = LockValue > 0;
    internal DaggerfallRdbDoorId Id => new(SourceKey, BlockX, BlockZ, ModelIndex);

    internal DaggerfallDoorSave Validate()
    {
        DaggerfallDoorIdentity.Validate(Id);
        if (!Enum.IsDefined(Motion)) throw new ArgumentOutOfRangeException(nameof(Motion));
        if (!float.IsFinite(Progress) || Progress < 0F || Progress > 1F) throw new ArgumentOutOfRangeException(nameof(Progress));
        if (LockValue < 0) throw new ArgumentOutOfRangeException(nameof(LockValue));
        if (FailedLockpickingSkill is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(FailedLockpickingSkill));
        if (Motion == DaggerfallDoorMotion.Closed && Progress != 0F || Motion == DaggerfallDoorMotion.Open && Progress != 1F)
            throw new ArgumentException("A terminal door motion must carry its terminal progress.");
        if (FailedLockpickingSkill is not null && !IsLocked)
            throw new ArgumentException("A failed lockpick skill can only be retained while the door remains locked.", nameof(FailedLockpickingSkill));
        return this;
    }
}

/// <summary>Read-only projection used by activation, presentation and the one Engine collision source.</summary>
internal readonly record struct DaggerfallDoorView(
    DaggerfallRdbDoorId Id,
    EntityId Entity,
    Transform Pose,
    DaggerfallDoorMotion Motion,
    float Progress,
    int LockValue,
    bool CollisionEnabled,
    DaggerfallDoorKind Kind)
{
    internal bool IsLocked { get; init; } = LockValue > 0;
    internal bool IsMagicallyHeld => IsLocked && LockValue >= 20;
    /// <summary>The door's collider as it stands now, in the site's frame: what blocks movement, sight and sound while it is shut.</summary>
    internal (Vector3 Min, Vector3 Max) Bounds { get; init; }
    /// <summary>The door's collider shut, in the site's frame, however far it stands open: the doorway it parts.</summary>
    internal (Vector3 Min, Vector3 Max) ClosedBounds { get; init; }
    /// <summary>The door's turned leaf as it stands shut (thin for street doors), for walking, occlusion, and segmented upright boxes.</summary>
    internal RustyWorlds.Walking.Door ClosedLeaf { get; init; }
    /// <summary>The door's turned leaf at its current pose (closed, swinging, or open).</summary>
    internal RustyWorlds.Walking.Door CurrentLeaf { get; init; }
    /// <summary>
    /// The flat leaf of a building's street door, shut: its middle and size, and its turn about the vertical in radians, from
    /// X toward Z. The source door is a plane in the wall, whose collider is as deep as it is wide. Null for any other door.
    /// </summary>
    internal (Vector3 Middle, float Width, float Height, float Turn)? StreetLeaf { get; init; }
}

/// <summary>
/// Daggerfall door authority over normalized RDB identities. Its Engine entity provides the one
/// pose/collider source; its matching CharacterObstacle is borrowed by the admitted spatial step.
/// </summary>
internal sealed class DaggerfallDoorRuntime : IDisposable
{
    /// <summary>How thick a house's street door is to those who walk, in metres.</summary>
    internal const float StreetDoorDepthMeters = .1F;

    private const int DungeonActionLockValue = 16;
    /// <summary>How long a door opened by someone going through stands open before it shuts behind them.</summary>
    private const float ResidentHoldSeconds = 2F;
    // The legacy no-input bash entry point had no actor strength.  This is the neutral value for
    // DaggerfallFormulaPolicy.DamageModifier, preserving its prior 20 - lock chance for interiors.
    private const int LegacyNeutralBashStrength = 50;
    private const ulong BashRandomSeed = 0x444F4F52UL;
    private const string BashRandomScope = "daggerfall.door.bash.v1";
    private static readonly Use OpenDoorUse = new(new Verb("open", "Open the door."), "Open");
    private static readonly Use CloseDoorUse = new(new Verb("close", "Close the door."), "Close");
    private static readonly Shape DoorLeafShape = new(new Extent(Vector3.Zero, Vector3.Zero));
    private readonly EntityDirectory _entities;
    private readonly EntityStore _store;
    private readonly string _profileId;
    private readonly IRandomService _random;
    private readonly Doorways _doorways;
    private readonly Dictionary<DaggerfallRdbDoorId, Door> _doors = [];
    // An EntityStore registers a component family once for its lifetime. Multiple site projections
    // intentionally coexist while destination admission is being checked, so descriptor admission
    // is tied to the store rather than to an individual site's door entities.
    private static readonly ConditionalWeakTable<EntityStore, object> RegisteredStores = [];
    private bool _disposed;
    private bool _suspended;
    // The doors as character obstacles, read once from their entities and kept until a door's pose or collider is next applied.
    private CharacterObstacle[]? _obstacles;
    private Door[]? _ordered;

    internal event Action<DaggerfallRdbDoorDefinition, DaggerfallDoorOperationKind>? SoundRequested;

    internal DaggerfallDoorRuntime(EntityDirectory entities, IRandomService random, IEnumerable<DaggerfallRdbDoorDefinition> definitions,
        string profileId,
        IEnumerable<DaggerfallDoorSave>? restored = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _store = entities.Store;
        _profileId = !string.IsNullOrWhiteSpace(profileId) ? profileId : throw new ArgumentException("A door runtime requires its world profile.", nameof(profileId));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _doorways = new Doorways(null!, null!, null!, null!, _profileId);
        // These exact SDK component descriptors are registered before any door entity exists.
        // The actor store otherwise contains only product components, and an automatic descriptor
        // would not be usable by the named Engine projection adapters.
        _ = RegisteredStores.GetValue(_store, static store =>
        {
            EntityStoreDiagnostics diagnostics = store.Diagnostics(0);
            if (!diagnostics.Components.Any(component => component.Key == EngineComponentTypes.Transform.Key))
                store.Register(EngineComponentTypes.Transform);
            if (!diagnostics.Components.Any(component => component.Key == EngineComponentTypes.SpatialCollider.Key))
                store.Register(EngineComponentTypes.SpatialCollider);
            return new object();
        });
        ArgumentNullException.ThrowIfNull(definitions);
        Dictionary<DaggerfallRdbDoorId, DaggerfallDoorSave> saves = (restored ?? [])
            .Select(save => save.Validate())
            .ToDictionary(save => save.Id);
        try
        {
            foreach (DaggerfallRdbDoorDefinition definition in definitions.Select(definition => definition.Validate()).OrderBy(definition => definition.Id.SourceKey, StringComparer.Ordinal).ThenBy(definition => definition.Id.BlockX).ThenBy(definition => definition.Id.BlockZ).ThenBy(definition => definition.Id.ModelIndex))
            {
                if (saves.Remove(definition.Id, out DaggerfallDoorSave? save))
                    Add(definition, save);
                else
                    Add(definition, null);
            }
            if (saves.Count != 0)
                throw new ArgumentException($"The selected content has no RDB door '{saves.Keys.First()}' saved by this session.", nameof(restored));
        }
        catch { Dispose(); throw; }
    }

    internal IEnumerable<DaggerfallDoorView> All => _suspended ? [] : Ordered.Select(View);

    /// <summary>
    /// Changes whenever a door is added, moves, or the doors are suspended or resumed, so a reader of every door's pose
    /// can keep what it read until then.
    /// </summary>
    internal int Revision { get; private set; }

    /// <summary>
    /// Every solid door leaf (shut doors at their closed pose, and fully open dungeon/interior leaves at their open pose) as
    /// colliders that block sight for perception queries: the Engine's scene has no door in it, so a creature would see
    /// through one. Swinging doors and open street building doors are excluded. Read again only once a door has moved.
    /// </summary>
    internal ReadOnlyMemory<SpatialEntityCollider> ShutOccluders()
    {
        if (_occluders is { } kept && kept.Revision == Revision) return kept.Colliders;
        List<SpatialEntityCollider> colliders = [];
        foreach (DaggerfallDoorView door in All)
        {
            if (door.Motion == DaggerfallDoorMotion.Closed)
            {
                foreach ((Vector3 min, Vector3 max) in door.ClosedLeaf.Upright())
                    colliders.Add(new SpatialEntityCollider(door.Entity.Value, min, max, 0, 0, true, false, false));
            }
            else if (door.Motion == DaggerfallDoorMotion.Open && door.StreetLeaf is null)
            {
                foreach ((Vector3 min, Vector3 max) in door.CurrentLeaf.Upright())
                    colliders.Add(new SpatialEntityCollider(door.Entity.Value, min, max, 0, 0, true, false, false));
            }
        }
        SpatialEntityCollider[] built = [.. colliders];
        _occluders = (Revision, built);
        return built;
    }

    private (int Revision, SpatialEntityCollider[] Colliders)? _occluders;

    /// <summary>The doors standing within <paramref name="distance"/> of a point across the ground, in the order of <see cref="All"/>.</summary>
    internal IEnumerable<DaggerfallDoorView> Near(WorldPoint point, double distance) => _suspended
        ? []
        : Ordered.Where(door => point.HorizontalDistanceTo(WorldPoint.From(door.Definition.Position)) <= distance).Select(View);

    /// <summary>The doors that do not stand shut, with how far each has swung (0 shut, 1 open), in the order of <see cref="All"/>.</summary>
    internal IEnumerable<(DaggerfallRdbDoorId Id, float Progress)> Ajar => _suspended
        ? []
        : Ordered.Where(door => door.Motion != DaggerfallDoorMotion.Closed).Select(door => (door.Definition.Id, door.Progress));

    /// <summary>Whether a resident door is swinging open or shut.</summary>
    internal bool AnyMoving => !_suspended && _doors.Values.Any(door => door.Motion is DaggerfallDoorMotion.Opening or DaggerfallDoorMotion.Closing);

    // The doors in source order, sorted once: every publish and prompt walks them, and only adding a door changes them.
    private Door[] Ordered => _ordered ??= [.. _doors.Values
        .OrderBy(door => door.Definition.Id.SourceKey, StringComparer.Ordinal)
        .ThenBy(door => door.Definition.Id.BlockX).ThenBy(door => door.Definition.Id.BlockZ)
        .ThenBy(door => door.Definition.Id.ModelIndex)];

    /// <summary>
    /// Releases the Engine entities for this location while retaining every authored door identity
    /// and its product state. A later <see cref="Resume"/> creates fresh native entities under the
    /// same durable resource identities.
    /// </summary>
    internal void Suspend()
    {
        ThrowIfDisposed();
        if (_suspended) return;
        foreach (Door door in _doors.Values)
        {
            _entities.Destroy(ReferenceFor(door.Definition.Id));
            door.Entity = default;
        }
        _suspended = true;
        Revision++;
    }

    /// <summary>Re-admits suspended door entities without changing their lock or motion state.</summary>
    internal void Resume()
    {
        ThrowIfDisposed();
        if (!_suspended) return;
        List<(Door Door, DurableIdentityReference Identity)> created = [];
        try
        {
            foreach (Door door in _doors.Values)
            {
                DurableIdentityReference identity = ReferenceFor(door.Definition.Id);
                EntityId entity = _entities.Create(identity, new EntityTypeId("daggerfall.rdb-door"));
                door.Entity = entity;
                created.Add((door, identity));
                Apply(door);
            }
            _suspended = false;
            Revision++;
        }
        catch
        {
            foreach ((Door door, DurableIdentityReference identity) in created)
            {
                _entities.Destroy(identity);
                door.Entity = default;
            }
            throw;
        }
    }

    internal void Rebase(Vector3 delta)
    {
        foreach (Door door in _doors.Values)
        {
            door.Definition = door.Definition with { Position = door.Definition.Position + delta };
            if (!_suspended) Apply(door);
        }
    }

    internal bool TryRead(DaggerfallRdbDoorId id, out DaggerfallDoorView view)
    {
        if (!_suspended && _doors.TryGetValue(id, out Door? door)) { view = View(door); return true; }
        view = default;
        return false;
    }

    internal DaggerfallDoorView Read(DaggerfallRdbDoorId id) => TryRead(id, out DaggerfallDoorView view)
        ? view : throw new KeyNotFoundException($"RDB door '{id}' is not loaded.");

    internal DurableIdentityReference IdentityOf(DaggerfallRdbDoorId id)
    {
        _ = Require(id);
        return ReferenceFor(id);
    }

    /// <summary>Reads the last failed skill retained by the canonical door, if any.</summary>
    internal int? FailedLockpickingSkill(DaggerfallRdbDoorId id) => Require(id).FailedLockpickingSkill;

    /// <summary>Returns the interaction surface carried by the admitted door definition.</summary>
    internal DaggerfallLockInteractionSurface InteractionSurface(DaggerfallRdbDoorId id) => Require(id).Definition.LockSurface;
    /// <summary>Whether this door is drawn swinging: a house's is, a city gate's is swapped whole.</summary>
    internal bool HasLeaf(DaggerfallRdbDoorId id) => Require(id).Definition.Face is not null;
    internal WorldRpg.Rulesets.Daggerfall.Content.DaggerfallSiteBuildingId? ExteriorBuildingOf(DaggerfallRdbDoorId id)
        => Require(id).Definition.ExteriorBuilding;

    /// <summary>Retains or clears the current door's failed lockpick attribution.</summary>
    internal void SetFailedLockpickingSkill(DaggerfallRdbDoorId id, int? skill)
    {
        if (skill is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(skill));
        Door door = Require(id);
        if (skill is not null && !door.IsLocked)
            throw new InvalidOperationException($"Door '{id}' cannot retain a failed lockpick skill after it is unlocked.");
        door.FailedLockpickingSkill = skill;
        Apply(door);
    }

    /// <summary>
    /// Sets a building entrance to what its building's entry rule says now. A locked entrance stands
    /// shut; an unlocked one keeps the swing it has, so a door a resident holds open does not jump. Its lock is the
    /// building's (by type, hour and standing), never the RMB model's own lock value. Building pick
    /// memory is owned by the site context and is shared by every entrance to that building.
    /// </summary>
    internal void ApplyBuildingEntry(DaggerfallRdbDoorId id, int lockValue, bool locked)
    {
        if (lockValue < 0) throw new ArgumentOutOfRangeException(nameof(lockValue));
        Door door = Require(id);
        if (door.Definition.ExteriorBuilding is null)
            throw new InvalidOperationException($"Door '{id}' is not a building entrance.");
        if (door.Definition.Kind == DaggerfallDoorKind.Special)
            throw new InvalidOperationException($"Building entrance '{id}' is a special door.");
        door.FailedLockpickingSkill = null; // Building attempts belong to the site, shared by all its doors.
        door.IsLocked = locked;
        door.LockValue = lockValue;
        if (locked)
        {
            door.Openable.Restore("shut");
            door.ResidentCloseDelaySeconds = 0F;
        }
        Apply(door);
    }

    /// <summary>Has a building's open or opening entrance shut again behind whoever goes in by it, as a resident's does.</summary>
    internal void ShutBehind(DaggerfallRdbDoorId id)
    {
        Door door = Require(id);
        if (door.Motion is DaggerfallDoorMotion.Open or DaggerfallDoorMotion.Opening)
            door.ResidentCloseDelaySeconds = MathF.Max(door.ResidentCloseDelaySeconds, ResidentHoldSeconds);
    }

    private DurableIdentityReference ReferenceFor(DaggerfallRdbDoorId id) =>
        new(DurableIdentityKind.Resource, StableHash.NonZeroFnv1a64($"daggerfall.door.v1|{_profileId}|{id}"));

    /// <summary>
    /// Opens a nearby building or interior door for a resident entering or leaving during a visible
    /// schedule transition (#11139). Residents use their own key so a locked exterior door visibly swings
    /// open and then closes back behind them without permanently unlocking the building for the player.
    /// </summary>
    internal bool TryOpenForResident(WorldPoint position, Content.DaggerfallSiteBuildingId? building = null, float autoCloseSeconds = ResidentHoldSeconds)
    {
        if (_disposed || _suspended || ResidentDoor(position, building) is not { } chosen) return false;
        float holdSeconds = MathF.Max(0.5F, autoCloseSeconds);
        if (chosen.Motion is DaggerfallDoorMotion.Open or DaggerfallDoorMotion.Opening)
        {
            if (chosen.ResidentCloseDelaySeconds > 0F)
                chosen.ResidentCloseDelaySeconds = MathF.Max(chosen.ResidentCloseDelaySeconds, holdSeconds);
            return true;
        }
        chosen.Openable.Open();
        chosen.ResidentCloseDelaySeconds = holdSeconds;
        Apply(chosen);
        SoundRequested?.Invoke(chosen.Definition, DaggerfallDoorOperationKind.Open);
        return true;
    }

    /// <summary>How the door a resident would open here stands; shut where there is none.</summary>
    internal DaggerfallResidentDoorway ResidentDoorway(WorldPoint position, Content.DaggerfallSiteBuildingId? building = null) =>
        ResidentDoor(position, building) is not { Motion: not DaggerfallDoorMotion.Closed } door ? DaggerfallResidentDoorway.Shut
        : door.Motion == DaggerfallDoorMotion.Closing || door.ResidentCloseDelaySeconds > 0F ? DaggerfallResidentDoorway.ShutsBehindThem
        : DaggerfallResidentDoorway.Open;

    /// <summary>The door a resident means at a place: the nearest of their building's, or the nearest at all.</summary>
    private Door? ResidentDoor(WorldPoint position, Content.DaggerfallSiteBuildingId? building)
    {
        const float reach = 3.5F;
        Door? chosen = null;
        float bestDistSq = float.MaxValue;
        bool chosenMatchesBuilding = false;
        foreach (Door door in Ordered)
        {
            if (door.Definition.Kind == DaggerfallDoorKind.Special) continue;
            if (MathF.Abs(door.Definition.Position.Y - position.Y) > 3.0F) continue;
            float dx = door.Definition.Position.X - position.X;
            float dz = door.Definition.Position.Z - position.Z;
            float distSq = (dx * dx) + (dz * dz);
            if (distSq > reach * reach) continue;
            bool matchesBuilding = building is { } target && door.Definition.ExteriorBuilding == target;
            if (chosen is null
                || (matchesBuilding && !chosenMatchesBuilding)
                || (matchesBuilding == chosenMatchesBuilding && distSq < bestDistSq))
            {
                chosen = door;
                bestDistSq = distSq;
                chosenMatchesBuilding = matchesBuilding;
            }
        }
        return chosen;
    }

    /// <summary>
    /// Routes a blocked enemy's donor door action through the active canonical door owner. The
    /// behavior layer supplies the source CanOpenDoors fact; this method only selects the nearest
    /// normalized door whose leaf is within reach, wherever along it the enemy stands, and opens or bashes it.
    /// </summary>
    internal bool TryOpenForEnemy(WorldPoint position)
    {
        const float reach = 1.75F;
        DaggerfallDoorView[] nearby = [.. All
            .Where(door => door.Kind == DaggerfallDoorKind.Normal && door.Motion == DaggerfallDoorMotion.Closed)
            .Where(door => MathF.Abs(door.Pose.Translation.Y - position.Y) <= 2.5F)
            .Where(door => ToLeaf(door) <= reach * reach)
            .OrderBy(ToLeaf)
            .ThenBy(door => door.Id.SourceKey, StringComparer.Ordinal)
            .ThenBy(door => door.Id.BlockX)
            .ThenBy(door => door.Id.BlockZ)
            .ThenBy(door => door.Id.ModelIndex)];
        foreach (DaggerfallDoorView door in nearby)
        {
            DaggerfallDoorOperationResult result = !door.IsLocked
                ? Open(door.Id, DaggerfallDoorOperationSource.Player)
                : door.IsMagicallyHeld ? DaggerfallDoorOperationResult.MagicallyHeld : Bash(door.Id);
            if (result is DaggerfallDoorOperationResult.Started or DaggerfallDoorOperationResult.AlreadyOpen)
                return true;
        }
        return false;

        // How far off the shut leaf is across the floor, squared (over segmented boxes for rotated doors).
        float ToLeaf(DaggerfallDoorView door)
        {
            float best = float.PositiveInfinity;
            foreach ((Vector3 min, Vector3 max) in door.ClosedLeaf.Upright())
            {
                float dx = Math.Clamp(position.X, min.X, max.X) - position.X, dz = Math.Clamp(position.Z, min.Z, max.Z) - position.Z;
                best = MathF.Min(best, (dx * dx) + (dz * dz));
            }
            return best;
        }
    }

    internal DaggerfallDoorOperationResult Open(DaggerfallRdbDoorId id, DaggerfallDoorOperationSource source)
    {
        Door door = Require(id);
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
        if (door.Definition.Kind == DaggerfallDoorKind.Special && source != DaggerfallDoorOperationSource.DungeonAction)
            return DaggerfallDoorOperationResult.SpecialDoor;
        if (source != DaggerfallDoorOperationSource.DungeonAction && door.LockValue >= 20)
            return DaggerfallDoorOperationResult.MagicallyHeld;
        if (source != DaggerfallDoorOperationSource.DungeonAction && door.IsLocked)
            return DaggerfallDoorOperationResult.Locked;
        if (door.Motion == DaggerfallDoorMotion.Open || door.Motion == DaggerfallDoorMotion.Opening)
            return DaggerfallDoorOperationResult.AlreadyOpen;
        if (source == DaggerfallDoorOperationSource.DungeonAction)
        {
            door.LockValue = 0; door.IsLocked = false;
            door.FailedLockpickingSkill = null;
        }
        door.Openable.Open();
        door.ResidentCloseDelaySeconds = 0F;
        Apply(door);
        SoundRequested?.Invoke(door.Definition, DaggerfallDoorOperationKind.Open);
        return DaggerfallDoorOperationResult.Started;
    }

    internal DaggerfallDoorOperationResult Close(DaggerfallRdbDoorId id, DaggerfallDoorOperationSource source)
    {
        Door door = Require(id);
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
        if (door.Definition.Kind == DaggerfallDoorKind.Special && source != DaggerfallDoorOperationSource.DungeonAction)
            return DaggerfallDoorOperationResult.SpecialDoor;
        if (door.Motion == DaggerfallDoorMotion.Closed || door.Motion == DaggerfallDoorMotion.Closing)
            return DaggerfallDoorOperationResult.AlreadyClosed;
        door.Openable.Close();
        door.ResidentCloseDelaySeconds = 0F;
        // The linked action restores the authored lock at the same operation boundary, matching
        // DaggerfallAction.CloseDoor while its visual close tween continues.
        if (source == DaggerfallDoorOperationSource.DungeonAction)
        {
            door.LockValue = door.Definition.StartingLockValue;
            door.IsLocked = door.LockValue > 0;
            door.FailedLockpickingSkill = null;
        }
        Apply(door);
        SoundRequested?.Invoke(door.Definition, DaggerfallDoorOperationKind.Close);
        return DaggerfallDoorOperationResult.Started;
    }

    internal DaggerfallDoorOperationResult Lock(DaggerfallRdbDoorId id, DaggerfallDoorOperationSource source, int lockValue = DungeonActionLockValue)
    {
        Door door = Require(id);
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
        if (lockValue <= 0) throw new ArgumentOutOfRangeException(nameof(lockValue));
        if (door.Definition.Kind == DaggerfallDoorKind.Special) return DaggerfallDoorOperationResult.SpecialDoor;
        if (door.IsLocked) return DaggerfallDoorOperationResult.AlreadyLocked;
        door.LockValue = lockValue;
        door.IsLocked = true;
        door.FailedLockpickingSkill = null;
        Apply(door);
        return DaggerfallDoorOperationResult.Started;
    }

    internal DaggerfallDoorOperationResult Unlock(DaggerfallRdbDoorId id, DaggerfallDoorOperationSource source)
    {
        Door door = Require(id);
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
        if (door.Definition.Kind == DaggerfallDoorKind.Special) return DaggerfallDoorOperationResult.SpecialDoor;
        if (!door.IsLocked) return DaggerfallDoorOperationResult.AlreadyUnlocked;
        if (source != DaggerfallDoorOperationSource.DungeonAction && door.LockValue >= 20)
            return DaggerfallDoorOperationResult.MagicallyHeld;
        ClearLock(door);
        Apply(door);
        return DaggerfallDoorOperationResult.Started;
    }

    /// <summary>The spell's level admission and resulting motion share this canonical door state.</summary>
    internal DaggerfallDoorOperationResult OpenByMagic(DaggerfallRdbDoorId id, int actorLevel, bool skeletonKey)
    {
        if (actorLevel < 1) throw new ArgumentOutOfRangeException(nameof(actorLevel));
        Door door = Require(id);
        if (door.Definition.Kind == DaggerfallDoorKind.Special) return DaggerfallDoorOperationResult.SpecialDoor;
        // The donor's exterior Open path always checks player level against the building quality / 2
        // lock, including an item cast from Skeleton's Key.  Interior action doors retain the donor
        // artifact bypass for magically held locks.
        if ((door.Definition.LockSurface == DaggerfallLockInteractionSurface.Exterior || !skeletonKey)
            && door.LockValue > actorLevel)
            return door.LockValue >= 20 ? DaggerfallDoorOperationResult.MagicallyHeld : DaggerfallDoorOperationResult.Locked;
        bool unlocked = door.IsLocked;
        ClearLock(door);
        Apply(door);
        DaggerfallDoorOperationResult result = door.Motion == DaggerfallDoorMotion.Closed
            ? Open(id, DaggerfallDoorOperationSource.Spell) : DaggerfallDoorOperationResult.AlreadyOpen;
        return unlocked && result == DaggerfallDoorOperationResult.AlreadyOpen ? DaggerfallDoorOperationResult.Started : result;
    }

    private static void ClearLock(Door door)
    {
        door.LockValue = 0; door.IsLocked = false;
        door.FailedLockpickingSkill = null;
    }

    internal DaggerfallDoorOperationResult Bash(DaggerfallRdbDoorId id)
        => Bash(id, strength: LegacyNeutralBashStrength, toolForce: 0, out _);

    /// <summary>
    /// Applies one ruleset lock/bashing decision to the canonical door. The
    /// policy supplies the state admission; this owner supplies the one
    /// persistent motion, lock and attempt mutation.
    /// </summary>
    internal DaggerfallDoorOperationResult ApplyLockInteraction(
        DaggerfallRdbDoorId id,
        DaggerfallLockInteractionDecision decision)
    {
        Door door = Require(id);
        if (decision.Kind == DaggerfallLockInteractionKind.Lockpick)
        {
            if (decision.Status == DaggerfallLockInteractionStatus.Failed)
            {
                if (decision.FailedSkillLevel is not int failed)
                    throw new InvalidOperationException("A failed lockpick decision must carry its attempted skill.");
                if (!door.IsLocked)
                    return DaggerfallDoorOperationResult.AlreadyUnlocked;
                if (door.Definition.ExteriorBuilding is null) door.FailedLockpickingSkill = failed;
                Apply(door);
                return DaggerfallDoorOperationResult.LockpickFailed;
            }
            if (decision.Status != DaggerfallLockInteractionStatus.Applied)
                return DecisionResult(decision.Status);
            if (decision.Mutation != DaggerfallDoorOperationKind.Unlock)
                throw new InvalidOperationException("An applied lockpick decision must unlock its door.");
            if (door.Definition.Kind == DaggerfallDoorKind.Special)
                return DaggerfallDoorOperationResult.SpecialDoor;
            if (!door.IsLocked)
                return DaggerfallDoorOperationResult.AlreadyUnlocked;
            if (door.LockValue >= 20)
                return DaggerfallDoorOperationResult.MagicallyHeld;
            if (door.Motion != DaggerfallDoorMotion.Closed)
                return DaggerfallDoorOperationResult.AlreadyOpen;
            door.LockValue = 0; door.IsLocked = false;
            door.FailedLockpickingSkill = null;
            if (decision.OpensAfterUnlock) door.Openable.Open();
            Apply(door);
            if (decision.OpensAfterUnlock) SoundRequested?.Invoke(door.Definition, DaggerfallDoorOperationKind.Open);
            return DaggerfallDoorOperationResult.Started;
        }

        if (decision.Kind != DaggerfallLockInteractionKind.Bash)
            throw new ArgumentOutOfRangeException(nameof(decision), "Unknown lock interaction kind.");
        if (decision.Status is DaggerfallLockInteractionStatus.Failed or DaggerfallLockInteractionStatus.Applied)
            SoundRequested?.Invoke(door.Definition, DaggerfallDoorOperationKind.Bash);
        if (decision.Status == DaggerfallLockInteractionStatus.Failed)
            return DaggerfallDoorOperationResult.BashFailed;
        if (decision.Status != DaggerfallLockInteractionStatus.Applied)
            return DecisionResult(decision.Status);
        if (decision.Mutation == DaggerfallDoorOperationKind.Close)
            return Close(id, DaggerfallDoorOperationSource.Player);
        if (decision.Mutation != DaggerfallDoorOperationKind.Open)
            throw new InvalidOperationException("An applied bash decision must open or close its door.");
        if (door.Definition.Kind == DaggerfallDoorKind.Special)
            return DaggerfallDoorOperationResult.SpecialDoor;
        if (door.Motion != DaggerfallDoorMotion.Closed)
            return DaggerfallDoorOperationResult.AlreadyOpen;
        if (door.LockValue >= 20)
            return DaggerfallDoorOperationResult.MagicallyHeld;
        door.LockValue = 0; door.IsLocked = false;
        door.FailedLockpickingSkill = null;
        door.Openable.Open();
        Apply(door);
        SoundRequested?.Invoke(door.Definition, DaggerfallDoorOperationKind.Open);
        return DaggerfallDoorOperationResult.Started;
    }

    /// <summary>
    /// Evaluates and applies a player bash with actual strength and equipped
    /// tool force. Rejected state does not draw randomness.
    /// </summary>
    internal DaggerfallDoorOperationResult Bash(
        DaggerfallRdbDoorId id,
        int strength,
        int toolForce,
        out DaggerfallLockInteractionDecision decision)
    {
        Door door = Require(id);
        DaggerfallDoorView view = View(door);
        DaggerfallLockInteractionSurface surface = door.Definition.LockSurface;
        decision = DaggerfallLockInteractionPolicy.EvaluateBashDeferred(
            view,
            surface,
            strength,
            toolForce,
            () => DrawBashRoll(door));
        if ((decision.Status == DaggerfallLockInteractionStatus.Applied
                && decision.Mutation == DaggerfallDoorOperationKind.Open)
            || decision.Status == DaggerfallLockInteractionStatus.Failed)
            door.BashAttempts = checked(door.BashAttempts + 1UL);
        DaggerfallDoorOperationResult result = ApplyLockInteraction(id, decision);
        return result;
    }

    /// <summary>Advances the one admitted door motion phase via Rusty Worlds <see cref="Doorways.Step"/> before activation or character stepping reads it.</summary>
    internal void Advance(double deltaSeconds)
    {
        if (_disposed) return;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0d) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        if (_suspended) return;
        List<Door>? stepped = null;
        foreach (Door door in _doors.Values)
        {
            if (door.Motion == DaggerfallDoorMotion.Open && door.ResidentCloseDelaySeconds > 0F)
            {
                door.ResidentCloseDelaySeconds -= (float)deltaSeconds;
                if (door.ResidentCloseDelaySeconds <= 0F)
                {
                    door.ResidentCloseDelaySeconds = 0F;
                    door.Openable.Close();
                    Apply(door);
                    SoundRequested?.Invoke(door.Definition, DaggerfallDoorOperationKind.Close);
                }
            }
            if (door.Motion is DaggerfallDoorMotion.Opening or DaggerfallDoorMotion.Closing)
                (stepped ??= []).Add(door);
        }
        if (stepped is not null)
        {
            _doorways.Step((float)deltaSeconds);
            foreach (Door door in stepped) Apply(door);
        }
    }

    internal CharacterStepEnvironment CharacterEnvironment()
    {
        ThrowIfDisposed();
        if (_suspended) return CharacterStepEnvironment.Empty;
        if (_obstacles is null)
        {
            List<CharacterObstacle> built = [];
            foreach (Door door in _doors.Values.OrderBy(door => door.Entity.Value))
            {
                Transform pose = _store.Get(door.Entity, EngineComponentTypes.Transform);
                SpatialCollider collider = _store.Get(door.Entity, EngineComponentTypes.SpatialCollider);
                if (!collider.Enabled)
                {
                    built.Add(new CharacterObstacle(door.Entity.Value, pose, collider.Min, collider.Max, false, Vector3.Zero, Vector3.Zero));
                    continue;
                }
                RustyWorlds.Walking.Door leaf = LeafBox(door.Entity, door.Definition, pose, shut: door.Motion == DaggerfallDoorMotion.Closed, streetThin: false);
                foreach ((Vector3 min, Vector3 max) in leaf.Upright())
                    built.Add(new CharacterObstacle(door.Entity.Value, pose, min - pose.Translation, max - pose.Translation, true, Vector3.Zero, Vector3.Zero));
            }
            _obstacles = [.. built];
        }
        return new CharacterStepEnvironment(default, _obstacles);
    }

    internal DaggerfallDoorSave[] Capture() => _doors.Values
        .OrderBy(door => door.Definition.Id.SourceKey, StringComparer.Ordinal).ThenBy(door => door.Definition.Id.BlockX).ThenBy(door => door.Definition.Id.BlockZ).ThenBy(door => door.Definition.Id.ModelIndex)
        .Select(door => door.ResidentCloseDelaySeconds > 0F
            ? new DaggerfallDoorSave(door.Definition.Id.SourceKey, door.Definition.Id.BlockX, door.Definition.Id.BlockZ, door.Definition.Id.ModelIndex, DaggerfallDoorMotion.Closed, 0F, door.LockValue, door.BashAttempts, door.FailedLockpickingSkill) { IsLocked = door.IsLocked }
            : new DaggerfallDoorSave(door.Definition.Id.SourceKey, door.Definition.Id.BlockX, door.Definition.Id.BlockZ, door.Definition.Id.ModelIndex, door.Motion, door.Progress, door.LockValue, door.BashAttempts, door.FailedLockpickingSkill) { IsLocked = door.IsLocked })
        .ToArray();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_suspended)
            foreach (Door door in _doors.Values)
            {
                ((IStands)door.Openable).Gone();
                _entities.Destroy(ReferenceFor(door.Definition.Id));
            }
        _doors.Clear();
        _ordered = null;
        _obstacles = null;
        Revision++;
    }

    private void Add(DaggerfallRdbDoorDefinition definition, DaggerfallDoorSave? saved)
    {
        if (_doors.ContainsKey(definition.Id)) throw new InvalidOperationException($"Normalized RDB content repeats door '{definition.Id}'.");
        DaggerfallDoorMotion motion = saved?.Motion ?? DaggerfallDoorMotion.Closed;
        float progress = saved?.Progress ?? 0F;
        int lockValue = saved?.LockValue ?? definition.StartingLockValue;
        if (definition.Kind == DaggerfallDoorKind.Special && (lockValue != 0 || saved?.IsLocked == true))
            throw new ArgumentException($"Special door '{definition.Id}' cannot restore a lock.", nameof(saved));
        DurableIdentityReference identity = ReferenceFor(definition.Id);
        EntityId entity = _entities.Create(identity, new EntityTypeId("daggerfall.rdb-door"));
        Openable openable = new(_doorways, OpenDoorUse, CloseDoorUse)
        {
            Takes = definition.OpenDurationSeconds,
            NoHand = definition.Kind == DaggerfallDoorKind.Special ? "This door only responds to its mechanism." : null,
        };
        ((IStands)openable).Stood(new Usable(definition.Id.ToString(), new Actor(_store, entity), new Placed(definition.Position, 0f, DoorLeafShape)));
        if (motion != DaggerfallDoorMotion.Closed || progress != 0F)
            openable.Restore(FormatOpenableState(motion, progress));
        Door door = new(definition, entity, openable, lockValue, saved?.BashAttempts ?? 0UL, saved?.FailedLockpickingSkill) { IsLocked = saved?.IsLocked ?? lockValue > 0 };
        try
        {
            _doors.Add(definition.Id, door);
            _ordered = null;
            Apply(door);
        }
        catch
        {
            _doors.Remove(definition.Id);
            _ordered = null;
            _obstacles = null;
            Revision++;
            _entities.Destroy(identity);
            throw;
        }
    }

    private Door Require(DaggerfallRdbDoorId id)
    {
        ThrowIfDisposed();
        if (_suspended)
            throw new InvalidOperationException($"RDB door '{id}' is not resident in the active site.");
        return _doors.TryGetValue(id, out Door? door)
            ? door : throw new KeyNotFoundException($"RDB door '{id}' is not loaded.");
    }

    private DaggerfallDoorView View(Door door)
    {
        Transform pose = _store.Get(door.Entity, EngineComponentTypes.Transform);
        SpatialCollider collider = _store.Get(door.Entity, EngineComponentTypes.SpatialCollider);
        Transform closedPose = DaggerfallDoorPose.Swung(door.Definition, 0F);
        (Vector3 min, Vector3 max) = Collider(closedPose, door);
        Vector3 across = Vector3.Transform(Vector3.UnitX, door.Definition.Rotation);
        bool shut = door.Motion == DaggerfallDoorMotion.Closed;
        return new(door.Definition.Id, door.Entity, pose, door.Motion, door.Progress, door.LockValue, collider.Enabled, door.Definition.Kind)
        {
            IsLocked = door.IsLocked,
            Bounds = (pose.Translation + collider.Min, pose.Translation + collider.Max),
            ClosedBounds = (min, max),
            ClosedLeaf = LeafBox(door.Entity, door.Definition, closedPose, shut, streetThin: true),
            CurrentLeaf = LeafBox(door.Entity, door.Definition, pose, shut, streetThin: true),
            StreetLeaf = door.Definition.ExteriorBuilding is null ? null
                : ((min + max) / 2F, door.Definition.BoundsMax.X - door.Definition.BoundsMin.X, max.Y - min.Y, MathF.Atan2(across.Z, across.X)),
        };
    }

    /// <summary>The door's exact turned leaf at <paramref name="pose"/> in site coordinates.</summary>
    private static RustyWorlds.Walking.Door LeafBox(EntityId entity, DaggerfallRdbDoorDefinition definition, Transform pose, bool shut, bool streetThin)
    {
        Vector3 localMid = (definition.BoundsMin + definition.BoundsMax) * 0.5F;
        Vector3 localHalf = (definition.BoundsMax - definition.BoundsMin) * 0.5F;
        if (streetThin && definition.ExteriorBuilding is not null)
            localHalf = localHalf with { Z = StreetDoorDepthMeters * 0.5F };
        Vector3 worldMid = pose.Translation + Vector3.Transform(localMid, pose.Rotation);
        Vector3 across = Vector3.Transform(Vector3.UnitX, pose.Rotation);
        float turn = MathF.Atan2(across.Z, across.X);
        return new(entity.Value, worldMid - localHalf, worldMid + localHalf, shut, turn);
    }

    /// <summary>The door's collider at a pose, in the site's frame.</summary>
    private static (Vector3 Min, Vector3 Max) Collider(Transform pose, Door door)
    {
        (Vector3 min, Vector3 max) = DaggerfallDoorPose.TranslationOffsetBounds(pose.Rotation, door.Definition.BoundsMin, door.Definition.BoundsMax);
        return (pose.Translation + min, pose.Translation + max);
    }

    private int DrawBashRoll(Door door)
    {
        ulong attempt = checked(door.BashAttempts + 1UL);
        return checked((int)_random.DrawKeyed(new KeyedRngRequest(
            BashRandomSeed,
            BashRandomScope,
            $"{door.Definition.Id}:{attempt}",
            1,
            100)).Value);
    }

    private static DaggerfallDoorOperationResult DecisionResult(DaggerfallLockInteractionStatus status) => status switch
    {
        DaggerfallLockInteractionStatus.AlreadyUnlocked => DaggerfallDoorOperationResult.AlreadyUnlocked,
        DaggerfallLockInteractionStatus.AlreadyOpen => DaggerfallDoorOperationResult.AlreadyOpen,
        DaggerfallLockInteractionStatus.SpecialDoor => DaggerfallDoorOperationResult.SpecialDoor,
        DaggerfallLockInteractionStatus.MagicallyHeld => DaggerfallDoorOperationResult.MagicallyHeld,
        DaggerfallLockInteractionStatus.DoorMoving => DaggerfallDoorOperationResult.AlreadyOpen,
        DaggerfallLockInteractionStatus.DuplicateAttempt => DaggerfallDoorOperationResult.LockpickFailed,
        _ => DaggerfallDoorOperationResult.BashFailed,
    };

    private void Apply(Door door)
    {
        Transform pose = Pose(door);
        // Swinging doors (Opening/Closing) are triggers so nobody gets trapped mid-swing.
        // Shut doors are always solid; fully open dungeon/interior leaves are also solid at their
        // open pose so players and walkers agree on the open leaf, while street building doors
        // remain open triggers for entering interiors.
        bool collisionEnabled = door.Motion == DaggerfallDoorMotion.Closed
            || (door.Motion == DaggerfallDoorMotion.Open && door.Definition.ExteriorBuilding is null);
        (Vector3 min, Vector3 max) = DaggerfallDoorPose.TranslationOffsetBounds(pose.Rotation, door.Definition.BoundsMin, door.Definition.BoundsMax);
        SpatialCollider collider = new(min, max, uint.MaxValue, uint.MaxValue, collisionEnabled, false, !collisionEnabled);
        _store.Set(door.Entity, EngineComponentTypes.Transform, pose);
        _store.Set(door.Entity, EngineComponentTypes.SpatialCollider, collider);
        _obstacles = null;
        Revision++;
    }

    private static string FormatOpenableState(DaggerfallDoorMotion motion, float progress) => motion switch
    {
        DaggerfallDoorMotion.Open => "open",
        DaggerfallDoorMotion.Opening => $"opening {progress.ToString("R", CultureInfo.InvariantCulture)}",
        DaggerfallDoorMotion.Closing => $"shutting {progress.ToString("R", CultureInfo.InvariantCulture)}",
        _ => "shut",
    };

    private static Transform Pose(Door door) => DaggerfallDoorPose.Swung(door.Definition, door.Progress);

    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallDoorRuntime)); }

    private sealed class Door(DaggerfallRdbDoorDefinition definition, EntityId entity, Openable openable, int lockValue, ulong bashAttempts, int? failedLockpickingSkill) : IHoldsShut
    {
        internal DaggerfallRdbDoorDefinition Definition { get; set; } = definition;
        internal EntityId Entity { get; set; } = entity;
        internal Openable Openable { get; } = openable;
        internal DaggerfallDoorMotion Motion => Openable.State switch
        {
            Opened.Opening => DaggerfallDoorMotion.Opening,
            Opened.Open or Opened.ForGood => DaggerfallDoorMotion.Open,
            Opened.Shutting => DaggerfallDoorMotion.Closing,
            _ => DaggerfallDoorMotion.Closed,
        };
        internal float Progress => Openable.Far;
        internal int LockValue { get; set; } = lockValue;
        internal bool IsLocked { get; set; } = lockValue > 0;
        internal ulong BashAttempts { get; set; } = bashAttempts;
        internal int? FailedLockpickingSkill { get; set; } = failedLockpickingSkill;
        /// <summary>Transient timer to close a door after a resident steps through during a schedule transition.</summary>
        internal float ResidentCloseDelaySeconds { get; set; }

        public string? WhyShut(in Asking asking) =>
            !IsLocked ? null : LockValue >= 20 ? "Magic holds the door fast." : "The door is locked.";
    }
}
