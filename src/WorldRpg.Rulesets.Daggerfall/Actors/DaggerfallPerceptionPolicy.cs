using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>
/// The ruleset facts that affect one enemy's read of the player. Engine geometry
/// is deliberately absent: the caller supplies the typed perception pair that
/// the Engine admitted for this update.
/// </summary>
/// <param name="SoundCarries">
/// Whether sound carries from the enemy to the player around walls, never through a shut door: asked only when the
/// enemy cannot see the player and a stealth check would otherwise be made. Null carries, as the donor's check does.
/// </param>
internal readonly record struct DaggerfallEnemyPerceptionContext(
    long GameMinute,
    int StealthSkill,
    int Personality,
    string? LanguageSkill,
    int LanguageSkillValue,
    bool TargetMovingLessThanHalfSpeed,
    bool TargetInsideDungeonCastle,
    bool TargetInvisible,
    bool TargetBlending,
    bool TargetShade,
    bool EnemySeesThroughInvisibility,
    bool TargetPacified,
    bool EnemyHostile,
    bool TargetWeaponSheathed,
    int ComprehendLanguagesBonus = 0,
    double Noise = 1d,
    Func<int, int>? RollPercent = null,
    bool IsWithinClassicSpawnRange = true,
    Func<bool>? SoundCarries = null)
{
    internal static DaggerfallEnemyPerceptionContext Default(long gameMinute) => new(
        gameMinute,
        StealthSkill: 0,
        Personality: 0,
        LanguageSkill: null,
        LanguageSkillValue: 0,
        TargetMovingLessThanHalfSpeed: false,
        TargetInsideDungeonCastle: false,
        TargetInvisible: false,
        TargetBlending: false,
        TargetShade: false,
        EnemySeesThroughInvisibility: false,
        TargetPacified: false,
        EnemyHostile: true,
        TargetWeaponSheathed: true);

    internal DaggerfallEnemyPerceptionContext Validate()
    {
        if (StealthSkill is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(StealthSkill));
        if (Personality is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(Personality));
        if (LanguageSkillValue is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(LanguageSkillValue));
        if (ComprehendLanguagesBonus < 0) throw new ArgumentOutOfRangeException(nameof(ComprehendLanguagesBonus));
        if (!double.IsFinite(Noise) || Noise < 0d) throw new ArgumentOutOfRangeException(nameof(Noise));
        if (LanguageSkill is not null && string.IsNullOrWhiteSpace(LanguageSkill)) throw new ArgumentException("A language skill must be null or non-blank.", nameof(LanguageSkill));
        return this;
    }
}

/// <summary>Mobile-specific source modifiers retained by the perception owner.</summary>
internal sealed record DaggerfallEnemyPerceptionSource(
    double SightRadius = DaggerfallPerceptionQueryDefaults.SightRadius,
    double HearingRadius = DaggerfallPerceptionQueryDefaults.HearingRadius,
    double SightModifier = 0d,
    double HearingModifier = 0d,
    bool SeesThroughInvisibility = false)
{
    internal DaggerfallEnemyPerceptionSource Validate()
    {
        if (!double.IsFinite(SightRadius) || SightRadius <= 0d) throw new ArgumentOutOfRangeException(nameof(SightRadius));
        if (!double.IsFinite(HearingRadius) || HearingRadius < 0d) throw new ArgumentOutOfRangeException(nameof(HearingRadius));
        if (!double.IsFinite(SightModifier)) throw new ArgumentOutOfRangeException(nameof(SightModifier));
        if (!double.IsFinite(HearingModifier)) throw new ArgumentOutOfRangeException(nameof(HearingModifier));
        double effectiveSightRadius = SightRadius + SightModifier;
        double effectiveHearingRadius = HearingRadius + HearingModifier;
        if (!double.IsFinite(effectiveSightRadius) || effectiveSightRadius <= 0d)
            throw new ArgumentOutOfRangeException(nameof(SightModifier));
        if (!double.IsFinite(effectiveHearingRadius) || effectiveHearingRadius < 0d)
            throw new ArgumentOutOfRangeException(nameof(HearingModifier));
        return this;
    }
}

/// <summary>One enemy's senses and durable disposition. Site changes clear only transient perception.</summary>
internal sealed class DaggerfallEnemyPerceptionMemory
{
    internal DaggerfallEnemyMotorMemory Motor { get; } = new();
    /// <summary>What a scored tactic remembers of its own choices; not saved.</summary>
    internal DaggerfallEnemyTacticMemory Tactic { get; } = new();
    internal bool Detected { get; set; }
    internal bool HasEncounteredPlayer { get; set; }
    internal bool LanguagePacified { get; set; }
    internal bool MagicallyPacified { get; set; }
    internal bool Passive { get; set; }
    internal int SpawnDistance { get; set; }
    internal bool WithinClassicSpawnRange { get; set; }
    /// <summary>
    /// Static classic dungeon placement truce: unalerted dungeon occupants do not fight each other off-camera until
    /// player proximity or luring/detection/provocation lifts the truce, keeping dungeons from self-clearing before arrival.
    /// </summary>
    internal bool LairTruce { get; set; }
    /// <summary>
    /// Opts this actor into natural-enemy creature-faction infighting freely (overland bands, staged faction clashes),
    /// independent of regional world conditions.
    /// </summary>
    internal bool FactionInfighting { get; set; }
    internal bool Pacified { get=>LanguagePacified || MagicallyPacified || (Passive && !ForcedHostile); set=>LanguagePacified=value; }
    internal bool ForcedHostile { get; set; }
    internal long? LastStealthCheckMinute { get; set; }
    internal long? LastDirectSightMinute { get; set; }
    /// <summary>Through this game minute the actor knows where its attacker is, having been struck; not saved.</summary>
    internal long? ProvokedUntilMinute { get; set; }
    /// <summary>The target this actor fled and leaves alone through <see cref="DisengagedUntilMinute"/> unless struck; not saved.</summary>
    internal long? DisengagedFrom { get; set; }
    internal long DisengagedUntilMinute { get; set; }

    /// <summary>Distance in metres at which player proximity activates a static dungeon placement out of <see cref="LairTruce"/>.</summary>
    internal const float LairTruceWakeRadius = 20f;

    /// <summary>Distance in metres at which an already-alerted natural enemy lured into sight breaks a dormant room occupant's <see cref="LairTruce"/>.</summary>
    internal const double LairTruceLureRadius = 8d;

    /// <summary>Whether the actor is still leaving <paramref name="target"/> alone at <paramref name="gameMinute"/>.</summary>
    internal bool LeavesAlone(long target, long gameMinute) => DisengagedFrom == target && gameMinute < DisengagedUntilMinute;

    /// <summary>Being struck ends a disengagement: the actor knows where its attacker is and answers it.</summary>
    internal void Reengage() => DisengagedFrom = null;

    /// <summary>
    /// Evaluates whether <see cref="LairTruce"/> still holds for this actor, lifting it permanently when the player
    /// enters wake proximity or alerts/lures/provokes the actor.
    /// </summary>
    internal bool RefreshLairTruce(bool withinWakeProximity, long gameMinute)
    {
        if (!LairTruce) return false;
        bool alerted = Detected || HasEncounteredPlayer || ForcedHostile
            || (ProvokedUntilMinute is long until && until >= gameMinute);
        if (alerted || withinWakeProximity)
        {
            LairTruce = false;
            return false;
        }
        return true;
    }

    internal void SetForcedHostile(bool hostile)
    {
        ForcedHostile = hostile;
        if (hostile)
        {
            Pacified = false;
            MagicallyPacified = false;
            // Attacking is already an encounter; language cannot pacify the same actor on its next detection.
            HasEncounteredPlayer = true;
            LairTruce = false;
        }
    }

    internal void Clear()
    {
        Detected = false;
        WithinClassicSpawnRange = false;
        HasEncounteredPlayer = LanguagePacified || ForcedHostile;
        // Hostility is durable gameplay state; site resets clear only transient perception.
        SetForcedHostile(ForcedHostile);
        LastStealthCheckMinute = null;
        LastDirectSightMinute = null;
        DisengagedFrom = null;
        Tactic.Clear();
    }
}

internal readonly record struct DaggerfallPacificationAttempt(
    string Skill,
    int Chance,
    int Roll,
    bool Succeeded);

/// <summary>Ruleset output consumed by the existing pursuit coordinator and skill-use owner.</summary>
internal sealed record DaggerfallEnemyPerceptionDecision(
    bool InSight,
    bool InEarshot,
    bool StealthCheckAttempted,
    bool Detected,
    bool BlockedByIllusion,
    bool Pacified,
    DaggerfallPacificationAttempt? Pacification,
    IReadOnlyList<DaggerfallSkillUse> SkillUses)
{
    internal bool PursuitVisible => Detected && !Pacified;
    /// <summary>The target these senses judged; the behaviour module sets it.</summary>
    internal long TargetId { get; init; }
}

/// <summary>
/// Daggerfall's senses decision over an Engine perception fact. The method keeps
/// the donor's ordering: direct sight, remembered hearing, then stealth, followed
/// by first-contact language pacification.
/// </summary>
internal static class DaggerfallPerceptionPolicy
{
    private const string StealthSkill = DaggerfallSkills.Stealth;

    internal static DaggerfallEnemyPerceptionDecision Evaluate(
        DaggerfallEnemyPerceptionMemory memory,
        PerceptionPair? pair,
        DaggerfallEnemyPerceptionSource source,
        DaggerfallEnemyPerceptionContext context,
        Func<int, int>? rollPercent = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(source);
        source.Validate();
        context.Validate();
        List<DaggerfallSkillUse> uses = [];

        if (context.TargetPacified)
            memory.Pacified = true;

        PerceptionPair observed = pair ?? default;
        bool hasPair = pair is not null;
        if (hasPair && (!double.IsFinite(observed.Distance) || observed.Distance < 0d))
            throw new ArgumentOutOfRangeException(nameof(pair), "A perception pair distance must be finite and non-negative.");
        bool inRange = hasPair && observed.Distance < source.SightRadius + source.SightModifier;
        bool physicalSight = inRange && observed.Kind == PerceptionPairKind.Visible;
        bool blockedByIllusion = false;
        if (!context.EnemySeesThroughInvisibility && !source.SeesThroughInvisibility)
        {
            if (context.TargetInvisible)
                blockedByIllusion = true;
            else if (context.TargetBlending)
                blockedByIllusion = !BreaksThrough(DaggerfallPerceptionQueryDefaults.BlendingBreakthroughChance, context, rollPercent);
            else if (context.TargetShade)
                blockedByIllusion = !BreaksThrough(DaggerfallPerceptionQueryDefaults.ShadeBreakthroughChance, context, rollPercent);
        }
        bool inSight = (physicalSight || hasPair && memory.ProvokedUntilMinute >= context.GameMinute) && !blockedByIllusion;
        if (inSight)
            memory.LastDirectSightMinute = context.GameMinute;

        bool inEarshot = !blockedByIllusion
            && physicalSight == false
            && memory.Detected
            && hasPair
            && observed.Kind != PerceptionPairKind.Occluded
            && observed.Distance < source.HearingRadius + source.HearingModifier
            && context.Noise > 0d;

        bool stealthAttempted = false;
        bool stealthDetected = false;
        if (!inSight && !inEarshot && !blockedByIllusion
            && context.IsWithinClassicSpawnRange
            && hasPair
            && observed.Distance <= DaggerfallPerceptionQueryDefaults.StealthMaximumDistance
            && !(context.TargetInsideDungeonCastle && !context.EnemyHostile)
            // The donor rolls stealth through any wall and behind the enemy's back; out of its sight, a shut door, or a
            // wall no sound goes round in reach, stops it.
            && (observed.Kind == PerceptionPairKind.Visible || context.SoundCarries?.Invoke() != false))
        {
            stealthDetected = StealthCheck(memory, context, observed.Distance, uses, rollPercent, out stealthAttempted);
        }

        bool detected = !blockedByIllusion && (inSight || inEarshot || stealthDetected);
        DaggerfallPacificationAttempt? pacification = null;
        if (detected && !memory.HasEncounteredPlayer)
        {
            memory.HasEncounteredPlayer = true;
            if (context.EnemyHostile && !memory.Pacified && context.LanguageSkill is { Length: > 0 } language)
            {
                pacification = TryPacification(language, context, rollPercent);
                if (pacification.Value.Succeeded)
                {
                    memory.Pacified = true;
                    uses.Add(new DaggerfallSkillUse(language, DaggerfallSkillUseReason.PacificationSucceeded, DaggerfallSkillUseOutcome.Succeeded));
                }
                else if (language is not DaggerfallSkills.Etiquette and not DaggerfallSkills.Streetwise)
                {
                    uses.Add(new DaggerfallSkillUse(language, DaggerfallSkillUseReason.PacificationFailed, DaggerfallSkillUseOutcome.Attempted));
                }
            }
        }

        memory.Detected = detected;
        return new(inSight, inEarshot, stealthAttempted, detected, blockedByIllusion, memory.Pacified, pacification, uses);
    }

    private static bool StealthCheck(
        DaggerfallEnemyPerceptionMemory memory,
        DaggerfallEnemyPerceptionContext context,
        double distance,
        List<DaggerfallSkillUse> uses,
        Func<int, int>? rollPercent,
        out bool attempted)
    {
        attempted = false;
        if (memory.LastStealthCheckMinute == context.GameMinute)
            return memory.Detected;

        // EnemySenses skips every other minute for a player moving at less than
        // half speed. A moving player already encountered by the enemy is always
        // detected in the donor path.
        if (context.TargetMovingLessThanHalfSpeed && (context.GameMinute & 1) == 1)
            return memory.Detected;
        // A moving player that has already been encountered stays detected in
        // the donor path. A slow player still gets the normal stealth roll on
        // even minutes; only odd minutes are skipped above. The live pursuit
        // seam does not let the same admitted minute's facing rejection replay
        // the direct sight that just ended.
        if (context.TargetMovingLessThanHalfSpeed
            && memory.HasEncounteredPlayer
            && memory.LastDirectSightMinute == context.GameMinute)
            return false;
        if (!context.TargetMovingLessThanHalfSpeed && memory.HasEncounteredPlayer)
            return true;

        memory.LastStealthCheckMinute = context.GameMinute;
        attempted = true;
        uses.Add(new DaggerfallSkillUse(StealthSkill, DaggerfallSkillUseReason.StealthCheck,
            DaggerfallSkillUseOutcome.Attempted, context.GameMinute));
        int chance = CalculateStealthChance(distance, context.StealthSkill);
        int roll = NormalizeRoll(rollPercent?.Invoke(100) ?? 0);
        // The donor's FailedRoll(chance) result is the detection result: chance
        // is the target's chance to remain hidden, without a final clamp.
        return roll >= chance;
    }

    private static DaggerfallPacificationAttempt TryPacification(
        string language,
        DaggerfallEnemyPerceptionContext context,
        Func<int, int>? rollPercent)
    {
        int roll = NormalizeRoll(rollPercent?.Invoke(200) ?? 0, 200);
        int chance = CalculateEnemyPacificationChance(language, context.LanguageSkillValue, context.Personality,
            context.TargetWeaponSheathed, context.ComprehendLanguagesBonus);
        bool succeeded = DaggerfallFormulaPolicy.CalculateEnemyPacification(language, context.LanguageSkillValue,
            context.Personality, context.TargetWeaponSheathed, context.ComprehendLanguagesBonus, roll);
        return new(language, chance, roll, succeeded);
    }

    private static bool BreaksThrough(
        int chance,
        DaggerfallEnemyPerceptionContext context,
        Func<int, int>? rollPercent)
    {
        int roll = NormalizeRoll(rollPercent?.Invoke(100) ?? 100);
        return roll < chance;
    }

    /// <summary>
    /// Donor <c>FormulaHelper.CalculateStealthChance</c>, expressed over the
    /// normalized Engine distance and the already-resolved player skill. The
    /// classic distance conversion intentionally truncates before the fixed
    /// point shift; callers own the random roll that compares this chance.
    /// </summary>
    internal static int CalculateStealthChance(float distanceToTarget, int targetStealthSkill) =>
        CalculateStealthChance((double)distanceToTarget, targetStealthSkill);

    internal static int CalculateStealthChance(double distanceToTarget, int targetStealthSkill)
    {
        if (!double.IsFinite(distanceToTarget) || distanceToTarget < 0d)
            throw new ArgumentOutOfRangeException(nameof(distanceToTarget));
        if (targetStealthSkill is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(targetStealthSkill));

        int classicDistance = checked((int)(distanceToTarget / DaggerfallPerceptionQueryDefaults.ClassicGlobalScale));
        return checked(2 * ((classicDistance * targetStealthSkill) >> 10));
    }

    internal static int CalculateEnemyPacificationChance(
        string languageSkill,
        int languageSkillValue,
        int personality,
        bool weaponSheathed,
        int comprehendLanguagesBonus = 0)
        => DaggerfallFormulaPolicy.CalculateEnemyPacificationChance(languageSkill, languageSkillValue, personality,
            weaponSheathed, comprehendLanguagesBonus);

    private static int NormalizeRoll(int value, int exclusiveMaximum = 100)
    {
        if (exclusiveMaximum <= 0) throw new ArgumentOutOfRangeException(nameof(exclusiveMaximum));
        return Math.Clamp(value, 0, exclusiveMaximum - 1);
    }
}

/// <summary>
/// Read-only Engine perception adapter. It leaves geometry and occlusion to
/// Engine, then projects Daggerfall's senses decision into the existing generic
/// pursuit receipt so pursuit does not grow a second AI loop.
/// </summary>
internal sealed class DaggerfallEnemyPerceptionService : IPerceptionService
{
    private readonly IPerceptionService _inner;
    private readonly Func<long, PerceptionReadoutResult, PerceptionReadoutResult> _filter;

    internal DaggerfallEnemyPerceptionService(
        IPerceptionService inner,
        Func<long, PerceptionReadoutResult, PerceptionReadoutResult> filter)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _filter = filter ?? throw new ArgumentNullException(nameof(filter));
    }

    public PerceptionReadoutResult QueryVisibility(PerceptionQueryRequest request)
    {
        PerceptionReadoutResult receipt = _inner.QueryVisibility(request);
        if (request.Observers.Length != 1 || request.Targets.Length != 1)
            return receipt;
        ulong observer = request.Observers.Span[0].Entity;
        if (observer > long.MaxValue)
            return receipt;
        return _filter((long)observer, receipt);
    }
}
