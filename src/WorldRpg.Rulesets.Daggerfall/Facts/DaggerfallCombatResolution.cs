using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;

namespace WorldRpg.Rulesets.Daggerfall.Facts;

/// <summary>What kind of harm reaches a target in Daggerfall.</summary>
public readonly record struct HarmChannelId
{
    public HarmChannelId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }
    public string Value { get; }
    public override string ToString() => Value;
}

/// <summary>Actual participants, with live stats/effects rather than copied bonuses.</summary>
public sealed record CombatParticipants(Actor Source, Actor Target, string Cause)
{
    public StatsComponent SourceStats => Source.Get<StatsComponent>();
    public StatsComponent TargetStats => Target.Get<StatsComponent>();
    public EffectsComponent SourceEffects => Source.Get<EffectsComponent>();
    public EffectsComponent TargetEffects => Target.Get<EffectsComponent>();
}

/// <summary>Delivery's pre-contact admission: one hit decision.</summary>
public sealed class TryHitEvent(CombatParticipants participants)
{
    public CombatParticipants Participants { get; } = participants;
    public int Chance { get; set; }
    public int Roll { get; set; }
    public bool Hit { get; set; }
}

/// <summary>Delivery's contact step: whether harm physically reached this target.</summary>
public sealed class ContactEvent(CombatParticipants participants, bool contact)
{
    public CombatParticipants Participants { get; } = participants;
    public bool Contact { get; set; } = contact;
}

/// <summary>How a target turned a whole harm away. Presentation reads it to tell the outcomes apart.</summary>
public enum HarmNegation
{
    None,
    /// <summary>The channel cannot harm the target at all.</summary>
    Immune,
    /// <summary>Turned aside before it landed, possibly back at its source.</summary>
    Deflected,
    /// <summary>Taken by the target's protection.</summary>
    Absorbed,
    /// <summary>Withstood by the target's resistance.</summary>
    Resisted,
}

/// <summary>Mitigation's first step: whether the target turns the whole harm away on this channel before it is calculated.</summary>
public sealed class NegationEvent(CombatParticipants participants, HarmChannelId channel)
{
    public CombatParticipants Participants { get; } = participants;
    public HarmChannelId Channel { get; } = channel;
    public HarmNegation Negation { get; set; }
    public bool Negated => Negation != HarmNegation.None;
}

public sealed class DamageEvent(CombatParticipants participants)
{
    public CombatParticipants Participants { get; } = participants;
    public int Damage { get; set; }
    /// <summary>Damage after base policy and ordered calculation contributions, before application contributions.</summary>
    public int CalculatedDamage { get => Damage; set => Damage = value; }
}

/// <summary>Mitigation's reduction step over the calculated harm.</summary>
public sealed class MitigationEvent(CombatParticipants participants, HarmChannelId channel, int incoming)
{
    public CombatParticipants Participants { get; } = participants;
    public HarmChannelId Channel { get; } = channel;
    /// <summary>The calculated harm that reached mitigation.</summary>
    public int Incoming { get; } = Math.Max(0, incoming);
    public int Deflected { get; set => field = Math.Max(0, value); }
    public int Absorbed { get; set => field = Math.Max(0, value); }
    public int Resisted { get; set => field = Math.Max(0, value); }
    public HarmNegation Negation { get; set; }
    public int Damage => Negation != HarmNegation.None ? 0 : Math.Max(0, Incoming - Deflected - Absorbed - Resisted);
}

/// <summary>What one harm resolution leaves for application.</summary>
public enum HarmOutcome
{
    NoContact,
    Negated,
    Reduced,
    Unmitigated,
}

/// <summary>One target's pass through delivery and mitigation, before application.</summary>
public sealed record HarmResolution(CombatParticipants Participants, HarmChannelId Channel, TryHitEvent? Admission,
    ContactEvent? Contact, NegationEvent? PreCalculation, DamageEvent? Calculation, MitigationEvent? Mitigation)
{
    public bool Connected => Contact?.Contact == true;
    public HarmNegation Negation => PreCalculation is { Negated: true } before ? before.Negation : Mitigation?.Negation ?? HarmNegation.None;
    public bool NegatedBeforeCalculation => PreCalculation?.Negated == true;
    public int Damage => Mitigation?.Damage ?? 0;
    public HarmOutcome Outcome => !Connected ? HarmOutcome.NoContact
        : Negation != HarmNegation.None ? HarmOutcome.Negated
        : Mitigation is not { } mitigation || mitigation.Damage == mitigation.Incoming ? HarmOutcome.Unmitigated
        : mitigation.Damage == 0 ? HarmOutcome.Negated
        : HarmOutcome.Reduced;
}

/// <summary>Ordinary damage or an admitted terminal health application, both using the same live track owner.</summary>
public enum HealthApplicationMode { Damage, Terminal }

public sealed class ApplyHitEvent(CombatParticipants participants, int damage, HealthApplicationMode mode = HealthApplicationMode.Damage)
{
    public HealthApplicationMode Mode { get; } = mode;
    public CombatParticipants Participants { get; } = participants;
    public int CalculatedDamage { get; } = damage;
    public int Damage { get; set; } = damage;
    public double ActualHealthLost { get; set; }
    public bool Defeated { get; set; }
    public DamageResult Result => new(Participants.Source, Participants.Target, Participants.Cause,
        CalculatedDamage, ActualHealthLost, Defeated);
}

/// <summary>Completed synchronous health application.</summary>
public readonly record struct DamageResult(Actor Source, Actor Target, string Cause, int CalculatedDamage,
    double ActualHealthLost, bool Defeated);

/// <summary>An otherwise lethal application, after damage contributions and before canonical health changes.</summary>
public sealed class DefeatEvent(ApplyHitEvent application, double currentHealth, double minimumHealth)
{
    public ApplyHitEvent Application { get; } = application;
    public CombatParticipants Participants => Application.Participants;
    public double CurrentHealth { get; } = currentHealth;
    public double MinimumHealth { get; } = minimumHealth;
    public double RetainedHealth { get; set; } = minimumHealth;
}

/// <summary>Explicit participant contributions, in registration order after each base calculation and before application.</summary>
public interface ICombatContribution
{
    void Hit(TryHitEvent interaction) { }
    void Contact(ContactEvent interaction) { }
    void Negate(NegationEvent interaction) { }
    void Damage(DamageEvent interaction) { }
    void Mitigate(MitigationEvent interaction) { }
    void Applying(ApplyHitEvent interaction) { }
    void Defeating(DefeatEvent interaction) { }
}

/// <summary>Attached contributions belong to their actor/item. Effect owners add/remove their own active contributions here.</summary>
public sealed class CombatContributions
{
    public List<ICombatContribution> Rules { get; } = [];
}

/// <summary>
/// Daggerfall's contribution-aware harm pipeline, ordered through Rusty Worlds <see cref="HitSteps{TOf}"/>.
/// Keeps Daggerfall's participant contribution hooks (Shield spell, Ring of Namira, Wabbajack, quest curses,
/// artifact triggers) while running every resolve pass along Worlds' canonical <see cref="HitSteps{TOf}"/> road.
/// </summary>
public sealed class CombatResolution
{
    private sealed class Pass(CombatParticipants participants, HarmChannelId channel, Action<TryHitEvent>? admit,
        bool contact, Action<NegationEvent>? negate, Action<DamageEvent> calculate, Action<MitigationEvent>? mitigate)
    {
        internal CombatParticipants Participants { get; } = participants;
        internal HarmChannelId Channel { get; } = channel;
        internal Action<TryHitEvent>? Admit { get; } = admit;
        internal bool ContactInput { get; } = contact;
        internal Action<NegationEvent>? Negate { get; } = negate;
        internal Action<DamageEvent> Calculate { get; } = calculate;
        internal Action<MitigationEvent>? Mitigate { get; } = mitigate;
        internal TryHitEvent? Admission { get; set; }
        internal ContactEvent? Contact { get; set; }
        internal NegationEvent? PreCalculation { get; set; }
        internal DamageEvent? Calculation { get; set; }
        internal MitigationEvent? Mitigation { get; set; }
    }

    private readonly Dictionary<string, IReadOnlyList<ICombatContribution>> _actions = new(StringComparer.Ordinal);
    private readonly HitSteps<Pass> _steps;

    public CombatResolution()
    {
        _steps = new HitSteps<Pass>
        {
            Allows = (ref Impact<Pass> hit) =>
            {
                Pass p = hit.Of;
                if (p.Admit is not null)
                {
                    p.Admission = TryHit(p.Participants, p.Admit);
                    if (!p.Admission.Hit) { hit.Spare("refused"); return; }
                }
                p.Contact = Contact(p.Participants, p.ContactInput);
                if (!p.Contact.Contact) hit.Spare("no-contact");
            },
            Aside = (ref Impact<Pass> hit) =>
            {
                Pass p = hit.Of;
                p.PreCalculation = Negate(p.Participants, p.Channel, p.Negate);
                if (p.PreCalculation.Negated) hit.TurnAside(1f, p.PreCalculation.Negation.ToString());
            },
            Strength = (ref Impact<Pass> hit) =>
            {
                Pass p = hit.Of;
                if (p.PreCalculation is { Negated: true }) return;
                p.Calculation = Damage(p.Participants, p.Calculate);
                hit.Harm = p.Calculation.Damage;
            },
            Armour = (ref Impact<Pass> hit) =>
            {
                Pass p = hit.Of;
                if (p.Calculation is null) return;
                p.Mitigation = Mitigate(p.Participants, p.Channel, p.Calculation.Damage, p.Mitigate);
                hit.Harm = p.Mitigation.Damage;
            },
        };
    }

    public void RegisterAction(string action, params ICombatContribution[] contributions) => _actions.Add(action, contributions);

    /// <summary>Delivery and mitigation for one target in Worlds <see cref="HitSteps{TOf}"/> order.</summary>
    public HarmResolution Resolve(CombatParticipants participants, HarmChannelId channel, Action<TryHitEvent>? admit,
        Action<DamageEvent> calculate, bool contact = true, Action<NegationEvent>? negate = null, Action<MitigationEvent>? mitigate = null)
    {
        ArgumentNullException.ThrowIfNull(calculate);
        Pass pass = new(participants, channel, admit, contact, negate, calculate, mitigate);
        Impact<Pass> impact = new() { Of = pass };
        _steps.Meets(ref impact, new Doing(), new ReelValues());
        return new(participants, channel, pass.Admission, pass.Contact, pass.PreCalculation, pass.Calculation, pass.Mitigation);
    }

    public TryHitEvent TryHit(CombatParticipants participants, Action<TryHitEvent> resolve)
    {
        TryHitEvent interaction = new(participants);
        resolve(interaction);
        foreach (ICombatContribution rule in Gather(participants)) rule.Hit(interaction);
        return interaction;
    }

    public ContactEvent Contact(CombatParticipants participants, bool contact)
    {
        ContactEvent interaction = new(participants, contact);
        foreach (ICombatContribution rule in Gather(participants)) rule.Contact(interaction);
        return interaction;
    }

    public NegationEvent Negate(CombatParticipants participants, HarmChannelId channel, Action<NegationEvent>? resolve = null)
    {
        NegationEvent interaction = new(participants, channel);
        resolve?.Invoke(interaction);
        foreach (ICombatContribution rule in Gather(participants)) rule.Negate(interaction);
        return interaction;
    }

    public DamageEvent Damage(CombatParticipants participants, Action<DamageEvent> resolve)
    {
        DamageEvent interaction = new(participants);
        resolve(interaction);
        foreach (ICombatContribution rule in Gather(participants)) rule.Damage(interaction);
        return interaction;
    }

    public MitigationEvent Mitigate(CombatParticipants participants, HarmChannelId channel, int incoming,
        Action<MitigationEvent>? resolve = null)
    {
        MitigationEvent interaction = new(participants, channel, incoming);
        resolve?.Invoke(interaction);
        foreach (ICombatContribution rule in Gather(participants)) rule.Mitigate(interaction);
        return interaction;
    }

    public ApplyHitEvent Apply(CombatParticipants participants, int damage, Action<ApplyHitEvent> apply,
        HealthApplicationMode mode = HealthApplicationMode.Damage)
    {
        ApplyHitEvent interaction = new(participants, damage, mode);
        foreach (ICombatContribution rule in Gather(participants).ToArray()) rule.Applying(interaction);
        apply(interaction);
        return interaction;
    }

    /// <summary>Runs application contributions then mutates the supplied canonical health track once.</summary>
    public ApplyHitEvent ApplyToHealth(CombatParticipants participants, int damage, Track health,
        HealthApplicationMode mode = HealthApplicationMode.Damage)
    {
        ArgumentNullException.ThrowIfNull(health);
        return Apply(participants, damage, interaction =>
        {
            double before = health.Current;
            if (before <= health.Minimum) return;
            double after = interaction.Mode == HealthApplicationMode.Terminal ? health.Minimum
                : Math.Max(health.Minimum, before - Math.Max(0d, interaction.Damage));
            if (after <= health.Minimum)
            {
                DefeatEvent defeat = new(interaction, before, health.Minimum);
                foreach (ICombatContribution rule in Gather(participants).ToArray()) rule.Defeating(defeat);
                after = Math.Min(before, defeat.RetainedHealth);
            }
            health.SetCurrent(after, clamp: true);
            interaction.ActualHealthLost = before - health.Current;
            interaction.Defeated = before > health.Minimum && health.Current <= health.Minimum;
        }, mode);
    }

    private IEnumerable<ICombatContribution> Gather(CombatParticipants participants)
    {
        foreach (ICombatContribution rule in FromActor(participants.Source)) yield return rule;
        if (participants.Target.Entity != participants.Source.Entity)
            foreach (ICombatContribution rule in FromActor(participants.Target)) yield return rule;
        if (_actions.TryGetValue(participants.Cause, out IReadOnlyList<ICombatContribution>? action))
            foreach (ICombatContribution rule in action) yield return rule;
    }

    private static IEnumerable<ICombatContribution> FromActor(Actor actor)
    {
        if (actor.TryGet<CombatContributions>(out var contributions))
            foreach (ICombatContribution rule in contributions.Rules) yield return rule;
        if (!actor.TryGet<EquipmentComponent>(out var equipment)) yield break;
        foreach (EntityId item in equipment.Assignments.Select(a => a.Item).Distinct())
            if (actor.Store.TryGet<CombatContributions>(item, out var itemRules))
                foreach (ICombatContribution rule in itemRules.Rules) yield return rule;
    }
}
