using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Kit.World;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>The tuning a site's projection and the exterior world read: its sounds, sprites and light, the origin's rebase and the ground.</summary>
internal sealed record DaggerfallSiteTuning(
    DaggerfallPresentationAudioTuning PresentationAudio,
    DaggerfallSpritesTuning Sprites,
    DaggerfallSiteLightingTuning SiteLighting,
    DaggerfallWorldOriginTuning WorldOrigin,
    DaggerfallGroundTuning Ground);

/// <summary>
/// Resources whose lifetime is one admitted Daggerfall site projection.  A candidate owns its own
/// door entities and render resources until the spatial service accepts its content artifact; it is
/// then the only projection the session publishes.
/// </summary>
internal sealed class DaggerfallSiteProjection : IDisposable
{
    private readonly SpatialMovementSystem _spatialMovement;
    private bool _disposed;
    private bool _ownsAppearance = true;
    private bool _waterTriggersActive;
    private bool _suspended;
    private Vector3 _worldOffset;

    private DaggerfallSiteProjection(DaggerfallSiteProfile inputs, DaggerfallDoorRuntime doors, DaggerfallDungeonMotionProjection motion, DaggerfallCityGates gates, DaggerfallSiteAppearance appearance, DaggerfallSiteLighting lighting, DaggerfallSitePortalRuntime portals, DaggerfallSiteNoticeBoardRuntime noticeBoards, SpatialMovementSystem spatialMovement)
    {
        Inputs = inputs;
        Doors = doors;
        Motion = motion;
        CityGates = gates;
        Appearance = appearance;
        Lighting = lighting;
        Portals = portals;
        NoticeBoards = noticeBoards;
        _spatialMovement = spatialMovement ?? throw new ArgumentNullException(nameof(spatialMovement));
        // Creation admits authored water below. Keep this false until registration and activation
        // have both succeeded so the initial projection cannot skip its trigger admission.
        _waterTriggersActive = false;
    }

    internal DaggerfallSiteProfile Inputs { get; }
    internal DaggerfallDoorRuntime Doors { get; }
    internal DaggerfallDungeonMotionProjection Motion { get; }
    /// <summary>The profile's city gates, opened and closed with the session calendar.</summary>
    internal DaggerfallCityGates CityGates { get; }
    internal DaggerfallSiteAppearance Appearance { get; }
    internal DaggerfallSiteLighting Lighting { get; }
    internal DaggerfallSitePortalRuntime Portals { get; }
    internal DaggerfallSiteNoticeBoardRuntime NoticeBoards { get; }
    internal bool IsSuspended => _suspended;

    /// <summary>
    /// Accumulated product-space displacement from the profile's authored source frame. Ambient
    /// zones and other source-coordinate consumers use this value when the Engine origin rebases;
    /// it is kept beside the projection so those consumers never infer it from native transforms.
    /// </summary>
    internal Vector3 WorldOffset => _worldOffset;

    internal static DaggerfallSiteProjection Create(
        IEngineContext engine,
        EntityDirectory actors,
        IRandomService random,
        DaggerfallSiteTuning tuning,
        DaggerfallCalendar calendar,
        DaggerfallSiteProfile inputs,
        DaggerfallAudioBundle? audioBundle,
        SpatialMovementSystem spatialMovement,
        Action<DaggerfallSiteAppearance> configureAppearance,
        IEnumerable<DaggerfallDoorSave>? restoredDoors = null,
        DaggerfallDungeonMotionSnapshot? restoredMotion = null,
        bool deferMotionCollisionAdmission = false,
        NormalizedClassicPresentation? sessionPresentation = null, DaggerfallDefinitions? definitions = null, bool carriesSky = true,
        bool prepareLocationOffUpdate = false)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(spatialMovement);
        ArgumentNullException.ThrowIfNull(configureAppearance);
        DaggerfallDoorRuntime doors = new(actors, random, inputs.Doors, inputs.ProfileKey.LogicalId, restoredDoors);
        DaggerfallDungeonMotionProjection? motion = null;
        DaggerfallCityGates? gates = null;
        DaggerfallSiteAppearance? appearance = null;
        DaggerfallSiteLighting? lighting = null;
        DaggerfallSitePortalRuntime? portals = null;
        DaggerfallSiteNoticeBoardRuntime? noticeBoards = null;
        try
        {
            motion = new(actors, engine.Spatial, spatialMovement.Session, doors, inputs.ProfileKey.LogicalId,
                inputs.DungeonActions, inputs.DungeonActionModels, restoredMotion, deferMotionCollisionAdmission);
            gates = new(actors, engine.Spatial, spatialMovement.Session, inputs.Geometry.NavigationGridId, inputs.ProfileKey.LogicalId, inputs.CityGates,
                DaggerfallCityGates.OpenAt(calendar));
            if (!deferMotionCollisionAdmission) gates.ActivateCollisionResidency();
            DaggerfallDungeonMotionProjection placedMotion = motion;
            DaggerfallCityGates placedGates = gates;
            DaggerfallLocationParts parts = new(() => doors.Revision, () => doors.All.Select(door => (door.Id, door.Pose)), () => doors.Ajar,
                () => placedGates.Open, () => placedGates.Visuals, () => placedMotion.Visuals, placedMotion.TryGetTransform);
            appearance = new(engine.Content, engine.Graphics, inputs, engine.Audio,
                tuning.PresentationAudio, random, audioBundle, parts, sessionPresentation, definitions, tuning.Sprites, tuning.SiteLighting,
                prepareLocationOffUpdate, (id, gender, sprite) => ResolvePlacedActorGender(definitions, random, inputs, id, gender, sprite), configureAppearance);
            doors.SoundRequested += appearance.PlayDoorSound;
            lighting = new(engine.Graphics, engine.CameraView, inputs, tuning.SiteLighting, calendar.Sky, carriesSky);
            portals = new(actors, inputs.ProfileKey, inputs.Portals);
            noticeBoards = new(actors, inputs.ProfileKey, inputs.NoticeBoards);
            DaggerfallSiteProjection projection = new(inputs, doors, motion, gates, appearance, lighting, portals, noticeBoards, spatialMovement);
            projection.ActivateWaterTriggers(tick: 0);
            return projection;
        }
        catch
        {
            try { noticeBoards?.Dispose(); }
            finally
            {
                try { portals?.Dispose(); }
                finally
                {
                    try { lighting?.Dispose(); }
                    finally
                    {
                        try { appearance?.Dispose(); }
                        finally
                        {
                            try { gates?.Dispose(); }
                            finally
                            {
                                try { motion?.Dispose(); }
                                finally { doors.Dispose(); }
                            }
                        }
                    }
                }
            }
            throw;
        }
    }

    internal void AdvanceMotion(double deltaSeconds) => Motion.Advance(deltaSeconds);

    private static string ResolvePlacedActorGender(
        DaggerfallDefinitions? definitions,
        IRandomService random,
        DaggerfallSiteProfile inputs,
        long entityId,
        string? explicitGender,
        NormalizedActorSprite sprite)
    {
        if (definitions is not null
            && inputs.Project.Actors.TryGetValue(entityId, out AuthoredActor? placed)
            && definitions.Actors.TryGetValue(placed.ActorId, out DaggerfallActorDefinition? definition)
            && definition.TemplateId is not null)
        {
            ActorInstanceIdentity identity = DaggerfallActorInstanceResolver.Resolve(
                definitions, definition, entityId, explicitGender: explicitGender, regionIndex: inputs.Site?.Region);
            return ActorGenderFormat.SpriteKey(identity.Gender);
        }
        return DaggerfallActorGender.Resolve(random, entityId, explicitGender ?? "unspecified", sprite);
    }

    internal DaggerfallDungeonMotionActivation ActivateMotion(string actionId) => Motion.Activate(actionId);

    internal DaggerfallDungeonMotionSnapshot CaptureMotion() => Motion.Capture();

    /// <summary>Admits the movable models' and the city gates' collision once the profile's own artifact is placed.</summary>
    internal void ActivateMotionCollisionResidency()
    {
        Motion.ActivateCollisionResidency();
        CityGates.ActivateCollisionResidency();
    }

    /// <summary>Opens or closes the profile's city gates for the time of day.</summary>
    internal void SyncCityGates(DaggerfallCalendar calendar) => CityGates.Sync(DaggerfallCityGates.OpenAt(calendar));

    internal void RebuildMotionCollisionResidency() => Motion.RebuildCollisionResidency();

    /// <summary>Retires this projection's Engine trigger definitions without retaining a second overlap map.</summary>
    internal void DeactivateWaterTriggers(ulong tick)
    {
        if (!_waterTriggersActive) return;
        foreach (CharacterWaterVolume volume in Inputs.WaterVolumes)
            _spatialMovement.ReleaseTrigger(volume.Trigger, tick);
        _waterTriggersActive = false;
    }

    /// <summary>Re-admits this profile's authored water triggers after a suspended location resumes.</summary>
    private void ActivateWaterTriggers(ulong tick)
    {
        if (_waterTriggersActive || Inputs.WaterVolumes.Count == 0) return;
        List<ulong> registered = [];
        try
        {
            foreach (CharacterWaterVolume volume in Inputs.WaterVolumes)
            {
                _ = _spatialMovement.RegisterTrigger(volume.Trigger, "daggerfall.profile-water", "water");
                registered.Add(volume.Trigger);
                _spatialMovement.ActivateTrigger(volume.Trigger, tick);
            }
            _waterTriggersActive = true;
        }
        catch
        {
            foreach (ulong trigger in registered)
            {
                try { _spatialMovement.ReleaseTrigger(trigger, tick); }
                catch { /* preserve the admission failure */ }
            }
            throw;
        }
    }
    /// <summary>
    /// Retires every Engine-backed resource belonging to this location cell while retaining the
    /// profile projection and its product state. Durable resource identities are recreated by
    /// <see cref="Resume"/> under the same profile key.
    /// </summary>
    /// <param name="retainedActors">Actors that stay live through the suspension.</param>
    /// <param name="keepSky">Leaves the sun and ambient standing, for a location unloading under the player's wilderness.</param>
    internal void Suspend(IReadOnlySet<long>? retainedActors = null, bool keepSky = false)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSiteProjection));
        if (_suspended) return;
        DeactivateWaterTriggers(tick: 0);
        Appearance.RetireAllActors(retainedActors);
        Appearance.SuspendLocationResources();
        CityGates.Suspend();
        Motion.Suspend();
        Doors.Suspend();
        Portals.Suspend();
        NoticeBoards.Suspend();
        Lighting.Suspend(keepSky);
        _suspended = true;
    }

    /// <summary>
    /// Re-admits the location's geometry, actors' supporting action models and portal resources; <paramref name="offUpdate"/>
    /// prepares its meshes and textures on the renderer's workers.
    /// </summary>
    internal void Resume(bool offUpdate = false)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSiteProjection));
        if (!_suspended) return;
        Doors.Resume();
        Motion.Resume();
        CityGates.Resume();
        Appearance.ResumeLocationResources(offUpdate);
        Portals.Resume();
        NoticeBoards.Resume();
        Lighting.Resume();
        ActivateWaterTriggers(tick: 0);
        _suspended = false;
    }

    internal void Rebase(Vector3 delta)
    {
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z))
            throw new ArgumentOutOfRangeException(nameof(delta), "A site rebase delta must be finite.");
        _worldOffset += delta;
        (_environment, _water) = (null, null);
        Doors.Rebase(delta);
        Motion.Rebase(delta);
        CityGates.Rebase(delta);
        Portals.Rebase(delta);
        NoticeBoards.Rebase(delta);
        Appearance.Rebase(delta);
        Lighting.Rebase(delta);
    }

    internal CharacterStepEnvironment CharacterEnvironment(CharacterMotion motion)
    {
        if (_suspended) return CharacterStepEnvironment.Empty;
        // Motion models enter Engine Spatial as exact triangle instances bound to their current
        // entity identities. Passing those instances lets Engine resolve support and carry from
        // retained triangle geometry; projecting the same models as AABB obstacles would duplicate
        // collision and over-block.
        _ = motion;
        CharacterMeshInstance[] meshes = [.. Motion.CharacterEnvironment().MeshInstances.Span, .. CityGates.CharacterEnvironment().MeshInstances.Span];
        CharacterStepEnvironment doors = Doors.CharacterEnvironment();
        // The doors keep their obstacles until one moves, so while the models and gates hold still too the
        // environment last joined is this one.
        if (_environment is { } held && held.Doors.Equals(doors.Obstacles) && held.Meshes.AsSpan().SequenceEqual(meshes))
            return held.Environment;
        _water ??= [.. Inputs.WaterVolumes.Select(volume => _worldOffset == Vector3.Zero
            ? volume
            : new CharacterWaterVolume(volume.Trigger, volume.Minimum + _worldOffset, volume.Maximum + _worldOffset))];
        CharacterStepEnvironment joined = CombineCharacterEnvironments(
            [doors, new CharacterStepEnvironment(default, ReadOnlyMemory<CharacterObstacle>.Empty, meshes)], _water);
        _environment = (doors.Obstacles, meshes, joined);
        return joined;
    }

    private (ReadOnlyMemory<CharacterObstacle> Doors, CharacterMeshInstance[] Meshes, CharacterStepEnvironment Environment)? _environment;
    private CharacterWaterVolume[]? _water;

    /// <summary>
    /// Joins environments into one proposal's, in the order given: their mesh instances, their obstacles less any whose entity
    /// also enters as a triangle mesh instance, and the water given (or theirs), validated in trigger order. The first's
    /// support is kept. A city's doors are thousands of obstacles, so they are copied once, without a query.
    /// </summary>
    internal static CharacterStepEnvironment CombineCharacterEnvironments(
        IReadOnlyList<CharacterStepEnvironment> environments,
        IReadOnlyList<CharacterWaterVolume>? waterVolumes = null)
    {
        int meshCount = 0;
        int obstacleCount = 0;
        foreach (CharacterStepEnvironment environment in environments)
        {
            meshCount += environment.MeshInstances.Length;
            obstacleCount += environment.Obstacles.Length;
        }
        CharacterMeshInstance[] meshInstances = new CharacterMeshInstance[meshCount];
        int meshAt = 0;
        foreach (CharacterStepEnvironment environment in environments)
        {
            environment.MeshInstances.Span.CopyTo(meshInstances.AsSpan(meshAt));
            meshAt += environment.MeshInstances.Length;
        }
        HashSet<ulong> meshEntities = [.. meshInstances.Select(mesh => mesh.Entity)];
        CharacterObstacle[] obstacles = new CharacterObstacle[obstacleCount];
        int obstacleAt = 0;
        foreach (CharacterStepEnvironment environment in environments)
        {
            if (meshEntities.Count == 0)
            {
                environment.Obstacles.Span.CopyTo(obstacles.AsSpan(obstacleAt));
                obstacleAt += environment.Obstacles.Length;
                continue;
            }
            foreach (CharacterObstacle obstacle in environment.Obstacles.Span)
                if (!meshEntities.Contains(obstacle.Entity)) obstacles[obstacleAt++] = obstacle;
        }
        CharacterWaterVolume[] water = (waterVolumes ?? [.. environments.SelectMany(environment => environment.WaterVolumes.ToArray())])
            .Select(volume => volume.Validate())
            .OrderBy(volume => volume.Trigger)
            .ToArray();
        return new CharacterStepEnvironment(environments.Count == 0 ? default : environments[0].Support,
            obstacles.AsMemory(0, obstacleAt), meshInstances, water);
    }

    /// <summary>The active snapshot must drop a resident's sprites before their owning appearance is disposed.</summary>
    internal DaggerfallSiteAppearance DetachAppearance()
    {
        _ownsAppearance = false;
        return Appearance;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception>? failures = null;
        try { DeactivateWaterTriggers(0); }
        catch (Exception exception) { failures = [exception]; }
        try { Lighting.Dispose(); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
        try { if (_ownsAppearance) Appearance.Dispose(); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
        try { Portals.Dispose(); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
        try { NoticeBoards.Dispose(); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
        try { CityGates.Dispose(); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
        try { Motion.Dispose(); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
        try { Doors.Dispose(); }
        catch (Exception exception) { (failures ??= []).Add(exception); }
        if (failures is { Count: > 0 }) throw new AggregateException(failures);
    }
}

/// <summary>Transient Engine entities used only to expose source-derived portals to the ordinary interaction service.</summary>
internal sealed class DaggerfallSitePortalRuntime : IDisposable
{
    private static readonly EntityTypeId PortalType = new("daggerfall.site-portal");
    private readonly EntityDirectory _entities;
    private readonly Dictionary<string, (DaggerfallSitePortal Portal, DurableIdentityReference Identity, EntityId Entity)> _portals;
    private bool _disposed;
    private bool _suspended;

    internal DaggerfallSitePortalRuntime(EntityDirectory entities, DaggerfallWorldProfileKey profile, IEnumerable<DaggerfallSitePortal> portals)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        profile.Validate();
        ArgumentNullException.ThrowIfNull(portals);
        Dictionary<string, (DaggerfallSitePortal Portal, DurableIdentityReference Identity, EntityId Entity)> admitted = new(StringComparer.Ordinal);
        try
        {
            foreach (DaggerfallSitePortal portal in portals.Select(portal => portal.Validate()).OrderBy(portal => portal.Id, StringComparer.Ordinal))
            {
                DurableIdentityReference identity = new(DurableIdentityKind.Resource, StableIdentity(profile.LogicalId, portal.Id));
                EntityId entity = _entities.Create(identity, PortalType);
                admitted.Add(portal.Id, (portal, identity, entity));
            }
            _portals = admitted;
        }
        catch
        {
            foreach ((DaggerfallSitePortal _, DurableIdentityReference identity, EntityId _) in admitted.Values)
                _entities.Destroy(identity);
            throw;
        }
    }

    internal IEnumerable<(DaggerfallSitePortal Portal, DurableIdentityReference Identity, EntityId Entity)> All => _portals.Values
        .Where(value => !_suspended)
        .OrderBy(value => value.Portal.Id, StringComparer.Ordinal).Select(value => (value.Portal, value.Identity, value.Entity));

    /// <summary>Releases portal entities while retaining their durable destination records.</summary>
    internal void Suspend()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSitePortalRuntime));
        if (_suspended) return;
        foreach (var value in _portals.Values.ToArray())
        {
            _entities.Destroy(value.Identity);
            _portals[value.Portal.Id] = (value.Portal, value.Identity, default);
        }
        _suspended = true;
    }

    /// <summary>Re-admits suspended portal entities under their original resource identities.</summary>
    internal void Resume()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSitePortalRuntime));
        if (!_suspended) return;
        List<(DaggerfallSitePortal Portal, DurableIdentityReference Identity, EntityId Entity)> created = [];
        try
        {
            foreach (var value in _portals.Values.ToArray())
            {
                EntityId entity = _entities.Create(value.Identity, PortalType);
                _portals[value.Portal.Id] = (value.Portal, value.Identity, entity);
                created.Add((value.Portal, value.Identity, entity));
            }
            _suspended = false;
        }
        catch
        {
            foreach ((DaggerfallSitePortal portal, DurableIdentityReference identity, EntityId entity) in created)
            {
                _entities.Destroy(identity);
                _portals[portal.Id] = (portal, identity, default);
            }
            throw;
        }
    }

    internal void Rebase(Vector3 delta)
    {
        if (_suspended) return;
        foreach (string id in _portals.Keys.ToArray())
        {
            var value = _portals[id];
            _portals[id] = (value.Portal with { Position = DaggerfallSceneOrigin.Shift(value.Portal.Position, delta) }, value.Identity, value.Entity);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_suspended)
            foreach ((DaggerfallSitePortal _, DurableIdentityReference identity, EntityId _) in _portals.Values)
                _entities.Destroy(identity);
    }

    private static ulong StableIdentity(string profile, string id) => StableHash.Fnv1a64($"site-portal:{profile}:{id}");
}

/// <summary>Transient Engine entities exposing deterministic town/tavern notice boards to the ordinary interaction service.</summary>
internal sealed class DaggerfallSiteNoticeBoardRuntime : IDisposable
{
    private static readonly EntityTypeId NoticeBoardType = new("daggerfall.notice-board");
    private readonly EntityDirectory _entities;
    private readonly Dictionary<string, (DaggerfallSiteNoticeBoard Board, DurableIdentityReference Identity, EntityId Entity)> _boards;
    private bool _disposed;
    private bool _suspended;

    internal DaggerfallSiteNoticeBoardRuntime(EntityDirectory entities, DaggerfallWorldProfileKey profile, IEnumerable<DaggerfallSiteNoticeBoard> boards)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        profile.Validate();
        ArgumentNullException.ThrowIfNull(boards);
        Dictionary<string, (DaggerfallSiteNoticeBoard Board, DurableIdentityReference Identity, EntityId Entity)> admitted = new(StringComparer.Ordinal);
        try
        {
            foreach (DaggerfallSiteNoticeBoard board in boards.Select(b => b.Validate()).OrderBy(b => b.Id, StringComparer.Ordinal))
            {
                DurableIdentityReference identity = new(DurableIdentityKind.Resource, StableIdentity(profile.LogicalId, board.Id));
                EntityId entity = _entities.Create(identity, NoticeBoardType);
                admitted.Add(board.Id, (board, identity, entity));
            }
            _boards = admitted;
        }
        catch
        {
            foreach ((DaggerfallSiteNoticeBoard _, DurableIdentityReference identity, EntityId _) in admitted.Values)
                _entities.Destroy(identity);
            throw;
        }
    }

    internal IEnumerable<(DaggerfallSiteNoticeBoard Board, DurableIdentityReference Identity, EntityId Entity)> All => _boards.Values
        .Where(_ => !_suspended)
        .OrderBy(value => value.Board.Id, StringComparer.Ordinal)
        .Select(value => (value.Board, value.Identity, value.Entity));

    internal void Suspend()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSiteNoticeBoardRuntime));
        if (_suspended) return;
        foreach (var value in _boards.Values.ToArray())
        {
            _entities.Destroy(value.Identity);
            _boards[value.Board.Id] = (value.Board, value.Identity, default);
        }
        _suspended = true;
    }

    internal void Resume()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DaggerfallSiteNoticeBoardRuntime));
        if (!_suspended) return;
        List<(DaggerfallSiteNoticeBoard Board, DurableIdentityReference Identity, EntityId Entity)> created = [];
        try
        {
            foreach (var value in _boards.Values.ToArray())
            {
                EntityId entity = _entities.Create(value.Identity, NoticeBoardType);
                _boards[value.Board.Id] = (value.Board, value.Identity, entity);
                created.Add((value.Board, value.Identity, entity));
            }
            _suspended = false;
        }
        catch
        {
            foreach ((DaggerfallSiteNoticeBoard board, DurableIdentityReference identity, EntityId _) in created)
            {
                _entities.Destroy(identity);
                _boards[board.Id] = (board, identity, default);
            }
            throw;
        }
    }

    internal void Rebase(Vector3 delta)
    {
        if (_suspended) return;
        foreach (string id in _boards.Keys.ToArray())
        {
            var value = _boards[id];
            _boards[id] = (value.Board with { Position = DaggerfallSceneOrigin.Shift(value.Board.Position, delta) }, value.Identity, value.Entity);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_suspended)
            foreach ((DaggerfallSiteNoticeBoard _, DurableIdentityReference identity, EntityId _) in _boards.Values)
                _entities.Destroy(identity);
    }

    private static ulong StableIdentity(string profile, string id) => StableHash.Fnv1a64($"site-notice-board:{profile}:{id}");
}

/// <summary>
/// Product values detached with an inactive site. Returning always creates fresh Engine entities
/// and resources; no entity, content reference, or native handle crosses the site boundary.
/// </summary>
internal sealed record DaggerfallSiteRuntimeDelta(
    DaggerfallActorSave[] Actors,
    DaggerfallDynamicActorSave[] DynamicActors,
    DaggerfallActorInventorySave[] ActorInventories,
    DaggerfallCorpseSave[] Corpses,
    DaggerfallDoorSave[] Doors,
    DaggerfallActiveEffectSave[] Effects,
    DaggerfallDungeonMotionSnapshot? Motion = null)
{
    internal long[] BanishedActors { get; init; } = [];

    /// <summary>The one delta among <paramref name="deltas"/> that keeps a dynamic actor, or null when none does; two is a broken save.</summary>
    internal static (DaggerfallWorldProfileKey Profile, DaggerfallSiteRuntimeDelta Delta, DaggerfallDynamicActorSave Actor)? Retaining(
        IReadOnlyDictionary<DaggerfallWorldProfileKey, DaggerfallSiteRuntimeDelta> deltas, long actorId)
    {
        DaggerfallWorldProfileKey? owner = null;
        DaggerfallSiteRuntimeDelta? retained = null;
        foreach ((DaggerfallWorldProfileKey profile, DaggerfallSiteRuntimeDelta delta) in deltas)
        {
            if (!delta.DynamicActors.Any(actor => actor.EntityId == actorId)) continue;
            if (owner is not null)
                throw new InvalidOperationException($"Actor {actorId} is retained by more than one site delta.");
            owner = profile;
            retained = delta;
        }
        if (retained is null || owner is not DaggerfallWorldProfileKey profileKey) return null;
        return (profileKey, retained, retained.DynamicActors.Single(value => value.EntityId == actorId));
    }

    /// <summary>This delta without a dynamic actor it kept: its inventories, corpse and the effects it cast or bore, with their stat entries.</summary>
    internal DaggerfallSiteRuntimeDelta WithoutActor(long actorId)
    {
        var retiredEffectIds = Effects.Where(value => value.TargetId == actorId || value.CasterId == actorId)
            .Select(value => value.Instance).ToHashSet(StringComparer.Ordinal);
        return this with
        {
            Actors = Actors.Select(value => value with { Stats = DaggerfallStatsSaveBoundary.WithoutEffects(value.Stats, retiredEffectIds) }).ToArray(),
            DynamicActors = DynamicActors.Where(value => value.EntityId != actorId)
                .Select(value => value with { Stats = DaggerfallStatsSaveBoundary.WithoutEffects(value.Stats, retiredEffectIds) }).ToArray(),
            ActorInventories = ActorInventories.Where(value => value.EntityId != actorId).ToArray(),
            Corpses = Corpses.Where(value => value.ActorId != actorId).ToArray(),
            Effects = Effects.Where(value => value.TargetId != actorId && value.CasterId != actorId).ToArray(),
        };
    }

    /// <summary>This delta without the effects an actor it does not keep cast or bore here, with their stat entries; null when there are none.</summary>
    internal DaggerfallSiteRuntimeDelta? WithoutEffectsOf(long actorId)
    {
        var ended = Effects.Where(value => value.TargetId == actorId || value.CasterId == actorId)
            .Select(value => value.Instance).ToHashSet(StringComparer.Ordinal);
        if (ended.Count == 0) return null;
        return this with
        {
            Effects = Effects.Where(value => !ended.Contains(value.Instance)).ToArray(),
            Actors = Actors.Select(value => value with { Stats = DaggerfallStatsSaveBoundary.WithoutEffects(value.Stats, ended) }).ToArray(),
            DynamicActors = DynamicActors.Select(value => value with { Stats = DaggerfallStatsSaveBoundary.WithoutEffects(value.Stats, ended) }).ToArray(),
        };
    }
}
