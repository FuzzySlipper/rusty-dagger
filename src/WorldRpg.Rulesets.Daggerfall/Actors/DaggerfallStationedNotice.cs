using System.Numerics;
using System.Text.Json;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>
/// How near the player comes before a stationed person looks round at them, how far off they go before it will again, how
/// long it looks (rusty-dagger #11345; Patch, 2026-12-03: once, on approach, within about 4 m), how long someone spoken to
/// still faces the player once the world runs on, and how fast they then turn back (#12803).
/// </summary>
internal sealed record DaggerfallNoticeTuning(double Metres, double RearmMetres, double Seconds, double TalkSeconds, double TurnDegreesPerSecond)
{
    internal static DaggerfallNoticeTuning Default { get; } = new(4d, 8d, 10d, 1.5d, 180d);

    internal static DaggerfallNoticeTuning Read(JsonElement root)
    {
        DaggerfallNoticeTuning tuning = new(Positive(root, "metres"), Positive(root, "rearmMetres"), Positive(root, "seconds"),
            Positive(root, "talkSeconds"), Positive(root, "turnDegreesPerSecond"));
        return tuning.RearmMetres > tuning.Metres
            ? tuning : throw new InvalidOperationException("Notice tuning 'rearmMetres' must be beyond 'metres'.");
    }

    private static double Positive(JsonElement parent, string name) =>
        parent.GetProperty(name).GetDouble() is var value && double.IsFinite(value) && value > 0d
            ? value : throw new InvalidOperationException($"Notice tuning '{name}' must be positive and finite.");
}

/// <summary>
/// Which way a stationed person (a site's fixed people, the cast individuals and questors among them) faces, and its look
/// round at the player. It keeps its own direction however the player walks about it, and turns to them only when they
/// speak to it (#12803; Patch, 2026-12-25: "they should only snap face when you talk to them"): at once, since the
/// conversation holds the world, and back at the tuning's rate a moment after. Its own direction is away from walls and
/// furniture: classic placements are billboards with no facing, so where it is first seen, and again where it is moved to,
/// it takes the best of <see cref="Bearings"/> directions as <paramref name="openMetres"/> measures them. When the player
/// first comes within the tuning's metres while it rests idle it looks round, which plays a clip and doesn't turn it. All of
/// this lasts moments and is rebuilt from where the player and the walls are, so none is saved.
/// </summary>
/// <param name="openMetres">How far open floor runs from a point along a direction, at most <see cref="OpenProbeMetres"/>;
/// none leaves each person facing the way it was placed.</param>
internal sealed class DaggerfallStationedNotice(DaggerfallNoticeTuning tuning, Func<Vector3, Vector3, float, float>? openMetres = null)
{
    private const int Bearings = 16;
    private const float OpenProbeMetres = 8F;
    // A standing person's eyes: over a shop's counter, and not over its shelves.
    private const float ProbeHeightMetres = 1.5F;
    // Nothing closer than this ahead, nor a bearing to either side, before how open the rest is counts.
    private const float ClearMetres = 2F;
    private const float MovedMetres = .5F;

    private readonly HashSet<long> _noticed = [];
    private readonly Dictionary<long, (Vector3 At, float Yaw)> _own = [];
    private readonly Dictionary<long, double> _spokenTo = [];

    /// <summary>Turns <paramref name="actor"/> to the player who has just spoken to it, at once.</summary>
    internal void SpokenTo(ActorState actor, Vector3 player)
    {
        _spokenTo[actor.DurableId] = tuning.TalkSeconds;
        Vector3 toward = player - actor.Position.ToVector();
        if (new Vector2(toward.X, toward.Z).Length() > 1e-3F) Face(actor, ActorHeading.Yaw(toward));
    }

    /// <summary>
    /// Looks round at the player at <paramref name="player"/> for each of <paramref name="stationed"/> this step, and turns
    /// each to its own direction, but for the one in conversation, <paramref name="talking"/>, and any spoken to just now.
    /// </summary>
    internal void Step(Vector3? player, IEnumerable<ActorState> stationed, long? talking, double seconds, ulong generation, ulong step)
    {
        HashSet<long> present = [];
        float turn = (float)(tuning.TurnDegreesPerSecond * Math.PI / 180d * seconds);
        foreach (ActorState actor in stationed)
        {
            long id = actor.DurableId;
            present.Add(id);
            Vector3 at = actor.Position.ToVector();
            if (!_own.TryGetValue(id, out (Vector3 At, float Yaw) own) || Vector3.Distance(own.At, at) > MovedMetres)
            {
                _own[id] = own = (at, OwnDirection(actor));
                if (!_spokenTo.ContainsKey(id)) Face(actor, own.Yaw);
            }
            if (actor.IsDefeated) continue;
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
            if (talking == id) continue;
            if (_spokenTo.TryGetValue(id, out double left) && left > 0d) _spokenTo[id] = left - seconds;
            else
            {
                _spokenTo.Remove(id);
                Face(actor, Toward(actor.HeadingYawRadians, own.Yaw, turn));
            }
        }
        _noticed.IntersectWith(present);
        foreach (long gone in _own.Keys.Where(id => !present.Contains(id)).ToArray()) _own.Remove(gone);
        foreach (long gone in _spokenTo.Keys.Where(id => !present.Contains(id)).ToArray()) _spokenTo.Remove(gone);
    }

    /// <summary>
    /// The way <paramref name="actor"/> faces from its spot: clear for <see cref="ClearMetres"/> ahead and a bearing to each
    /// side, or as near that as there is, and of those the middle of the most open ground. Its placed heading when nothing
    /// measures.
    /// </summary>
    private float OwnDirection(ActorState actor)
    {
        if (openMetres is null) return actor.HeadingYawRadians;
        Vector3 from = actor.Position.ToVector() + Vector3.UnitY * ProbeHeightMetres;
        float[] open = [.. Enumerable.Range(0, Bearings).Select(i => openMetres(from, ActorHeading.Forward(Yaw(i)), OpenProbeMetres))];
        float best = actor.HeadingYawRadians, clearest = 0F, widest = 0F;
        for (int i = 0; i < Bearings; i++)
        {
            float clear = MathF.Min(ClearMetres, MathF.Min(open[i], MathF.Min(open[(i + 1) % Bearings], open[(i + Bearings - 1) % Bearings])));
            float wide = 0F;
            for (int j = 0; j < Bearings; j++) wide += open[j] * MathF.Max(0F, MathF.Cos(Yaw(i - j)));
            if (clear > clearest + 1e-3F || clear > clearest - 1e-3F && wide > widest + 1e-3F) (best, clearest, widest) = (Yaw(i), clear, wide);
        }
        return Wrap(best);

        static float Yaw(int bearing) => MathF.Tau * bearing / Bearings;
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
