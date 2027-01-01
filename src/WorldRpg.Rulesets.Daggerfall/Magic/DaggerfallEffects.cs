using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Walking;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>What kind of delivery bundle owns an active effect, matching the donor's separate incumbent classes.</summary>
internal enum DaggerfallEffectBundleKind
{
    None,
    Spell,
    HeldMagicItem,
    Potion,
}

/// <summary>Compiled movement-protection policy carried by an active Daggerfall effect.</summary>
internal readonly record struct DaggerfallMovementProtection(
    bool PreventsFallDamage,
    bool GrantsLevitation = false,
    bool GrantsWaterWalking = false,
    bool GrantsWaterBreathing = false,
    bool EnhancesClimbing = false,
    bool EnhancesJumping = false,
    bool GrantsSlowfall = false)
{
    internal static DaggerfallMovementProtection None => default;

    internal DaggerfallMovementProtection Combine(DaggerfallMovementProtection other) => new(
        PreventsFallDamage || other.PreventsFallDamage,
        GrantsLevitation || other.GrantsLevitation,
        GrantsWaterWalking || other.GrantsWaterWalking,
        GrantsWaterBreathing || other.GrantsWaterBreathing,
        EnhancesClimbing || other.EnhancesClimbing,
        EnhancesJumping || other.EnhancesJumping,
        GrantsSlowfall || other.GrantsSlowfall);
}

/// <summary>Compiled definition of one Daggerfall effect family, powered by Rusty Worlds' <see cref="Bodies"/>.</summary>
internal sealed record DaggerfallEffectDefinition(
    string Key,
    string LikeKind,
    SecondDose Second,
    Func<DaggerfallActiveEffect, IEnumerable<Action>>? Apply = null,
    Action<DaggerfallActiveEffect>? MagicRound = null,
    Func<DaggerfallActiveEffect, IEnumerable<Action>>? Resume = null,
    DaggerfallMovementProtection MovementProtection = default,
    DaggerfallPerceptionEffectState Perception = default,
    Func<DaggerfallActiveEffect, DaggerfallMagicDefense>? MagicDefense = null,
    DaggerfallSpellBinding? Spell = null,
    DaggerfallEffectFeedback Feedback = DaggerfallEffectFeedback.None,
    Action<DaggerfallActiveEffect, JsonElement>? RefreshState = null,
    Func<JsonElement, JsonElement, bool>? IncumbentSettingsMatch = null,
    bool SourceScopedIncumbent = false,
    ActorControlRestrictions ControlRestrictions = default,
    DaggerfallDoorMagic DoorMagic = DaggerfallDoorMagic.None,
    Func<DaggerfallActiveEffect, DaggerfallPerceptionEffectState>? LivePerception = null,
    DaggerfallDetection Detection = DaggerfallDetection.None,
    bool ShowSpellIcon = true,
    Func<DaggerfallEffectDefinition, bool>? IncumbentDefinitionMatch = null,
    Func<Effect, double>? Most = null,
    Func<JsonElement, double>? ReadStrength = null,
    double? Every = 1,
    bool RunInitialRound = true,
    Action<DaggerfallActiveEffect, Ending>? OnEnded = null)
{
    internal bool HasCustomMatching =>
        IncumbentSettingsMatch is not null || IncumbentDefinitionMatch is not null || SourceScopedIncumbent;

    internal bool MatchesIncumbent => Second != SecondDose.Beside || IncumbentSettingsMatch is not null;
}

internal static class DaggerfallSecondDoseExtensions
{
    internal static bool IsBeside(this SecondDose second) => second == SecondDose.Beside;
    internal static bool IsMerge(this SecondDose second) =>
        second != SecondDose.Beside && second != SecondDose.Replaces && second != SecondDose.LongerOne && second != SecondDose.Nothing;
    internal static string KeyTag(this SecondDose second) => second == SecondDose.Beside ? "B"
        : second == SecondDose.Replaces ? "R"
        : second == SecondDose.LongerOne ? "L"
        : second == SecondDose.Nothing ? "N"
        : $"M{(int)second.Time}{(int)second.Strength}";
}

/// <summary>Explicit catalog of compiled Daggerfall effect definitions.</summary>
internal sealed class DaggerfallEffectCatalog
{
    private readonly Dictionary<string, DaggerfallEffectDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Type, int SubType), DaggerfallEffectDefinition> _spells = [];

    internal static DaggerfallEffectCatalog Empty { get; } = new([]);

    internal DaggerfallEffectCatalog(IEnumerable<DaggerfallEffectDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        foreach (DaggerfallEffectDefinition definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentException.ThrowIfNullOrWhiteSpace(definition.Key);
            ArgumentException.ThrowIfNullOrWhiteSpace(definition.LikeKind);
            if (!_definitions.TryAdd(definition.Key, definition))
                throw new ArgumentException($"Duplicate Daggerfall effect definition '{definition.Key}'.", nameof(definitions));
            if (definition.Spell is { } spell && !_spells.TryAdd((spell.Type, spell.SubType), definition))
                throw new ArgumentException($"Duplicate Daggerfall spell binding {spell.Type}:{spell.SubType}.", nameof(definitions));
        }
    }

    internal DaggerfallEffectDefinition Require(string key) =>
        _definitions.TryGetValue(key, out DaggerfallEffectDefinition? definition)
            ? definition
            : throw new ArgumentException($"Unknown Daggerfall effect definition '{key}'.", nameof(key));

    internal DaggerfallEffectDefinition? TryResolveSpell(int type, int subType) =>
        _spells.GetValueOrDefault((type, subType));

    internal bool TryResolveSpell(DaggerfallSpellEffectDefinition setting, [NotNullWhen(true)] out DaggerfallEffectDefinition? definition)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return _spells.TryGetValue((setting.Type, setting.SubType), out definition);
    }

    internal IEnumerable<DaggerfallEffectDefinition> SpellDefinitions => _spells.Values;

    internal static string Label(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        string words = key.Replace('-', ' ');
        return char.ToUpperInvariant(words[0]) + words[1..];
    }
}

/// <summary>Admission request for a compiled Daggerfall effect.</summary>
internal sealed record DaggerfallEffectRequest(
    string Instance,
    string EffectKey,
    string Source,
    long? CasterId,
    long TargetId,
    string Settings,
    string? Element,
    ulong? ItemId,
    ushort Stacks,
    uint? RemainingRounds,
    JsonElement State)
{
    internal string? BundleId { get; init; }
    internal long BundleSequence { get; init; }
    internal string? BundleName { get; init; }
    internal DaggerfallEffectBundleKind BundleKind { get; init; }

    /// <summary>Continuous duration in game minutes, used when an effect is timed directly in minutes (e.g. blessings, poisons) rather than classic spell rounds.</summary>
    internal double? DurationMinutes { get; init; }

    /// <summary>Onset delay in game minutes before the effect begins (e.g. poisons).</summary>
    internal double AfterMinutes { get; init; }

    /// <summary>Initial Worlds effect strength (e.g. shield pool, attribute drain magnitude).</summary>
    internal double Strength { get; init; } = 1d;

    /// <summary>Optional override of the Worlds <see cref="EffectKind.Same"/> key (e.g. poison residue effects that live beside a running poison).</summary>
    internal string? SameOverride { get; init; }

    /// <summary>Optional override of <see cref="DaggerfallEffectDefinition.Second"/> (e.g. poison residue effects using <see cref="SecondDose.Beside"/>).</summary>
    internal SecondDose? SecondOverride { get; init; }

    /// <summary>Optional override disabling periodic ticking (e.g. completed poison residue holding persisting attribute damage).</summary>
    internal bool SuppressPeriodic { get; init; }
}

internal enum DaggerfallEffectAdmissionOutcome
{
    Started,
    Replaced,
    Refreshed,
    Rejected,
    NoMatch,
    TargetUnavailable,
    SourceUnavailable,
}

/// <summary>Live Daggerfall effect backed by a Rusty Worlds <see cref="Effect"/> inside <see cref="Bodies"/>.</summary>
internal sealed class DaggerfallActiveEffect
{
    private readonly Func<double> _clock;
    private readonly Func<Actor?> _caster;

    internal DaggerfallActiveEffect(
        DaggerfallEffectDefinition definition,
        Effect worldsEffect,
        EffectInstanceId instance,
        string source,
        long? casterId,
        long targetId,
        ulong? itemId,
        Actor target,
        Func<Actor?> caster,
        string settings,
        string? element,
        ushort stacks,
        JsonElement state,
        Func<double> clock,
        string? bundleId = null,
        long bundleSequence = 0,
        string? bundleName = null,
        DaggerfallEffectBundleKind bundleKind = DaggerfallEffectBundleKind.None,
        string? sameOverride = null,
        SecondDose? secondOverride = null,
        bool suppressPeriodic = false)
    {
        Definition = definition;
        WorldsEffect = worldsEffect;
        Instance = instance;
        Source = source;
        CasterId = casterId;
        TargetId = targetId;
        ItemId = itemId;
        Target = target;
        _caster = caster;
        Settings = settings;
        Element = element;
        Stacks = stacks;
        State = state.Clone();
        _clock = clock;
        BundleId = bundleId;
        BundleSequence = bundleSequence;
        BundleName = bundleName;
        BundleKind = bundleKind;
        SameOverride = sameOverride;
        SecondOverride = secondOverride;
        SuppressPeriodic = suppressPeriodic;
    }

    internal DaggerfallEffectDefinition Definition { get; }
    internal Effect WorldsEffect { get; set; }
    internal EffectInstanceId Instance { get; }
    internal string Source { get; }
    internal long? CasterId { get; }
    internal long TargetId { get; }
    internal ulong? ItemId { get; }
    internal Actor Target { get; }
    internal Actor? Caster => _caster();
    internal Actor SourceActor => _caster() ?? Target;
    internal string Settings { get; }
    internal string? Element { get; }
    internal ushort Stacks { get; }
    internal string? BundleId { get; }
    internal long BundleSequence { get; }
    internal string? BundleName { get; }
    internal DaggerfallEffectBundleKind BundleKind { get; }
    internal string? SameOverride { get; }
    internal SecondDose? SecondOverride { get; }
    internal bool SuppressPeriodic { get; }
    internal JsonElement State { get; set; }
    internal bool ExpireAfterCurrentRound { get; set; }
    internal DaggerfallEffectAdmissionOutcome? InitialOutcome { get; set; }
    internal List<Action> Cleanups { get; } = [];
    internal bool SuppressOutcome { get; set; }
    internal bool CleanedUp { get; set; }

    /// <summary>Remaining time in game minutes directly from Worlds' <see cref="Effect.Left"/>, or null when indefinite.</summary>
    internal double? RemainingMinutes => WorldsEffect.Left(_clock());

    /// <summary>Remaining whole magic rounds (1 round = 1 game minute), or null when indefinite.</summary>
    internal uint? RemainingRounds => RemainingMinutes is double left
        ? checked((uint)Math.Max(0L, (long)Math.Ceiling(left - 1e-6)))
        : null;

    internal bool HasBegun => WorldsEffect.Begun;

    internal DaggerfallActiveEffectSave ToSave() => new(
        Instance.Value,
        Definition.Key,
        Source,
        CasterId,
        TargetId,
        Settings,
        Element,
        ItemId,
        Stacks,
        State.Clone(),
        WorldsEffect.Number,
        WorldsEffect.Strength,
        WorldsEffect.First,
        WorldsEffect.Begins,
        WorldsEffect.Lasts,
        WorldsEffect.Times,
        WorldsEffect.Begun)
    {
        BundleId = BundleId,
        BundleName = BundleName,
        BundleKind = BundleKind,
        BundleSequence = BundleSequence,
        Taken = WorldsEffect.Taken,
        WaitsSince = WorldsEffect.WaitsSince,
        SameOverride = SameOverride,
        SuppressPeriodic = SuppressPeriodic,
    };
}

/// <summary>
/// Canonical owner of Daggerfall active effects, powered by Rusty Worlds' <see cref="Bodies"/>.
/// Timed effects (spells, potions, worn magic items, poisons, diseases, temple blessings, infections,
/// and curses) run on one continuous game-minute clock with no two-day catch-up limit.
/// </summary>
internal sealed class DaggerfallEffects : IDisposable, IDaggerfallMovementEffects, IActorMaker<ConditionState, string>, IRosterRules, IHarmRules, IBodyRules
{
    private const string Place = "daggerfall";
    private static readonly TrackId HealthTrack = TrackId.Parse(DaggerfallMechanicsIds.Health.Value);

    private readonly ActorsState _actors;
    private readonly DaggerfallEffectCatalog _catalog;
    private readonly EntityStore _bodiesStore = new();
    private readonly Ledger<ConditionState, string> _ledger;
    private readonly Roster _roster;
    private readonly Harm _harm;
    private readonly Bodies _bodies;

    private readonly Dictionary<string, EffectKind> _kinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DaggerfallActiveEffect> _byInstance = new(StringComparer.Ordinal);
    private readonly Dictionary<Effect, DaggerfallActiveEffect> _byWorldsEffect = new(ReferenceEqualityComparer.Instance);
    private readonly List<DaggerfallActiveEffect> _ordered = [];

    private readonly HashSet<long> _admittedActors = [];
    private long _bucketSequence;
    private long _nextEffectNumber;
    private bool _trackCalendarDays;
    private (long TargetId, DaggerfallHeldEnchantments Held)? _heldDefense;
    private Func<long, DaggerfallMagicDefense>? _careerDefense;

    // Pending context while Bodies.Give is running Began/Ended synchronously on Start.
    private PendingStart? _pendingStart;
    private List<string>? _replacedDuringGive;

    internal DaggerfallEffects(ActorsState actors, DaggerfallEffectCatalog catalog, double initialClockMinutes = 0d)
    {
        _actors = actors ?? throw new ArgumentNullException(nameof(actors));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        if (!double.IsFinite(initialClockMinutes) || initialClockMinutes < 0d)
            throw new ArgumentOutOfRangeException(nameof(initialClockMinutes));

        _bodiesStore.Register(EngineComponentTypes.Transform);
        _ledger = new Ledger<ConditionState, string>(this);
        _roster = new Roster(_bodiesStore, _ledger, this, initialClockMinutes);
        _harm = new Harm(_ledger, _roster, this);
        _bodies = new Bodies(_ledger, _roster, _harm, this);
    }

    internal DaggerfallEffectCatalog Catalog => _catalog;
    internal Bodies Bodies => _bodies;
    internal double ClockMinutes => _roster.Now;
    internal long MagicRounds { get; private set; }
    internal long NextEffectNumber => _nextEffectNumber;

    /// <summary>Current calendar day during a calendar-backed advance, so diseases tick chronologically across multi-day stretches.</summary>
    internal long? CurrentDayNumber => _trackCalendarDays ? (long)Math.Floor((_roster.Now + 1e-9) / (DaggerfallCalendar.HoursPerDay * DaggerfallCalendar.MinutesPerHour)) : null;

    internal IReadOnlyList<DaggerfallActiveEffect> Active => _ordered;
    internal event Action<DaggerfallEffectOutcome>? Completed;

    internal void UseHeldDefense(long targetId, DaggerfallHeldEnchantments held) =>
        _heldDefense = (targetId, held ?? throw new ArgumentNullException(nameof(held)));

    internal void UseCareerDefense(Func<long, DaggerfallMagicDefense> defense) =>
        _careerDefense = defense ?? throw new ArgumentNullException(nameof(defense));

    internal void RestoreClock(double clockMinutes, long magicRounds, long nextEffectNumber = 0)
    {
        if (!double.IsFinite(clockMinutes) || clockMinutes < 0d)
            throw new ArgumentOutOfRangeException(nameof(clockMinutes));
        if (magicRounds < 0) throw new ArgumentOutOfRangeException(nameof(magicRounds));
        if (nextEffectNumber < 0) throw new ArgumentOutOfRangeException(nameof(nextEffectNumber));
        if (clockMinutes > _roster.Now) _roster.Step(clockMinutes);
        MagicRounds = magicRounds;
        _nextEffectNumber = Math.Max(_nextEffectNumber, nextEffectNumber);
    }

    private static DaggerfallEffectBundleKind IncumbentBundleClass(DaggerfallEffectBundleKind kind) =>
        kind == DaggerfallEffectBundleKind.None ? DaggerfallEffectBundleKind.Spell : kind;

    private static string DefaultSameBucket(DaggerfallEffectDefinition definition, DaggerfallEffectBundleKind bundleKind, ulong? itemId)
    {
        DaggerfallEffectBundleKind cls = IncumbentBundleClass(bundleKind);
        return cls == DaggerfallEffectBundleKind.HeldMagicItem
            ? $"{definition.LikeKind}|{(int)cls}|item:{itemId}"
            : $"{definition.LikeKind}|{(int)cls}";
    }

    /// <summary>Finds an incumbent matching Daggerfall's bundle-kind, source-scope, and settings rules.</summary>
    internal DaggerfallActiveEffect? FindIncumbent(long targetId, DaggerfallEffectDefinition definition,
        DaggerfallEffectBundleKind bundleKind, long? casterId, ulong? itemId, JsonElement incoming)
    {
        DaggerfallEffectBundleKind cls = IncumbentBundleClass(bundleKind);
        foreach (DaggerfallActiveEffect effect in _ordered)
        {
            if (effect.TargetId != targetId) continue;
            if (effect.SameOverride is not null) continue;
            bool kindMatch = effect.Definition.IncumbentDefinitionMatch?.Invoke(definition) ?? effect.Definition.LikeKind == definition.LikeKind;
            if (!kindMatch) continue;
            if (IncumbentBundleClass(effect.BundleKind) != cls) continue;
            if (cls == DaggerfallEffectBundleKind.HeldMagicItem && effect.ItemId != itemId) continue;
            if (definition.SourceScopedIncumbent && (effect.CasterId != casterId || effect.ItemId != itemId)) continue;
            if (definition.IncumbentSettingsMatch is not null && !definition.IncumbentSettingsMatch(effect.State, incoming)) continue;
            return effect;
        }
        return null;
    }

    internal DaggerfallActiveEffect? FindActive(EffectInstanceId instance) =>
        _byInstance.GetValueOrDefault(instance.Value);

    /// <summary>
    /// Refreshes or rejects an existing incumbent directly before the caller runs a saving throw
    /// (Daggerfall grants no saving throw against extending an already-active spell).
    /// </summary>
    internal bool TryAdmitIncumbent(DaggerfallEffectRequest request, out DaggerfallEffectAdmissionOutcome outcome,
        Func<JsonElement>? incomingState = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        DaggerfallEffectDefinition definition = _catalog.Require(request.EffectKey);
        if (definition.MatchesIncumbent
            && FindIncumbent(request.TargetId, definition, request.BundleKind, request.CasterId, request.ItemId, request.State) is not null)
        {
            outcome = Start(definition.RefreshState is not null && incomingState is not null
                ? request with { State = incomingState() } : request);
            return true;
        }

        outcome = default;
        return false;
    }

    internal DaggerfallEffectAdmissionOutcome Start(DaggerfallEffectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Instance);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.EffectKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Settings);
        if (request.Stacks == 0) throw new ArgumentOutOfRangeException(nameof(request), "Effect stacks must be positive.");
        if (request.RemainingRounds == 0) throw new ArgumentOutOfRangeException(nameof(request), "Finite effect rounds must be positive.");
        if (request.DurationMinutes is double dm && (!double.IsFinite(dm) || dm <= 0d))
            throw new ArgumentOutOfRangeException(nameof(request), "Effect duration minutes must be positive.");
        if (!double.IsFinite(request.AfterMinutes) || request.AfterMinutes < 0d)
            throw new ArgumentOutOfRangeException(nameof(request), "Effect onset delay cannot be negative.");
        if (!double.IsFinite(request.Strength))
            throw new ArgumentOutOfRangeException(nameof(request), "Effect strength must be finite.");
        if (request.State.ValueKind == JsonValueKind.Undefined)
            throw new ArgumentException("Effect request must supply explicit JSON state.", nameof(request));

        DaggerfallEffectDefinition definition = _catalog.Require(request.EffectKey);
        ValidateLifetime(definition, request.BundleKind, request.TargetId, request.CasterId, request.ItemId,
            request.DurationMinutes is not null || request.RemainingRounds is not null);
        Actor target = RequireActor(request.TargetId);
        Actor? caster = request.CasterId is long casterId && TryLiveActor(casterId, out Actor foundCaster) ? foundCaster : null;

        // Refuse reusing an active instance id on another target (or on the same target when not refreshing an incumbent).
        if (_byInstance.TryGetValue(request.Instance, out DaggerfallActiveEffect? existingById))
        {
            if (existingById.TargetId != request.TargetId || !definition.MatchesIncumbent)
                throw new ArgumentException($"Active effect instance '{request.Instance}' is already live.", nameof(request));
        }

        ActorId targetWho = EnsureAdmitted(request.TargetId);
        ActorId? casterWho = request.CasterId is long cid ? KnowActor(cid) : null;

        SecondDose effectiveSecond = request.SecondOverride ?? definition.Second;
        DaggerfallActiveEffect? incumbent = request.SameOverride is null && !effectiveSecond.IsBeside()
            ? FindIncumbent(request.TargetId, definition, request.BundleKind, request.CasterId, request.ItemId, request.State)
            : null;

        // Determine the Worlds EffectKind (and Same bucket) so Bodies.Give executes the exact second-dose rule.
        string sameBucket;
        if (request.SameOverride is not null)
        {
            sameBucket = request.SameOverride;
        }
        else if (incumbent is not null)
        {
            sameBucket = incumbent.WorldsEffect.Kind.Same;
        }
        else if (effectiveSecond.IsBeside())
        {
            sameBucket = DefaultSameBucket(definition, request.BundleKind, request.ItemId);
        }
        else if (definition.HasCustomMatching)
        {
            sameBucket = $"{DefaultSameBucket(definition, request.BundleKind, request.ItemId)}|b{++_bucketSequence}";
        }
        else
        {
            sameBucket = DefaultSameBucket(definition, request.BundleKind, request.ItemId);
        }

        bool isImmediateOneRound = request.DurationMinutes is null && request.RemainingRounds == 1 && definition.RunInitialRound;
        bool isMergingIncumbent = incumbent is not null && effectiveSecond.IsMerge();

        double? lasts;
        if (request.DurationMinutes is double explicitMinutes)
        {
            lasts = explicitMinutes;
        }
        else if (request.RemainingRounds is uint rounds)
        {
            if (isMergingIncumbent)
            {
                // Extending or refreshing an incumbent adds/sets the full incoming rounds (no initial round consumed).
                lasts = rounds;
            }
            else if (rounds == 1 && definition.RunInitialRound)
            {
                // 1-round effect runs its initial round on Begins and expires immediately.
                lasts = 1d;
            }
            else
            {
                // N-round effect with initial round runs round 1 on Begins and rounds 2..N over N - 1 minutes.
                lasts = definition.RunInitialRound ? rounds - 1d : rounds;
            }
        }
        else
        {
            lasts = null;
        }

        // Handle Reject (SecondDose.Nothing) when an incumbent exists.
        if (incumbent is not null && effectiveSecond == SecondDose.Nothing)
        {
            Publish(DaggerfallEffectOutcomeKind.Rejected, request.Instance, definition.Key, request.TargetId,
                casterId: request.CasterId, itemId: request.ItemId);
            return DaggerfallEffectAdmissionOutcome.Rejected;
        }

        // Handle merging into an incumbent via Worlds Bodies.Give (add/refresh time and/or strength).
        if (isMergingIncumbent && incumbent is not null)
        {
            EffectKind mergeKind = GetOrCreateKind(definition, sameBucket, effectiveSecond, request.SuppressPeriodic);
            double incomingStrength = ResolveStrength(definition, request);
            // For indefinite effects or effects whose strength cap is already reached, RefreshState still runs.
            _ = _bodies.Give(targetWho, mergeKind, strength: incomingStrength, lasts: lasts, after: 0d, by: casterWho, from: incumbent.Instance.Value);
            definition.RefreshState?.Invoke(incumbent, request.State.Clone());
            Publish(DaggerfallEffectOutcomeKind.Refreshed, incumbent.Instance.Value, incumbent.Definition.Key, request.TargetId,
                definition.Feedback, request.CasterId, request.ItemId);
            return DaggerfallEffectAdmissionOutcome.Refreshed;
        }

        // Fresh admission, Replace, or LongerOne via Worlds Bodies.Give.
        // If Replace meets multiple prior Beside incumbents in the same bucket, retire the extras first so Worlds
        // replaces the remaining incumbent and no stale like-kind entry is left behind.
        if (effectiveSecond == SecondDose.Replaces && request.SameOverride is null)
        {
            DaggerfallActiveEffect[] matching = _ordered
                .Where(effect => effect.TargetId == request.TargetId
                    && effect.SameOverride is null
                    && effect.WorldsEffect.Kind.Same == sameBucket)
                .ToArray();
            for (int i = 1; i < matching.Length; i++)
            {
                matching[i].SuppressOutcome = true;
                _ = End(matching[i].Instance, Ending.Replaced);
            }
        }
        EffectKind kind = GetOrCreateKind(definition, sameBucket, effectiveSecond, request.SuppressPeriodic);
        double startStrength = ResolveStrength(definition, request);
        List<string> replaced = [];
        PendingStart pending = new(
            definition,
            request,
            target,
            caster,
            isImmediateOneRound,
            request.SameOverride,
            request.SecondOverride,
            request.SuppressPeriodic);

        PendingStart? previousPending = _pendingStart;
        List<string>? previousReplaced = _replacedDuringGive;
        _pendingStart = pending;
        _replacedDuringGive = replaced;
        Effect? given;
        try
        {
            given = _bodies.Give(targetWho, kind, strength: startStrength, lasts: lasts, after: request.AfterMinutes, by: casterWho, from: request.Instance);
        }
        catch
        {
            if (pending.Active is { } failed)
            {
                RollbackFailedStart(targetWho, failed);
            }
            throw;
        }
        finally
        {
            _pendingStart = previousPending;
            _replacedDuringGive = previousReplaced;
        }

        if (given is null)
        {
            // LongerOne outlasted, or Nothing rejected, or carrier dead.
            Publish(DaggerfallEffectOutcomeKind.Rejected, request.Instance, definition.Key, request.TargetId,
                casterId: request.CasterId, itemId: request.ItemId);
            return DaggerfallEffectAdmissionOutcome.Rejected;
        }

        // Bodies.Remove skips IBodyRules.Ended when replacing an effect that had not yet Begun (e.g. a waiting poison).
        if (incumbent is not null && !ReferenceEquals(given, incumbent.WorldsEffect) && _byWorldsEffect.ContainsKey(incumbent.WorldsEffect))
        {
            replaced.Add(incumbent.Instance.Value);
            CompleteEnding(incumbent, Ending.Replaced);
        }

        // Register when Bodies.Give did not invoke Began: either delayed-onset (AfterMinutes > 0), or re-entrant
        // Start inside an active Bodies.Work step (where AfterMinutes == 0 still runs Apply + initial round now).
        bool immediateReentrant = pending.Active is null && request.AfterMinutes == 0d;
        DaggerfallActiveEffect active = pending.Active ?? RegisterEffect(pending, given, runApplyAndInitial: immediateReentrant);
        _nextEffectNumber = Math.Max(_nextEffectNumber, given.Number + 1);

        // If onset > 0 (e.g. waiting poison), attach cleanup immediately so curing during onset runs cleanup.
        if (!given.Begun && !immediateReentrant && definition.Apply is not null)
        {
            try
            {
                foreach (Action cleanup in definition.Apply(active))
                    active.Cleanups.Add(cleanup);
            }
            catch
            {
                RollbackFailedStart(targetWho, active);
                throw;
            }
        }

        bool completesNow = pending.ExpiredDuringStart || active.ExpireAfterCurrentRound || isImmediateOneRound;
        DaggerfallEffectAdmissionOutcome admissionOutcome = active.InitialOutcome
            ?? (replaced.Count > 0 ? DaggerfallEffectAdmissionOutcome.Replaced : DaggerfallEffectAdmissionOutcome.Started);

        DaggerfallEffectOutcomeKind startKind = admissionOutcome switch
        {
            DaggerfallEffectAdmissionOutcome.NoMatch => DaggerfallEffectOutcomeKind.NoMatch,
            DaggerfallEffectAdmissionOutcome.TargetUnavailable => DaggerfallEffectOutcomeKind.TargetUnavailable,
            DaggerfallEffectAdmissionOutcome.SourceUnavailable => DaggerfallEffectOutcomeKind.SourceUnavailable,
            DaggerfallEffectAdmissionOutcome.Replaced => DaggerfallEffectOutcomeKind.Replaced,
            _ => DaggerfallEffectOutcomeKind.Started,
        };
        Publish(startKind, active.Instance.Value, definition.Key, request.TargetId,
            startKind is DaggerfallEffectOutcomeKind.Started or DaggerfallEffectOutcomeKind.Replaced ? definition.Feedback : DaggerfallEffectFeedback.None,
            request.CasterId, request.ItemId, completesNow);

        if (completesNow && _byWorldsEffect.ContainsKey(given))
        {
            active.SuppressOutcome = true;
            _ = End(active.Instance, Ending.RanOut);
        }

        return admissionOutcome;
    }

    /// <summary>Updates the Worlds strength of an active effect; reaching 0 ends it with <see cref="Ending.UsedUp"/>.</summary>
    internal void Strengthen(EffectInstanceId instance, double strength)
    {
        if (!_byInstance.TryGetValue(instance.Value, out DaggerfallActiveEffect? active)) return;
        ActorId who = KnowActor(active.TargetId);
        _bodies.Strengthen(who, active.WorldsEffect, Math.Max(0d, strength));
    }

    /// <summary>Advances the Worlds clock and all active effects by one ordinary magic round (1 game minute).</summary>
    internal void AdvanceOrdinaryRound()
    {
        AdvanceTo(_roster.Now + 1d, trackCalendarDays: false);
        MagicRounds = checked(MagicRounds + 1);
    }

    /// <summary>Advances the Worlds clock and all active effects by <paramref name="elapsedRounds"/> game minutes with no catch-up cap.</summary>
    internal long AdvanceElapsedRounds(long elapsedRounds)
    {
        if (elapsedRounds < 0) throw new ArgumentOutOfRangeException(nameof(elapsedRounds));
        if (elapsedRounds == 0) return 0;
        AdvanceTo(_roster.Now + elapsedRounds, trackCalendarDays: false);
        MagicRounds = checked(MagicRounds + elapsedRounds);
        return elapsedRounds;
    }

    /// <summary>
    /// Advances the Worlds clock continuously to <paramref name="targetMinutes"/> (supporting sub-minute expiry
    /// such as temple blessings, multi-day prison stretches with no cap, and chronological day progression).
    /// </summary>
    internal void AdvanceTo(double targetMinutes, bool trackCalendarDays = true)
    {
        if (!double.IsFinite(targetMinutes)) throw new ArgumentOutOfRangeException(nameof(targetMinutes));
        double eps = Math.Max(1e-9, Math.Abs(targetMinutes) * 1e-12);
        if (targetMinutes <= _roster.Now + eps) return;

        bool previousTrack = _trackCalendarDays;
        _trackCalendarDays = trackCalendarDays;
        try
        {
            while (_roster.Now < targetMinutes - eps)
            {
                double next = _bodies.Next ?? double.PositiveInfinity;
                double stop = Math.Min(targetMinutes, next);
                if (stop > _roster.Now)
                {
                    foreach (ActorId who in _roster.Awake)
                        if (_roster.TryGet(who, out Actor? actor))
                            _bodies.Live(who, actor, stop);
                    _roster.Lived(stop);
                }
                _bodies.Happen(_roster.Now);
                if (stop <= _roster.Now + eps && next <= _roster.Now + eps && (_bodies.Next ?? double.PositiveInfinity) <= _roster.Now + eps)
                    break;
            }
            _roster.Step(_roster.Now);
        }
        finally
        {
            _trackCalendarDays = previousTrack;
        }
    }

    internal void AdvanceMagicRoundCounter(long rounds)
    {
        if (rounds < 0) throw new ArgumentOutOfRangeException(nameof(rounds));
        MagicRounds = checked(MagicRounds + rounds);
    }

    internal bool Cancel(EffectInstanceId instance) => End(instance, Ending.CauseGone);
    internal bool Cure(EffectInstanceId instance) => End(instance, Ending.Cured);
    internal bool Expire(EffectInstanceId instance) => End(instance, Ending.RanOut);

    private bool End(EffectInstanceId instance, Ending why)
    {
        if (!_byInstance.TryGetValue(instance.Value, out DaggerfallActiveEffect? active)) return false;
        ActorId who = KnowActor(active.TargetId);
        bool hadBegun = active.WorldsEffect.Begun;
        bool removed = _bodies.End(who, active.WorldsEffect, why);
        if (!removed) return false;
        // Bodies.Remove skips IBodyRules.Ended when an effect ends before Begins (e.g. curing a waiting poison).
        if (!hadBegun && _byWorldsEffect.ContainsKey(active.WorldsEffect))
            CompleteEnding(active, why);
        return true;
    }

    internal int CancelSource(string sourceKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);
        EffectInstanceId[] matches = _ordered.Where(effect => effect.Source == sourceKey).Select(effect => effect.Instance).ToArray();
        foreach (EffectInstanceId instance in matches) _ = Cancel(instance);
        return matches.Length;
    }

    internal int CancelTarget(long targetId)
    {
        EffectInstanceId[] matches = _ordered.Where(effect => effect.TargetId == targetId).Select(effect => effect.Instance).ToArray();
        foreach (EffectInstanceId instance in matches) _ = Cancel(instance);
        return matches.Length;
    }

    internal int CancelActorReferences(long actorId)
    {
        EffectInstanceId[] matches = _ordered
            .Where(effect => effect.TargetId == actorId || effect.CasterId == actorId)
            .Select(effect => effect.Instance)
            .ToArray();
        foreach (EffectInstanceId instance in matches) _ = Cancel(instance);
        return matches.Length;
    }

    internal int CancelItemReferences(ulong itemId)
    {
        EffectInstanceId[] matches = _ordered
            .Where(effect => effect.ItemId == itemId)
            .Select(effect => effect.Instance)
            .ToArray();
        foreach (EffectInstanceId instance in matches) _ = Cancel(instance);
        return matches.Length;
    }

    internal int CancelHeldItem(ulong itemId)
    {
        EffectInstanceId[] matches = _ordered
            .Where(effect => effect.ItemId == itemId && effect.BundleKind == DaggerfallEffectBundleKind.HeldMagicItem)
            .Select(effect => effect.Instance)
            .ToArray();
        foreach (EffectInstanceId instance in matches) _ = Cancel(instance);
        return matches.Length;
    }

    /// <summary>
    /// Drops live effects for actors that are leaving the active scene without raising completion
    /// outcomes; their durable saves have already been captured by persistence into the actor ledger.
    /// </summary>
    internal int SuspendTargets(IEnumerable<long> targetIds)
    {
        ArgumentNullException.ThrowIfNull(targetIds);
        HashSet<long> targets = [.. targetIds];
        if (targets.Count == 0) return 0;

        DaggerfallActiveEffect[] matches = _ordered.Where(effect => targets.Contains(effect.TargetId)).ToArray();
        foreach (DaggerfallActiveEffect active in matches)
        {
            active.SuppressOutcome = true;
            _ = End(active.Instance, Ending.LeftBehind);
        }

        foreach (long targetId in targets)
        {
            if (!_admittedActors.Remove(targetId)) continue;
            ActorId who = KnowActor(targetId);
            if (_roster.PresenceOf(who) != Presence.Away)
                _roster.Leave(who);
        }
        _roster.Step(_roster.Now);
        return matches.Length;
    }

    internal DaggerfallActiveEffectSave[] Capture() =>
        _ordered.Select(effect => effect.ToSave()).ToArray();

    internal void Restore(IEnumerable<DaggerfallActiveEffectSave> saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        DaggerfallActiveEffectSave[] list = [.. saved];
        foreach (DaggerfallActiveEffectSave entry in list)
        {
            ArgumentNullException.ThrowIfNull(entry);
            entry.Validate();
            if (_byInstance.ContainsKey(entry.Instance))
                throw new ArgumentException($"Saved effect instance '{entry.Instance}' is already active.", nameof(saved));
        }

        // Group by target so Worlds Condition.Give restores every actor's condition once, before Resume callbacks capture live wrappers.
        foreach (IGrouping<long, DaggerfallActiveEffectSave> group in list.GroupBy(entry => entry.TargetId))
        {
            long targetId = group.Key;
            Actor target = RequireActor(targetId);
            ActorId targetWho = EnsureAdmitted(targetId);
            DaggerfallActiveEffectSave[] targetEntries = [.. group];

            using Visit visit = _roster.Visit(targetWho);
            ConditionState? existing = Condition.Read(visit.Actor);
            List<EffectState> states = [.. existing?.Effects ?? []];
            long count = Math.Max(existing?.Count ?? 0, _nextEffectNumber);

            var prepared = new List<(DaggerfallActiveEffectSave Entry, DaggerfallEffectDefinition Definition, SecondDose? SecondOverride)>(targetEntries.Length);
            foreach (DaggerfallActiveEffectSave entry in targetEntries)
            {
                DaggerfallEffectDefinition definition = _catalog.Require(entry.EffectKey);
                ValidateLifetime(definition, entry.BundleKind, entry.TargetId, entry.CasterId, entry.ItemId, entry.Lasts is not null);
                ActorId? casterWho = entry.CasterId is long cid ? KnowActor(cid) : null;

                SecondDose effectiveSecond = entry.SameOverride is not null ? SecondDose.Beside : definition.Second;
                string sameBucket = entry.SameOverride
                    ?? (effectiveSecond.IsBeside()
                        ? DefaultSameBucket(definition, entry.BundleKind, entry.ItemId)
                        : definition.HasCustomMatching
                            ? $"{DefaultSameBucket(definition, entry.BundleKind, entry.ItemId)}|b{++_bucketSequence}"
                            : DefaultSameBucket(definition, entry.BundleKind, entry.ItemId));

                EffectKind kind = GetOrCreateKind(definition, sameBucket, effectiveSecond, entry.SuppressPeriodic);
                states.Add(new EffectState(
                    kind.Name,
                    entry.EffectNumber,
                    entry.Strength,
                    entry.FirstStrength,
                    entry.Begins,
                    entry.Lasts,
                    entry.Times,
                    entry.Begun)
                {
                    By = casterWho,
                    From = entry.Instance,
                    WaitsSince = entry.WaitsSince,
                    Taken = entry.Taken,
                });
                count = Math.Max(count, entry.EffectNumber + 1);
                _nextEffectNumber = Math.Max(_nextEffectNumber, entry.EffectNumber + 1);
                prepared.Add((entry, definition, entry.SameOverride is not null ? SecondDose.Beside : null));
            }

            visit.Actor.Remove<Condition>();
            Condition.Give(visit.Actor, new ConditionState(count, states), name => _kinds[name]);
            Condition rebuilt = visit.Actor.Get<Condition>();
            RebindExistingEffects(targetId, rebuilt);

            Dictionary<string, Effect> byFrom = new(StringComparer.Ordinal);
            foreach (Effect effect in rebuilt.Effects)
                if (effect.From is string from) byFrom[from] = effect;

            foreach (var (entry, definition, secondOverride) in prepared)
            {
                Effect restoredEffect = byFrom[entry.Instance];
                long? savedCasterId = entry.CasterId;
                DaggerfallActiveEffect active = new(
                    definition,
                    restoredEffect,
                    EffectInstanceId.Parse(entry.Instance),
                    entry.Source,
                    savedCasterId,
                    entry.TargetId,
                    entry.ItemId,
                    target,
                    () => savedCasterId is long casterId && TryLiveActor(casterId, out Actor found) ? found : null,
                    entry.Settings,
                    entry.Element,
                    entry.Stacks,
                    entry.State,
                    () => _roster.Now,
                    entry.BundleId,
                    entry.BundleSequence,
                    entry.BundleName,
                    entry.BundleKind,
                    entry.SameOverride,
                    secondOverride,
                    entry.SuppressPeriodic);

                _byInstance.Add(active.Instance.Value, active);
                _byWorldsEffect.Add(restoredEffect, active);
                _ordered.Add(active);

                try
                {
                    if (definition.Resume is not null)
                    {
                        foreach (Action cleanup in definition.Resume(active))
                            active.Cleanups.Add(cleanup);
                    }
                    else if (definition.Apply is not null)
                    {
                        foreach (Action cleanup in definition.Apply(active))
                            active.Cleanups.Add(cleanup);
                    }
                }
                catch
                {
                    RollbackFailedStart(targetWho, active);
                    throw;
                }
            }
        }
    }

    internal DaggerfallMovementProtection MovementProtectionFor(long targetId)
    {
        DaggerfallMovementProtection combined = DaggerfallMovementProtection.None;
        foreach (DaggerfallActiveEffect effect in _ordered)
            if (effect.TargetId == targetId)
                combined = combined.Combine(effect.Definition.MovementProtection);
        return combined;
    }

    internal bool PreventsFallDamage(long targetId) => MovementProtectionFor(targetId).PreventsFallDamage;
    public bool GrantsLevitation(long targetId) => MovementProtectionFor(targetId).GrantsLevitation;
    public bool GrantsWaterWalking(long targetId) => MovementProtectionFor(targetId).GrantsWaterWalking;
    public bool GrantsWaterBreathing(long targetId) => MovementProtectionFor(targetId).GrantsWaterBreathing;
    public bool EnhancesClimbing(long targetId) => MovementProtectionFor(targetId).EnhancesClimbing;
    public bool EnhancesJumping(long targetId) => MovementProtectionFor(targetId).EnhancesJumping;
    public bool GrantsSlowfall(long targetId) => MovementProtectionFor(targetId).GrantsSlowfall;

    internal DaggerfallPerceptionEffectState PerceptionFor(long targetId)
    {
        DaggerfallPerceptionEffectState combined = default;
        foreach (DaggerfallActiveEffect effect in _ordered)
            if (effect.TargetId == targetId)
                combined = combined.Combine(effect.Definition.Perception)
                    .Combine(effect.Definition.LivePerception?.Invoke(effect) ?? default);
        return combined;
    }

    internal DaggerfallMagicDefense MagicDefenseFor(long targetId)
    {
        List<DaggerfallMagicDefense> defenses = [];
        foreach (DaggerfallActiveEffect effect in _ordered)
            if (effect.TargetId == targetId && effect.Definition.MagicDefense is not null)
                defenses.Add(effect.Definition.MagicDefense(effect));
        if (_heldDefense is { } held && held.TargetId == targetId)
            defenses.Add(held.Held.MagicDefense);
        if (_careerDefense is not null)
            defenses.Add(_careerDefense(targetId));
        return defenses.Count == 0 ? DaggerfallMagicDefense.None : DaggerfallMagicDefense.Combine(defenses);
    }

    public ActorControlRestrictions ControlsFor(long targetId)
    {
        ActorControlRestrictions combined = default;
        bool preventsParalysis = MagicDefenseFor(targetId).PreventsParalysis;
        foreach (DaggerfallActiveEffect effect in _ordered)
            if (effect.TargetId == targetId && (!preventsParalysis || effect.Definition.Spell?.IsParalysis != true))
                combined = combined.Combine(effect.Definition.ControlRestrictions);
        return combined;
    }

    internal DaggerfallActiveEffect? ReadyDoorMagicFor(long targetId) =>
        _ordered.LastOrDefault(effect => effect.TargetId == targetId && effect.Definition.DoorMagic != DaggerfallDoorMagic.None);

    internal IReadOnlyList<DaggerfallActiveEffect> DetectionsFor(long targetId) =>
        _ordered.Where(effect => effect.TargetId == targetId && effect.Definition.Detection != DaggerfallDetection.None).ToArray();

    public void Dispose()
    {
        Exception? firstFailure = null;
        foreach (DaggerfallActiveEffect active in _ordered.ToArray())
        {
            for (int i = active.Cleanups.Count - 1; i >= 0; i--)
            {
                try { active.Cleanups[i](); }
                catch (Exception error) { firstFailure ??= error; }
            }
            active.Cleanups.Clear();
            active.CleanedUp = true;
        }
        _byInstance.Clear();
        _byWorldsEffect.Clear();
        _ordered.Clear();
        if (firstFailure is not null) throw firstFailure;
    }

    // --- RustyWorlds bridge (IActorMaker, IRosterRules, IHarmRules, IBodyRules) ---

    void IActorMaker<ConditionState, string>.Make(ActorId who, Actor actor, WorldsActorOrigin origin, ConditionState? kept, string? notes)
    {
        long durableId = long.Parse(origin.Name, CultureInfo.InvariantCulture);
        if (TryLiveActor(durableId, out Actor? live))
            actor.Add(live.Get<StatsComponent>());
        Condition.Give(actor, kept, name => _kinds[name]);
    }

    ConditionState? IActorMaker<ConditionState, string>.Read(ActorId who, Actor actor, WorldsActorOrigin origin) => Condition.Read(actor);

    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) => _bodies.CatchUp(who, actor, lapse);

    TrackId IHarmRules.Health => HealthTrack;
    bool IHarmRules.Protects(ActorId who, WorldsActorOrigin origin) => false;
    Fate IHarmRules.WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Dead;
    void IHarmRules.FateChanged(in FateChange change, Actor actor) => _bodies.FateChanged(change, actor);

    double IBodyRules.Mends(ActorId who, Actor actor) => 0d;

    void IBodyRules.Began(ActorId who, Actor actor, Effect effect)
    {
        if (_pendingStart is { } pending && ReferenceEquals(pending.ClaimedEffect, null) && effect.From == pending.Request.Instance)
        {
            pending.ClaimedEffect = effect;
            DaggerfallActiveEffect active = RegisterEffect(pending, effect, runApplyAndInitial: true);
            if (active.ExpireAfterCurrentRound || pending.IsImmediateOneRound)
                pending.ExpiredDuringStart = true;
            return;
        }
    }

    void IBodyRules.Ended(ActorId who, Actor actor, Effect effect, Ending why)
    {
        if (!_byWorldsEffect.TryGetValue(effect, out DaggerfallActiveEffect? active)) return;
        CompleteEnding(active, why);
    }

    // --- Internal helpers ---

    private void RunMagicRound(Acting acting)
    {
        if (!_byWorldsEffect.TryGetValue(acting.Effect, out DaggerfallActiveEffect? active)) return;
        active.Definition.MagicRound?.Invoke(active);
        if (active.ExpireAfterCurrentRound && _byWorldsEffect.ContainsKey(acting.Effect))
            _ = _bodies.End(acting.Who, acting.Effect, Ending.RanOut);
    }

    private DaggerfallActiveEffect RegisterEffect(PendingStart pending, Effect worldsEffect, bool runApplyAndInitial)
    {
        long? requestCasterId = pending.Request.CasterId;
        DaggerfallActiveEffect active = new(
            pending.Definition,
            worldsEffect,
            EffectInstanceId.Parse(pending.Request.Instance),
            pending.Request.Source,
            requestCasterId,
            pending.Request.TargetId,
            pending.Request.ItemId,
            pending.Target,
            () => requestCasterId is long casterId && TryLiveActor(casterId, out Actor found) ? found : null,
            pending.Request.Settings,
            pending.Request.Element,
            pending.Request.Stacks,
            pending.Request.State,
            () => _roster.Now,
            pending.Request.BundleId,
            pending.Request.BundleSequence,
            pending.Request.BundleName,
            pending.Request.BundleKind,
            pending.SameOverride,
            pending.SecondOverride,
            pending.SuppressPeriodic);

        pending.Active = active;
        _byInstance.Add(active.Instance.Value, active);
        _byWorldsEffect.Add(worldsEffect, active);
        _ordered.Add(active);

        if (runApplyAndInitial)
        {
            if (pending.Definition.Apply is not null)
            {
                foreach (Action cleanup in pending.Definition.Apply(active))
                    active.Cleanups.Add(cleanup);
            }
            if (pending.Definition.RunInitialRound && pending.Request.DurationMinutes is null && !active.ExpireAfterCurrentRound)
                pending.Definition.MagicRound?.Invoke(active);
        }

        return active;
    }

    private void CompleteEnding(DaggerfallActiveEffect active, Ending why)
    {
        _byWorldsEffect.Remove(active.WorldsEffect);
        _byInstance.Remove(active.Instance.Value);
        _ordered.Remove(active);

        if (why == Ending.Replaced) _replacedDuringGive?.Add(active.Instance.Value);

        // Allow effects with ending-sensitive behavior (e.g. poisons retaining persisting attribute damage on RanOut/Replaced)
        // to handle cleanup before default cleanups run.
        if (active.Definition.OnEnded is not null)
        {
            active.Definition.OnEnded(active, why);
        }
        else if (!active.CleanedUp)
        {
            RunCleanups(active);
        }

        if (active.SuppressOutcome || why == Ending.Replaced) return;

        DaggerfallEffectOutcomeKind outcomeKind = why switch
        {
            Ending.RanOut or Ending.UsedUp => DaggerfallEffectOutcomeKind.Expired,
            Ending.Cured => DaggerfallEffectOutcomeKind.Cured,
            _ => DaggerfallEffectOutcomeKind.Cancelled,
        };
        Publish(outcomeKind, active.Instance.Value, active.Definition.Key, active.TargetId,
            casterId: active.CasterId, itemId: active.ItemId);
    }

    private static void ValidateLifetime(DaggerfallEffectDefinition definition, DaggerfallEffectBundleKind bundleKind,
        long targetId, long? casterId, ulong? itemId, bool isFinite)
    {
        if (bundleKind == DaggerfallEffectBundleKind.HeldMagicItem
            && (itemId is null || casterId is null || targetId != casterId || isFinite))
            throw new ArgumentException("Held magic bundles require one equipped item, its caster, and a source-owned lifetime.");
        if (definition.Spell?.UntilTriggered == true && isFinite)
            throw new ArgumentException("Ready world operations must remain active until their target consumes them.");
        if (definition.Spell?.UntilHealed == true && (isFinite || casterId is not null || itemId is not null))
            throw new ArgumentException("Permanent attribute damage must retain target-owned lifetime and historical cast origin in its state.");
    }

    private void Publish(DaggerfallEffectOutcomeKind kind, string instance, string key, long targetId,
        DaggerfallEffectFeedback feedback = DaggerfallEffectFeedback.None, long? casterId = null, ulong? itemId = null, bool completedImmediately = false)
    {
        DaggerfallEffectDefinition definition = _catalog.Require(key);
        DaggerfallEffectFeedback resolved = feedback != DaggerfallEffectFeedback.None ? feedback
            : definition.Feedback != DaggerfallEffectFeedback.None ? definition.Feedback
            : definition.Spell is not null && kind is DaggerfallEffectOutcomeKind.Started or DaggerfallEffectOutcomeKind.Refreshed or DaggerfallEffectOutcomeKind.Replaced
                ? DaggerfallEffectFeedback.MagicSparkle : DaggerfallEffectFeedback.None;
        Completed?.Invoke(new(kind, instance, key, targetId)
        {
            Feedback = resolved,
            CasterId = casterId,
            ItemId = itemId,
            CompletedImmediately = completedImmediately,
        });
    }

    internal static void RunCleanups(DaggerfallActiveEffect active)
    {
        if (active.CleanedUp) return;
        active.CleanedUp = true;
        Exception? firstFailure = null;
        for (int i = active.Cleanups.Count - 1; i >= 0; i--)
        {
            try { active.Cleanups[i](); }
            catch (Exception error) { firstFailure ??= error; }
        }
        active.Cleanups.Clear();
        if (firstFailure is not null) throw firstFailure;
    }

    private void RollbackFailedStart(ActorId targetWho, DaggerfallActiveEffect failed)
    {
        failed.SuppressOutcome = true;
        _byWorldsEffect.Remove(failed.WorldsEffect);
        _byInstance.Remove(failed.Instance.Value);
        _ordered.Remove(failed);
        try { RunCleanups(failed); } catch { }
        _ = _bodies.End(targetWho, failed.WorldsEffect, Ending.CauseGone);
    }

    private static double ResolveStrength(DaggerfallEffectDefinition definition, DaggerfallEffectRequest request)
    {
        double raw = definition.ReadStrength is not null ? definition.ReadStrength(request.State) : request.Strength;
        return double.IsFinite(raw) && raw > 0d ? raw : 1d;
    }

    private void RebindExistingEffects(long targetId, Condition rebuilt)
    {
        Dictionary<string, Effect> byFrom = new(StringComparer.Ordinal);
        foreach (Effect effect in rebuilt.Effects)
            if (effect.From is string from) byFrom[from] = effect;

        foreach (DaggerfallActiveEffect active in _ordered)
        {
            if (active.TargetId != targetId) continue;
            if (!byFrom.TryGetValue(active.Instance.Value, out Effect? replacement) || ReferenceEquals(replacement, active.WorldsEffect))
                continue;
            _byWorldsEffect.Remove(active.WorldsEffect);
            active.WorldsEffect = replacement;
            _byWorldsEffect[replacement] = active;
        }
    }

    private EffectKind GetOrCreateKind(DaggerfallEffectDefinition definition, string sameBucket, SecondDose second, bool suppressPeriodic)
    {
        string kindName = $"{definition.Key}@{sameBucket}|{second.KeyTag()}:{(suppressPeriodic ? 0 : 1)}";
        if (_kinds.TryGetValue(kindName, out EffectKind? cached)) return cached;

        double? every = suppressPeriodic || definition.MagicRound is null ? null : definition.Every;
        EffectKind created = new(kindName)
        {
            Same = sameBucket,
            Second = second,
            Most = definition.Most,
            Every = every,
            AtOnce = false,
            Acts = every is not null ? RunMagicRound : null,
            WhenAway = Then.Waits,
            WhenDead = Then.Waits,
        };
        _kinds.Add(kindName, created);
        return created;
    }

    private static WorldsActorOrigin OriginFor(long durableId) =>
        WorldsActorOrigin.Seeded(Place, durableId.ToString(CultureInfo.InvariantCulture));

    private ActorId KnowActor(long durableId) => _ledger.Know(OriginFor(durableId));

    private ActorId EnsureAdmitted(long durableId)
    {
        WorldsActorOrigin origin = OriginFor(durableId);
        ActorId who = _ledger.Know(origin);
        if (_roster.PresenceOf(who) == Presence.Away)
        {
            _roster.Belong(Place, [new Placing(origin, new Spot(Place, Vector3.Zero))]);
            _roster.Step(_roster.Now);
        }
        _admittedActors.Add(durableId);
        return who;
    }

    private bool TryLiveActor(long durableId, out Actor actor)
    {
        if (durableId == _actors.Player.DurableId)
        {
            actor = _actors.Player.Actor;
            return true;
        }
        if (_actors.TryGet(durableId, out ActorState? found) && found is not null)
        {
            actor = found.Actor;
            return true;
        }
        actor = default!;
        return false;
    }

    private Actor RequireActor(long durableId) =>
        TryLiveActor(durableId, out Actor actor)
            ? actor
            : throw new ArgumentException($"Active effect references missing actor {durableId}.", nameof(durableId));

    private sealed class PendingStart(
        DaggerfallEffectDefinition definition,
        DaggerfallEffectRequest request,
        Actor target,
        Actor? caster,
        bool isImmediateOneRound,
        string? sameOverride,
        SecondDose? secondOverride,
        bool suppressPeriodic)
    {
        internal DaggerfallEffectDefinition Definition { get; } = definition;
        internal DaggerfallEffectRequest Request { get; } = request;
        internal Actor Target { get; } = target;
        internal Actor? Caster { get; } = caster;
        internal bool IsImmediateOneRound { get; } = isImmediateOneRound;
        internal string? SameOverride { get; } = sameOverride;
        internal SecondDose? SecondOverride { get; } = secondOverride;
        internal bool SuppressPeriodic { get; } = suppressPeriodic;
        internal Effect? ClaimedEffect { get; set; }
        internal DaggerfallActiveEffect? Active { get; set; }
        internal bool ExpiredDuringStart { get; set; }
    }
}
