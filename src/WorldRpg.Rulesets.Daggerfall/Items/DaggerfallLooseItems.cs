using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Handling;
using RustyWorlds.Walking;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Loot;

/// <summary>A loose item this update: its pile, where its foot stands, and its billboard's width and height, or null before it is first drawn.</summary>
internal readonly record struct DaggerfallLooseItem(long Id, Vector3 Foot, Vector2? Size);

/// <summary>The player's hand as loose items meet it: where the eye is, which way it looks, and the player's Strength.</summary>
internal readonly record struct DaggerfallLooseItemHand(Vector3 Eye, Vector3 Forward, int Strength);

/// <summary>
/// The site loose items lie in, as the session binds it: its collision and the version of it now, what a pile weighs and
/// the revision of every pile's contents, whether the collision about a point is in the scene (so a body made there has a
/// floor), whether an item's box can move from one point to another without meeting collision, where a moved pile's foot
/// now stands, and how far from its middle the player's body reaches.
/// </summary>
internal sealed record DaggerfallLooseItemSite(SpatialSession Collision, ulong CollisionVersion, Func<long, float> Kilograms, ulong ContentsRevision,
    Func<Vector3, bool> Collides, Func<Vector3, Vector3, Vector3, bool> Reaches, Action<long, Vector3> Moved, float PlayerRadius);

/// <summary>One loose item's body as a developer reads it.</summary>
internal readonly record struct DaggerfallLooseItemReadout(long Id, Vector3 Foot, Quaternion Turn, Vector3 Velocity, bool Sleeping, float Kilograms, Vector3 Size, bool Carried);

/// <summary>
/// Loose items (dropped, or placed by a quest) powered by Rusty Worlds <see cref="Carrying"/> over Engine Dynamics.
/// Each pile is tracked as an upright cuboid matching its billboard size and pile weight. Worlds <see cref="Carrying"/>
/// owns body residency, held-item driving, slip-on-lag, release, throwing, support waking, and out-of-bounds recovery;
/// Daggerfall keeps simultaneous drop ring-spreading and pile weight/placement sync.
/// </summary>
internal sealed class DaggerfallLooseItems(IDynamicsService dynamics, ISpatialService spatial, DaggerfallLooseItemTuning tuning) : IDisposable, IRosterRules, ICarryRules
{
    private const string Place = "daggerfall-loose";
    private const float RetireMargin = 2f;
    private const float MinimumHalfExtent = .03f;
    private const float Stirs = .001f;
    private const float LostFall = 30f;
    private const float Placed = .05f;
    private const int DropRings = 4;
    private static readonly ActorId PlayerCarrier = new(1);

    private readonly DaggerfallLooseItemTuning _tuning = tuning.Validate();
    private readonly Dictionary<long, TrackedMeta> _tracked = [];
    private readonly HashSet<long> _woken = [];
    private readonly Dictionary<long, Vector3> _dropped = [];
    private readonly Queue<double> _costs = new();
    private readonly List<CarryPose> _poseBuffer = [];

    private Carrying? _carrying;
    private SpatialSession? _session;
    private ulong? _weighed;
    private Vector3? _playerFeet;
    private int _currentStrength = 50;
    private float _currentPlayerRadius = .35f;
    private Func<Vector3, bool>? _currentCollides;
    private DaggerfallLooseItemHand _lastHand = new(new(0, 1.6f, 0), Vector3.UnitZ, 50);

    private sealed class TrackedMeta(string key, Vector2 size, Vector3 half, float mass, Vector3 foot)
    {
        internal string Key { get; } = key;
        internal Vector2 Size { get; } = size;
        internal Vector3 Half { get; } = half;
        internal float Mass { get; set; } = mass;
        internal Vector3 LastReportedFoot { get; set; } = foot;
    }

    /// <summary>The pile the player carries, or null.</summary>
    internal long? Carried => _carrying?.CarriedBy(PlayerCarrier) is string key && long.TryParse(key, CultureInfo.InvariantCulture, out long id) ? id : null;

    /// <summary>Why the carried item was last let go of by itself, once, or null.</summary>
    internal string? TakeNotice()
    {
        string? notice = _notice;
        _notice = null;
        return notice;
    }

    private string? _notice;

    /// <summary>Whether the pile has a body now.</summary>
    internal bool Holds(long id) => _tracked.ContainsKey(id);

    /// <summary>A pile just dropped from the inventory: its body is made awake, leaving the hand at <paramref name="velocity"/>.</summary>
    internal void Drop(long id, Vector3 velocity) => _dropped[id] = velocity;

    /// <summary>
    /// Pile IDs that have not yet come to rest (awake dynamic bodies, carried items, freshly dropped items waiting for room,
    /// or woken piles awaiting body creation). Saved so a falling pile finishes falling after loading instead of hanging asleep in mid-air.
    /// </summary>
    internal long[] CaptureUnsettled()
    {
        HashSet<long> unsettled = [.. _woken, .. _dropped.Keys];
        if (_carrying is not null)
        {
            foreach ((long id, TrackedMeta meta) in _tracked)
                if (_carrying.TryGetPose(meta.Key, out CarryPose pose) && !pose.Sleeping)
                    unsettled.Add(id);
        }
        return [.. unsettled.Order()];
    }

    /// <summary>Marks piles saved while still in motion so their bodies are created awake on the next step.</summary>
    internal void RestoreUnsettled(IEnumerable<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        _woken.Clear();
        foreach (long id in ids) _woken.Add(id);
    }

    /// <summary>
    /// Takes hold of a pile's item through Rusty Worlds <see cref="Carrying.Lift"/>, or says why not:
    /// it has no body, it is beyond reach, or it weighs more than the player's Strength can lift.
    /// </summary>
    internal string? Grab(long id, DaggerfallLooseItemHand hand)
    {
        if (_carrying is null || !_tracked.TryGetValue(id, out TrackedMeta? meta)) return "That cannot be moved.";
        _lastHand = hand;
        _currentStrength = hand.Strength;
        CarryResult result = _carrying.Lift(meta.Key, ToCarryHand(hand));
        return result.Succeeded ? null : result.WhyNot ?? "That cannot be moved.";
    }

    /// <summary>Lets the carried item go through Rusty Worlds <see cref="Carrying.Release"/>.</summary>
    internal void Release()
    {
        if (_carrying is null || Carried is null) return;
        _ = _carrying.Release(ToCarryHand(_lastHand));
    }

    /// <summary>
    /// Throws the carried item along the look through Rusty Worlds <see cref="Carrying.Throw"/>.
    /// False when nothing is carried.
    /// </summary>
    internal bool Throw(DaggerfallLooseItemHand hand)
    {
        if (_carrying is null || Carried is null) return false;
        _lastHand = hand;
        _currentStrength = hand.Strength;
        return _carrying.Throw(ToCarryHand(hand)).Succeeded;
    }

    /// <summary>
    /// Drops every body, as the site changes or the world's origin moves under them; the piles keep where they are, and
    /// each body is made again there next update, awake if it was moving.
    /// </summary>
    internal void LetGo()
    {
        if (_carrying is not null)
        {
            foreach ((long id, TrackedMeta meta) in _tracked)
                if (_carrying.TryGetPose(meta.Key, out CarryPose pose) && !pose.Sleeping)
                    _woken.Add(id);
            _carrying.Dispose();
            _carrying = null;
        }
        _session = null;
        _tracked.Clear();
    }

    /// <summary>
    /// World seconds admitted: synchronizes loose piles with Worlds <see cref="Carrying"/>, steps carried/falling bodies,
    /// and reports moved pile feet back to the site.
    /// </summary>
    internal void Step(float elapsed, DaggerfallLooseItemSite site, IReadOnlyList<DaggerfallLooseItem> items, Vector3 feet, DaggerfallLooseItemHand hand)
    {
        _playerFeet = feet;
        _lastHand = hand;
        _currentStrength = hand.Strength;
        _currentPlayerRadius = site.PlayerRadius;
        _currentCollides = site.Collides;

        if (!ReferenceEquals(_session, site.Collision))
        {
            LetGo();
            _session = site.Collision;
            _carrying = CreateCarrying(site.Collision);
        }

        Dictionary<long, DaggerfallLooseItem> here = items.ToDictionary(item => item.Id);
        long? carriedId = Carried;

        foreach ((long id, TrackedMeta meta) in _tracked.ToArray())
        {
            if (!here.TryGetValue(id, out DaggerfallLooseItem item))
            {
                RemoveTracked(id);
            }
            else if (item.Size != meta.Size)
            {
                if (_carrying!.TryGetPose(meta.Key, out CarryPose pose) && !pose.Sleeping) _woken.Add(id);
                RemoveTracked(id);
            }
            else if (_carrying!.TryGetPose(meta.Key, out CarryPose pose))
            {
                if (id != carriedId && pose.Sleeping && Vector3.Distance(item.Foot, feet) > _tuning.ActivationRadius + RetireMargin)
                    RemoveTracked(id);
                else if (Vector3.Distance(item.Foot, meta.LastReportedFoot) > Placed)
                    RemoveTracked(id);
            }
        }

        foreach (long gone in _dropped.Keys.Concat(_woken).Where(id => !here.ContainsKey(id)).ToArray())
        {
            _dropped.Remove(gone);
            _woken.Remove(gone);
        }

        List<CarriedObjectState>? pendingVelocityDrops = null;
        foreach (DaggerfallLooseItem item in items)
        {
            if (item.Size is not Vector2 size || _tracked.ContainsKey(item.Id)) continue;
            if (Vector3.Distance(item.Foot, feet) > _tuning.ActivationRadius) continue;
            Vector3 half = Half(size);
            Vector3 foot = item.Foot;
            if (!site.Collides(foot + Vector3.UnitY * half.Y)) continue;

            bool isDrop = _dropped.TryGetValue(item.Id, out Vector3 dropVelocity);
            if (isDrop)
            {
                Vector3 centre = foot + Vector3.UnitY * half.Y;
                if (Clear(centre, half, site) is not Vector3 clear) continue;
                if (clear != centre)
                {
                    foot = clear - Vector3.UnitY * half.Y;
                    site.Moved(item.Id, foot);
                }
                _dropped.Remove(item.Id);
            }

            bool awake = isDrop | _woken.Remove(item.Id);
            string key = item.Id.ToString(CultureInfo.InvariantCulture);
            float mass = Math.Max(site.Kilograms(item.Id), _tuning.MinimumKilograms);
            _tracked.Add(item.Id, new TrackedMeta(key, size, half, mass, foot));

            if (isDrop && dropVelocity.LengthSquared() > 1e-6f)
            {
                Spot spot = new(Place, foot);
                (pendingVelocityDrops ??= []).Add(new CarriedObjectState(
                    key, CarryPhase.Settling, spot, Quaternion.Identity, dropVelocity, Vector3.Zero, spot));
            }
            else
            {
                _carrying!.Track(key, new Spot(Place, foot), Quaternion.Identity, settled: !awake);
            }
        }

        if (pendingVelocityDrops is not null)
        {
            CarryState state = _carrying!.Read();
            _carrying.Restore(new CarryState(state.NextImpactId, [.. state.Objects, .. pendingVelocityDrops]));
        }

        if (_weighed != site.ContentsRevision)
        {
            _weighed = site.ContentsRevision;
            foreach ((long id, TrackedMeta meta) in _tracked)
            {
                float mass = Math.Max(site.Kilograms(id), _tuning.MinimumKilograms);
                if (MathF.Abs(mass - meta.Mass) < 1e-4f) continue;
                meta.Mass = mass;
                _carrying!.RefreshSpec(meta.Key);
            }
        }

        if (_carrying is null || _tracked.Count == 0 || elapsed <= 0f) return;

        long start = Stopwatch.GetTimestamp();
        _carrying.Step(elapsed, ToCarryHand(hand), site.CollisionVersion);
        _costs.Enqueue(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        while (_costs.Count > 600) _costs.Dequeue();

        foreach ((long id, TrackedMeta meta) in _tracked)
        {
            if (!_carrying.TryGetPose(meta.Key, out CarryPose pose)) continue;
            if (Vector3.Distance(pose.Foot, meta.LastReportedFoot) > Stirs || (pose.Sleeping && pose.Foot != meta.LastReportedFoot))
            {
                meta.LastReportedFoot = pose.Foot;
                site.Moved(id, pose.Foot);
            }
        }
    }

    /// <summary>Every body now, nearest the player first.</summary>
    internal IReadOnlyList<DaggerfallLooseItemReadout> Read()
    {
        if (_carrying is null || _tracked.Count == 0) return [];
        _carrying.ReadAll(_poseBuffer);
        long? carriedId = Carried;
        List<DaggerfallLooseItemReadout> results = new(_poseBuffer.Count);
        foreach (CarryPose pose in _poseBuffer)
        {
            if (!long.TryParse(pose.Id, CultureInfo.InvariantCulture, out long id) || !_tracked.TryGetValue(id, out TrackedMeta? meta))
                continue;
            results.Add(new DaggerfallLooseItemReadout(
                id,
                pose.Foot,
                pose.Rotation,
                pose.LinearVelocity,
                pose.Sleeping,
                pose.Mass,
                meta.Half * 2f,
                carriedId == id));
        }
        results.Sort((a, b) =>
        {
            if (_playerFeet is Vector3 at)
            {
                int byDistance = Vector3.Distance(a.Foot, at).CompareTo(Vector3.Distance(b.Foot, at));
                if (byDistance != 0) return byDistance;
            }
            return a.Id.CompareTo(b.Id);
        });
        return results;
    }

    /// <summary>How many loose items have bodies, how many are awake and how many dropped wait for room, what stepping them costs, and the nearest few.</summary>
    internal string Describe()
    {
        IReadOnlyList<DaggerfallLooseItemReadout> read = Read();
        string cost = _costs.Count == 0 ? "no steps yet" : $"over the last {_costs.Count} stepped updates a step took {_costs.Average():0.000} ms on average "
            + $"(longest {_costs.Max():0.000})";
        string nearest = string.Join("; ", read.Take(5).Select(item => $"pile {item.Id} {(item.Carried ? "carried" : item.Sleeping ? "asleep" : "awake")} at "
            + $"<{item.Foot.X:0.00}, {item.Foot.Y:0.00}, {item.Foot.Z:0.00}> moving {item.Velocity.Length():0.00} m/s, {item.Kilograms:0.##} kg, "
            + $"{item.Size.X:0.00} by {item.Size.Y:0.00} m"));
        return $"{read.Count} loose items have bodies, {read.Count(item => !item.Sleeping)} awake{(Carried is long id ? $", pile {id} carried" : "")}"
            + $"{(_dropped.Count > 0 ? $", {_dropped.Count} dropped waiting for room" : "")}; {cost}."
            + (nearest.Length == 0 ? "" : $" Nearest the player: {nearest}.");
    }

    public void Dispose() => LetGo();

    private Carrying CreateCarrying(SpatialSession session)
    {
        // Daggerfall uses 0 to mean "Engine's default sleep thresholds (0.1 m/s for 0.5 s)".
        float sleepSpeed = _tuning.SleepSpeed == 0f ? .1f : _tuning.SleepSpeed;
        float sleepSeconds = _tuning.SleepSeconds == 0f ? .5f : _tuning.SleepSeconds;
        CarryTuning carryTuning = new()
        {
            ActivationRadius = _tuning.ActivationRadius,
            RetireMargin = RetireMargin,
            StepsPerSecond = _tuning.StepsPerSecond,
            Reach = _tuning.Reach,
            PlaceReach = MathF.Max(_tuning.Reach, 2.8f),
            HoldDistance = _tuning.HoldDistance,
            HoldDrop = 0f,
            FollowSeconds = _tuning.FollowSeconds,
            CarrySpeed = _tuning.CarrySpeed,
            BreakDistance = _tuning.BreakDistance,
            Friction = _tuning.Friction,
            Restitution = _tuning.Restitution,
            LinearDamping = _tuning.LinearDamping,
            AngularDamping = 0f,
            MinimumMass = _tuning.MinimumKilograms,
            SleepSpeed = sleepSpeed,
            SleepSeconds = sleepSeconds,
            MaxFallBelowRest = LostFall,
        };
        return new Carrying(dynamics, new Barriers(spatial, session), this, this, carryTuning);
    }

    private void RemoveTracked(long id)
    {
        if (_tracked.Remove(id, out TrackedMeta? meta))
            _carrying?.Remove(meta.Key);
    }

    private static Vector3 Half(Vector2 size) =>
        new(Math.Max(size.X / 2, MinimumHalfExtent), Math.Max(size.Y / 2, MinimumHalfExtent), Math.Max(size.X / 2, MinimumHalfExtent));

    private Vector3? Clear(Vector3 centre, Vector3 half, DaggerfallLooseItemSite site)
    {
        bool Free(Vector3 at)
        {
            if (_carrying is null) return true;
            foreach (TrackedMeta meta in _tracked.Values)
            {
                Vector3 otherCentre = _carrying.TryGetPose(meta.Key, out CarryPose pose)
                    ? pose.Centre
                    : meta.LastReportedFoot + Vector3.UnitY * meta.Half.Y;
                if (MathF.Abs(otherCentre.X - at.X) < meta.Half.X + half.X
                    && MathF.Abs(otherCentre.Y - at.Y) < meta.Half.Y + half.Y
                    && MathF.Abs(otherCentre.Z - at.Z) < meta.Half.Z + half.Z)
                    return false;
            }
            return true;
        }
        if (Free(centre)) return centre;
        for (int ring = 1; ring <= DropRings; ring++)
            for (int step = 0; step < 8 * ring; step++)
            {
                float angle = step * MathF.PI / (4 * ring), radius = site.PlayerRadius + half.X + (ring - 1) * (2 * half.X + .05f) + .05f;
                Vector3 at = centre + new Vector3(MathF.Cos(angle) * radius, 0, MathF.Sin(angle) * radius);
                if (Free(at) && site.Reaches(centre, at, half)) return at;
            }
        return null;
    }

    private CarryHand ToCarryHand(in DaggerfallLooseItemHand hand)
    {
        Vector3 forward = hand.Forward.LengthSquared() > 1e-6f ? Vector3.Normalize(hand.Forward) : -Vector3.UnitZ;
        float yaw = MathF.Atan2(forward.X, -forward.Z);
        return new CarryHand(PlayerCarrier, hand.Eye, forward, _playerFeet ?? Vector3.Zero, yaw);
    }

    // --- RustyWorlds IRosterRules / ICarryRules ---

    Ground IRosterRules.GroundAt(in Spot spot) =>
        _currentCollides is null || _currentCollides(spot.Feet + Vector3.UnitY * MinimumHalfExtent) ? Ground.Ready : Ground.Loading;

    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) { }

    CarrySpec ICarryRules.SpecOf(string id)
    {
        if (long.TryParse(id, CultureInfo.InvariantCulture, out long pileId) && _tracked.TryGetValue(pileId, out TrackedMeta? meta))
            return new CarrySpec(meta.Half, meta.Mass, Hands.None, KeepUpright: true, HoldDistance: _tuning.HoldDistance);
        return new CarrySpec(new Vector3(.1f, .1f, .1f), _tuning.MinimumKilograms, Hands.None, KeepUpright: true, HoldDistance: _tuning.HoldDistance);
    }

    string? ICarryRules.WhyCannotLift(ActorId carrier, string id, in CarrySpec spec) =>
        spec.Mass > _tuning.CarryKilogramsPerStrength * _currentStrength ? "That is too heavy to lift." : null;

    float ICarryRules.ThrowImpulse(ActorId carrier, string id, in CarrySpec spec) => _tuning.ThrowImpulsePerStrength * _currentStrength;
    float ICarryRules.MaxThrowSpeed(ActorId carrier, string id, in CarrySpec spec) => _tuning.MaxThrowSpeed;
    float ICarryRules.ThrowLift(ActorId carrier, string id, in CarrySpec spec) => 0f;
    float ICarryRules.CarrierRadius(ActorId carrier) => _currentPlayerRadius;

    void ICarryRules.OnLostCarry(ActorId carrier, string id, CarryLostReason reason, string? message)
    {
        if (reason is CarryLostReason.LostReach or CarryLostReason.Blocked)
            _notice = "It slipped from your grasp.";
    }
}
