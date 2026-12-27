using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Policies;
using EquipmentAssignment = WorldRpg.Kit.Inventory.EquipmentAssignment;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>
/// Physical mitigation by contact. A blow that connects is never missed; the target instead deflects or
/// absorbs it, by channel:
/// <list type="bullet">
/// <item>The player's raised guard answers first (<see cref="DaggerfallContactGuard"/>).</item>
/// <item>The weapon-material requirement is a target property: an immune target is never harmed, and a
/// player whose racial override requires silver is cut only by silver or better.</item>
/// <item>Deflection is the target's chance (Dodging and Agility) to turn the blow aside. On a channel the
/// tuning marks full it negates the whole blow before damage is rolled; on a partial channel it turns aside
/// a share of the rolled damage.</item>
/// <item>Absorption is the armour or shield covering the struck body part (or a monster's natural armour),
/// scaled per channel, taken off the damage that reaches it.</item>
/// </list>
/// </summary>
internal sealed class DaggerfallContactMitigation(DaggerfallContactInputs session, DaggerfallContactTuning tuning, DaggerfallContactGuard guard)
{
    /// <summary>The deflection draw's salt.</summary>
    internal const int DeflectionSalt = 71;

    /// <summary>Whether the attack's weapon can't hurt the target at all, for its material.</summary>
    internal bool Immune(DaggerfallPhysicalHarm harm)
    {
        string? minimum = harm.TargetId == DaggerfallActorIdentity.PlayerEntityId && session.PlayerCurse()?.RequiresSilver == true
            ? "silver" : harm.Target.MinimumMaterial;
        return harm.WeaponMaterial is not null
            && !DaggerfallFormulaPolicy.CanHitMaterial(harm.WeaponMaterial, minimum, DaggerfallFormulaPolicy.ClassicWeaponMaterialRanks);
    }

    /// <summary>What the player's guard makes of a blow, and pays for; null when it isn't up, or the blow can't hurt them anyway.</summary>
    internal DaggerfallGuardAnswer? Guard(DaggerfallPhysicalHarm harm, HarmChannelId channel, DaggerfallStrikePose stands, Vector3 from, bool shot, bool weapon) =>
        Immune(harm) ? null : guard.Meets(stands.Eye, stands.Forward, from, channel, shot, weapon);

    /// <summary>Whether the target turns the whole harm away before it is calculated.</summary>
    public void Negate(NegationEvent negation, DaggerfallPhysicalHarm harm)
    {
        if (Immune(harm)) negation.Negation = HarmNegation.Immune;
        if (negation.Negated || !DaggerfallHarmChannels.IsPhysical(negation.Channel)) return;
        if (tuning.DeflectionFor(negation.Channel) is { Mode: DaggerfallDeflectionMode.Full } && Deflects(harm))
            negation.Negation = HarmNegation.Deflected;
    }

    /// <summary>What the target deflects, absorbs or resists of the calculated harm.</summary>
    public void Mitigate(MitigationEvent mitigation, DaggerfallPhysicalHarm harm)
    {
        if (!DaggerfallHarmChannels.IsPhysical(mitigation.Channel)) return;
        int guarded = (int)Math.Round(mitigation.Incoming * harm.Guarded, MidpointRounding.AwayFromZero);
        mitigation.Deflected += guarded;
        if (tuning.DeflectionFor(mitigation.Channel) is { Mode: DaggerfallDeflectionMode.Partial, Fraction: double fraction } && Deflects(harm))
            mitigation.Deflected += (int)Math.Round((mitigation.Incoming - guarded) * fraction, MidpointRounding.AwayFromZero);
        mitigation.Absorbed += Absorption(harm, mitigation.Channel);
    }

    /// <summary>
    /// The target's deflection chance in percent: a base, its Dodging skill, Agility and Luck above average, and the
    /// player's biography. It is the same with a guard up.
    /// </summary>
    internal int DeflectionChance(long target)
    {
        if (session.StatsOf(target) is not StatsComponent stats) return 0;
        double chance = tuning.DeflectionBaseChance
            + Read(stats, DaggerfallMechanicsIds.Dodging) * tuning.DeflectionPerDodgingPoint
            + (Read(stats, DaggerfallMechanicsIds.Agility) - 50) * tuning.DeflectionPerAgilityAbove50
            + (Read(stats, DaggerfallMechanicsIds.Luck) - 50) * tuning.DeflectionPerLuckAbove50
            + (target == DaggerfallActorIdentity.PlayerEntityId ? session.PlayerAvoidHit() : 0);
        return (int)Math.Clamp(Math.Round(chance, MidpointRounding.AwayFromZero), 0d, tuning.DeflectionMaximumChance);
    }

    /// <summary>What the target's protection on the struck body part takes off one blow on a channel.</summary>
    internal int Absorption(DaggerfallPhysicalHarm harm, HarmChannelId channel)
    {
        double points = 0d;
        string slot = DaggerfallCombatRules.BodySlot(harm.BodyPart);
        foreach (EquipmentAssignment assignment in session.EquipmentOf(harm.TargetId).Assignments)
        {
            DaggerfallItemDefinition item = session.Definitions.RequireItem(new DaggerfallItemId(assignment.Item.Definition.Value));
            if (item.Armor is { } worn && assignment.Slot.Value == slot)
                points += session.Definitions.ArmorValuesByMaterial[worn.Material] * tuning.AbsorptionPerArmorPoint;
            else if (item.Shield is { } shield && assignment.Slot.Value == "left-hand" && DaggerfallCombatRules.ShieldCovers(item, harm.BodyPart))
                points += shield.Armor * tuning.AbsorptionPerShieldPoint;
        }
        // The player's worn armor enchantments shift its whole armor value once, not any one piece; the
        // donor's value falls as armor strengthens, so a negative shift absorbs more.
        if (harm.TargetId == DaggerfallActorIdentity.PlayerEntityId)
            points = Math.Max(0d, points - session.PlayerArmorValueModifier() * tuning.AbsorptionPerArmorValueShift);
        // A creature's natural armour class is lower the tougher its hide; the baseline is an unarmoured beast.
        if (harm.Target.Capabilities.UsesNaturalArmor || (harm.Target.TemplateId is null && harm.Target.Kind == DaggerfallActorKinds.Monster))
            points += Math.Max(0d, tuning.MonsterArmorBaseline - harm.Target.Armor) * tuning.MonsterAbsorptionPerPoint;
        return (int)Math.Round(points * tuning.AbsorptionMultiplier(channel), MidpointRounding.AwayFromZero);
    }

    private bool Deflects(DaggerfallPhysicalHarm harm)
    {
        if (!session.CanDeflect(harm.TargetId)) return false;
        int chance = DeflectionChance(harm.TargetId);
        if (chance <= 0) return false;
        bool enemy = harm.AttackerId != DaggerfallActorIdentity.PlayerEntityId;
        long roll = session.Random.DrawKeyed(new KeyedRngRequest(DaggerfallRandomKey.Seed, enemy ? CombatRandomKey.EnemyScope : DaggerfallRandomKey.PlayerScope,
            DaggerfallRandomKey.For(harm.Generation, harm.SimulationStep, harm.AttackerId, harm.TargetId, DeflectionSalt), 1, 100)).Value;
        return roll <= chance;
    }

    private static int Read(StatsComponent stats, DaggerfallStatId stat) => stats.GetStat(StatId.Parse(stat.Value)).ValueInt;
}
