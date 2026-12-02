using System.Text.Json;
using WorldRpg.Kit.Actors;
using WorldRpg.Rulesets.Daggerfall.Facts;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>
/// How a perching flyer comes down and goes up: how long it rests with no target in sight before it lands, and how long
/// its take-off and landing last (rusty-dagger #11353; Patch, 2026-12-02).
/// </summary>
internal sealed record DaggerfallFlightTuning(double PerchSeconds, double TakeOffSeconds, double LandSeconds)
{
    internal static DaggerfallFlightTuning Default { get; } = new(8d, .8d, 1d);

    internal static DaggerfallFlightTuning Read(JsonElement root) => new(
        Positive(root, "perchSeconds"), Positive(root, "takeOffSeconds"), Positive(root, "landSeconds"));

    private static double Positive(JsonElement parent, string name) =>
        parent.GetProperty(name).GetDouble() is var value && double.IsFinite(value) && value > 0d
            ? value : throw new InvalidOperationException($"Flight tuning '{name}' must be positive and finite.");
}

/// <summary>
/// Which perching flyers (a template's <c>perches</c>: the giant bat, the harpy, the imp) are down on the floor. One that has
/// rested with no target in sight for the tuning's time lands: it plays its landing as pursuit lets it sink to its floor, then
/// rests perched. It takes off, playing its take-off as pursuit lifts it to its hover, as soon as it does anything but rest.
/// Where it is lasts moments and is rebuilt from what it sees, so it isn't saved: a flyer loaded on the floor rises to its
/// hover, and lands again once it has rested.
/// </summary>
/// <param name="perches">Whether an actor is a flyer that perches.</param>
internal sealed class DaggerfallFlyerPerches(Func<long, bool> perches, DaggerfallFlightTuning tuning)
{
    private readonly Dictionary<long, double> _rested = [];
    private readonly HashSet<long> _perched = [];

    /// <summary>Whether <paramref name="actorId"/> is down on the floor, or landing there.</summary>
    internal bool Perched(long actorId) => _perched.Contains(actorId);

    /// <summary>
    /// Whether <paramref name="actor"/> is down, or still taking off at <paramref name="step"/>: it strikes and casts only
    /// once its take-off has played, so its first action follows the take-off rather than being drawn over by it.
    /// </summary>
    internal bool Grounded(ActorState actor, ulong generation, ulong step) =>
        _perched.Contains(actor.DurableId) || actor.Activity.At(generation, step).Kind == ActorActivityKind.TakeOff;

    /// <summary>
    /// Counts <paramref name="actor"/>'s rest after its decision this step (<paramref name="decided"/>, with its target
    /// <paramref name="inSight"/> or not), and lands or launches it.
    /// </summary>
    internal void Settle(ActorState actor, EnemyBehaviorState decided, bool inSight, double seconds, ulong generation, ulong step)
    {
        long id = actor.DurableId;
        if (actor.IsDefeated || !perches(id))
        {
            Forget(id);
            return;
        }
        bool resting = decided is EnemyBehaviorState.Idle or EnemyBehaviorState.TargetLost && !inSight;
        if (_perched.Contains(id))
        {
            // Resting still, it stays perched, whatever idle state its pursuit passed through this step.
            if (resting)
            {
                actor.Activity.Rest(ActorActivityKind.Perch, generation, step);
                return;
            }
            Forget(id);
            actor.Activity.Rest(DaggerfallEnemyBehaviorModule.RestFor(decided) ?? ActorActivityKind.Idle, generation, step);
            actor.Activity.Start(ActorActivityKind.TakeOff, generation, step, Steps(tuning.TakeOffSeconds, seconds));
            return;
        }
        if (!resting)
        {
            _rested.Remove(id);
            return;
        }
        double rested = _rested[id] = (_rested.TryGetValue(id, out double before) ? before : 0d) + seconds;
        if (rested < tuning.PerchSeconds) return;
        _perched.Add(id);
        actor.Activity.Rest(ActorActivityKind.Perch, generation, step);
        actor.Activity.Start(ActorActivityKind.Land, generation, step, Steps(tuning.LandSeconds, seconds));
    }

    /// <summary>Forgets every flyer's rest, as a site leaves the live world.</summary>
    internal void Clear()
    {
        _rested.Clear();
        _perched.Clear();
    }

    private void Forget(long actorId)
    {
        _rested.Remove(actorId);
        _perched.Remove(actorId);
    }

    private static ulong Steps(double activitySeconds, double stepSeconds) =>
        (ulong)Math.Max(1d, Math.Round(activitySeconds / Math.Max(stepSeconds, 1e-6)));
}
