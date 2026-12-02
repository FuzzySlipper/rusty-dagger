using System.Numerics;
using System.Reflection;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using Xunit;

namespace WorldRpg.Kit.Tests;

public sealed class ActorContactTests
{
    private static readonly ContentSha256 Hash = new(1, 2, 3, 4);
    private static readonly ActorBodyEnvelope Body = new(.3f, 1.8f);
    private static readonly Vector3 Chest = new(0f, 1f, 0f);

    [Fact]
    public void A_segment_contacts_the_nearest_actor_body_first_and_passes_defeated_bodies()
    {
        using Scene scene = new();
        SegmentContact first = scene.Contact.Segment(1, Chest, Chest + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)2), (first.Kind, first.ActorId));
        Assert.Equal(1.7d, first.Distance, 3);

        scene.Actors.Get(2).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0, clamp: true);
        SegmentContact past = scene.Contact.Segment(1, Chest, Chest + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)3), (past.Kind, past.ActorId));
    }

    [Fact]
    public void A_segment_ignores_its_own_source_body()
    {
        using Scene scene = new();
        Vector3 inside = new(2f, 1f, 0f);
        SegmentContact contact = scene.Contact.Segment(2, inside, inside + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)3), (contact.Kind, contact.ActorId));
        Assert.DoesNotContain(scene.Spatial.Requests[^1].Entities.ToArray(), collider => collider.Entity == scene.Entity(2));
    }

    [Fact]
    public void World_geometry_before_a_body_occludes_it()
    {
        using Scene scene = new() { WallAt = 1f };
        SegmentContact contact = scene.Contact.Segment(1, Chest, Chest + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.World, (long?)null), (contact.Kind, contact.ActorId));
        Assert.Equal(1d, contact.Distance, 3);
    }

    [Fact]
    public void A_step_that_reaches_nothing_reports_no_contact_so_its_projectile_keeps_flying()
    {
        using Scene scene = new();
        Assert.Equal(SegmentContact.None, scene.Contact.Segment(1, Chest, Chest + new Vector3(1f, 0f, 0f)));
        Assert.Equal((ContactKind.Actor, (long?)2), (scene.Contact.Segment(1, Chest + new Vector3(1f, 0f, 0f), Chest + new Vector3(2f, 0f, 0f)) is var next ? (next.Kind, next.ActorId) : default));
    }

    [Fact]
    public void An_ineligible_actor_presents_no_body_and_an_unknown_entity_is_world()
    {
        using Scene scene = new(eligible: id => id != 2);
        SegmentContact contact = scene.Contact.Segment(1, Chest, Chest + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)3), (contact.Kind, contact.ActorId));
        Assert.Null(scene.Contact.ActorFor(new SpatialHit(true, SpatialHitKind.Entity, 999, 0, 0, 0, 0, 0, 0, default,
            Vector3.Zero, Vector3.UnitY, 1d, 0d, 0d, false, true)));
    }

    [Fact]
    public void An_enemy_segment_contacts_the_player_through_the_engine_character_shape()
    {
        using Scene scene = new();
        Vector3 from = new(4f, 1f, 0f);
        SegmentContact contact = scene.Contact.Segment(3, from, new Vector3(-1f, 1f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)2), (contact.Kind, contact.ActorId)); // Actor 2 stands between.
        scene.Actors.Get(2).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0, clamp: true);
        Assert.Equal((ContactKind.Actor, (long?)1), scene.Contact.Segment(3, from, new Vector3(-1f, 1f, 0f)) is var hit ? (hit.Kind, hit.ActorId) : default);
    }

    [Fact]
    public void A_passes_predicate_excludes_both_site_actors_and_the_player_from_segments_and_volumes()
    {
        using Scene scene = new();
        Vector3 from = new(4f, 1f, 0f);
        SegmentContact skipMid = scene.Contact.Segment(3, from, new Vector3(-1f, 1f, 0f), passes: id => id == 2);
        Assert.Equal((ContactKind.Actor, (long?)1), (skipMid.Kind, skipMid.ActorId));

        SegmentContact skipBoth = scene.Contact.Segment(3, from, new Vector3(-1f, 1f, 0f), passes: id => id is 1 or 2);
        Assert.Equal(SegmentContact.None, skipBoth);

        VolumeContact swing = scene.Contact.Volume(3, Reach(-1f, 5f), SpatialPose.Identity, from, passes: id => id is 1 or 2);
        Assert.Empty(swing.Actors);
        Assert.DoesNotContain(scene.Spatial.Overlaps[^1].Entities.ToArray(), collider => collider.Entity == scene.Entity(1) || collider.Entity == scene.Entity(2));
    }

    [Fact]
    public void A_contact_segment_needs_a_positive_length_and_the_body_needs_positive_dimensions()
    {
        using Scene scene = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => scene.Contact.Segment(1, Chest, Chest));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ActorBodyEnvelope(0f, 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ActorBodyEnvelope(.3f, float.NaN));
    }

    private static SpatialShape Reach(float fromX, float toX) => SpatialShape.Aabb(new(fromX, .5f, -.5f), new(toX, 1.5f, .5f));

    [Fact]
    public void A_volume_touches_every_actor_body_in_it_in_the_engines_order_and_ignores_its_source()
    {
        using Scene scene = new();
        VolumeContact swing = scene.Contact.Volume(1, Reach(1f, 5f), SpatialPose.Identity, Chest);
        Assert.Equal([2L, 3L], swing.Actors.Select(actor => actor.ActorId));
        Assert.False(swing.World);
        Assert.DoesNotContain(scene.Spatial.Overlaps[^1].Entities.ToArray(), collider => collider.Entity == scene.Entity(1));

        VolumeContact fromNear = scene.Contact.Volume(2, Reach(1f, 5f), SpatialPose.Identity, new(2f, 1f, 0f));
        Assert.Equal([3L], fromNear.Actors.Select(actor => actor.ActorId));
    }

    [Fact]
    public void A_volume_does_not_touch_an_actor_it_reaches_only_through_world_geometry()
    {
        using Scene scene = new() { WallAt = 3f, WorldOverlap = true };
        VolumeContact swing = scene.Contact.Volume(1, Reach(1f, 5f), SpatialPose.Identity, Chest);
        Assert.Equal([2L], swing.Actors.Select(actor => actor.ActorId)); // The wall stands between the chest and actor 3.
        Assert.True(swing.World);
    }

    [Fact]
    public void A_volume_with_nothing_in_reach_touches_no_one_and_defeated_bodies_are_not_touched()
    {
        using Scene scene = new();
        Assert.Empty(scene.Contact.Volume(1, Reach(-5f, -1f), SpatialPose.Identity, Chest).Actors);
        scene.Actors.Get(2).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0, clamp: true);
        Assert.Equal([3L], scene.Contact.Volume(1, Reach(1f, 5f), SpatialPose.Identity, Chest).Actors.Select(actor => actor.ActorId));
    }

    [Fact]
    public void A_posed_actor_is_met_by_its_parts_so_a_segment_beside_its_box_passes_and_one_through_a_part_names_the_bone()
    {
        Bodies posed = new();
        // Actor 2 is drawn on a skeleton with one part held high above where its box would stand: a wing at 2.5 to 3 m.
        posed.Set(2, Part(1, "wing", new Vector3(2f, 2.75f, 0f), new Vector3(.25f)));
        using Scene scene = new(posed: posed);

        SegmentContact chest = scene.Contact.Segment(1, Chest, Chest + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)3, (string?)null), (chest.Kind, chest.ActorId, chest.Bone));
        Assert.Equal(3.7d, chest.Distance, 3);

        Vector3 high = new(0f, 2.75f, 0f);
        SegmentContact wing = scene.Contact.Segment(1, high, high + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)2, "wing"), (wing.Kind, wing.ActorId, wing.Bone));
        Assert.Equal(1.75d, wing.Distance, 2);
        Assert.DoesNotContain(scene.Spatial.Sweeps[^1].Entities.ToArray(), collider => collider.Entity == scene.Entity(2));
    }

    [Fact]
    public void A_volume_touches_a_posed_actor_only_where_a_part_is_and_names_the_bone()
    {
        Bodies posed = new();
        posed.Set(2, Part(1, "tail", new Vector3(2f, 2.75f, 0f), new Vector3(.25f)));
        using Scene scene = new(posed: posed);
        Assert.Equal([3L], scene.Contact.Volume(1, Reach(1f, 5f), SpatialPose.Identity, Chest).Actors.Select(actor => actor.ActorId));

        VolumeContact high = scene.Contact.Volume(1, SpatialShape.Aabb(new(1f, 2.5f, -.5f), new(5f, 3f, .5f)), SpatialPose.Identity, Chest);
        ActorVolumeContact tail = Assert.Single(high.Actors);
        Assert.Equal((2L, "tail"), (tail.ActorId, tail.Bone));
    }

    [Fact]
    public void A_posed_actor_stands_in_clearance_as_the_box_holding_its_posed_body_and_others_keep_their_envelope()
    {
        Bodies posed = new();
        posed.Set(2, Part(1, "wing", new Vector3(2f, 2.75f, 0f), new Vector3(.25f)));
        using Scene scene = new(posed: posed);
        SpatialEntityCollider[] colliders = scene.Contact.Colliders(1);
        SpatialEntityCollider drawn = Assert.Single(colliders, collider => collider.Entity == scene.Entity(2));
        Assert.Equal((new Vector3(1.75f, 2.5f, -.25f), new Vector3(2.25f, 3f, .25f)), (drawn.Min, drawn.Max));
        SpatialEntityCollider boxed = Assert.Single(colliders, collider => collider.Entity == scene.Entity(3));
        Assert.Equal((new Vector3(3.7f, 0f, -.3f), new Vector3(4.3f, 1.8f, .3f)), (boxed.Min, boxed.Max));
    }

    [Fact]
    public void With_no_actor_posed_a_segment_is_the_envelope_ray_it_always_was()
    {
        using Scene scene = new(posed: new Bodies());
        SegmentContact first = scene.Contact.Segment(1, Chest, Chest + new Vector3(10f, 0f, 0f));
        Assert.Equal((ContactKind.Actor, (long?)2, (string?)null), (first.Kind, first.ActorId, first.Bone));
        Assert.Single(scene.Spatial.Requests);
        Assert.Empty(scene.Spatial.Sweeps);
    }

    private static PosedActorBody Part(uint part, string bone, Vector3 centre, Vector3 half) =>
        new([new PosedBodyPart(part, bone, SpatialShape.Box(half, Vector3.Zero), SpatialPose.At(centre))], centre - half, centre + half);

    private sealed class Bodies : IPosedActorBodies
    {
        private readonly Dictionary<long, PosedActorBody> _bodies = [];
        internal void Set(long actor, PosedActorBody body) => _bodies[actor] = body;
        public PosedActorBody? Posed(long actor) => _bodies.GetValueOrDefault(actor);
    }

    internal sealed class Scene : IDisposable
    {
        internal ActorsState Actors { get; } = new();
        internal SpatialDouble Spatial { get; } = SpatialDouble.Create();
        internal ActorContact Contact { get; }
        internal float? WallAt { get => Spatial.WallAt; init => Spatial.WallAt = value; }
        internal bool WorldOverlap { get => Spatial.WorldOverlap; init => Spatial.WorldOverlap = value; }
        private readonly SpatialMovementSystem _movement;
        private readonly PlayerControlState _player = new(new WorldPoint(0f, 1f, 0f), 0f, 0f);

        internal Scene(Func<long, bool>? eligible = null, IPosedActorBodies? posed = null)
        {
            Actors.CreatePlayer(1, new EntityTypeId("player"), Stats(), "health");
            Actors.CreateActor(2, new EntityTypeId("near"), Stats(), new ActorPose(new WorldPoint(2, 0, 0), 0), "health");
            Actors.CreateActor(3, new EntityTypeId("far"), Stats(), new ActorPose(new WorldPoint(4, 0, 0), 0), "health");
            _movement = new SpatialMovementSystem(Spatial.Service, ContentDouble.Create().Service,
                new SpatialContentArtifact("spatial/test", Hash, 1), new SpatialTuning(.5, 8, 8, 1));
            Contact = new ActorContact(Actors, _movement, () => _player, Body, eligible ?? (_ => true), posed);
        }
        internal ulong Entity(long id) => Actors.Get(id).Actor.Entity.Value;
        public void Dispose() { _movement.Dispose(); Actors.Dispose(); }
    }

    private static StatsComponent Stats()
    {
        Stat maximum = new(100);
        StatsComponent stats = new();
        stats.AddStat(StatId.Parse("health-maximum"), maximum);
        stats.AddTrack(TrackId.Parse("health"), new Track(maximum, 100));
        return stats;
    }

    private class ContentDouble : DispatchProxy
    {
        public IContentService Service { get; private set; } = null!;
        public static ContentDouble Create()
        {
            IContentService service = DispatchProxy.Create<IContentService, ContentDouble>();
            ContentDouble result = (ContentDouble)(object)service;
            result.Service = service;
            return result;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name == nameof(IContentService.ResolveReference)
            ? new ContentReference(new ContentReferenceHandle(1), static () => { })
            : throw new NotSupportedException(method?.Name);
    }

    /// <summary>Answers rays with the nearest caller-supplied box along them, or a wall at a fixed distance.</summary>
    internal class SpatialDouble : DispatchProxy
    {
        public ISpatialService Service { get; private set; } = null!;
        public List<SpatialRaycastRequest> Requests { get; } = [];
        public List<SpatialContactQueryRequest> Overlaps { get; } = [];
        public List<SpatialContactQueryRequest> Sweeps { get; } = [];
        public float? WallAt { get; set; }
        public bool WorldOverlap { get; set; }
        public static SpatialDouble Create()
        {
            ISpatialService service = DispatchProxy.Create<ISpatialService, SpatialDouble>();
            SpatialDouble result = (SpatialDouble)(object)service;
            result.Service = service;
            return result;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(ISpatialService.DefaultCharacterControllerConfig) => default(CharacterControllerConfig),
            nameof(ISpatialService.ValidateCharacterControllerConfig) => null,
            nameof(ISpatialService.CreateSession) => new SpatialSession(new SpatialSessionHandle(1), static () => { }),
            nameof(ISpatialService.ReplaceContentArtifact) => new SpatialContentArtifactReplaceReceipt(),
            nameof(ISpatialService.CastRay) => Cast((SpatialRaycastRequest)arguments![0]!),
            nameof(ISpatialService.OverlapContacts) => Overlap((SpatialContactQueryRequest)arguments![0]!),
            nameof(ISpatialService.SweepContacts) => Sweep((SpatialContactQueryRequest)arguments![0]!),
            _ => throw new NotSupportedException(method?.Name),
        };

        private SpatialHit Cast(SpatialRaycastRequest request)
        {
            Requests.Add(request);
            double best = WallAt is float wall && wall <= request.MaxDistance ? wall : double.PositiveInfinity;
            SpatialHitKind kind = double.IsFinite(best) ? SpatialHitKind.StaticMesh : SpatialHitKind.None;
            ulong entity = 0;
            foreach (SpatialEntityCollider collider in request.Entities.Span)
                if (Enter(request.Origin, request.Direction, collider.Min, collider.Max) is double t && t <= request.MaxDistance && t < best)
                { best = t; kind = SpatialHitKind.Entity; entity = collider.Entity; }
            if (kind == SpatialHitKind.None) return default;
            return new SpatialHit(true, kind, entity, 0, 0, 0, 0, 0, 0, default,
                request.Origin + request.Direction * (float)best, -request.Direction, best, 0d, 0d, false, true);
        }

        /// <summary>The supplied boxes an axis-aligned query box overlaps, by entity, each at its point nearest the box's centre.</summary>
        private SpatialContactResult Overlap(SpatialContactQueryRequest request)
        {
            Overlaps.Add(request);
            Vector3 min = request.Shape.Center - request.Shape.HalfExtents + request.Start.Translation;
            Vector3 max = request.Shape.Center + request.Shape.HalfExtents + request.Start.Translation;
            Vector3 center = (min + max) / 2f;
            SpatialContact[] contacts = [.. Boxes(request)
                .Where(box => box.Min.X <= max.X && box.Max.X >= min.X && box.Min.Y <= max.Y && box.Max.Y >= min.Y
                    && box.Min.Z <= max.Z && box.Max.Z >= min.Z)
                .OrderBy(box => box.Entity).ThenBy(box => box.Part)
                .Select(box => new SpatialContact(SpatialHitKind.Entity, box.Entity, box.Part, 0, 0, 0, 0,
                    Vector3.Clamp(center, box.Min, box.Max), Vector3.Zero, 0d, .1d, false))];
            return new(contacts, WorldOverlap, false, 1, 1);
        }

        /// <summary>A point swept from start to end meets the supplied boxes and parts (unturned) and the wall, nearest first.</summary>
        private SpatialContactResult Sweep(SpatialContactQueryRequest request)
        {
            Sweeps.Add(request);
            Vector3 origin = request.Start.Translation, delta = request.End.Translation - origin;
            float length = delta.Length();
            Vector3 direction = delta / length;
            List<SpatialContact> met = [];
            if (WallAt is float wall && wall <= length)
                met.Add(new(SpatialHitKind.StaticMesh, 0, 0, 0, 1, 1, 1, origin + direction * wall, -direction, wall / length, 0d, false));
            foreach ((ulong entity, uint part, Vector3 lo, Vector3 hi) in Boxes(request))
                if (Enter(origin, direction, lo, hi) is double t && t <= length)
                    met.Add(new(SpatialHitKind.Entity, entity, part, 0, 0, 0, 0, origin + direction * (float)t, -direction, t / length, 0d, false));
            return new(met.OrderBy(contact => contact.Fraction).ToArray(), WallAt is not null, false, 1, 1);
        }

        private static IEnumerable<(ulong Entity, uint Part, Vector3 Min, Vector3 Max)> Boxes(SpatialContactQueryRequest request) =>
            request.Entities.ToArray().Select(collider => (collider.Entity, 0u, collider.Min, collider.Max))
                .Concat(request.Parts.ToArray().Select(part => (part.Entity, part.Part,
                    part.Pose.Translation + part.Shape.Center - part.Shape.HalfExtents, part.Pose.Translation + part.Shape.Center + part.Shape.HalfExtents)));

        /// <summary>Where a ray first enters a box, ignoring a box it starts inside the way a cast from a body leaves it.</summary>
        private static double? Enter(Vector3 origin, Vector3 direction, Vector3 min, Vector3 max)
        {
            double near = double.NegativeInfinity, far = double.PositiveInfinity;
            for (int axis = 0; axis < 3; axis++)
            {
                double o = origin[axis], d = direction[axis], lo = min[axis], hi = max[axis];
                if (Math.Abs(d) < 1e-9) { if (o < lo || o > hi) return null; continue; }
                double a = (lo - o) / d, b = (hi - o) / d;
                near = Math.Max(near, Math.Min(a, b));
                far = Math.Min(far, Math.Max(a, b));
            }
            return near <= far && near > 0d ? near : null;
        }
    }
}
