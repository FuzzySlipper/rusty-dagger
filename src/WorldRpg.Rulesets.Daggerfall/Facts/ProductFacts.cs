using RustyWorlds.Actors;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall.Facts;

/// <summary>What the guard did with a blow that met it up.</summary>
/// <param name="Met">What became of the blow.</param>
/// <param name="Stops">What share of the blow it stopped.</param>
/// <param name="Broke">Whether the blow broke it.</param>
/// <param name="Perfect">Whether it had come up just before the blow, which then cost nothing.</param>
/// <param name="Shield">Whether a shield was held up, rather than a weapon or empty hands.</param>
internal readonly record struct DaggerfallGuardAnswer(GuardMet Met, double Stops, bool Broke, bool Perfect, bool Shield);

internal interface IProductFact : IWorldRpgFact;
internal sealed record SpellCastFact(DaggerfallCastOutcome Outcome, long? Sequence, long? CasterId,
    string? SpellKey, int Cost, DaggerfallCastEffectResult[] Effects, DaggerfallSpellAbsorptionResult[]? Absorptions = null,
    string? SpellName = null, int Element = 0, ulong? SourceItem = null) : IProductFact;
internal sealed record MagicEffectFact(DaggerfallEffectOutcome Outcome) : IProductFact;
internal sealed record SpellTrackRestoredFact(long TargetId, string Track, int Requested, double Restored) : IProductFact;
/// <summary>One delivered transfer reports requested loss, bounded loss, bounded recovery and terminal target outcome.</summary>
internal sealed record VitalTransferredFact(long CasterId, long TargetId, string Track, int AdmittedAmount,
    double ActualLoss, double ActualRecovery, bool TargetDefeated, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
internal sealed record MagicItemIdentifiedFact(ulong ItemId,bool Success) : IProductFact;
internal enum DaggerfallDamageCause { PhysicalAttack, Fall, Hazard, Effect, Quest, Drowning, Exhaustion }
/// <summary>One accepted live health application. Calculated damage and actual health lost intentionally differ at bounds or contributions.</summary>
internal sealed record DamageAppliedFact(long SourceActorId, long TargetActorId, DaggerfallDamageCause Cause,
    int CalculatedDamage, double ActualHealthLost, int StruckBody, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
internal sealed record ActorDamagedFact(long ActorId, long SourceActorId, DaggerfallDamageCause Cause,
    int CalculatedDamage, double ActualHealthLost) : IProductFact
{
    /// <summary>The accepted application outcome, independent of later damage in the same delivered batch.</summary>
    public bool TargetDefeated { get; init; }
}
internal sealed record ActorDiedFact(long ActorId, long KillerId, DaggerfallDamageCause Cause,
    int CalculatedDamage, double ActualHealthLost, ulong OriginatingGeneration, ulong OriginatingSequence) : IProductFact;
internal sealed record AzurasStarCaptureFact(long TargetId, ulong? ItemId, DaggerfallStarCaptureOutcome Outcome) : IProductFact;
/// <summary>One ring's accepted reflection, tied to its durable item source and ordinary damage result.</summary>
internal sealed record ArtifactDamageReflectedFact(ulong SourceItemId, long SourceActorId, long TargetActorId,
    int ReflectedDamage, double ActualHealthLost, ulong OriginatingGeneration, ulong OriginatingSequence) : IProductFact;
internal sealed record ArtifactTerminalStrikeFact(ulong SourceItemId, long SourceActorId, long TargetActorId,
    int AddedDamage, ulong OriginatingGeneration, ulong OriginatingSequence) : IProductFact;
internal sealed record ArtifactResourceTransferredFact(ulong SourceItemId, long SourceActorId, long TargetActorId,
    double Magicka, int Strength, ulong OriginatingGeneration, ulong OriginatingSequence) : IProductFact;
internal sealed record ActorTransformedFact(ulong SourceItemId, long SourceActorId, long TargetActorId,
    DaggerfallWabbajackOutcome Outcome, string? ReplacementDefinition, ulong OriginatingGeneration, ulong OriginatingSequence) : IProductFact;
/// <summary>A monster's accepted fatigue consequence remains distinct from health damage and its bounded live loss is observable.</summary>
internal sealed record FatigueAppliedFact(long SourceActorId, long TargetActorId,
    int CalculatedFatigueLoss, double ActualFatigueLost, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
internal sealed record SpellPointsAppliedFact(long SourceActorId, long TargetActorId,
    int CalculatedSpellPointLoss, double ActualSpellPointsLost, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>One accepted dungeon action magicka drain on a canonical actor track.</summary>
internal sealed record DungeonMagickaDrainedFact(long TargetActorId, string ActionId, double ActualMagickaLost,
    ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
internal enum AttackRejection { MissingPlayerPosition, UnknownExplicitCombatant, TargetDefeated, Equipping, Cooldown, AttackInProgress, Winded, NoAttackPolicy, InsufficientWeaponMaterial, EmptyQuiver, Incapacitated }
internal sealed record AttackRejectedFact(AttackRejection Reason, long? ActorId = null) : IProductFact;
/// <summary>The player's guard broke, by being held until the stamina was gone or <paramref name="ByBlow"/>, whose own <see cref="BlowMetGuardFact"/> comes first.</summary>
internal sealed record PlayerGuardBrokeFact(bool ByBlow, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>
/// A blow or shot reached the player with the guard up. One the guard stopped whole has no other outcome; of any other,
/// what it did comes first.
/// </summary>
internal sealed record BlowMetGuardFact(long AttackerId, DaggerfallGuardAnswer Answer, bool Shot, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact
{ internal DaggerfallStrikeFeedback Feedback { get; init; } = DaggerfallStrikeFeedback.Unarmed; }
/// <summary>
/// One player attack passed cooldown and stamina admission, independently of what it meets.
/// <paramref name="TargetId"/> is the target it was aimed at, if any.
/// </summary>
internal sealed record PlayerAttackStartedFact(ulong OriginatingGeneration, ulong OriginatingSimulationStep, long? TargetId = null) : IProductFact
{ internal DaggerfallStrikeFeedback Feedback { get; init; } = DaggerfallStrikeFeedback.Unarmed; }
/// <summary>
/// A player attack motion began, which presentation plays to the rules' clock. <paramref name="Attack"/> is one of
/// <see cref="Modules.Combat.DaggerfallAttackIds"/>; a null <paramref name="Timing"/> is a hold with no set length.
/// </summary>
internal sealed record PlayerAttackMotionFact(string Attack, Modules.Combat.DaggerfallAttackTiming? Timing,
    ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>The left hand began a cast of a spell of this element; the weapon rests in the right.</summary>
internal sealed record PlayerCastMotionFact(int Element, Modules.Combat.DaggerfallAttackTiming Timing,
    ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>The player's last attack motion ended with nothing after it: the weapon returns to rest.</summary>
internal sealed record PlayerAttackRestFact(ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>
/// An enemy's swing at <paramref name="TargetId"/> began a wind-up its damage cannot land before:
/// <paramref name="WindUpSeconds"/> after the admitted step, however early the strike's frame comes.
/// </summary>
internal sealed record EnemyAttackTelegraphFact(long AttackerId, long TargetId, double WindUpSeconds,
    ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>
/// One enemy melee swing began. The attack's outcome is already decided, so the
/// presentation can play the matching strike, but nothing has been applied yet:
/// the damage lands when the authored damage frame is reached.
/// </summary>
internal sealed record EnemyAttackStartedFact(long AttackerId, long TargetId, bool WillHit, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact
{ internal bool Ranged { get; init; }
  internal DaggerfallStrikeFeedback Feedback { get; init; } = DaggerfallStrikeFeedback.Unarmed; }
/// <summary>
/// A released shot met world geometry before it met an actor. The missile died on the cover.
/// </summary>
internal sealed record RangedShotBlockedFact(long AttackerId, long TargetId, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>Physical contact is distinct from accepted health loss; body follows the donor table.</summary>
internal sealed record AttackHitFact(long AttackerId, long TargetId, int CalculatedDamage, double ActualHealthLost,
    int StruckBody, bool EnemyAttack, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact
{
    internal DaggerfallStrikeFeedback Feedback { get; init; } = DaggerfallStrikeFeedback.Unarmed;
    /// <summary>What the target turned aside or absorbed of this blow before it reached health; none under classic.</summary>
    internal DaggerfallHarmMitigation Mitigated { get; init; }
    /// <summary>The target's protection took the whole blow: it connected but cost no health.</summary>
    internal bool FullyAbsorbed => Mitigated.Absorbed > 0 && ActualHealthLost <= 0d;
}
/// <summary>
/// A blow or shot met a body drawn on a skeleton at <paramref name="Bone"/>. Nothing reads a meaning into the bone yet:
/// headshots or limb harm are Patch's call.
/// </summary>
internal sealed record AttackMetBoneFact(long AttackerId, long TargetId, string Bone, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>A player's blow landed on a body: what it did to it, and which attack it was, one of <see cref="Modules.Combat.DaggerfallAttackIds"/>.</summary>
internal sealed record ActorStruckFact(long TargetId, DaggerfallStrikeReaction Reaction, string Attack, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>The damage a target's mitigation took off one connected blow: deflected aside and absorbed by its protection.</summary>
internal readonly record struct DaggerfallHarmMitigation(int Deflected, int Absorbed);
/// <summary>
/// A blow that connected and the target negated whole before any damage, by deflecting it or absorbing all of it.
/// Classic never negates a connected blow this way; its miss is the to-hit roll.
/// </summary>
internal sealed record AttackNegatedFact(long AttackerId, long TargetId, WorldRpg.Rulesets.Daggerfall.Facts.HarmNegation Negation, bool EnemyAttack,
    ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact
{ internal DaggerfallStrikeFeedback Feedback { get; init; } = DaggerfallStrikeFeedback.Unarmed; }
/// <summary>
/// A blow or shot that met no body: a swing whose volume touched no one, or an arrow that flew its range.
/// <paramref name="TargetId"/> is whom it was aimed at, when anyone.
/// </summary>
internal sealed record AttackWhiffedFact(long AttackerId, long? TargetId, bool EnemyAttack, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact
{ internal DaggerfallStrikeFeedback Feedback { get; init; } = DaggerfallStrikeFeedback.Unarmed; }
internal sealed record LootAwardedFact(long ActorId, string ItemId, ulong Quantity, ulong OriginatingSequence) : IProductFact;
/// <summary>
/// One item's condition changed through an accepted physical hit, carrying the break that the change
/// caused. Effects and presentation observe this result instead of running wear again: the hit already
/// resolved, and the item's owner is whoever was wearing or swinging it. <paramref name="PluralBreak"/>
/// carries the donor's authored plural set (boots, gauntlets, greaves) resolved from the item's native
/// template, so a reader never re-derives content meaning from the identifier it prints.
/// </summary>
internal sealed record EquipmentWornFact(long OwnerActorId, ulong DurableItemId, string ItemId, bool PluralBreak,
    int PreviousCondition, int CurrentCondition, bool Broken, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;
/// <summary>Explicit interaction emptied the defeated actor's durable loot container.</summary>
internal sealed record CorpseLootedFact(long ActorId) : IProductFact;
/// <summary>One explicit interaction confirmed that a defeated actor left no generated loot.</summary>
internal sealed record CorpseSearchedEmptyFact(long ActorId) : IProductFact;
internal sealed record ExperienceAwardedFact(long ActorId, int Amount) : IProductFact;
/// <summary>Ruleset-owned state change; presentation maps it to normalized actor media without depending on behavior internals.</summary>
internal sealed record EnemyBehaviorTransitionFact(long ActorId, EnemyBehaviorState Previous, EnemyBehaviorState Current, ulong OriginatingGeneration, ulong OriginatingSimulationStep) : IProductFact;

/// <summary>Accepted weapon meaning captured before impact wear can break or unequip the source.</summary>
internal readonly record struct DaggerfallStrikeFeedback(bool Weapon, string SwingCue)
{
    internal static DaggerfallStrikeFeedback Unarmed => new(false, "swing");
    internal static DaggerfallStrikeFeedback Bow => new(true, "sound.3");

    /// <summary>Whether it was loosed from a bow, so that it lands far from whoever struck.</summary>
    internal bool Shot => SwingCue == Bow.SwingCue;
}

internal sealed record SoulTrapResolvedFact(long TargetId, string Message, bool AllowsDeath) : IProductFact;
