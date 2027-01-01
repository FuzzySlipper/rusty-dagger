using System.Numerics;
using System.Reflection;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

internal class SpatialFake : DispatchProxy
{
    internal List<NavigationStepRequest> NavigationRequests { get; } = [];
    /// <summary>
    /// What a navigation step answers; by default ground a body may stand on everywhere but no route across it: a step
    /// from a place to itself is reached and any other answers an honest no-path receipt.
    /// </summary>
    internal Func<NavigationStepRequest, NavigationStepResult> NavigationResult { get; set; } = NoRoute;
    private NavigationStepResult Navigate(NavigationStepRequest request) { NavigationRequests.Add(request); return NavigationResult(request) with { Start = request.From }; }
    /// <summary>The navigation grids the session reports holding; none by default.</summary>
    internal NavigationGridInfo[] NavigationGrids { get; set; } = [];
    internal Func<CharacterStepRequest, CharacterStepReceipt, CharacterStepReceipt>? StepResult { get; set; }
    internal bool KeepPosition { get; set; }
    internal Func<CharacterStepRequest, CharacterMovementFact> MovementFact { get; set; } = request =>
        request.Command.Movement.Mode == CharacterMovementMode.Climbing
            ? default(CharacterMovementFact) with { ClimbAttached = true }
            : default;
    internal Func<SpatialCapsuleQueryRequest, SpatialHit> OverlapHit { get; set; } = _ => default;
    internal List<SpatialCapsuleQueryRequest> OverlapRequests { get; } = [];
    private SpatialHit Overlap(SpatialCapsuleQueryRequest request) { OverlapRequests.Add(request); return OverlapHit(request); }
    internal Func<SpatialCapsuleQueryRequest, SpatialHit> CapsuleCastHit { get; set; } = _ => default;
    internal List<SpatialCapsuleQueryRequest> CapsuleCastRequests { get; } = [];
    private SpatialHit CastCapsule(SpatialCapsuleQueryRequest request) { CapsuleCastRequests.Add(request); return CapsuleCastHit(request); }
    internal Func<SpatialRaycastRequest, SpatialHit> FloorHit { get; set; } = _ => default;
    /// <summary>What an overlap-contacts query answers; nothing is touched by default.</summary>
    internal Func<SpatialContactQueryRequest, SpatialContactResult> OverlapContactsResult { get; set; } = _ => new(ReadOnlyMemory<SpatialContact>.Empty, false, false, 1, 1);
    internal List<SpatialContactQueryRequest> OverlapContactsRequests { get; } = [];
    private SpatialContactResult OverlapContacts(SpatialContactQueryRequest request) { OverlapContactsRequests.Add(request); return OverlapContactsResult(request); }
    /// <summary>What a sweep-contacts query answers; nothing is hit by default.</summary>
    internal Func<SpatialContactQueryRequest, SpatialContactResult> SweepContactsResult { get; set; } = _ => new(ReadOnlyMemory<SpatialContact>.Empty, false, false, 1, 1);
    internal List<SpatialContactQueryRequest> SweepContactsRequests { get; } = [];
    private SpatialContactResult SweepContacts(SpatialContactQueryRequest request) { SweepContactsRequests.Add(request); return SweepContactsResult(request); }
    internal List<SpatialRaycastRequest> FloorProbes { get; } = [];
    private SpatialHit ProbeFloor(SpatialRaycastRequest request)
    {
        FloorProbes.Add(request);
        SpatialHit hit = FloorHit(request);
        // A body the ray is told to ignore is passed through, as the Engine does.
        return hit.Present && request.IgnoredEntities.Span.Contains(hit.Entity) ? default : hit;
    }
    private List<string> releases = null!;
    internal ISpatialService Service { get; private set; } = null!;
    internal int HeightfieldColliderCreates { get; private set; }
    internal int HeightfieldColliderReleases { get; private set; }
    internal List<HeightfieldColliderFocus[]> HeightfieldColliderFocuses { get; } = [];
    /// <summary>Whether the ground about a read point stands; a test holding an arrival clears it.</summary>
    internal bool HeightfieldColliderReady { get; set; } = true;
    /// <summary>Whether the ground about one read point stands, for ground that arrives at one place before another.</summary>
    internal Func<HeightfieldColliderReadRequest, bool>? HeightfieldColliderReadyAt { get; set; }
    internal List<HeightfieldColliderReadRequest> HeightfieldColliderReads { get; } = [];
    internal uint HeightfieldColliderRefusedTiles { get; set; }
    internal int ReplaceCalls { get; private set; }
    internal List<SpatialContentArtifactResidencyRequest> ContentResidencyRequests { get; } = [];
    internal int ReadCalls { get; private set; }
    internal int CreateSessionCalls { get; private set; }
    internal int StepCalls { get; private set; }
    internal int ConfigValidationCalls { get; private set; }
    internal int CommandValidationCalls { get; private set; }
    internal bool RejectConfigValidation { get; set; }
    internal bool RejectProposedStep { get; set; }
    internal bool RejectContentReplacement { get; set; }
    internal SpatialContentArtifactReplaceRequest? LastRequest { get; private set; }
    internal List<CharacterStepRequest> StepRequests { get; } = [];
    internal List<SpatialTriggerRegisterRequest> TriggerRegistrations { get; } = [];
    internal List<SpatialTriggerSetActiveRequest> TriggerLifecycleRequests { get; } = [];
    /// <summary>Every residency delta the product applied, in order, including one the fake refused.</summary>
    internal List<CollisionResidencyRequest> CollisionResidencyRequests { get; } = [];
    /// <summary>
    /// Keeps deferred batches baking, as reads report them, until <see cref="InstallDeferredCollision"/>; otherwise
    /// the first read or synchronous change after a deferred batch installs it, as a bake finished by then would.
    /// </summary>
    internal bool HoldDeferredCollision { get; set; }
    /// <summary>What a read reports of a baking collision batch while batches are held: instances baked, of those planned.</summary>
    internal (ulong Baked, ulong Planned) DeferredBake { get; set; }
    /// <summary>What a read reports of a composing placement batch while batches are held: cells composed, of those planned.</summary>
    internal (ulong Composed, ulong Planned) DeferredCompose { get; set; }
    /// <summary>Refuses each deferred collision batch when it would install, as the Engine refuses one it cannot validate.</summary>
    internal bool RefuseDeferredCollision { get; set; }
    /// <summary>Refuses each deferred placement batch when it would install, as the Engine refuses an artifact it cannot read.</summary>
    internal bool RefuseDeferredPlacements { get; set; }
    /// <summary>Rejects this many deferred placement requests in the call, unrecorded and before any batch is made.</summary>
    internal int RejectDeferredPlacementCalls { get; set; }
    /// <summary>The location placements live in the most recently created session, by placement id.</summary>
    internal IReadOnlyCollection<ulong> PlacedArtifacts => CurrentSession.Placed;
    /// <summary>The deferred batches made in the most recent session and not yet installed or refused.</summary>
    internal int PendingDeferredBatches => CurrentSession.Deferred.Count;
    /// <summary>How many synchronous collision or content changes found deferred batches pending and had to wait for them.</summary>
    internal int SynchronousWaitsOnDeferred { get; private set; }
    /// <summary>The collision assets resident in the most recently created spatial session.</summary>
    internal IReadOnlyCollection<ulong> ResidentCollisionAssets => CurrentSession.Assets;
    /// <summary>The collision instances resident in the most recently created session, each with the asset it uses.</summary>
    internal IReadOnlyDictionary<ulong, ulong> ResidentCollisionInstances => CurrentSession.Instances;
    /// <summary>Whether the product released its most recent spatial session, which drops every collider it retained.</summary>
    internal bool SessionReleased => CurrentSession.Released;
    /// <summary>
    /// How many assets and instances the product still had resident when it released its most recent
    /// session, which is what it left for the release to drop instead of removing itself.
    /// </summary>
    internal (int Assets, int Instances) CollidersLeftAtRelease => CurrentSession.LeftAtRelease
        ?? throw new InvalidOperationException("The most recent spatial session has not been released.");
    private readonly Dictionary<ulong, SessionColliders> sessions = [];
    private ulong latestSession;
    private SessionColliders CurrentSession => sessions.TryGetValue(latestSession, out SessionColliders? current)
        ? current
        : throw new InvalidOperationException("No spatial session was created.");
    // Representative fixture only: Engine owns the actual default and validity contract.
    internal CharacterControllerConfig RepresentativeValidConfig { get; } = default(CharacterControllerConfig) with
    {
        Shape = new CharacterShapeConfig(2.2f, 1.3f, .45f, .03f, .02f),
        Ground = new CharacterGroundConfig(6f, 5f, 4f, 31f, 42f, 7f, 3f, 2f),
        Air = new CharacterAirConfig(4f, 10f, 1f, 4f, 1f, 0f),
        Vertical = new CharacterVerticalConfig(18f, 48f, 46f, 6f, .4f),
        Jump = new CharacterJumpConfig(.2f, .15f, 0f, false),
        Surface = new CharacterSurfaceConfig(.9f, .02f, 16f, 9f, .35f, .04f, .2f, 8f, .2f),
        Recovery = new CharacterRecoveryConfig(.7f, 18f, .002f, .003f),
        Platform = new CharacterPlatformConfig(true, true, true, .8f, 0f, .03f),
        ExternalMotion = new CharacterExternalMotionConfig(1f, 0f, 40f, 70f, 400f),
        Solver = new CharacterSolverConfig(4, 7, 3, 24, 1, 8f, 48),
    };

    internal static SpatialFake Create(List<string> releaseLog)
    {
        ISpatialService service = DispatchProxy.Create<ISpatialService, SpatialFake>();
        SpatialFake fake = (SpatialFake)(object)service;
        fake.Service = service;
        fake.releases = releaseLog;
        return fake;
    }

    /// <summary>The collision-derived grids asked for, the wild grid's among them.</summary>
    internal List<CollisionNavigationReplaceRequest> CollisionNavigationRequests { get; } = [];
    /// <summary>The grids cleared by id.</summary>
    internal List<ulong> ClearedNavigation { get; } = [];
    private CollisionNavigationReplaceReceipt DeriveCollisionNavigation(CollisionNavigationReplaceRequest request)
    {
        CollisionNavigationRequests.Add(request);
        return default;
    }
    private object? ClearNavigation(NavigationClearRequest request)
    {
        ClearedNavigation.Add(request.GridId);
        return null;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
    {
        nameof(ISpatialService.CreateSession) => CreateSession(),
        nameof(ISpatialService.DefaultCharacterControllerConfig) => RepresentativeValidConfig,
        nameof(ISpatialService.OverlapCapsule) => Overlap((SpatialCapsuleQueryRequest)arguments![0]!),
        nameof(ISpatialService.CastCapsule) => CastCapsule((SpatialCapsuleQueryRequest)arguments![0]!),
        nameof(ISpatialService.CastRay) => ProbeFloor((SpatialRaycastRequest)arguments![0]!),
        nameof(ISpatialService.OverlapContacts) => OverlapContacts((SpatialContactQueryRequest)arguments![0]!),
        nameof(ISpatialService.SweepContacts) => SweepContacts((SpatialContactQueryRequest)arguments![0]!),
        nameof(ISpatialService.ValidateCharacterControllerConfig) => ValidateConfig((CharacterControllerConfig)arguments![0]!),
        nameof(ISpatialService.ValidateCharacterControllerCommand) => ValidateCommand((CharacterControllerValidationRequest)arguments![0]!),
        nameof(ISpatialService.ReplaceContentArtifact) => Replace((SpatialContentArtifactReplaceRequest)arguments![0]!),
        nameof(ISpatialService.ApplyContentArtifactResidency) => ApplyContentResidency((SpatialContentArtifactResidencyRequest)arguments![0]!),
        nameof(ISpatialService.ApplyCollisionResidency) => ApplyCollisionResidency((CollisionResidencyRequest)arguments![0]!),
        nameof(ISpatialService.ReadCollisionResidency) => ReadCollisionResidency((CollisionResidencyReadRequest)arguments![0]!),
        // The fake's floor answers everywhere, so exterior ground stands at once and no tile is asked for.
        nameof(ISpatialService.CreateHeightfieldCollider) => CreateHeightfieldCollider(),
        nameof(ISpatialService.ReadHeightfieldCollider) => ReadHeightfieldCollider((HeightfieldColliderReadRequest)arguments![0]!),
        nameof(ISpatialService.ReadHeightfieldColliderRequests) => ReadOnlyMemory<HeightfieldTileRequest>.Empty,
        nameof(ISpatialService.SetHeightfieldColliderFocuses) => SetHeightfieldColliderFocuses((HeightfieldColliderFocusRequest)arguments![0]!),
        nameof(ISpatialService.ReadContentArtifact) => Read(),
        // Loose items read the collision's version each update; it never changes here.
        nameof(ISpatialService.ReadProjection) => default(SpatialProjectionReadout),
        nameof(ISpatialService.ProposeCharacterStep) => Step((CharacterStepRequest)arguments![0]!),
        // These general session tests have no authored trigger contact. Action trigger
        // edge behavior is exercised by its dedicated Spatial fake.
        nameof(ISpatialService.RegisterTrigger) => RegisterTrigger((SpatialTriggerRegisterRequest)arguments![0]!),
        nameof(ISpatialService.SetTriggerActive) => SetTriggerActive((SpatialTriggerSetActiveRequest)arguments![0]!),
        nameof(ISpatialService.RestoreTriggers) => RestoreTriggerRows((SpatialTriggerRestoreRequest)arguments![0]!),
        nameof(ISpatialService.ReconcileTriggers) => ReconcileTriggerRows((SpatialTriggerReconcileRequest)arguments![0]!),
        nameof(ISpatialService.QueryTriggersAtPoints) => QueryTriggerRows((SpatialTriggerPointQueryRequest)arguments![0]!),
        // Navigation is not under test here: an honest no-path receipt leaves the
        // actor's pose intact instead of reporting a bogus waypoint.
        nameof(ISpatialService.EvaluateNavigationStep) => Navigate((NavigationStepRequest)arguments![0]!),
        nameof(ISpatialService.EvaluateNavigationWaypoint) => Waypoint(Navigate((NavigationStepRequest)arguments![0]!)),
        nameof(ISpatialService.ReadNavigationGrids) => new ReadOnlyMemory<NavigationGridInfo>(NavigationGrids),
        // The wild grid outdoors and the indoor grid: their derivations are recorded and stand installed at once; nothing
        // routes on them here.
        nameof(ISpatialService.DefaultCollisionNavigationConfig) => default(CollisionNavigationConfig) with { GridId = 1, CellSize = 1, ChunkSize = 16, MaximumCells = 65_536 },
        nameof(ISpatialService.ReplaceCollisionNavigation) => DeriveCollisionNavigation((CollisionNavigationReplaceRequest)arguments![0]!),
        nameof(ISpatialService.ReadCollisionNavigation) => new CollisionNavigationReadout(false, false, default, 0),
        nameof(ISpatialService.ExplainCollisionNavigationColumn) => default(CollisionNavigationColumnResult),
        nameof(ISpatialService.ClearNavigation) => ClearNavigation((NavigationClearRequest)arguments![0]!),
        // Shut doors close nothing here, where nothing routes.
        nameof(ISpatialService.ClearNavigationTraversal) => default(NavigationTraversalReplaceReceipt),
        nameof(ISpatialService.SetNavigationAreas) => null,
        nameof(ISpatialService.CaptureCharacterContinuation) => Capture((CharacterContinuationCaptureRequest)arguments![0]!),
        _ => throw new NotSupportedException(method?.Name),
    };

    /// <summary>The same answer as the Engine gives one that asks only for the next waypoint.</summary>
    internal static NavigationWaypointReadout Waypoint(NavigationStepResult step) => default(NavigationWaypointReadout) with
    {
        Outcome = step.Outcome,
        NextWaypoint = step.NextWaypoint,
        NextPathCell = step.NextPathCell,
        PathCells = (uint)step.Path.Length,
        NearestPresent = step.NearestPresent,
        Nearest = step.Nearest,
        Start = step.Start,
    };

    private static NavigationStepResult NoRoute(NavigationStepRequest request) => new(
        ReadOnlyMemory<PlanarNavCell>.Empty, ReadOnlyMemory<NavigationPathEdge>.Empty,
        request.From == request.Target ? NavigationPathOutcome.Reached : NavigationPathOutcome.NoPath, request.Target, default, default, 0f, 0, 0, 0, 0, false, default, default, default);

    private object? RegisterTrigger(SpatialTriggerRegisterRequest request)
    {
        TriggerRegistrations.Add(request);
        return null;
    }

    // Like Engine: each reconcile or restore replaces the complete trigger geometry, so a trigger's
    // geometry is its row from the last one and a trigger that request left out has none; an inactive
    // trigger contains nothing. Overlap facts are not modelled here.
    private readonly Dictionary<ulong, SpatialEntityCollider> triggerRows = [];
    private readonly HashSet<ulong> inactiveTriggers = [];
    internal int TriggerReconcileCalls { get; private set; }
    internal Func<SpatialTriggerReconcileRequest, SpatialTriggerReconcileResult>? TriggerResult { get; set; }
    /// <summary>Each trigger's row from the last reconcile or restore, as the Engine holds it.</summary>
    internal IReadOnlyDictionary<ulong, SpatialEntityCollider> TriggerRows => triggerRows;

    private SpatialTriggerReconcileResult ReconcileTriggerRows(SpatialTriggerReconcileRequest request)
    {
        TriggerReconcileCalls++;
        triggerRows.Clear();
        foreach (SpatialEntityCollider row in request.Entities.Span)
            if (row.Trigger) triggerRows[row.Entity] = row;
        return TriggerResult?.Invoke(request) ?? default;
    }

    private SpatialTriggerRestoreReceipt RestoreTriggerRows(SpatialTriggerRestoreRequest request)
    {
        HashSet<ulong> known = [.. triggerRows.Keys];
        triggerRows.Clear();
        foreach (SpatialEntityCollider row in request.Entities.Span)
            if (row.Trigger) triggerRows[row.Entity] = row;
        // A restore replaces the complete active set: every known trigger outside it becomes inactive.
        HashSet<ulong> active = [.. request.ActiveTriggers.ToArray()];
        inactiveTriggers.Clear();
        foreach (ulong trigger in known.Concat(triggerRows.Keys).Concat(TriggerRegistrations.Select(registration => registration.Trigger)))
            if (!active.Contains(trigger)) inactiveTriggers.Add(trigger);
        return default;
    }

    /// <summary>The active triggers whose current row contains <paramref name="point"/>, as Engine answers a point query.</summary>
    internal ulong[] TriggersAt(Vector3 point) =>
        [.. TriggerHits([point]).Select(hit => hit.Trigger)];

    private SpatialTriggerPointQueryResult QueryTriggerRows(SpatialTriggerPointQueryRequest request)
    {
        Vector3[] points = request.Points.ToArray();
        return new SpatialTriggerPointQueryResult(TriggerHits(points), checked((uint)points.Length));
    }

    private SpatialTriggerPointHit[] TriggerHits(Vector3[] points)
    {
        List<SpatialTriggerPointHit> hits = [];
        for (int index = 0; index < points.Length; index++)
            foreach (SpatialEntityCollider row in triggerRows.Values.OrderBy(row => row.Entity))
                if (!inactiveTriggers.Contains(row.Entity)
                    && points[index].X > row.Min.X && points[index].X < row.Max.X
                    && points[index].Y > row.Min.Y && points[index].Y < row.Max.Y
                    && points[index].Z > row.Min.Z && points[index].Z < row.Max.Z)
                    hits.Add(new SpatialTriggerPointHit(checked((uint)index), row.Entity));
        return [.. hits];
    }

    private SpatialTriggerLifecycleResult SetTriggerActive(SpatialTriggerSetActiveRequest request)
    {
        TriggerLifecycleRequests.Add(request);
        if (request.Active) inactiveTriggers.Remove(request.Trigger);
        else inactiveTriggers.Add(request.Trigger);
        return new SpatialTriggerLifecycleResult(ReadOnlyMemory<SpatialTriggerFact>.Empty, request.Trigger, request.Active, 0);
    }

    private SpatialContentArtifactReplaceReceipt Replace(SpatialContentArtifactReplaceRequest request)
    {
        ReplaceCalls++;
        if (RejectContentReplacement) throw new InvalidOperationException("Rejected spatial content replacement.");
        LastRequest = request;
        // A content artifact replaces the session's complete static collision set, so every collider a
        // residency delta admitted is gone afterwards and has to be admitted again.
        SessionColliders colliders = Live(request.Session);
        colliders.Assets.Clear();
        colliders.Instances.Clear();
        return new(request.Content.Handle.Value, 1, 2, 3, 4, 5, 6, 7, 8);
    }

    /// <remarks>
    /// A deferred placement is queued under the next batch number in the same order as deferred collision; a
    /// synchronous one installs every queued batch first.
    /// </remarks>
    private SpatialContentArtifactResidencyReceipt ApplyContentResidency(SpatialContentArtifactResidencyRequest request)
    {
        if (request.Deferred && RejectDeferredPlacementCalls > 0)
        {
            RejectDeferredPlacementCalls--;
            throw new InvalidOperationException("Rejected deferred placement in the call.");
        }
        ContentResidencyRequests.Add(request);
        SessionColliders colliders = Live(request.Session);
        // Keep the historical counter as a count of accepted/attempted static world admissions so
        // the existing transition tests continue to assert one Engine admission per profile change.
        ReplaceCalls++;
        ulong[] placed = [.. request.Admitted.ToArray().Select(instance => instance.Id)];
        ulong[] removed = request.Removed.ToArray();
        if (request.Deferred)
        {
            colliders.Deferred.Enqueue(new(++colliders.LastBatch, true, () =>
            {
                if (RefuseDeferredPlacements) throw new InvalidOperationException("Refused deferred placement.");
                Place(colliders, placed, removed);
            }));
            return new SpatialContentArtifactResidencyReceipt(0UL, (ulong)colliders.Placed.Count,
                (ulong)colliders.Placed.Count, 0UL, 0UL, 0UL, 0UL, colliders.LastBatch);
        }
        WaitForDeferred(colliders);
        if (RejectContentReplacement) throw new InvalidOperationException("Rejected spatial content replacement.");
        Place(colliders, placed, removed);
        return new SpatialContentArtifactResidencyReceipt(0UL, (ulong)request.Admitted.Length,
            (ulong)request.Admitted.Length, 0UL, 0UL, 0UL, 0UL, 0UL);
    }

    private static void Place(SessionColliders colliders, ulong[] placed, ulong[] removed)
    {
        colliders.Placed.ExceptWith(removed);
        colliders.Placed.UnionWith(placed);
    }

    /// <summary>
    /// Applies one residency delta the way Engine Spatial does: removals precede upserts and a missing
    /// removal is harmless; each asset reads its own vertex and triangle slice, with triangle indices
    /// local to that slice; an identity may appear once per delta; every retained instance must name a
    /// resident asset. A delta that breaks any of these is refused whole and changes nothing.
    /// </summary>
    /// <remarks>
    /// A deferred delta is copied and queued under the next batch number, and the receipt names it with the counts
    /// live now; a synchronous one installs every queued batch first.
    /// </remarks>
    private HeightfieldColliderReadout ReadHeightfieldCollider(HeightfieldColliderReadRequest request)
    {
        HeightfieldColliderReads.Add(request);
        bool ready = HeightfieldColliderReady && (HeightfieldColliderReadyAt?.Invoke(request) ?? true);
        return new HeightfieldColliderReadout(ready, 1, ready ? 0U : 1U, HeightfieldColliderRefusedTiles);
    }

    private HeightfieldCollider CreateHeightfieldCollider()
    {
        HeightfieldColliderCreates++;
        return new HeightfieldCollider(new HeightfieldColliderHandle(1), () => HeightfieldColliderReleases++);
    }

    private object? SetHeightfieldColliderFocuses(HeightfieldColliderFocusRequest request)
    {
        HeightfieldColliderFocuses.Add(request.Focuses.ToArray());
        return null;
    }

    private CollisionReplaceReceipt ApplyCollisionResidency(CollisionResidencyRequest request)
    {
        // Engine consumes the request at admission. Keep the receipt's memory independent of
        // caller-owned arrays so a later origin commit cannot rewrite the admitted frame.
        request = SnapshotCollisionResidency(request);
        CollisionResidencyRequests.Add(request);
        SessionColliders colliders = Live(request.Session);
        if (request.Deferred)
        {
            colliders.Deferred.Enqueue(new(++colliders.LastBatch, false, () =>
            {
                if (RefuseDeferredCollision) throw new InvalidOperationException("Refused deferred collision.");
                _ = Admit(colliders, request);
            }));
            return new CollisionReplaceReceipt(colliders.Revision, colliders.Revision, (ulong)colliders.Assets.Count,
                (ulong)colliders.Instances.Count, 0, colliders.LastBatch);
        }
        WaitForDeferred(colliders);
        return Admit(colliders, request);
    }

    /// <summary>A synchronous change installs pending deferred batches first, which in the Engine blocks the update on their bake.</summary>
    private void WaitForDeferred(SessionColliders colliders)
    {
        if (colliders.Deferred.Count != 0) SynchronousWaitsOnDeferred++;
        InstallDeferred(colliders);
    }

    /// <summary>Installs the queued deferred batches in order; one the fake would refuse, or told to refuse, is counted refused.</summary>
    private void InstallDeferred(SessionColliders colliders)
    {
        while (colliders.Deferred.TryDequeue(out DeferredBatch? deferred))
        {
            try
            {
                deferred.Install();
            }
            catch (InvalidOperationException)
            {
                colliders.RefusedBatches++;
                colliders.LastRefusedBatch = deferred.Batch;
            }
            colliders.CompletedBatch = deferred.Batch;
        }
    }

    /// <summary>Installs whatever a bake finished by now would have, unless held; then reports the session's batches.</summary>
    internal void InstallDeferredCollision() => InstallDeferred(CurrentSession);

    private CollisionResidencyReadout ReadCollisionResidency(CollisionResidencyReadRequest request)
    {
        SessionColliders colliders = Live(request.Session);
        if (!HoldDeferredCollision) InstallDeferred(colliders);
        DeferredBatch? front = colliders.Deferred.Count == 0 ? null : colliders.Deferred.Peek();
        (ulong baked, ulong planned) = front is { Placement: false } ? DeferredBake : default;
        (ulong composed, ulong cells) = front is { Placement: true } ? DeferredCompose : default;
        return new CollisionResidencyReadout(colliders.CompletedBatch, (uint)colliders.Deferred.Count, baked, planned,
            composed, cells, colliders.RefusedBatches, colliders.LastRefusedBatch, colliders.Revision);
    }

    private static CollisionReplaceReceipt Admit(SessionColliders colliders, CollisionResidencyRequest request)
    {
        HashSet<ulong> nextAssets = [.. colliders.Assets];
        foreach (ulong removed in request.RemovedAssets.Span) nextAssets.Remove(removed);
        HashSet<ulong> admitted = [];
        foreach (StaticMeshAsset asset in request.Assets.Span)
        {
            if (!admitted.Add(asset.Id)) throw new InvalidOperationException($"Collision asset {asset.Id:X} appears twice in one delta.");
            if ((ulong)asset.FirstVertex + asset.VertexCount > (ulong)request.Vertices.Length
                || (ulong)asset.FirstTriangle + asset.TriangleCount > (ulong)request.Triangles.Length)
                throw new InvalidOperationException($"Collision asset {asset.Id:X} names a slice outside the delta's arrays.");
            foreach (Triangle triangle in request.Triangles.Span.Slice(checked((int)asset.FirstTriangle), checked((int)asset.TriangleCount)))
            {
                if (triangle.A >= asset.VertexCount || triangle.B >= asset.VertexCount || triangle.C >= asset.VertexCount)
                    throw new InvalidOperationException($"Collision asset {asset.Id:X} has a triangle outside its own vertex slice.");
            }
            nextAssets.Add(asset.Id);
        }
        Dictionary<ulong, ulong> nextInstances = new(colliders.Instances);
        foreach (ulong removed in request.RemovedInstances.Span) nextInstances.Remove(removed);
        HashSet<ulong> upserted = [];
        foreach (StaticMeshInstance instance in request.Instances.Span)
        {
            if (!upserted.Add(instance.Id)) throw new InvalidOperationException($"Collision instance {instance.Id:X} appears twice in one delta.");
            nextInstances[instance.Id] = instance.Asset;
        }
        foreach ((ulong instance, ulong asset) in nextInstances)
        {
            if (!nextAssets.Contains(asset)) throw new InvalidOperationException($"Collision instance {instance:X} names asset {asset:X}, which is not resident.");
        }
        colliders.Assets.Clear();
        colliders.Assets.UnionWith(nextAssets);
        colliders.Instances.Clear();
        foreach ((ulong instance, ulong asset) in nextInstances) colliders.Instances.Add(instance, asset);
        ulong before = colliders.Revision++;
        return new CollisionReplaceReceipt(before, colliders.Revision, (ulong)colliders.Assets.Count, (ulong)colliders.Instances.Count, 0, 0);
    }

    private static CollisionResidencyRequest SnapshotCollisionResidency(CollisionResidencyRequest request) => new(
        request.Session,
        request.Assets.ToArray(),
        request.Vertices.ToArray(),
        request.Triangles.ToArray(),
        request.Instances.ToArray(),
        request.RemovedAssets.ToArray(),
        request.RemovedInstances.ToArray(),
        request.Deferred);

    private SessionColliders Live(SpatialSession session)
    {
        if (!sessions.TryGetValue(session.Handle.Value, out SessionColliders? colliders))
            throw new InvalidOperationException($"Spatial session {session.Handle.Value} was never created.");
        if (colliders.Released) throw new InvalidOperationException($"Spatial session {session.Handle.Value} was already released.");
        return colliders;
    }

    private SpatialSession CreateSession()
    {
        CreateSessionCalls++;
        ulong handle = checked((ulong)CreateSessionCalls);
        SessionColliders colliders = new();
        sessions.Add(handle, colliders);
        latestSession = handle;
        return new SpatialSession(new SpatialSessionHandle(handle), () =>
        {
            releases.Add("session");
            // Releasing a session releases every collider it retained.
            colliders.Released = true;
            colliders.LeftAtRelease = (colliders.Assets.Count, colliders.Instances.Count);
            colliders.Assets.Clear();
            colliders.Instances.Clear();
            colliders.Placed.Clear();
        });
    }

    /// <summary>A queued deferred batch: a collision delta or a set of location placements, and what installing it does.</summary>
    private sealed record DeferredBatch(ulong Batch, bool Placement, Action Install);

    /// <summary>The static colliders one spatial session retains.</summary>
    private sealed class SessionColliders
    {
        internal HashSet<ulong> Assets { get; } = [];
        internal Dictionary<ulong, ulong> Instances { get; } = [];
        internal ulong Revision { get; set; }
        internal HashSet<ulong> Placed { get; } = [];
        internal Queue<DeferredBatch> Deferred { get; } = [];
        internal ulong LastBatch { get; set; }
        internal ulong CompletedBatch { get; set; }
        internal ulong RefusedBatches { get; set; }
        internal ulong LastRefusedBatch { get; set; }
        internal bool Released { get; set; }
        internal (int Assets, int Instances)? LeftAtRelease { get; set; }
    }

    private object? ValidateConfig(CharacterControllerConfig config)
    {
        ConfigValidationCalls++;
        if (RejectConfigValidation) throw new InvalidOperationException("Rejected controller configuration.");
        return null;
    }

    private object? ValidateCommand(CharacterControllerValidationRequest request)
    {
        CommandValidationCalls++;
        return null;
    }

    private SpatialContentArtifactReadout Read()
    {
        ReadCalls++;
        SpatialContentArtifactReplaceRequest request = LastRequest ?? throw new InvalidOperationException("Read before replace.");
        return new(true, request.Content.Handle.Value, 2, 3, 4, 5, 6, 7, 8);
    }

    private CharacterStepReceipt Step(CharacterStepRequest request)
    {
        if (RejectProposedStep) throw new InvalidOperationException("Rejected controller command.");
        StepCalls++;
        StepRequests.Add(request);
        var result = default(CharacterStepReceipt) with
        {
            Generation = checked((ulong)StepCalls),
            Transform = new Transform(KeepPosition ? request.Position : request.Position + new Vector3(1f, 0f, 0f), Quaternion.Identity, Vector3.One),
            Displacement = !KeepPosition && request.Command.PlanarIntent != Vector2.Zero ? Vector3.UnitX : Vector3.Zero,
            Motion = request.Motion with { Grounded = true, LastCommandSequence = request.Command.Sequence },
            Ground = default(CharacterGround) with { Present = true },
            Movement = MovementFact(request),
        };
        return StepResult?.Invoke(request, result) ?? result;
    }

    private CharacterContinuationCheckpoint Capture(CharacterContinuationCaptureRequest request)
    {
        if (request.ExpectedGeneration != checked((ulong)StepCalls)) throw new InvalidOperationException("Stale checkpoint generation.");
        CharacterMotion motion = StepRequests.Last().Motion with { LastCommandSequence = StepRequests.Last().Command.Sequence };
        // The Engine's checkpoint carries the controller config of the step it captured.
        return new CharacterContinuationCheckpoint(1, request.ExpectedGeneration, StepRequests.Last().Config, motion);
    }

}
