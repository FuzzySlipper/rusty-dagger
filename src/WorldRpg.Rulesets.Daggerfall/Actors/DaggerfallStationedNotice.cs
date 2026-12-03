using System.Numerics;
using System.Text.Json;
using WorldRpg.Kit.Actors;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>
/// How near the player comes before a stationed person looks round at them, how far off they go before it will again, and
/// how long it looks (rusty-dagger #11345; Patch, 2026-12-03: once, on approach, within about 4 m).
/// </summary>
internal sealed record DaggerfallNoticeTuning(double Metres, double RearmMetres, double Seconds)
{
    internal static DaggerfallNoticeTuning Default { get; } = new(4d, 8d, 10d);

    internal static DaggerfallNoticeTuning Read(JsonElement root)
    {
        DaggerfallNoticeTuning tuning = new(Positive(root, "metres"), Positive(root, "rearmMetres"), Positive(root, "seconds"));
        return tuning.RearmMetres > tuning.Metres
            ? tuning : throw new InvalidOperationException("Notice tuning 'rearmMetres' must be beyond 'metres'.");
    }

    private static double Positive(JsonElement parent, string name) =>
        parent.GetProperty(name).GetDouble() is var value && double.IsFinite(value) && value > 0d
            ? value : throw new InvalidOperationException($"Notice tuning '{name}' must be positive and finite.");
}

/// <summary>
/// A stationed person (a site's fixed people, the cast individuals among them) looking round at the player: once, when the
/// player first comes within the tuning's metres while it rests idle, and not again until the player has gone beyond its
/// re-arm distance. Whom it has noticed lasts moments and is rebuilt from where the player is, so it isn't saved.
/// </summary>
internal sealed class DaggerfallStationedNotice(DaggerfallNoticeTuning tuning)
{
    private readonly HashSet<long> _noticed = [];

    /// <summary>Notices the player at <paramref name="player"/> for each of <paramref name="stationed"/> this step.</summary>
    internal void Step(Vector3? player, IEnumerable<ActorState> stationed, double seconds, ulong generation, ulong step)
    {
        HashSet<long> present = [];
        foreach (ActorState actor in stationed)
        {
            long id = actor.DurableId;
            present.Add(id);
            if (actor.IsDefeated || player is not { } at) continue;
            float distance = Vector3.Distance(actor.Position.ToVector(), at);
            if (distance > tuning.RearmMetres) _noticed.Remove(id);
            if (distance > tuning.Metres || _noticed.Contains(id)) continue;
            // Only one at rest looks round: one striking or flinching has the player in mind already.
            if (actor.Activity.At(generation, step).Kind != ActorActivityKind.Idle) continue;
            _noticed.Add(id);
            actor.Activity.Start(ActorActivityKind.Notice, generation, step, Math.Max(1UL, (ulong)Math.Ceiling(tuning.Seconds / seconds - 1e-9)));
        }
        _noticed.IntersectWith(present);
    }
}
