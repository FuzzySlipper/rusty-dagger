using System.Numerics;
using System.Text.Json;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>
/// How near the player comes before a stationed person looks round at them, how far off they go before it will again, how
/// long it looks (rusty-dagger #11345; Patch, 2026-12-03: once, on approach, within about 4 m), and how fast they turn to
/// face the player and back (#11376).
/// </summary>
internal sealed record DaggerfallNoticeTuning(double Metres, double RearmMetres, double Seconds, double TurnDegreesPerSecond)
{
    internal static DaggerfallNoticeTuning Default { get; } = new(4d, 8d, 10d, 180d);

    internal static DaggerfallNoticeTuning Read(JsonElement root)
    {
        DaggerfallNoticeTuning tuning = new(Positive(root, "metres"), Positive(root, "rearmMetres"), Positive(root, "seconds"),
            Positive(root, "turnDegreesPerSecond"));
        return tuning.RearmMetres > tuning.Metres
            ? tuning : throw new InvalidOperationException("Notice tuning 'rearmMetres' must be beyond 'metres'.");
    }

    private static double Positive(JsonElement parent, string name) =>
        parent.GetProperty(name).GetDouble() is var value && double.IsFinite(value) && value > 0d
            ? value : throw new InvalidOperationException($"Notice tuning '{name}' must be positive and finite.");
}

/// <summary>
/// A stationed person (a site's fixed people, the cast individuals and questors among them) noticing the player: once,
/// when the player first comes within the tuning's metres while it rests idle, it looks round and turns to face them, and
/// keeps facing them until they have gone beyond the re-arm distance (#11376; Patch, 2026-12-03: "Turn to player on
/// Notice"). Otherwise it faces open floor: classic placements are billboards with no facing, so when it is first seen it
/// takes the most open of <see cref="Bearings"/> directions from its spot, measured by <paramref name="openMetres"/>.
/// Whom it has noticed and which way is open last moments and are rebuilt from where the player and the walls are, so
/// neither is saved.
/// </summary>
/// <param name="openMetres">How far open floor runs from a point along a direction, at most <see cref="OpenProbeMetres"/>;
/// none leaves each person facing the way it was placed.</param>
internal sealed class DaggerfallStationedNotice(DaggerfallNoticeTuning tuning, Func<Vector3, Vector3, float, float>? openMetres = null)
{
    private const int Bearings = 16;
    private const float OpenProbeMetres = 8F;
    private const float ProbeHeightMetres = 1F;

    private readonly HashSet<long> _noticed = [];
    private readonly Dictionary<long, float> _open = [];

    /// <summary>Notices the player at <paramref name="player"/> for each of <paramref name="stationed"/> this step, and turns them.</summary>
    internal void Step(Vector3? player, IEnumerable<ActorState> stationed, double seconds, ulong generation, ulong step)
    {
        HashSet<long> present = [];
        float turn = (float)(tuning.TurnDegreesPerSecond * Math.PI / 180d * seconds);
        foreach (ActorState actor in stationed)
        {
            long id = actor.DurableId;
            present.Add(id);
            if (!_open.TryGetValue(id, out float open))
            {
                _open.Add(id, open = OpenFloor(actor));
                Face(actor, open);
            }
            if (actor.IsDefeated) continue;
            Vector3 at = actor.Position.ToVector();
            if (player is { } seen)
            {
                float distance = Vector3.Distance(at, seen);
                if (distance > tuning.RearmMetres) _noticed.Remove(id);
                // Only one at rest looks round: one striking or flinching has the player in mind already.
                if (distance <= tuning.Metres && !_noticed.Contains(id) && actor.Activity.At(generation, step).Kind == ActorActivityKind.Idle)
                {
                    _noticed.Add(id);
                    actor.Activity.Start(ActorActivityKind.Notice, generation, step, Math.Max(1UL, (ulong)Math.Ceiling(tuning.Seconds / seconds - 1e-9)));
                }
            }
            float target = _noticed.Contains(id) && player is { } faced && Vector2.Distance(new(faced.X, faced.Z), new(at.X, at.Z)) > 1e-3F
                ? ActorHeading.Yaw(faced - at) : open;
            Face(actor, Toward(actor.HeadingYawRadians, target, turn));
        }
        _noticed.IntersectWith(present);
        foreach (long gone in _open.Keys.Where(id => !present.Contains(id)).ToArray()) _open.Remove(gone);
    }

    /// <summary>The most open of the bearings from <paramref name="actor"/>'s spot, the first of equals; its placed heading when nothing measures.</summary>
    private float OpenFloor(ActorState actor)
    {
        if (openMetres is null) return actor.HeadingYawRadians;
        Vector3 from = actor.Position.ToVector() + Vector3.UnitY * ProbeHeightMetres;
        float best = actor.HeadingYawRadians, farthest = -1F;
        for (int i = 0; i < Bearings; i++)
        {
            float yaw = MathF.Tau * i / Bearings;
            float metres = openMetres(from, ActorHeading.Forward(yaw), OpenProbeMetres);
            if (metres > farthest + 1e-3F) (best, farthest) = (yaw, metres);
        }
        return Wrap(best);
    }

    private static void Face(ActorState actor, float yaw)
    {
        if (MathF.Abs(Wrap(yaw - actor.HeadingYawRadians)) > 1e-5F) actor.ApplyPose(new ActorPose(actor.Position, Wrap(yaw)));
    }

    private static float Toward(float from, float to, float most)
    {
        float delta = Wrap(to - from);
        return MathF.Abs(delta) <= most ? to : from + MathF.CopySign(most, delta);
    }

    private static float Wrap(float radians) => radians - MathF.Tau * MathF.Floor((radians + MathF.PI) / MathF.Tau);
}
