using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// How a protected spectre drifts: at <paramref name="SpeedUnitsPerSecond"/>, round <paramref name="Points"/> points on a ring
/// <paramref name="RadiusMetres"/> about where it was first seen and <paramref name="HeightMetres"/> above it (flight stops short
/// of the floor, so a ring on it is never reached), lingering <paramref name="LingerSeconds"/> at each, turning
/// at most <paramref name="TurnDegreesPerSecond"/> and easing off and to a stop over <paramref name="EaseSeconds"/>. Its first
/// eased steps must still move it: the character step reads a shift under about 0.3 mm as no move.
/// </summary>
internal sealed record DaggerfallSpectreDriftTuning(float SpeedUnitsPerSecond, float RadiusMetres, float HeightMetres, int Points, float LingerSeconds,
    uint NavigationMaximumVisited, float TurnDegreesPerSecond, float EaseSeconds)
{
    internal static DaggerfallSpectreDriftTuning Default { get; } = new(.8F, 2.5F, .3F, 5, 4F, 64, 120F, .25F);

    internal DaggerfallSpectreDriftTuning Validate()
    {
        if (!float.IsFinite(SpeedUnitsPerSecond) || SpeedUnitsPerSecond <= 0F) throw new ArgumentOutOfRangeException(nameof(SpeedUnitsPerSecond));
        if (!float.IsFinite(RadiusMetres) || RadiusMetres is <= 0F or > 20F) throw new ArgumentOutOfRangeException(nameof(RadiusMetres));
        if (!float.IsFinite(HeightMetres) || HeightMetres is < 0F or > 2F) throw new ArgumentOutOfRangeException(nameof(HeightMetres));
        if (Points is < 2 or > 16) throw new ArgumentOutOfRangeException(nameof(Points));
        if (!float.IsFinite(LingerSeconds) || LingerSeconds < 0F) throw new ArgumentOutOfRangeException(nameof(LingerSeconds));
        if (NavigationMaximumVisited == 0) throw new ArgumentOutOfRangeException(nameof(NavigationMaximumVisited));
        if (!float.IsFinite(TurnDegreesPerSecond) || TurnDegreesPerSecond <= 0F) throw new ArgumentOutOfRangeException(nameof(TurnDegreesPerSecond));
        if (!float.IsFinite(EaseSeconds) || EaseSeconds < 0F) throw new ArgumentOutOfRangeException(nameof(EaseSeconds));
        return this;
    }

    internal static DaggerfallSpectreDriftTuning Read(JsonElement section) => new DaggerfallSpectreDriftTuning(
        section.GetProperty("speedUnitsPerSecond").GetSingle(),
        section.GetProperty("radiusMetres").GetSingle(),
        section.GetProperty("heightMetres").GetSingle(),
        section.GetProperty("points").GetInt32(),
        section.GetProperty("lingerSeconds").GetSingle(),
        section.GetProperty("navigationMaximumVisited").GetUInt32(),
        section.GetProperty("turnDegreesPerSecond").GetSingle(),
        section.GetProperty("easeSeconds").GetSingle()).Validate();
}

/// <summary>
/// A protected spectre's drift, in place of the fight it never joins (Patch 2026-12-09, #11505: "he should move about in some
/// kinda spooky walk"): it drifts slowly round a ring about where it was first seen, flying as its kind moves, and lingers at
/// each point. Its activity rests moving while it drifts and idle while it lingers, so its body plays its drift and its hover.
/// The ring is where it was first seen this visit, kept for as long as it stays in the live world.
/// </summary>
internal sealed class DaggerfallSpectreDrift(ActorNavigationCoordinator navigation, DaggerfallSpectreDriftTuning tuning, Func<long, bool> drifts)
{
    /// <summary>Steps that may fail in a row before it lingers as blocked: its first, slowest steps as it sets off may not register.</summary>
    private const uint Failures = 6;
    private readonly ActorWanderCoordinator _wander = new(navigation);
    private readonly Dictionary<long, WanderMemoryComponent> _drifting = [];

    /// <summary>Whether the actor drifts: a protected spectre, as the session says.</summary>
    internal bool Drifts(long actorId) => drifts(actorId);

    /// <summary>One drift step of a spectre that drifts, flying by <paramref name="mode"/>; its activity rests as it moves.</summary>
    internal WanderEvidence Step(ActorState actor, ActorNavigationMode mode, ulong generation, ulong simulationStep, float deltaSeconds)
    {
        if (!_drifting.TryGetValue(actor.DurableId, out WanderMemoryComponent? memory))
        {
            memory = new WanderMemoryComponent();
            memory.Stage(Ring(actor.Position));
            _drifting.Add(actor.DurableId, memory);
        }
        WanderEvidence evidence = _wander.Update(actor, memory, new WanderPolicy(tuning.SpeedUnitsPerSecond, tuning.RadiusMetres,
            tuning.LingerSeconds, tuning.NavigationMaximumVisited, Failures, mode,
            TurnRadiansPerSecond: tuning.TurnDegreesPerSecond * MathF.PI / 180F, EaseSeconds: tuning.EaseSeconds), simulationStep, deltaSeconds);
        if (!actor.IsDefeated)
            actor.Activity.Rest(memory.State is WanderState.Moving or WanderState.Seeking ? ActorActivityKind.Move : ActorActivityKind.Idle,
                generation, simulationStep);
        return evidence;
    }

    /// <summary>Moves every ring with the world's origin, each spectre drifting on from its ring's first point.</summary>
    internal void Rebase(Vector3 delta)
    {
        if (delta == Vector3.Zero) return;
        foreach (WanderMemoryComponent memory in _drifting.Values)
            if (memory.Route is { } ring) memory.Stage([.. ring.Select(point => WorldPoint.From(point.ToVector() + delta))]);
    }

    /// <summary>Forgets every ring: the spectres left the live world with their site.</summary>
    internal void Clear() => _drifting.Clear();

    /// <summary>The points round the ring about <paramref name="home"/> at the drift's height above it, the first over where it stands.</summary>
    private WorldPoint[] Ring(WorldPoint home)
    {
        Vector3 centre = home.ToVector() + new Vector3(-tuning.RadiusMetres, tuning.HeightMetres, 0F);
        return [.. Enumerable.Range(0, tuning.Points).Select(index =>
        {
            float angle = 2F * MathF.PI * index / tuning.Points;
            return WorldPoint.From(centre + tuning.RadiusMetres * new Vector3(MathF.Cos(angle), 0F, MathF.Sin(angle)));
        })];
    }
}
