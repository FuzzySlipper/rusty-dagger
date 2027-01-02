using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Walking;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>
/// The ruleset facts that affect one enemy's read of the player under Rusty Worlds' <see cref="Noticing"/>.
/// Stealth, lighting, weather, crouching, movement speed, illusions, and first-contact language pacification
/// feed into Worlds' continuous awareness model rather than the retired donor stealth roll.
/// </summary>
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
    Func<bool>? SoundCarries = null,
    bool TargetCrouched = false,
    float AmbientLight = 1f,
    DaggerfallWeatherKind Weather = DaggerfallWeatherKind.Sunny)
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
        if (!float.IsFinite(AmbientLight) || AmbientLight < 0f) throw new ArgumentOutOfRangeException(nameof(AmbientLight));
        if (LanguageSkill is not null && string.IsNullOrWhiteSpace(LanguageSkill)) throw new ArgumentException("A language skill must be null or non-blank.", nameof(LanguageSkill));
        return this;
    }
}

/// <summary>Effective sight and hearing summary reported for overlays and actor inspection.</summary>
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
    internal bool Pacified { get => LanguagePacified || MagicallyPacified || (Passive && !ForcedHostile); set => LanguagePacified = value; }
    internal bool ForcedHostile { get; set; }
    internal long? LastStealthCheckMinute { get; set; }
    internal long? LastDirectSightMinute { get; set; }
    /// <summary>Through this game minute the actor knows where its attacker is, having been struck; not saved.</summary>
    internal long? ProvokedUntilMinute { get; set; }
    /// <summary>The target this actor fled and leaves alone through <see cref="DisengagedUntilMinute"/> unless struck; not saved.</summary>
    internal long? DisengagedFrom { get; set; }
    internal long DisengagedUntilMinute { get; set; }
    /// <summary>Continuous Rusty Worlds awareness accumulation for this watcher's active target (0..1); not saved.</summary>
    internal float AwarenessProgress { get; set; }
    /// <summary>True when a packmate's cry alerted this actor through Worlds' <see cref="Noticing"/> + <see cref="Knowledge"/>; not saved.</summary>
    internal bool AlertedByPack { get; set; }
    /// <summary>Whether this actor has already called out to nearby packmates during the current sighting; not saved.</summary>
    internal bool CalledPack { get; set; }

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
        AwarenessProgress = 0f;
        AlertedByPack = false;
        CalledPack = false;
        Tactic.Clear();
    }
}

internal readonly record struct DaggerfallPacificationAttempt(
    string Skill,
    int Chance,
    int Roll,
    bool Succeeded);

/// <summary>Ruleset output consumed by the pursuit coordinator, overlays, and skill-use owner.</summary>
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
/// Rusty Worlds <see cref="Noticing"/> and <see cref="Knowledge"/> owner for Daggerfall enemy senses (DEC-14).
/// Feeds Daggerfall lighting, weather, crouching, movement speed, Stealth skill, illusions, and pack cries into
/// Worlds' <see cref="Influencing"/>, <see cref="Noticing"/>, and <see cref="Knowledge"/> while keeping Daggerfall's
/// first-contact language pacification rule.
/// </summary>
internal sealed class DaggerfallEnemyNoticing
{
    private const string StealthSkill = DaggerfallSkills.Stealth;
    private const string PlayerThingId = "player";
    internal const float PackCallRadius = 14f;
    private const float StealthTrainingRadius = 25f;

    internal static readonly Taking DefaultTaking = new()
    {
        Fades = .05f,
        Warns = 0f,
        Follows = 1.5f,
        Chance = 0f,
    };

    private readonly Knowledge _knowledge;
    private readonly Noticing? _noticing;
    private readonly Barriers? _barriers;
    private readonly Rules? _rules;
    private double _clockSeconds;

    internal DaggerfallEnemyNoticing(Barriers? barriers = null)
    {
        _barriers = barriers;
        _knowledge = new Knowledge(new KnowingRules());
        if (barriers is not null)
        {
            _rules = new Rules();
            _noticing = new Noticing(_rules, barriers, _knowledge);
        }
    }

    internal Knowledge Knowledge => _knowledge;
    internal Noticing? Noticing => _noticing;

    /// <summary>Advances the noticing clock and steps Worlds' <see cref="Noticing"/> when barriers are bound.</summary>
    internal void Step(double deltaSeconds, IReadOnlyList<Watcher>? watchers = null, IReadOnlyList<Subject>? subjects = null)
    {
        if (deltaSeconds > 0d) _clockSeconds += deltaSeconds;
        if (_noticing is null || _rules is null) return;
        _rules.SetFrame(watchers ?? [], subjects ?? []);
        _noticing.Step(_clockSeconds);
    }

    /// <summary>Records an immediate touch/provocation in Worlds' <see cref="Noticing"/> and <see cref="Knowledge"/>.</summary>
    internal void Touch(long actorId, long attackerId, Vector3 attackerPosition)
    {
        string watcherId = Key(actorId);
        string subjectId = attackerId == DaggerfallActorIdentity.PlayerEntityId ? PlayerThingId : Key(attackerId);
        _noticing?.Touches(watcherId, subjectId, _clockSeconds);
        _knowledge.Learns(watcherId, new Account(subjectId, "struck")
        {
            By = subjectId,
            At = _clockSeconds,
            Where = new Spot("active", attackerPosition),
        }, How.Felt, _clockSeconds);
    }

    /// <summary>
    /// Broadcasts a pack call cry through Worlds' <see cref="Noticing.Sounds"/> (<see cref="Sound.Tells"/> = true) and
    /// <see cref="Knowledge.Hears"/> so nearby same-team allies hear the call unless blocked by a shut door or wall.
    /// </summary>
    internal IReadOnlyList<long> CallPack(long callerId, Vector3 callerPosition, long targetId, Vector3 targetPosition,
        IEnumerable<(long ActorId, Vector3 Position, bool Eligible)> allies)
    {
        string callerKey = Key(callerId);
        string targetKey = targetId == DaggerfallActorIdentity.PlayerEntityId ? PlayerThingId : Key(targetId);
        Learned call = _knowledge.Learns(callerKey, new Account(targetKey, "spotted")
        {
            By = targetKey,
            At = _clockSeconds,
            Where = new Spot("active", targetPosition),
        }, How.Saw, _clockSeconds);

        _noticing?.Sounds(new Sound(callerKey, callerPosition, PackCallRadius, call.Account) { Tells = true }, _clockSeconds);

        List<long> alerted = [];
        float radiusSq = PackCallRadius * PackCallRadius;
        foreach ((long allyId, Vector3 allyPos, bool eligible) in allies)
        {
            if (allyId == callerId || !eligible) continue;
            float distSq = Vector3.DistanceSquared(callerPosition, allyPos);
            if (distSq > radiusSq) continue;
            if (_barriers is not null)
            {
                float heard = _barriers.Heard(callerPosition + Vector3.UnitY * 0.8f, allyPos + Vector3.UnitY * 0.8f);
                if (heard <= 0f) continue;
            }
            _knowledge.Hears(Key(allyId), callerKey, call.Account, How.Told, _clockSeconds);
            alerted.Add(allyId);
        }
        return alerted;
    }

    /// <summary>Shifts remembered positions when the exterior world origin rebases.</summary>
    internal void MoveOrigin(Vector3 delta) => _noticing?.MoveOrigin(delta);

    /// <summary>Forgets transient noticing state for one actor.</summary>
    internal void Forget(long actorId)
    {
        string key = Key(actorId);
        _noticing?.Forget(key);
        _knowledge.Forget(key);
    }

    /// <summary>Clears transient noticing state on site transition.</summary>
    internal void Clear()
    {
        foreach (string holder in _knowledge.Holders.ToArray())
        {
            _noticing?.Forget(holder);
            _knowledge.Forget(holder);
        }
    }

    /// <summary>Weather sight visibility multiplier (1.0 sunny/cloudy down to 0.5 fog/thunder).</summary>
    internal static float WeatherSightFactor(DaggerfallWeatherKind weather) => weather switch
    {
        DaggerfallWeatherKind.Fog or DaggerfallWeatherKind.Thunder => 0.5f,
        DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Snow => 0.7f,
        DaggerfallWeatherKind.Overcast => 0.9f,
        _ => 1f,
    };

    /// <summary>Weather hearing multiplier (rain and thunder drown footsteps).</summary>
    internal static float WeatherSoundFactor(DaggerfallWeatherKind weather) => weather switch
    {
        DaggerfallWeatherKind.Thunder => 0.55f,
        DaggerfallWeatherKind.Rain => 0.65f,
        DaggerfallWeatherKind.Snow => 0.85f,
        _ => 1f,
    };

    /// <summary>Continuous Stealth-skill sight modifier fed into Worlds' <see cref="Influences"/> (1.0 at 0, 0.3 at 100).</summary>
    internal static float StealthSightFactor(int stealthSkill) => 1f - 0.7f * Math.Clamp(stealthSkill, 0, 100) / 100f;

    /// <summary>Continuous Stealth-skill sound modifier fed into Worlds' <see cref="Influences"/> (1.0 at 0, 0.35 at 100).</summary>
    internal static float StealthSoundFactor(int stealthSkill) => 1f - 0.65f * Math.Clamp(stealthSkill, 0, 100) / 100f;

    /// <summary>
    /// Computes how quickly a watcher notices a visible subject per second using Rusty Worlds'
    /// <see cref="Influencing.Sight"/> plus Daggerfall's weather and Stealth skill modifiers.
    /// </summary>
    internal static float SightBrings(double distanceMetres, double facingCosine, DaggerfallEnemyPerceptionContext context)
    {
        float d = MathF.Max(0.1f, (float)distanceMetres);
        float cos = Math.Clamp((float)facingCosine, -1f, 1f);
        float sin = MathF.Sqrt(MathF.Max(0f, 1f - cos * cos));
        Watcher watcher = new("w", new Gaze(Vector3.Zero, -Vector3.UnitZ));
        Vector3 subjectPos = new(sin * d, 0f, -cos * d);
        Subject subject = new(new Thing(PlayerThingId, ThingKind.Someone, subjectPos, new BodySize(0.3f, context.TargetCrouched ? 1.1f : 1.75f)))
        {
            Speed = (float)context.Noise,
            Crouched = context.TargetCrouched,
            Light = Math.Clamp(context.AmbientLight, 0.05f, 1f),
        };
        Influences influences = new();
        Influencing.Sight(watcher, subject, d, influences);
        // Hostile combatants keep watch like sentries (Worlds' Influencing.Open) so plain-sight foes are spotted across bow range (~51m).
        if (context.EnemyHostile)
            influences.Add("sentry", 2f);
        influences.Add("weather", WeatherSightFactor(context.Weather));
        influences.Add("stealth", StealthSightFactor(context.StealthSkill));
        return influences.All;
    }

    /// <summary>
    /// Effective hearing carry distance in metres from movement noise, crouching, weather, and Stealth skill.
    /// </summary>
    internal static double HearingCarryMetres(DaggerfallEnemyPerceptionContext context)
    {
        if (context.Noise <= 0d) return 0d;
        // Standing still = 0; creeping = ~6 m; walking = ~12 m; running = up to 24 m before Stealth/weather.
        double baseCarry = context.TargetMovingLessThanHalfSpeed
            ? Math.Clamp(context.Noise * 4d, 2.5d, 8d)
            : Math.Clamp(6d + context.Noise * 3.5d, 10d, DaggerfallPerceptionQueryDefaults.HearingRadius);
        double crouchFactor = context.TargetCrouched ? 0.5d : 1d;
        return baseCarry * crouchFactor * WeatherSoundFactor(context.Weather) * StealthSoundFactor(context.StealthSkill);
    }

    /// <summary>
    /// Evaluates one watcher's perception of its target using Rusty Worlds' <see cref="Influencing"/>,
    /// continuous <see cref="Aware"/> accumulation, <see cref="Knowledge"/>, illusions, and first-contact language pacification.
    /// </summary>
    internal DaggerfallEnemyPerceptionDecision Evaluate(
        long actorId,
        DaggerfallEnemyPerceptionMemory memory,
        PerceptionPair? pair,
        DaggerfallEnemyPerceptionContext context,
        float deltaSeconds = 1f / 60f)
    {
        ArgumentNullException.ThrowIfNull(memory);
        context.Validate();
        List<DaggerfallSkillUse> uses = [];

        if (context.TargetPacified)
            memory.Pacified = true;

        PerceptionPair observed = pair ?? default;
        bool hasPair = pair is not null;
        if (hasPair && (!double.IsFinite(observed.Distance) || observed.Distance < 0d))
            throw new ArgumentOutOfRangeException(nameof(pair), "A perception pair distance must be finite and non-negative.");

        bool blockedByIllusion = false;
        if (!context.EnemySeesThroughInvisibility)
        {
            if (context.TargetInvisible)
                blockedByIllusion = true;
            else if (context.TargetBlending)
                blockedByIllusion = !BreaksThrough(DaggerfallPerceptionQueryDefaults.BlendingBreakthroughChance, context);
            else if (context.TargetShade)
                blockedByIllusion = !BreaksThrough(DaggerfallPerceptionQueryDefaults.ShadeBreakthroughChance, context);
        }

        bool provoked = hasPair && memory.ProvokedUntilMinute >= context.GameMinute;
        bool physicalVisible = hasPair
            && observed.Kind == PerceptionPairKind.Visible
            && observed.Distance < DaggerfallPerceptionQueryDefaults.SightRadius;

        float sightBrings = physicalVisible && !blockedByIllusion
            ? SightBrings(observed.Distance, observed.FacingCosine, context)
            : 0f;

        // Continuous awareness accumulation (Worlds Aware model: adds up at brings - fades, fades when unseen).
        bool sneaking = context.TargetCrouched || context.StealthSkill >= 50 || context.AmbientLight < 0.5f || context.Weather is DaggerfallWeatherKind.Fog or DaggerfallWeatherKind.Thunder;
        bool inSight = false;
        if (!blockedByIllusion)
        {
            if (provoked)
            {
                memory.AwarenessProgress = 1f;
                inSight = true;
            }
            else if (physicalVisible && sightBrings > DefaultTaking.Fades)
            {
                if (!sneaking)
                {
                    // Plain sight in open light without sneaking notices immediately anywhere inside Worlds' sight floor.
                    memory.AwarenessProgress = 1f;
                    inSight = true;
                }
                else
                {
                    memory.AwarenessProgress = Math.Clamp(memory.AwarenessProgress + (sightBrings - DefaultTaking.Fades) * MathF.Max(deltaSeconds, 1f / 60f), 0f, 1f);
                    inSight = memory.AwarenessProgress >= 1f - 1e-4f || (memory.Detected && sightBrings >= DefaultTaking.Fades * 2f);
                }
            }
            else
            {
                memory.AwarenessProgress = Math.Clamp(memory.AwarenessProgress - DefaultTaking.Fades * MathF.Max(deltaSeconds, 1f / 60f), 0f, 1f);
            }
        }
        else
        {
            memory.AwarenessProgress = 0f;
        }

        if (inSight)
            memory.LastDirectSightMinute = context.GameMinute;

        // Hearing via Worlds' sound carry + Barriers / SoundCarries (shut doors block sound!).
        bool inEarshot = false;
        if (!inSight && !blockedByIllusion && hasPair && context.Noise > 0d)
        {
            double carry = HearingCarryMetres(context);
            if (observed.Distance < carry)
            {
                bool soundPasses = observed.Kind != PerceptionPairKind.Occluded || context.SoundCarries?.Invoke() == true;
                // When behind the enemy's back with an explicit SoundCarries check (e.g. shut door), respect it too.
                if (observed.Kind == PerceptionPairKind.FacingRejected && context.SoundCarries is not null && !context.SoundCarries())
                    soundPasses = false;
                if (soundPasses && (memory.Detected || observed.Distance < carry * 0.75d))
                {
                    inEarshot = true;
                    memory.AwarenessProgress = 1f;
                }
            }
        }

        // Pack cry awareness learned through Worlds' Knowledge.Hears.
        bool packAlerted = !blockedByIllusion && memory.AlertedByPack;

        bool detected = !blockedByIllusion && (inSight || inEarshot || packAlerted);
        if (detected)
        {
            memory.AlertedByPack = false;
            _knowledge.Learns(Key(actorId), new Account(PlayerThingId, inSight ? "seen" : inEarshot ? "heard" : "alerted")
            {
                By = PlayerThingId,
                At = _clockSeconds,
            }, inSight ? How.Saw : How.Heard, _clockSeconds);
        }

        // Stealth skill progression: evading a nearby enemy while sneaking/hidden trains Stealth once per game minute.
        bool stealthAttempted = false;
        if (!detected && !blockedByIllusion && hasPair && observed.Distance <= StealthTrainingRadius
            && (context.TargetCrouched || context.StealthSkill > 0 || context.TargetMovingLessThanHalfSpeed)
            && !(context.TargetInsideDungeonCastle && !context.EnemyHostile)
            && memory.LastStealthCheckMinute != context.GameMinute)
        {
            memory.LastStealthCheckMinute = context.GameMinute;
            stealthAttempted = true;
            uses.Add(new DaggerfallSkillUse(StealthSkill, DaggerfallSkillUseReason.StealthCheck,
                DaggerfallSkillUseOutcome.Attempted, context.GameMinute));
        }

        // Daggerfall's unique first-contact language pacification rule.
        DaggerfallPacificationAttempt? pacification = null;
        if (detected && !memory.HasEncounteredPlayer)
        {
            memory.HasEncounteredPlayer = true;
            if (context.EnemyHostile && !memory.Pacified && context.LanguageSkill is { Length: > 0 } language)
            {
                pacification = TryPacification(language, context);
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

    internal static int CalculateEnemyPacificationChance(
        string languageSkill,
        int languageSkillValue,
        int personality,
        bool weaponSheathed,
        int comprehendLanguagesBonus = 0)
        => DaggerfallFormulaPolicy.CalculateEnemyPacificationChance(languageSkill, languageSkillValue, personality,
            weaponSheathed, comprehendLanguagesBonus);

    private static DaggerfallPacificationAttempt TryPacification(string language, DaggerfallEnemyPerceptionContext context)
    {
        int roll = Math.Clamp(context.RollPercent?.Invoke(200) ?? 0, 0, 199);
        int chance = CalculateEnemyPacificationChance(language, context.LanguageSkillValue, context.Personality,
            context.TargetWeaponSheathed, context.ComprehendLanguagesBonus);
        bool succeeded = DaggerfallFormulaPolicy.CalculateEnemyPacification(language, context.LanguageSkillValue,
            context.Personality, context.TargetWeaponSheathed, context.ComprehendLanguagesBonus, roll);
        return new(language, chance, roll, succeeded);
    }

    private static bool BreaksThrough(int chance, DaggerfallEnemyPerceptionContext context)
    {
        int roll = Math.Clamp(context.RollPercent?.Invoke(100) ?? 100, 0, 99);
        return roll < chance;
    }

    private static string Key(long actorId) => $"actor:{actorId}";

    private sealed class KnowingRules : IKnowingRules
    {
        public double Lasts(string holder, Learned learned) => 120d;
    }

    private sealed class Rules : INoticingRules
    {
        private IReadOnlyList<Watcher> _watchers = [];
        private IReadOnlyList<Subject> _subjects = [];

        internal void SetFrame(IReadOnlyList<Watcher> watchers, IReadOnlyList<Subject> subjects)
        {
            _watchers = watchers;
            _subjects = subjects;
        }

        public void Watchers(List<Watcher> watchers) => watchers.AddRange(_watchers);
        public void Subjects(List<Subject> subjects) => subjects.AddRange(_subjects);
        public bool Minds(in Watcher watcher, in Subject subject) => watcher.Id != subject.Thing.Id;
        public Account Knows(in Watcher watcher, in Subject subject, double at) =>
            new(subject.Thing.Id, "seen") { By = subject.Thing.Id, At = at, Where = SpotOf(subject.Thing) };
        public Spot? SpotOf(in Thing thing) => new Spot("active", thing.Feet);
        public Taking By(string watcher) => DefaultTaking;
    }
}

/// <summary>
/// Read-only Engine perception adapter. It leaves geometry and occlusion to
/// Engine, then projects Daggerfall's Worlds-backed noticing decision into the
/// pursuit receipt.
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
