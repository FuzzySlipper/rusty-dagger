using System.Numerics;

namespace WorldRpg.Kit.Ai;

/// <summary>
/// The melee circle's numbers (#11470). Its ring stands just inside a melee attacker's reach from its target, or where
/// their bodies meet if that is further. Each slot on it spans the attacker's body and <see cref="Gap"/>. The waiting ring
/// stands one body and <see cref="WaitMargin"/> outside it.
/// </summary>
/// <param name="Slots">The most attackers one target has in its circle at once, however many bodies would fit.</param>
/// <param name="Gap">Room left between two attackers' bodies in the circle, and between a waiting body and the circle, in metres.</param>
/// <param name="WaitMargin">How much further than the circle's outer edge a waiting attacker stands, in metres.</param>
/// <param name="Approach">How far beyond the waiting ring, or the queue on it, an attacker still claims a turn; one further off is simply on its way, in metres.</param>
/// <param name="KeepPace">How far a standing waiter's place on the ring moves away before it walks after it, in metres.</param>
/// <param name="PatienceSeconds">How long a slot holder may go without its target in reach before it gives the slot up to one waiting.</param>
public sealed record MeleeCircleTuning(int Slots, float Gap, float WaitMargin, float Approach, float KeepPace, float PatienceSeconds)
{
    public MeleeCircleTuning Validate()
    {
        if (Slots < 1) throw new ArgumentOutOfRangeException(nameof(Slots));
        foreach ((float value, string name) in new[] { (Gap, nameof(Gap)), (WaitMargin, nameof(WaitMargin)), (Approach, nameof(Approach)) })
            if (!float.IsFinite(value) || value < 0f) throw new ArgumentOutOfRangeException(name);
        if (!float.IsFinite(KeepPace) || KeepPace <= 0f) throw new ArgumentOutOfRangeException(nameof(KeepPace));
        if (!float.IsFinite(PatienceSeconds) || PatienceSeconds <= 0f) throw new ArgumentOutOfRangeException(nameof(PatienceSeconds));
        return this;
    }
}

/// <summary>A body in a melee: who it is, where its feet stand and how far it reaches about them across the floor.</summary>
public readonly record struct MeleeBody(long Id, Vector3 Feet, float Radius);

public enum MeleeTurnKind
{
    /// <summary>Too far off to need a turn: it closes in as it would with no circle.</summary>
    OnItsWay,
    /// <summary>It holds a slot in its target's circle: it may close in and strike.</summary>
    Slot,
    /// <summary>The circle has no slot for it: it keeps to its place on the waiting ring and does not strike.</summary>
    Wait,
}

/// <summary>
/// One attacker's turn in its target's melee circle. For a slot, <see cref="Point"/> is the slot's place on the circle;
/// for a wait, its place on the waiting ring and whether it stands there.
/// </summary>
public readonly record struct MeleeTurn(MeleeTurnKind Kind, Vector3 Point, bool Standing = false);

/// <summary>
/// The melee circle, or "kung fu circle" (#11470). Each melee target has a few slots around it, and an attacker must hold
/// one to close in and strike. The rest stand on a waiting ring outside the circle, keep pace with the fight and face
/// it, and never press through.
/// <list type="bullet">
/// <item>Slots stand on a ring where a holder's strike, measured as its attack measures it, is within its reach, and a slot covers
/// the arc its holder's body spans there. Slots never overlap, and there are no more than
/// <see cref="MeleeCircleTuning.Slots"/> of them. One the ground does not allow (a wall, a ledge, a corridor's sides)
/// is never handed out, so a corridor fight lines up.</item>
/// <item>A holder gives its slot up when it changes target, stops claiming (it died, fled, or was removed), is knocked
/// or left further off than the waiting ring and <see cref="MeleeCircleTuning.Approach"/>, or goes
/// <see cref="MeleeCircleTuning.PatienceSeconds"/> without reaching its target while another waits; then it takes no
/// slot again while another waits that can reach one.</item>
/// <item>A freed slot goes to the waiter nearest the target.</item>
/// </list>
/// A claim is made every update by every melee attacker near its target; one that stops claiming is let go a few steps later.
/// </summary>
public sealed class MeleeCircle
{
    private readonly MeleeCircleTuning _tuning;
    private readonly Func<MeleeBody, Vector3, float, bool> _reachable;
    private readonly Dictionary<long, Ring> _rings = [];
    private readonly Dictionary<long, long> _targets = [];

    /// <summary>How many steps after its last claim a holder or waiter is let go, as one that died, fled or was removed.</summary>
    private const ulong StaleSteps = 30;

    /// <summary>How far apart the arcs the circle tries for a free slot are, in radians.</summary>
    private const float SearchStep = MathF.PI / 36f;

    /// <summary>How far clear of a taken arc a place beside it stands, in radians, so neighbours never quite touch.</summary>
    private const float EdgeSlack = MathF.PI / 180f;

    /// <param name="reachable">
    /// Whether a body of a radius may stand at a slot (the point) and strike its target there: ground the grid holds,
    /// with no wall between them and room for the body on either side; the target's own body walls nothing.
    /// </param>
    public MeleeCircle(MeleeCircleTuning tuning, Func<MeleeBody, Vector3, float, bool> reachable)
    {
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        _reachable = reachable ?? throw new ArgumentNullException(nameof(reachable));
    }

    private sealed class Ring
    {
        internal readonly Dictionary<long, Hold> Holders = [];
        internal readonly Dictionary<long, Waiter> Waiters = [];
    }

    private record struct Hold(float Angle, float HalfWidth, ulong Step, float Unreached);

    /// <summary>
    /// A waiter: how far off it is, when it last claimed, whether it stands, its place (an arc on a band of the waiting
    /// ring), whether it found no slot it could reach while one was free, so it gives way to the waiters behind it, and
    /// whether it lost its slot for want of patience, so it takes none again while another waits.
    /// </summary>
    private record struct Waiter(float Distance, ulong Step, bool Standing, float Angle, int Band, float HalfWidth, bool Shut = false,
        bool Yielded = false);

    /// <summary>How many bands the waiting ring has, each a body further out than the last, before a waiter has no place kept for it.</summary>
    private const int Bands = 6;

    /// <summary>How far inside its reach a slot stands, so a holder there reaches its target however its strike is measured.</summary>
    private const float StandIn = .9f;

    /// <summary>
    /// The attacker's turn this update against its target. <paramref name="inReach"/> says whether its strike reaches the
    /// target now, which keeps a holder's patience. <paramref name="measuredShort"/> is how much nearer the strike's
    /// distance is measured than the two bodies' feet stand apart (a sight line from one body's front to the other's side),
    /// so the slot stands where that distance is within <paramref name="reach"/>.
    /// </summary>
    public MeleeTurn Claim(MeleeBody attacker, MeleeBody target, double reach, bool inReach, ulong step, float seconds, float measuredShort = 0f)
    {
        if (!double.IsFinite(reach) || reach <= 0d) throw new ArgumentOutOfRangeException(nameof(reach));
        if (!float.IsFinite(measuredShort)) throw new ArgumentOutOfRangeException(nameof(measuredShort));
        if (_targets.TryGetValue(attacker.Id, out long before) && before != target.Id) Release(attacker.Id);
        _targets[attacker.Id] = target.Id;
        if (!_rings.TryGetValue(target.Id, out Ring? ring)) _rings[target.Id] = ring = new();
        Prune(ring, step);

        // Where the strike, as it is measured, is just within reach, and never closer than the bodies keep apart.
        float radius = MathF.Max((float)reach * StandIn + measuredShort, target.Radius + attacker.Radius + _tuning.Gap);
        float waiting = radius + 2f * attacker.Radius + _tuning.Gap + _tuning.WaitMargin;
        Vector3 offset = (attacker.Feet - target.Feet) with { Y = 0f };
        float distance = offset.Length();
        float bearing = distance > .0001f ? MathF.Atan2(offset.Z, offset.X) : Apart(attacker.Id);
        float halfWidth = MathF.Asin(MathF.Min(1f, (attacker.Radius + _tuning.Gap * .5f) / radius));

        // One further off than the waiting ring's outermost queue and Approach is on its way; a holder knocked or left
        // that far off from the waiting ring itself has lost its turn.
        bool holds = ring.Holders.TryGetValue(attacker.Id, out Hold held);
        bool waited = ring.Waiters.TryGetValue(attacker.Id, out Waiter was);
        int queue = ring.Waiters.Where(pair => pair.Key != attacker.Id).Select(pair => pair.Value.Band + 1).DefaultIfEmpty(0).Max();
        if (distance > (holds ? waiting : Band(waiting, attacker, Math.Min(queue, Bands))) + _tuning.Approach)
        {
            Leave(ring, attacker.Id);
            return new(MeleeTurnKind.OnItsWay, attacker.Feet);
        }
        // One that lost its slot for want of patience takes none again while another claiming now waits for one it can reach.
        bool yielded = waited && was.Yielded;
        if (holds)
        {
            float unreached = inReach ? 0f : held.Unreached + seconds;
            bool someoneWaits = ring.Waiters.Keys.Any(waiter => waiter != attacker.Id);
            ring.Holders.Remove(attacker.Id);
            if (unreached > _tuning.PatienceSeconds && someoneWaits) yielded = true;
            else
            {
                float? kept = Reaches(target, held.Angle, radius, attacker.Radius) ? held.Angle : Slot(ring, target, bearing, radius, halfWidth, attacker.Radius);
                if (kept is float angle)
                {
                    ring.Holders[attacker.Id] = new(angle, halfWidth, step, unreached);
                    return new(MeleeTurnKind.Slot, OnRing(target, angle, radius));
                }
            }
        }
        yielded &= ring.Waiters.Any(pair => pair.Key != attacker.Id && pair.Value.Step + 1 >= step && !pair.Value.Yielded && !pair.Value.Shut);
        bool shut = false;
        if (!holds && !yielded && ring.Holders.Count < _tuning.Slots && Nearest(ring, attacker.Id, distance, step))
        {
            if (Slot(ring, target, bearing, radius, halfWidth, attacker.Radius) is float angle)
            {
                ring.Waiters.Remove(attacker.Id);
                ring.Holders[attacker.Id] = new(angle, halfWidth, step, 0f);
                return new(MeleeTurnKind.Slot, OnRing(target, angle, radius));
            }
            // The free slots are all on ground it cannot reach from where it stands: the next waiter may try.
            shut = true;
        }

        // No slot: a place on the waiting ring, the free arc nearest the way it stands beside the places of those
        // waiting nearer the target. With the ring full, or walls about it (a corridor), the next band out, so a queue
        // lines up nearest first. It stands once there and walks again only when its place has moved off by KeepPace,
        // so it doesn't shuffle with every step the target takes.
        ring.Waiters.Remove(attacker.Id);
        (float Angle, int Band, float HalfWidth) spot = Place(ring, target, attacker, bearing, waiting, distance);
        // Past the last band it has no place kept: it waits where it stands.
        Vector3 place = spot.Band < Bands ? OnRing(target, spot.Angle, Band(waiting, attacker, spot.Band)) : attacker.Feet;
        float off = Vector2.Distance(new(attacker.Feet.X, attacker.Feet.Z), new(place.X, place.Z));
        bool standing = waited && was.Standing
            ? off <= _tuning.KeepPace && distance >= radius + attacker.Radius
            : off <= _tuning.KeepPace * .25f;
        ring.Waiters[attacker.Id] = new(distance, step, standing, spot.Angle, spot.Band, spot.HalfWidth, shut, yielded);
        return new(MeleeTurnKind.Wait, place, standing);
    }

    /// <summary>How far out a band of the waiting ring stands: each a body and the gap further than the last.</summary>
    private float Band(float waiting, MeleeBody attacker, int band) => waiting + band * (2f * attacker.Radius + _tuning.Gap);

    /// <summary>
    /// A waiter's place: the free arc nearest its bearing, beside the places of those waiting nearer the target, on the
    /// innermost band with one. With none on any band, the band past the last, which keeps no place.
    /// </summary>
    private (float Angle, int Band, float HalfWidth) Place(Ring ring, MeleeBody target, MeleeBody attacker, float bearing, float waiting,
        float distance)
    {
        Waiter[] nearer = [.. ring.Waiters.Where(pair => pair.Value.Distance < distance || pair.Value.Distance == distance && pair.Key < attacker.Id)
            .Select(pair => pair.Value)];
        for (int band = 0; band < Bands; band++)
        {
            float radius = Band(waiting, attacker, band);
            float halfWidth = MathF.Asin(MathF.Min(1f, (attacker.Radius + _tuning.Gap * .5f) / radius));
            if (FreeArc(nearer.Where(other => other.Band == band).Select(other => (other.Angle, other.HalfWidth)),
                    target, bearing, radius, halfWidth, attacker.Radius) is float angle)
                return (angle, band, halfWidth);
        }
        return (bearing, Bands, 0f);
    }

    /// <summary>Lets an attacker go from the circle it is in, holding or waiting: it changed target, died, fled or lost it.</summary>
    public void Release(long attacker)
    {
        if (!_targets.Remove(attacker, out long target) || !_rings.TryGetValue(target, out Ring? ring)) return;
        Leave(ring, attacker);
        if (ring.Holders.Count == 0 && ring.Waiters.Count == 0) _rings.Remove(target);
    }

    /// <summary>Whether an attacker holds a slot in a target's circle.</summary>
    public bool Holds(long attacker, long target) => _rings.TryGetValue(target, out Ring? ring) && ring.Holders.ContainsKey(attacker);

    /// <summary>Who holds slots in a target's circle.</summary>
    public IReadOnlyCollection<long> HoldersOf(long target) => _rings.TryGetValue(target, out Ring? ring) ? ring.Holders.Keys : [];

    /// <summary>Who waits on a target's waiting ring.</summary>
    public IReadOnlyCollection<long> WaitingFor(long target) => _rings.TryGetValue(target, out Ring? ring) ? ring.Waiters.Keys : [];

    private static void Leave(Ring ring, long attacker)
    {
        ring.Holders.Remove(attacker);
        ring.Waiters.Remove(attacker);
    }

    /// <summary>Lets go of holders and waiters that stopped claiming: one that died, fled or was removed without a release.</summary>
    private static void Prune(Ring ring, ulong step)
    {
        foreach (long stale in ring.Holders.Where(pair => pair.Value.Step + StaleSteps < step).Select(pair => pair.Key).ToArray()) ring.Holders.Remove(stale);
        foreach (long stale in ring.Waiters.Where(pair => pair.Value.Step + StaleSteps < step).Select(pair => pair.Key).ToArray()) ring.Waiters.Remove(stale);
    }

    /// <summary>A free slot's angle for an attacker standing on its bearing: one the ground allows beside the holders'.</summary>
    private float? Slot(Ring ring, MeleeBody target, float bearing, float radius, float halfWidth, float body) =>
        FreeArc(ring.Holders.Values.Select(hold => (hold.Angle, hold.HalfWidth)), target, bearing, radius, halfWidth, body);

    /// <summary>
    /// Whether no other waiter claiming now stands nearer the target, bar one that found the free slots out of its reach
    /// or gave its own slot up for want of patience, so a free slot is this attacker's to take.
    /// </summary>
    private static bool Nearest(Ring ring, long attacker, float distance, ulong step) =>
        !ring.Waiters.Any(pair => pair.Key != attacker && pair.Value.Step + 1 >= step && !pair.Value.Shut && !pair.Value.Yielded
            && (pair.Value.Distance < distance || pair.Value.Distance == distance && pair.Key < attacker));

    /// <summary>
    /// The free arc nearest a bearing: wide enough for the body's half-width beside every held slot, on ground it may
    /// stand on and strike from, and with ground all along the circle from the bearing to it, so a slot behind the
    /// target in a corridor, which it could reach only through the target, is not handed out. Null when there is none.
    /// </summary>
    private float? FreeArc(IEnumerable<(float Angle, float HalfWidth)> taken, MeleeBody target, float bearing, float radius, float halfWidth, float body)
    {
        (float Angle, float HalfWidth)[] arcs = [.. taken];
        // Every step round the circle, and each place just beside a taken arc, so a gap barely wide enough is found too.
        IEnumerable<float> turns = Enumerable.Range(0, (int)(MathF.PI / SearchStep) + 1).SelectMany(step => step == 0 ? new[] { 0f } : new[] { step * SearchStep, -step * SearchStep })
            .Concat(arcs.SelectMany(arc => new[] { arc.Angle + arc.HalfWidth + halfWidth + EdgeSlack, arc.Angle - arc.HalfWidth - halfWidth - EdgeSlack })
                .Select(edge => Difference(edge, bearing)));
        foreach (float turn in turns.OrderBy(MathF.Abs))
        {
            float angle = bearing + turn;
            if (arcs.All(arc => MathF.Abs(Difference(angle, arc.Angle)) >= halfWidth + arc.HalfWidth)
                && Reaches(target, angle, radius, body) && Around(target, bearing, turn, radius, body))
                return angle;
        }
        return null;
    }

    /// <summary>How far apart the points checked along the circle on the way round to a slot are, in radians.</summary>
    private const float AroundStep = MathF.PI / 8f;

    /// <summary>Whether a body may walk round the circle from a bearing by a turn: ground at each step along it.</summary>
    private bool Around(MeleeBody target, float bearing, float turn, float radius, float body)
    {
        for (float done = AroundStep; done < MathF.Abs(turn); done += AroundStep)
            if (!Reaches(target, bearing + done * MathF.Sign(turn), radius, body)) return false;
        return true;
    }

    private bool Reaches(MeleeBody target, float angle, float radius, float body) => _reachable(target, OnRing(target, angle, radius), body);

    private static Vector3 OnRing(MeleeBody target, float angle, float radius) =>
        target.Feet + new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * radius;

    /// <summary>The signed angle from one bearing to another, within half a turn either way.</summary>
    private static float Difference(float first, float second)
    {
        float difference = (first - second) % (2f * MathF.PI);
        return difference > MathF.PI ? difference - 2f * MathF.PI : difference < -MathF.PI ? difference + 2f * MathF.PI : difference;
    }

    /// <summary>The bearing an attacker standing on its target's very point takes: the same each time.</summary>
    private static float Apart(long attacker) => unchecked((ulong)attacker * 2654435761UL) % 6283UL / 1000f;
}
