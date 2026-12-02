using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Kit.Combat;

/// <summary>The body a site actor presents to contact queries: an upright box around its canonical feet position.</summary>
public readonly record struct ActorBodyEnvelope
{
    public ActorBodyEnvelope(float halfWidth, float height)
    {
        if (!float.IsFinite(halfWidth) || halfWidth <= 0f) throw new ArgumentOutOfRangeException(nameof(halfWidth));
        if (!float.IsFinite(height) || height <= 0f) throw new ArgumentOutOfRangeException(nameof(height));
        HalfWidth = halfWidth;
        Height = height;
    }
    public float HalfWidth { get; }
    public float Height { get; }
}

/// <summary>What a delivery query touched first.</summary>
public enum ContactKind { None, World, Actor }

/// <summary>
/// The first contact along a delivery segment. <see cref="ContactKind.World"/> includes call-local
/// obstacles and entity bodies that are not live eligible actors; an actor contact names its durable id, and the bone
/// it met when the actor's body is drawn on a skeleton.
/// </summary>
public readonly record struct SegmentContact(ContactKind Kind, long? ActorId, Vector3 Point, double Distance, string? Bone = null)
{
    public static SegmentContact None { get; } = new(ContactKind.None, null, default, 0d);
}

/// <summary>
/// One actor body a delivery volume touches, at the point on its surface the Engine reports, and the bone it touched
/// when the body is drawn on a skeleton.
/// </summary>
public readonly record struct ActorVolumeContact(long ActorId, Vector3 Point, double PenetrationDepth, string? Bone = null);

/// <summary>
/// Every actor a delivery volume touches, in the Engine's deterministic order, after world occlusion;
/// whether the volume also overlaps world geometry; and whether the Engine's bound left contacts out.
/// </summary>
public sealed record VolumeContact(IReadOnlyList<ActorVolumeContact> Actors, bool World, bool Truncated);

/// <summary>
/// Harm delivery's physical contact queries over the admitted Engine scene. Actor bodies are query-local
/// colliders projected from canonical actor state for each call, never a second collision world: site
/// actors from their position and the ruleset's body envelope, the player from the Engine character
/// shape. An actor drawn on a skeleton (<see cref="IPosedActorBodies"/>) is met by its posed parts instead, where
/// its body is drawn, so a strike through the air beside or under it misses. The Engine answers every query.
/// </summary>
public sealed class ActorContact
{
    private readonly ActorsState _actors;
    private readonly SpatialMovementSystem _spatial;
    private readonly Func<PlayerControlState> _player;
    private readonly ActorBodyEnvelope _body;
    private readonly Func<long, bool> _eligible;
    private readonly IPosedActorBodies? _posed;

    /// <param name="eligible">Whether a live site actor takes part in contact; the player always does while alive.</param>
    /// <param name="posed">The actors drawn on a skeleton, met by their posed parts; none keeps every actor's box.</param>
    public ActorContact(ActorsState actors, SpatialMovementSystem spatial, Func<PlayerControlState> player,
        ActorBodyEnvelope body, Func<long, bool> eligible, IPosedActorBodies? posed = null)
    {
        _actors = actors ?? throw new ArgumentNullException(nameof(actors));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _body = body;
        _eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        _posed = posed;
    }

    /// <summary>
    /// The bodies of every live eligible actor except <paramref name="excluded"/>, the query's own source, and those
    /// <paramref name="passes"/> says this query goes through, each as one box: an actor drawn on a skeleton as the box
    /// that holds its posed body, for a clearance or a line of sight; contact meets its parts.
    /// </summary>
    public SpatialEntityCollider[] Colliders(long? excluded, Func<long, bool>? passes = null)
    {
        List<SpatialEntityCollider> colliders = [];
        foreach (ActorState actor in Taking(excluded, passes))
            colliders.Add(_posed?.Posed(actor.DurableId) is { } body
                ? new SpatialEntityCollider(actor.Actor.Entity.Value, body.Minimum, body.Maximum, 0, 0, true, false, false)
                : Box(actor));
        if (PlayerTakes(excluded, passes)) colliders.Add(PlayerBody());
        return colliders.ToArray();
    }

    /// <summary>
    /// What a delivery meets: the box of every taking actor not drawn on a skeleton, and the posed parts of every one
    /// that is, with each such actor's body.
    /// </summary>
    private (SpatialEntityCollider[] Boxes, SpatialEntityPart[] Parts, Dictionary<ulong, PosedActorBody>? Posed) Bodies(long? excluded, Func<long, bool>? passes)
    {
        List<SpatialEntityCollider> boxes = [];
        List<SpatialEntityPart> parts = [];
        Dictionary<ulong, PosedActorBody>? posed = null;
        foreach (ActorState actor in Taking(excluded, passes))
        {
            if (_posed?.Posed(actor.DurableId) is not { } body)
            {
                boxes.Add(Box(actor));
                continue;
            }
            ulong entity = actor.Actor.Entity.Value;
            (posed ??= [])[entity] = body;
            foreach (PosedBodyPart part in body.Parts) parts.Add(new SpatialEntityPart(entity, part.Part, part.Shape, part.Pose, 0));
        }
        if (PlayerTakes(excluded, passes)) boxes.Add(PlayerBody());
        return (boxes.ToArray(), parts.ToArray(), posed);
    }

    private IEnumerable<ActorState> Taking(long? excluded, Func<long, bool>? passes) => _actors.All
        .Where(actor => actor.DurableId != excluded && !actor.IsDefeated && _eligible(actor.DurableId) && passes?.Invoke(actor.DurableId) != true);

    private bool PlayerTakes(long? excluded, Func<long, bool>? passes) =>
        _actors.Player.DurableId != excluded && !_actors.Player.IsDefeated && passes?.Invoke(_actors.Player.DurableId) != true;

    private SpatialEntityCollider PlayerBody() => _spatial.ProjectCharacterCollider(_player(), _actors.Player.Actor.Entity.Value);

    private SpatialEntityCollider Box(ActorState actor)
    {
        Vector3 reach = new(_body.HalfWidth, 0f, _body.HalfWidth);
        Vector3 top = new(_body.HalfWidth, _body.Height, _body.HalfWidth);
        return new SpatialEntityCollider(actor.Actor.Entity.Value, actor.Position.ToVector() - reach,
            actor.Position.ToVector() + top, 0, 0, true, false, false);
    }

    /// <summary>The live eligible actor an Engine hit names, or none for world geometry and other bodies.</summary>
    public long? ActorFor(SpatialHit hit) => hit.Present && hit.Kind == SpatialHitKind.Entity ? ActorFor(hit.Entity) : null;

    private long? ActorFor(ulong entity)
    {
        if (_actors.Player.Actor.Entity.Value == entity) return _actors.Player.DurableId;
        return _actors.All.Where(actor => _eligible(actor.DurableId) && actor.Actor.Entity.Value == entity)
            .Select(actor => (long?)actor.DurableId).SingleOrDefault();
    }

    /// <summary>
    /// Every live eligible actor a delivery volume touches during one admitted step: a melee swing's
    /// volume at its hit frame, or a touch spell's reach. The shape is placed at
    /// <paramref name="pose"/> and tested against the actor bodies, ignoring its own
    /// <paramref name="source"/>. An actor the volume reaches only through world geometry is not
    /// touched: the line from <paramref name="origin"/> (the attacker's eye or chest) to the contact
    /// must be clear of the world. Actor bodies do not shield one another, so one swing can touch several.
    /// </summary>
    public VolumeContact Volume(long? source, SpatialShape shape, SpatialPose pose, Vector3 origin, CharacterStepEnvironment? environment = null, Func<long, bool>? passes = null)
    {
        (SpatialEntityCollider[] boxes, SpatialEntityPart[] parts, Dictionary<ulong, PosedActorBody>? posed) = Bodies(source, passes);
        (SpatialContact[] contacts, bool world, bool truncated) = _spatial.OverlapContacts(shape, pose, boxes, environment, parts: parts);
        List<ActorVolumeContact> touched = [];
        foreach (SpatialContact contact in contacts)
        {
            if (contact.Kind != SpatialHitKind.Entity || ActorFor(contact.Entity) is not long actor
                || touched.Any(value => value.ActorId == actor) || Occluded(origin, contact.Point, environment)) continue;
            touched.Add(new(actor, contact.Point, contact.PenetrationDepth, BoneOf(posed, contact)));
        }
        return new(touched, world, truncated);
    }

    private static string? BoneOf(Dictionary<ulong, PosedActorBody>? posed, SpatialContact contact) =>
        contact.Part != 0 && posed is not null && posed.TryGetValue(contact.Entity, out PosedActorBody? body) ? body.Bone(contact.Part) : null;

    /// <summary>Whether world geometry or a call-local obstacle stands on the line between two points.</summary>
    private bool Occluded(Vector3 from, Vector3 to, CharacterStepEnvironment? environment)
    {
        Vector3 delta = to - from;
        float distance = delta.Length();
        if (!float.IsFinite(distance) || distance <= OcclusionTolerance) return false;
        SpatialHit hit = _spatial.CastRay(from, delta / distance, distance, ReadOnlyMemory<SpatialEntityCollider>.Empty, environment);
        return hit.Present && hit.Distance < distance - OcclusionTolerance;
    }

    /// <summary>How far short of a contact point the world may end without occluding it, absorbing surface rounding.</summary>
    private const float OcclusionTolerance = .001f;

    /// <summary>
    /// The first world surface or actor body a projectile meets moving from <paramref name="from"/> to
    /// <paramref name="to"/> during one admitted step, ignoring its own <paramref name="source"/>. A caller
    /// steps the same projectile segment by segment until it reports contact.
    /// </summary>
    public SegmentContact Segment(long? source, Vector3 from, Vector3 to, CharacterStepEnvironment? environment = null, Func<long, bool>? passes = null)
    {
        Vector3 delta = to - from;
        float distance = delta.Length();
        if (!float.IsFinite(distance) || distance <= 0f)
            throw new ArgumentOutOfRangeException(nameof(to), "A contact segment needs a finite, positive length.");
        (SpatialEntityCollider[] boxes, SpatialEntityPart[] parts, Dictionary<ulong, PosedActorBody>? posed) = Bodies(source, passes);
        if (parts.Length == 0)
        {
            SpatialHit hit = _spatial.CastRay(from, delta / distance, distance, boxes, environment);
            if (!hit.Present) return SegmentContact.None;
            long? actor = ActorFor(hit);
            return new(actor is null ? ContactKind.World : ContactKind.Actor, actor, hit.Point, hit.Distance);
        }
        // Posed parts answer a sweep, not a ray: a point-sized ball swept along the segment meets the same first surface.
        SpatialContact[] met = _spatial.SweepContacts(SegmentProbe, from, to, boxes, parts, environment);
        if (met.Length == 0) return SegmentContact.None;
        SpatialContact first = met[0];
        long? struck = first.Kind == SpatialHitKind.Entity ? ActorFor(first.Entity) : null;
        return new(struck is null ? ContactKind.World : ContactKind.Actor, struck, first.Point, first.Fraction * distance,
            struck is null ? null : BoneOf(posed, first));
    }

    /// <summary>The ball a segment sweeps where posed parts take part: a millimetre, a ray for every body.</summary>
    private static readonly SpatialShape SegmentProbe = SpatialShape.Sphere(.001d, Vector3.Zero);
}
