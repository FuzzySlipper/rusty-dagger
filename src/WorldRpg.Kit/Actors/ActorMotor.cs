using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Places;
using RustyWorlds.Walking;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Kit.Actors;

/// <summary>
/// Moves actors' bodies under the Engine character controller, which owns their collision, gravity and steps: one going
/// straight for a point, off every grid or in the air or water, and one a blow has thrown. It finds no way for anyone.
/// </summary>
/// <param name="controller">The controller every actor steps under, but for its capsule.</param>
/// <param name="environment">The colliders, ground and water about an actor.</param>
/// <param name="shapes">The capsule an actor walks in where it has one of its own (its body's size); none walks in the controller's.</param>
public sealed class ActorMotor(ISpatialService spatial, SpatialSession session, CharacterControllerConfig controller = default,
    Func<ActorState, CharacterStepEnvironment>? environment = null, Func<ActorState, CharacterShapeConfig?>? shapes = null)
{
    /// <summary>How far a body told to go further shifts and still counts as standing where it was, in metres.</summary>
    private const float HardlyMoved = .00031622776f;

    private const string RecoveryPlace = "actor-motor";
    private readonly ISpatialService _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
    private readonly SpatialSession _session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly CharacterControllerConfig _characterControllerConfig = controller;
    private readonly Func<ActorState, CharacterStepEnvironment>? _environmentProvider = environment;
    private readonly Func<ActorState, CharacterShapeConfig?>? _shapes = shapes;
    private readonly WalkGround _ground = new(new Barriers(spatial, session));
    // Actors held in collision with no clear spot in reach, each reported once until it steps (BodyRecovery).
    private readonly HashSet<EntityId> _heldInCollision = [];

    /// <summary>The capsule an actor walks in.</summary>
    public CharacterShapeConfig ShapeOf(ActorState actor) => _shapes?.Invoke(actor) ?? _characterControllerConfig.Shape;

    /// <summary>
    /// Runs an actor's accepted target intent through the Engine character controller. The
    /// controller owns collision, gravity, water immersion, and the accepted Transform; this
    /// only converts a ruleset target into a bounded command and says what came of it.
    /// </summary>
    /// <param name="to">Where this step heads, when that isn't its target itself: a stride of the way there, or nearer ground.</param>
    public ActorStep Step(ActorState actor, ActorNavigationRequest request, Vector3? to = null)
    {
        Vector3 goal = request.Target.ToVector();
        if (_environmentProvider is null)
            throw new InvalidOperationException("Character actor navigation requires an admitted environment provider.");
        if (!actor.Actor.Store.Has(actor.Actor.Entity, EngineComponentTypes.Transform)
            || !actor.Actor.Store.Has(actor.Actor.Entity, EngineComponentTypes.CharacterMotion))
            throw new InvalidOperationException($"Actor {actor.DurableId} has no Engine Transform and CharacterMotion components.");

        CharacterStepEnvironment environment = _environmentProvider(actor);
        ActorPose before = actor.Pose;
        Vector3 delta = (to ?? goal) - before.Position.ToVector();
        float distance = delta.Length();
        if (!float.IsFinite(distance))
            return new ActorStep(NavigationPathOutcome.NonFinitePosition, goal, before.Position.ToVector(), null, Straight: true);
        if (distance <= .0001f)
            return new ActorStep(NavigationPathOutcome.Reached, goal, before.Position.ToVector(), null, Straight: true);

        CharacterWaterVolume? water = request.Mode == ActorNavigationMode.Swimming
            ? WaterAt(environment, before.Position.ToVector())
            : null;
        if (request.Mode == ActorNavigationMode.Swimming && water is null)
            return new ActorStep(NavigationPathOutcome.ProjectionUnavailable, goal, before.Position.ToVector(), null, Straight: true);

        float stepDistance = MathF.Min(distance, request.MaximumStepUnits);
        Vector3 direction = delta / distance;
        // The normalized three-dimensional direction can round the horizontal magnitude a few
        // ulps above one. Engine command admission treats the planar intent envelope as strict,
        // so keep this derived input inside that published contract.
        float planarDistance = Math.Clamp(
            MathF.Sqrt((direction.X * direction.X) + (direction.Z * direction.Z)), 0f, 1f);
        float heading = planarDistance > .0001f
            ? MathF.Atan2(direction.X, -direction.Z)
            : before.HeadingYawRadians;
        Vector2 planarIntent = planarDistance > .0001f ? new(0f, planarDistance) : Vector2.Zero;
        float verticalIntent = request.Mode is ActorNavigationMode.Flying or ActorNavigationMode.Swimming
            ? Math.Clamp(direction.Y, -1f, 1f)
            : 0f;
        float speed = stepDistance / request.StepSeconds;
        float acceleration = MathF.Max(speed, speed / request.StepSeconds);
        CharacterMovementMode engineMode = request.Mode switch
        {
            ActorNavigationMode.Swimming => CharacterMovementMode.Swimming,
            ActorNavigationMode.Flying => CharacterMovementMode.Flying,
            ActorNavigationMode.WaterWalking or ActorNavigationMode.Ground => CharacterMovementMode.Walking,
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
        CharacterMovementRequest movement = new(
            engineMode,
            verticalIntent,
            speed,
            acceleration,
            Drag: 0f,
            Minimum: water?.Minimum ?? Vector3.Zero,
            Maximum: water?.Maximum ?? Vector3.Zero,
            GravityScale: 0f,
            Buoyancy: request.Mode == ActorNavigationMode.Swimming ? 1f : 0f,
            ClimbReach: 0f);
        CharacterMotion motion = actor.Actor.Store.Get(actor.Actor.Entity, EngineComponentTypes.CharacterMotion);
        CharacterControllerCommand command = new(
            movement,
            planarIntent,
            heading,
            JumpPressed: false,
            JumpHeld: false,
            CrouchRequested: false,
            ExternalVelocity: Vector3.Zero,
            ExternalImpulse: Vector3.Zero,
            request.StepSeconds,
            checked(motion.LastCommandSequence + 1));
        CharacterControllerConfig controller = ControllerFor(actor);
        Vector3 centerOffset = CenterOffset(controller, motion);
        CharacterStepReceipt accepted;
        try
        {
            accepted = _spatial.ProposeCharacterStep(new CharacterStepRequest(
                _session, before.Position.ToVector() + centerOffset, motion, environment.Support,
                environment.Obstacles, environment.MeshInstances, controller, command));
        }
        catch (EngineCallException failure) when (BodyRecovery.IsUnresolvedPenetration(failure))
        {
            StandClear(actor, motion, environment, failure);
            return new ActorStep(NavigationPathOutcome.StartBlocked, goal, actor.Pose.Position.ToVector(), null, Straight: true);
        }

        _heldInCollision.Remove(actor.Actor.Entity);
        actor.Actor.Store.Set(actor.Actor.Entity, EngineComponentTypes.CharacterMotion, accepted.Motion);
        Vector3 position = accepted.Transform.Translation - centerOffset;
        // A body in a wall's way still shifts by a hair. So does one told to go no further, and that one got on.
        bool moved = accepted.Displacement.Length() > MathF.Min(HardlyMoved, stepDistance * .5f)
            || Vector3.DistanceSquared(position, goal) <= .04f;
        if (moved)
        {
            float acceptedHeading = planarDistance > .0001f ? heading : before.HeadingYawRadians;
            actor.ApplyPose(new ActorPose(WorldPoint.From(position), acceptedHeading));
            return new ActorStep(NavigationPathOutcome.Reached, goal, position, null, Straight: true);
        }

        NavigationPathOutcome outcome = accepted.BlockFlags != CharacterBlockFlags.None
            ? NavigationPathOutcome.StartBlocked
            : NavigationPathOutcome.NoPath;
        return new ActorStep(outcome, goal, position, null, Straight: true);
    }

    /// <summary>
    /// One step of an actor thrown at <paramref name="velocity"/>, or falling once it stops. The Engine
    /// character controller owns collision and gravity; a flying actor drifts without falling. Null when
    /// the actor is wedged and cannot move: it is then stood clear or held (<see cref="BodyRecovery"/>).
    /// </summary>
    public CharacterStepReceipt? Throw(ActorState actor, Vector3 velocity, ActorNavigationMode mode, float stepSeconds)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (_environmentProvider is null)
            throw new InvalidOperationException("A thrown actor requires an admitted environment provider.");
        CharacterStepEnvironment environment = _environmentProvider(actor);
        ActorPose before = actor.Pose;
        CharacterMotion motion = actor.Actor.Store.Get(actor.Actor.Entity, EngineComponentTypes.CharacterMotion).WithGiven(velocity);
        CharacterMovementRequest movement = mode == ActorNavigationMode.Flying
            ? new(CharacterMovementMode.Flying, 0f, 1f, 1f, Drag: 0f, Minimum: Vector3.Zero, Maximum: Vector3.Zero, GravityScale: 0f, Buoyancy: 0f, ClimbReach: 0f)
            : default;
        CharacterControllerCommand command = new(movement, Vector2.Zero, before.HeadingYawRadians, JumpPressed: false, JumpHeld: false,
            CrouchRequested: false, ExternalVelocity: Vector3.Zero, ExternalImpulse: Vector3.Zero, stepSeconds, checked(motion.LastCommandSequence + 1));
        CharacterControllerConfig controller = ControllerFor(actor);
        Vector3 centerOffset = CenterOffset(controller, motion);
        CharacterStepReceipt accepted;
        try
        {
            accepted = _spatial.ProposeCharacterStep(new CharacterStepRequest(
                _session, before.Position.ToVector() + centerOffset, motion, environment.Support,
                environment.Obstacles, environment.MeshInstances, controller, command));
        }
        catch (EngineCallException failure) when (BodyRecovery.IsUnresolvedPenetration(failure))
        {
            StandClear(actor, motion, environment, failure);
            return null;
        }
        _heldInCollision.Remove(actor.Actor.Entity);
        actor.Actor.Store.Set(actor.Actor.Entity, EngineComponentTypes.CharacterMotion, accepted.Motion);
        actor.ApplyPose(new ActorPose(WorldPoint.From(accepted.Transform.Translation - centerOffset), before.HeadingYawRadians));
        return accepted;
    }

    /// <summary>Ends a throw: what the blow gave the actor stops carrying it.</summary>
    public void Settle(ActorState actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        CharacterMotion motion = actor.Actor.Store.Get(actor.Actor.Entity, EngineComponentTypes.CharacterMotion);
        actor.Actor.Store.Set(actor.Actor.Entity, EngineComponentTypes.CharacterMotion, motion.WithGiven(Vector3.Zero) with { ControlledVelocity = Vector3.Zero });
    }

    /// <summary>The controller an actor steps under: the shared one, in the capsule of its own body where it has one.</summary>
    private CharacterControllerConfig ControllerFor(ActorState actor) =>
        _shapes?.Invoke(actor) is { } shape ? _characterControllerConfig with { Shape = shape } : _characterControllerConfig;

    // Navigation/actor poses are feet; the Engine character proposal takes a capsule center.
    // Keep that projection local so switching movement medium never changes the actor's origin.
    private static Vector3 CenterOffset(CharacterControllerConfig controller, CharacterMotion motion)
    {
        CharacterShapeConfig shape = controller.Shape;
        float height = motion.Stance == CharacterStance.Crouched ? shape.CrouchedHeight : shape.StandingHeight;
        return Vector3.UnitY * (height * .5f + shape.ContactSkin + shape.ClearancePadding);
    }

    /// <summary>
    /// The Engine refused an actor's step for a body its recovery cannot free. The actor is stood at the nearest clear
    /// spot in reach, at rest in its stance, and steps on from there; with none clear it stays where it is, reported once
    /// until it steps.
    /// </summary>
    private void StandClear(ActorState actor, CharacterMotion motion, CharacterStepEnvironment environment, EngineCallException failure)
    {
        ActorPose before = actor.Pose;
        CharacterControllerConfig controller = ControllerFor(actor);
        if (controller.Recovery.MaximumDistance > 0f)
        {
            BodyRecovery recovery = new(SpatialMovementSystem.RecoveryRulesFor(controller));
            RecoveryResult result = recovery.Recover(
                _ground,
                new Spot(RecoveryPlace, before.Position.ToVector()),
                motion,
                SpatialMovementSystem.BodyOf(controller, motion.Stance),
                controller.Shape.ContactSkin,
                static spot => spot.Feet,
                static feet => new Spot(RecoveryPlace, feet),
                environment.Obstacles,
                collidersPending: false,
                failure: failure);
            if (result.Moved && result.Spot is Spot chosen)
            {
                Vector3 centerOffset = CenterOffset(controller, motion);
                Vector3 clearCentre = chosen.Feet + centerOffset;
                actor.Actor.Store.Set(actor.Actor.Entity, EngineComponentTypes.CharacterMotion,
                    default(CharacterMotion) with { Stance = motion.Stance, PeakY = clearCentre.Y, FallOriginY = clearCentre.Y });
                actor.ApplyPose(new ActorPose(WorldPoint.From(chosen.Feet), before.HeadingYawRadians));
                _heldInCollision.Remove(actor.Actor.Entity);
                Console.Error.WriteLine($"Actor {actor.DurableId} is stood clear at {actor.Pose.Position}, out of collision at {before.Position}: {failure.Message}");
                return;
            }
        }
        if (_heldInCollision.Add(actor.Actor.Entity))
            Console.Error.WriteLine($"Actor {actor.DurableId} stays at {before.Position}, with no clear spot within "
                + $"{_characterControllerConfig.Recovery.MaximumDistance} m: {failure.Message}");
    }

    /// <summary>
    /// The first of the environment's water volumes whose Engine trigger contains the position. The
    /// environment says which volumes apply to this actor; the Engine trigger point query decides
    /// containment, under the same rule as trigger overlap, from each trigger's current registered row.
    /// A product that offers water to a swimming actor therefore registers each volume as a spatial
    /// trigger under its <see cref="CharacterWaterVolume.Trigger"/> identity and keeps its row current
    /// through the trigger reconcile, as it does for the player's own water.
    /// </summary>
    private CharacterWaterVolume? WaterAt(CharacterStepEnvironment environment, Vector3 position)
    {
        if (environment.WaterVolumes.IsEmpty) return null;
        SpatialTriggerPointQueryResult containing = _spatial.QueryTriggersAtPoints(
            new SpatialTriggerPointQueryRequest(_session, new[] { position }));
        if (containing.Hits.IsEmpty) return null;
        foreach (CharacterWaterVolume volume in environment.WaterVolumes.Span)
            foreach (SpatialTriggerPointHit hit in containing.Hits.Span)
                if (hit.Trigger == volume.Trigger) return volume;
        return null;
    }
}
