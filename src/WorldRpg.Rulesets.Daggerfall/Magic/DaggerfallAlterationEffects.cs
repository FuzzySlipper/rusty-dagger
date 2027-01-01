using System.Text.Json;
using System.Text.Json.Serialization;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Facts;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallShieldState([property: JsonRequired] int Starting, [property: JsonRequired] int Remaining);

/// <summary>Compiled alteration policy over the canonical effect and accepted-damage owners.</summary>
internal static class DaggerfallAlterationEffects
{
    private static readonly SecondDose ExtendTimeKeepStrength = new(Keeps.Sum, Keeps.Had);
    private static readonly SecondDose ExtendTimeSumStrength = new(Keeps.Sum, Keeps.Sum);

    internal static IEnumerable<DaggerfallEffectDefinition> Definitions(Action<DaggerfallActiveEffect> depleted, Action<DaggerfallActiveEffect, double>? updateStrength = null)
    {
        foreach (var element in new[] { DaggerfallMagicResistanceElement.Fire, DaggerfallMagicResistanceElement.Frost,
            DaggerfallMagicResistanceElement.DiseaseOrPoison, DaggerfallMagicResistanceElement.Shock, DaggerfallMagicResistanceElement.Magic })
        {
            var selected = element;
            string key = $"resist-{element.ToString().ToLowerInvariant()}";
            yield return new(key, key, SecondDose.Beside,
                Apply: effect => ValidateResistance(effect, selected), Resume: effect => ValidateResistance(effect, selected),
                Feedback: DaggerfallEffectFeedback.MagicSparkle,
                Spell: new(8, (int)element, SpellMaker: true, SupportsDuration: true),
                MagicDefense: effect =>
                {
                    var state = effect.State.Deserialize(DaggerfallMagicJson.Default.DaggerfallCastEffectState)
                        ?? throw new ArgumentException("Resistance effect state is missing.");
                    return new(0, 0, [new(selected,
                        DaggerfallMagicAdmissionPolicy.CalculateEffectChance(state.Settings, state.CasterLevel))]);
                },
                Every: null);
        }
        yield return new("shield", "shield", ExtendTimeSumStrength,
            Apply: effect => AttachShield(effect, depleted, updateStrength), Resume: effect => AttachShield(effect, depleted, updateStrength, resumed: true),
            Feedback: DaggerfallEffectFeedback.MagicSparkle,
            Spell: new(35, -1, SpellMaker: true, SupportsDuration: true, SupportsMagnitude: true,
                CreateState: state => ShieldState(new(state.Amount, state.Amount))),
            RefreshState: (incumbent, incoming) =>
            {
                var prior = ReadShield(incumbent.State);
                var added = ReadShield(incoming);
                int updated = (int)Math.Min(prior.Starting, (long)prior.Remaining + added.Starting);
                incumbent.State = ShieldState(prior with { Remaining = updated });
                updateStrength?.Invoke(incumbent, updated);
            },
            Most: static had => had.First,
            ReadStrength: static payload => ReadShield(payload).Starting,
            Every: null);

        yield return Movement("climbing", 28, new(false, EnhancesClimbing: true));
        yield return Movement("jumping", 27, new(false, EnhancesJumping: true));
        yield return Movement("slowfall", 25, new(false, GrantsSlowfall: true), DaggerfallMagicAllowedTargets.CasterOnly);
        yield return Movement("water-breathing", 30, new(false, GrantsWaterBreathing: true));
    }

    private static DaggerfallEffectDefinition Movement(string key, int type, DaggerfallMovementProtection protection,
        DaggerfallMagicAllowedTargets targets = DaggerfallMagicAllowedTargets.All) =>
        new(key, key, ExtendTimeKeepStrength,
            Apply: effect => ValidateMovement(effect, type), Resume: effect => ValidateMovement(effect, type),
            MovementProtection: protection,
            Spell: new(type, -1, SpellMaker: true, SupportsDuration: true, AllowedTargets: targets),
            IncumbentSettingsMatch: (_, _) => true,
            Every: null);

    internal static DaggerfallShieldState ReadShield(JsonElement state)
    {
        var value = state.Deserialize(DaggerfallMagicJson.Default.DaggerfallShieldState)
            ?? throw new ArgumentException("Shield effect state is missing.");
        if (value.Starting < 0 || value.Remaining < 0 || value.Remaining > value.Starting)
            throw new ArgumentException("Shield effect state contains an invalid remaining pool.");
        return value;
    }

    internal static JsonElement ShieldState(DaggerfallShieldState state) =>
        JsonSerializer.SerializeToElement(state, DaggerfallMagicJson.Default.DaggerfallShieldState);

    private static IEnumerable<Action> ValidateResistance(DaggerfallActiveEffect effect, DaggerfallMagicResistanceElement element)
    {
        var state = effect.State.Deserialize(DaggerfallMagicJson.Default.DaggerfallCastEffectState);
        if (state?.Settings is not { Type: 8 } settings || settings.SubType != (int)element || state.CasterLevel < 1)
            throw new ArgumentException("Resistance effect state does not match its compiled variant.");
        return [];
    }

    private static IEnumerable<Action> ValidateMovement(DaggerfallActiveEffect effect, int type)
    {
        DaggerfallCastEffectState? state = effect.State.Deserialize(DaggerfallMagicJson.Default.DaggerfallCastEffectState);
        if (state?.Settings is not { Type: var actualType, SubType: -1 } || actualType != type || state.CasterLevel < 1
            || state.Amount != 0 || state.SavePercent is < 1 or > 100)
            throw new ArgumentException($"Alteration movement state does not match its duration-only variant {type}:-1.");
        return [];
    }

    private static IEnumerable<Action> AttachShield(DaggerfallActiveEffect effect, Action<DaggerfallActiveEffect> depleted, Action<DaggerfallActiveEffect, double>? updateStrength, bool resumed = false)
    {
        var state = ReadShield(effect.State);
        if (resumed && state.Remaining == 0) throw new ArgumentException("A saved active shield cannot have a depleted pool.");
        if (state.Remaining == 0) effect.ExpireAfterCurrentRound = true;
        var rules = effect.Target.Get<CombatContributions>();
        var contribution = new ShieldContribution(effect, depleted, updateStrength);
        rules.Rules.Add(contribution);
        return [() => rules.Rules.Remove(contribution)];
    }

    private sealed class ShieldContribution(DaggerfallActiveEffect effect, Action<DaggerfallActiveEffect> depleted, Action<DaggerfallActiveEffect, double>? updateStrength) : ICombatContribution
    {
        public void Applying(ApplyHitEvent interaction)
        {
            if (interaction.Mode == HealthApplicationMode.Terminal
                || interaction.Participants.Target.Entity != effect.Target.Entity || interaction.Damage <= 0
                || effect.Target.Get<StatsComponent>().GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current <= 0)
                return;
            var prior = ReadShield(effect.State);
            int absorbed = Math.Min(prior.Remaining, interaction.Damage);
            interaction.Damage -= absorbed;
            int remaining = prior.Remaining - absorbed;
            effect.State = ShieldState(prior with { Remaining = remaining });
            if (remaining == 0) depleted(effect);
            else updateStrength?.Invoke(effect, remaining);
        }
    }
}
