using System.Text.Json;
using RustyWorlds.Walking;
using WorldRpg.Kit.Ai;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Ruleset policy for visibility-led enemy chase and attack decisions.
/// </summary>
/// <remarks>
/// There is no reach here: how far an attack carries is a property of the attack, so it is authored on the
/// action the actor swings with and read from there. A single tuned reach would make every enemy in the
/// world reach the same distance, which is wrong the moment one of them carries a bow.
/// </remarks>
internal sealed record DaggerfallEnemyBehaviorTuning(
    double DetectionDistance,
    float ChaseSpeedUnitsPerSecond,
    uint NavigationMaximumVisited,
    float SpawnGroundProbeLift = .2f,
    double SpawnGroundProbeDistance = 3d)
{
    /// <summary>EnemyMotor's close-range retreat and strafe decisions, which the Kit pursuit policy applies.</summary>
    internal DaggerfallPursuitManeuverTuning Maneuvers { get; init; } = DaggerfallPursuitManeuverTuning.Default;
    /// <summary>The scored tactics' rule numbers.</summary>
    internal DaggerfallEnemyTacticTuning Tactics { get; init; } = DaggerfallEnemyTacticTuning.Default;
    /// <summary>The melee circle each melee target keeps: how many slots, the room about them and the waiting ring (#11470).</summary>
    internal MeleeCircleTuning MeleeCircle { get; init; } = DefaultMeleeCircle;

    /// <summary>How an attacker turns to its target between two blows, and how far aside it may stand for one to begin (#12778).</summary>
    internal StrikeTurning StrikeTurning { get; init; } = DefaultStrikeTurning;

    /// <summary>How a creature turns to the way it walks (#12845).</summary>
    internal WalkTurning WalkTurning { get; init; } = DefaultWalkTurning;

    internal static WalkTurning DefaultWalkTurning { get; } = new(float.DegreesToRadians(360f), .15f);

    internal static StrikeTurning DefaultStrikeTurning { get; } = new(float.DegreesToRadians(150f), .25f, float.DegreesToRadians(35f));

    internal static MeleeCircleTuning DefaultMeleeCircle { get; } = new(4, .1f, .5f, 2f, .75f, 4f);

    internal DaggerfallEnemyBehaviorTuning Validate()
    {
        Maneuvers.Validate();
        Tactics.Validate();
        MeleeCircle.Validate();
        StrikeTurning.Validate();
        WalkTurning.Validate();
        if (!double.IsFinite(DetectionDistance) || DetectionDistance <= 0d) throw new ArgumentOutOfRangeException(nameof(DetectionDistance));
        if (!float.IsFinite(ChaseSpeedUnitsPerSecond) || ChaseSpeedUnitsPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(ChaseSpeedUnitsPerSecond));
        if (!float.IsFinite(SpawnGroundProbeLift) || SpawnGroundProbeLift < 0f) throw new ArgumentOutOfRangeException(nameof(SpawnGroundProbeLift));
        if (!double.IsFinite(SpawnGroundProbeDistance) || SpawnGroundProbeDistance <= SpawnGroundProbeLift) throw new ArgumentOutOfRangeException(nameof(SpawnGroundProbeDistance));
        if (NavigationMaximumVisited == 0) throw new ArgumentOutOfRangeException(nameof(NavigationMaximumVisited));
        return this;
    }

    internal static DaggerfallEnemyBehaviorTuning Read(JsonElement section)
    {
        // This profile used to tune one reach for every enemy in the world. Reach is authored on the
        // attack that carries it now, so a profile still naming it is refused rather than loaded with its
        // intent quietly dropped: an operator who had tuned melee reach would otherwise get the authored
        // value back with no way to tell why their tuning stopped applying.
        if (section.TryGetProperty("attackReach", out _))
            throw new InvalidOperationException("Tuning profile enemyBehavior.attackReach is obsolete: how far an attack carries is authored on the action, not on the enemy behaviour tuning. Remove the key and set reach on the actions that need it.");
        JsonElement maneuvers = section.GetProperty("maneuvers");
        return new DaggerfallEnemyBehaviorTuning(
            section.GetProperty("detectionDistance").GetDouble(),
            section.GetProperty("chaseSpeedUnitsPerSecond").GetSingle(),
            checked((uint)section.GetProperty("navigationMaximumVisited").GetInt32()),
            section.GetProperty("spawnGroundProbeLift").GetSingle(),
            section.GetProperty("spawnGroundProbeDistance").GetDouble())
        {
            Maneuvers = new(
                maneuvers.GetProperty("enhancedCombatAi").GetBoolean(),
                maneuvers.GetProperty("retreatDistance").GetSingle(),
                maneuvers.GetProperty("strafeDistance").GetSingle(),
                maneuvers.GetProperty("retreatMultiplier").GetSingle(),
                maneuvers.GetProperty("tooCloseMultiplier").GetSingle(),
                maneuvers.GetProperty("advanceDistanceMultiplier").GetSingle(),
                maneuvers.GetProperty("searchDistance").GetSingle(),
                maneuvers.GetProperty("searchStep").GetSingle()),
            Tactics = DaggerfallEnemyTacticTuning.Read(section.GetProperty("tactics")),
            MeleeCircle = ReadMeleeCircle(section.GetProperty("meleeCircle")),
            StrikeTurning = ReadStrikeTurning(section.GetProperty("strikeTurning")),
            WalkTurning = ReadWalkTurning(section.GetProperty("walkTurning")),
        }.Validate();
    }

    private static StrikeTurning ReadStrikeTurning(JsonElement turning) => new(
        float.DegreesToRadians(turning.GetProperty("degreesPerSecond").GetSingle()),
        turning.GetProperty("easeSeconds").GetSingle(),
        float.DegreesToRadians(turning.GetProperty("mostOffDegrees").GetSingle()));

    private static WalkTurning ReadWalkTurning(JsonElement turning) => new(
        float.DegreesToRadians(turning.GetProperty("degreesPerSecond").GetSingle()),
        turning.GetProperty("easeSeconds").GetSingle());

    private static MeleeCircleTuning ReadMeleeCircle(JsonElement circle) => new(
        circle.GetProperty("slots").GetInt32(),
        circle.GetProperty("gap").GetSingle(),
        circle.GetProperty("waitMargin").GetSingle(),
        circle.GetProperty("approach").GetSingle(),
        circle.GetProperty("keepPace").GetSingle(),
        circle.GetProperty("patienceSeconds").GetSingle());
}

/// <summary>EnemyMotor's default enhanced combat decisions and bounded last-position search.</summary>
internal sealed record DaggerfallPursuitManeuverTuning(bool EnhancedCombatAi, float RetreatDistance, float StrafeDistance,
    float RetreatMultiplier, float TooCloseMultiplier, float AdvanceDistanceMultiplier, float SearchDistance, float SearchStep)
{
    internal static DaggerfallPursuitManeuverTuning Default { get; } = new(true, 2.5f, 1.5f, 2.25f, .8f, 2.75f, 10f, 1f);

    internal DaggerfallPursuitManeuverTuning Validate()
    {
        foreach (float value in new[] { RetreatDistance, StrafeDistance, RetreatMultiplier, TooCloseMultiplier, AdvanceDistanceMultiplier, SearchDistance, SearchStep })
            if (!float.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
        return this;
    }
}
