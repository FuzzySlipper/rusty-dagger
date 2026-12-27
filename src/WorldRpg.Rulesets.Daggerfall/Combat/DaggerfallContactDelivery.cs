using System.Numerics;
using Rusty.Engine;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Policies;
using Combatant = WorldRpg.Rulesets.Daggerfall.Modules.Combat.DaggerfallCombatRules.Combatant;
using PreparedPhysicalAttack = WorldRpg.Rulesets.Daggerfall.Modules.Combat.DaggerfallCombatRules.DaggerfallPreparedAttack;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>
/// Physical delivery by contact. There is no to-hit roll: a blow that physically connects has hit, and the
/// target's mitigation decides what it takes.
/// <list type="bullet">
/// <item>The player's swing sweeps an authored arc through its hit window and lands on the first actor body in its
/// path. An enemy's swing waits for its hit frame and reaches every actor body its swing volume touches there, which may
/// be an actor it was not aimed at, or several.</item>
/// <item>An arrow flies segment by segment each admitted step from the shooter's eye, and harms the first
/// actor body it meets; world geometry stops it. An enemy archer leads a moving target and holds a shot
/// another body or the world would stop.</item>
/// </list>
/// The player's raised guard answers a blow before anything else does (<see cref="DaggerfallContactGuard"/>).
/// Dodging is deflection and records a use on each blow that connects with the player; Critical Strike, with a held enchantment's attack-chance shift, is a
/// chance of bonus damage on a power attack or a chain finisher; a target that hasn't noticed the player takes a
/// backstab by Backstabbing; a monster's natural
/// attack lands the slots that clear the player's reflexes; armour absorbs; and a whiff or a negated blow runs no
/// Strikes payload.
/// </summary>
internal sealed class DaggerfallContactDelivery(IDaggerfallPhysicalHarmOperations ops, DaggerfallContactTuning tuning)
{
    private const long PlayerId = DaggerfallActorIdentity.PlayerEntityId;
    /// <summary>The critical-strike draw's salt.</summary>
    internal const int CriticalSalt = 70;
    // An arrow struck out of the air, for the eye alone: how far ahead of the player's eye the weapon meets it, and how fast
    // (metres a second), how long (seconds) and at what turning (radians a second) it goes on, slow enough to be seen going.
    private const float TurnedAhead = .9f, TurnedSpeed = 8f, TurnedFalls = 9.8f, TurnedSpin = 14f;
    private const double TurnedFlies = .7d;
    private readonly List<DeferredAttackImpact> _released = [];
    private readonly List<Shot> _shots = [];

    /// <summary>Whether a player's projectile is released or in flight.</summary>
    public bool HasPlayerFlight => _released.Any(shot => shot.Request.AttackerId == PlayerId) || _shots.Any(shot => shot.Release.Request.AttackerId == PlayerId);

    /// <summary>An enemy archer holds a shot that another body or the world would stop before its target.</summary>
    public bool HoldsFire(long archer, long target) => !LineOfFireClear(archer, target);

    /// <summary>Whether a shot from the archer's muzzle at its target's eye would meet the target first.</summary>
    private bool LineOfFireClear(long archer, long target)
    {
        if (ops.StrikePose(archer) is not DaggerfallStrikePose from || ops.StrikePose(target) is not DaggerfallStrikePose to) return false;
        SegmentContact first = ops.Contact.Segment(archer, from.Muzzle, to.Eye, ops.ContactEnvironment());
        return first.Kind == ContactKind.None || first.Kind == ContactKind.Actor && first.ActorId == target;
    }

    /// <summary>Delivers a prepared attack at its impact.</summary>
    public void Apply(AttackRequest request, PreparedPhysicalAttack attack, FactBuffer<IProductFact> facts)
    {
        DaggerfallAdmittedAttack admission = attack.Admission
            ?? throw new InvalidOperationException("A contact-delivered attack carries its admission to the impact that resolves it.");
        if (admission.Ranged)
        {
            // A shot with no animated release (an explicit attack) flies its whole range at once.
            if (Launch(new DeferredAttackImpact(request, attack)) is not Shot shot || !Fly(shot, shot.Remaining, facts)) Whiff(request, attack, facts);
            return;
        }
        // The player's timed swing has already swept its arc through the hit window, and met whom it met.
        if (request.AttackerId == PlayerId && request.Delayed)
        {
            if (ops.TakeSweptTarget() is { } swept) Connect(request, attack, swept.Target, facts, swept.Bone);
            else Whiff(request, attack, facts);
            return;
        }
        if (ops.StrikePose(request.AttackerId) is not DaggerfallStrikePose pose) { Whiff(request, attack, facts); return; }
        double reach = admission.Attack.Reach ?? ops.ReachOf(request.AttackerId) ?? tuning.DefaultReach;
        // The swing sweeps a box from the attacker's eye, as deep as the attack's reach beyond the front of its body, so it
        // meets whoever stands within its body's span as well as at its reach's end.
        (SpatialShape swing, SpatialPose at) = DaggerfallContactVolume.Ahead(pose.Eye, pose.Forward, tuning.SwingWidth, tuning.SwingHeight, tuning.SwingDrop,
            reach + pose.Front);
        VolumeContact touched = ops.Contact.Volume(request.AttackerId, swing, at, pose.Eye, ops.ContactEnvironment(), Passes(admission));
        if (touched.Actors.Count == 0) { Whiff(request, attack, facts); return; }
        foreach (ActorVolumeContact contact in touched.Actors) Connect(request, attack, contact.ActorId, facts, contact.Bone);
    }

    /// <summary>Takes a released projectile into flight; false when the impact is not a flight.</summary>
    public bool DeferImpact(DeferredAttackImpact impact)
    {
        if (!impact.Request.Delayed || impact.Attack is not PreparedPhysicalAttack { IsRanged: true }) return false;
        _released.Add(impact);
        return true;
    }

    /// <summary>Launches this update's releases from the shooter's current eye, then flies every arrow on by the elapsed time.</summary>
    public void AdvanceFlight(ulong generation, ulong simulationStep, double elapsedSeconds,
        IReadOnlyDictionary<long, WorldPoint> positions, FactBuffer<IProductFact> facts)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0d) throw new ArgumentOutOfRangeException(nameof(elapsedSeconds));
        foreach (DeferredAttackImpact release in _released)
            if (release.Request.Generation == generation && Launch(release, simulationStep) is Shot shot) _shots.Add(shot);
        _released.Clear();
        double step = tuning.ProjectileSpeed * elapsedSeconds;
        foreach (Shot shot in _shots.ToArray())
        {
            if (shot.Release.Request.Generation != generation) { _shots.Remove(shot); continue; }
            if (shot.Turned is not null)
            {
                Tumble(shot, (float)elapsedSeconds);
                if (shot.Remaining <= 0d) _shots.Remove(shot);
            }
            else if (Fly(shot, Math.Min(step, shot.Remaining), facts))
            {
                if (shot.Turned is null) _shots.Remove(shot);
            }
            else if (shot.Remaining <= 0d)
            {
                _shots.Remove(shot);
                Whiff(shot.Release.Request, (PreparedPhysicalAttack)shot.Release.Attack, facts);
            }
        }
    }

    /// <summary>The current flight poses the world appearance draws.</summary>
    public IReadOnlyList<DaggerfallRangedFlightView> ReadFlights(ulong generation, ulong simulationStep) =>
        [.. _shots.Where(shot => shot.Release.Request.Generation == generation)
            .OrderBy(shot => shot.Release.Request.AttackerId).ThenBy(shot => shot.ReleaseStep)
            .Select(shot => new DaggerfallRangedFlightView(
                new RangedShotIdentity(generation, shot.Release.Request.AttackerId, shot.Release.Request.TargetId ?? 0, shot.ReleaseStep),
                WorldPoint.From(shot.Position), shot.Direction))];

    /// <summary>A site transition retires every flight.</summary>
    public void ClearFlight()
    {
        _released.Clear();
        _shots.Clear();
    }

    public void RebaseFlight(Vector3 delta)
    {
        foreach (Shot shot in _shots) shot.Position += delta;
    }

    /// <summary>An arrow's start: the shooter's muzzle, aimed along the player's look or at a named target's eye.</summary>
    private Shot? Launch(DeferredAttackImpact release, ulong? releaseStep = null)
    {
        AttackRequest request = release.Request;
        if (!ops.IsLiveCombatant(request.AttackerId) || ops.StrikePose(request.AttackerId) is not DaggerfallStrikePose pose) return null;
        Vector3 aim = request.AttackerId != PlayerId && request.TargetId is long target && ops.StrikePose(target) is DaggerfallStrikePose targeted
            ? Lead(pose.Muzzle, targeted.Eye, ops.VelocityOf(target)) - pose.Muzzle : pose.Forward;
        if (!float.IsFinite(aim.LengthSquared()) || aim.LengthSquared() <= 1e-6f) return null;
        var attack = (PreparedPhysicalAttack)release.Attack;
        double range = attack.Admission?.Attack.Reach ?? ops.ReachOf(request.AttackerId) ?? tuning.DefaultRange;
        return new Shot(release, pose.Muzzle, Vector3.Normalize(aim), range, releaseStep ?? request.SimulationStep);
    }

    /// <summary>
    /// Where an enemy archer aims to meet a moving target: its eye now, carried along its velocity for the
    /// arrow's flight time there, by the tuned share of a full lead.
    /// </summary>
    private Vector3 Lead(Vector3 from, Vector3 target, Vector3 velocity)
    {
        double flight = Vector3.Distance(from, target) / tuning.ProjectileSpeed;
        Vector3 led = target + velocity * (float)(flight * tuning.ArcherLeadFraction);
        return float.IsFinite(led.LengthSquared()) ? led : target;
    }

    /// <summary>The bodies an attack goes through: allies on the same side (and civilians when spared).</summary>
    private Func<long, bool>? Passes(DaggerfallAdmittedAttack? admission) =>
        admission is not null ? target => ops.PassesThrough(admission.Request.AttackerId, target, admission.HarmsCivilians) : null;

    /// <summary>Flies one segment; true when the shot ended by meeting an actor or the world.</summary>
    private bool Fly(Shot shot, double distance, FactBuffer<IProductFact> facts)
    {
        if (distance <= 0d) return false;
        Vector3 to = shot.Position + shot.Direction * (float)distance;
        AttackRequest request = shot.Release.Request;
        SegmentContact contact = ops.Contact.Segment(request.AttackerId, shot.Position, to, ops.ContactEnvironment(), Passes(((PreparedPhysicalAttack)shot.Release.Attack).Admission));
        shot.Position = to;
        shot.Remaining -= distance;
        switch (contact.Kind)
        {
            case ContactKind.Actor:
                if (Connect(request, (PreparedPhysicalAttack)shot.Release.Attack, contact.ActorId!.Value, facts, contact.Bone, shot.Direction) is { Perfect: true, Shield: false })
                    TurnAside(shot);
                return true;
            case ContactKind.World:
                facts.Append(new RangedShotBlockedFact(request.AttackerId, request.TargetId ?? 0, request.Generation, request.SimulationStep));
                return true;
            default:
                return false;
        }
    }

    // An arrow the player's weapon struck out of the air glances off ahead, up and to the side, tumbles and falls, and meets no one.
    private void TurnAside(Shot shot)
    {
        if (ops.StrikePose(PlayerId) is not DaggerfallStrikePose stands) return;
        Vector3 right = Vector3.Cross(shot.Direction, Vector3.UnitY) is var across && across.LengthSquared() > 1e-6f ? -Vector3.Normalize(across) : Vector3.UnitX;
        shot.Position = stands.Eye - shot.Direction * TurnedAhead;
        shot.Turned = Vector3.Normalize(right * .4f - shot.Direction * .8f + Vector3.UnitY * .5f) * TurnedSpeed;
        shot.Remaining = TurnedFlies;
    }

    private void Tumble(Shot shot, float seconds)
    {
        Vector3 flies = shot.Turned!.Value - Vector3.UnitY * (TurnedFalls * seconds), to = shot.Position + flies * seconds;
        SegmentContact met = ops.Contact.Segment(PlayerId, shot.Position, to, ops.ContactEnvironment(), static _ => true);
        // It goes end over end along its way.
        shot.Direction = Vector3.Normalize(Vector3.Transform(shot.Direction, Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.UnitY, flies)), TurnedSpin * seconds)));
        (shot.Position, shot.Turned) = (to, flies);
        shot.Remaining = met.Kind == ContactKind.World ? 0d : shot.Remaining - seconds;
    }

    /// <summary>
    /// One blow that connected with <paramref name="targetId"/>: contact, the player's guard, negation before the roll, the
    /// damage roll with backstab and critical bonus (or the monster's landed slots), mitigation, then the
    /// shared application. A blow that met a body drawn on a skeleton says at which <paramref name="bone"/>, which gives
    /// it nothing more (what a bone means is Patch's call). A shot comes along <paramref name="flies"/>. Returns what the
    /// player's guard did with it, when it met one.
    /// </summary>
    private DaggerfallGuardAnswer? Connect(AttackRequest request, PreparedPhysicalAttack attack, long targetId, FactBuffer<IProductFact> facts, string? bone = null, Vector3? flies = null)
    {
        if (bone is not null) facts.Append(new AttackMetBoneFact(request.AttackerId, targetId, bone, request.Generation, request.SimulationStep));
        DaggerfallAdmittedAttack admission = attack.Admission!;
        if (!ops.TryResolve(request.AttackerId, out Combatant attacker) || !ops.TryResolve(targetId, out Combatant target)) return null;
        bool enemy = admission.EnemyAttack;
        // Dodging is the player's deflection, so every enemy blow that reaches the player uses it.
        if (enemy && targetId == PlayerId)
            ops.RecordSkillUse(new DaggerfallSkillUse(DaggerfallMechanicsIds.Dodging.Value, DaggerfallSkillUseReason.DodgingEnemyAttack, DaggerfallSkillUseOutcome.Attempted));
        CombatParticipants participants = ops.Participants(attacker.Id, targetId, admission.Action ?? attacker.Definition.ActionId ?? "attack");
        if (!ops.Rules.Contact(participants, true).Contact) return null;
        // Whatever the blow then does, its target now knows who struck it.
        bool backstab = attacker.Id == PlayerId && ops.TargetUnaware(targetId);
        if (attacker.Id == PlayerId) ops.AlertTarget(targetId);
        // Every connect trains the player's weapon skill, whatever the target then does to the blow; the
        // shared application credits a blow that lands, so only a negated connect is credited here.
        string? playerSkill = attacker.Id == PlayerId ? admission.Attack.Skill : null;
        void CreditNegatedConnect() { if (playerSkill is not null) ops.RecordPlayerWeaponHit(playerSkill); }
        // Force doesn't need the blow to hurt: a kick that armour stops still shoves.
        void Strike() { if (admission.PlayerAttack is { } attack) ops.Strike(request, targetId, attack, facts); }
        void StrikeKick() { if (admission.PlayerAttack == DaggerfallAttackIds.Kick) Strike(); }
        void Negated(HarmNegation how) => facts.Append(new AttackNegatedFact(attacker.Id, targetId, how, enemy, request.Generation, request.SimulationStep) { Feedback = attack.Feedback });
        ExplicitMeleeRequest key = new(attacker.Id, targetId, request.Generation, request.SimulationStep, request.FixedDeltaSeconds);
        DaggerfallAttackDefinition weapon = admission.Attack;
        int body = DaggerfallFormulaPolicy.CalculateStruckBodyPart(ops.Draw(key, attacker.Id, targetId, CombatRandomKey.BodySalt, 0, 19, enemy));
        DaggerfallPhysicalHarm harm = new(attacker.Id, targetId, target.Definition, weapon.Skill, weapon.Material, body, request.Generation, request.SimulationStep);
        HarmChannelId channel = DaggerfallHarmChannels.ForWeaponSkill(weapon.Skill);
        DaggerfallGuardAnswer? guarded = targetId == PlayerId && ops.StrikePose(PlayerId) is DaggerfallStrikePose stands
            // A blow is judged by where its striker stands and a shot by the way it comes; one from nowhere known comes from ahead.
            ? ops.Mitigation.Guard(harm, channel, stands, flies is { } way ? stands.Eye - way : ops.StrikePose(attacker.Id)?.Eye ?? stands.Eye + stands.Forward,
                shot: admission.Ranged, weapon: ops.PlayerHoldsWeapon) : null;
        // What a blow at a raised guard came to, once its harm is told.
        void Guarded()
        {
            if (guarded is not { } answer) return;
            facts.Append(new BlowMetGuardFact(attacker.Id, answer, admission.Ranged, request.Generation, request.SimulationStep) { Feedback = attack.Feedback });
            if (answer.Broke) facts.Append(new PlayerGuardBrokeFact(ByBlow: true, request.Generation, request.SimulationStep));
        }
        if (guarded is { Stops: >= 1d }) { Guarded(); return guarded; }
        harm = harm with { Guarded = guarded?.Stops ?? 0d };
        NegationEvent negation = ops.Rules.Negate(participants, channel, value => ops.Mitigation.Negate(value, harm));
        if (negation.Negation == HarmNegation.Immune && !enemy)
            facts.Append(new AttackRejectedFact(AttackRejection.InsufficientWeaponMaterial));
        if (negation.Negated)
        {
            CreditNegatedConnect();
            // Immunity is reported by the material refusal above; a deflection is a negation the player sees and hears.
            if (negation.Negation != HarmNegation.Immune) Negated(negation.Negation);
            StrikeKick();
            Guarded();
            return guarded;
        }

        DaggerfallMonsterHit[] slots = [];
        Action<DamageEvent> roll;
        if ((attacker.Definition.Capabilities.UsesNaturalArmor || (attacker.Definition.TemplateId is null && attacker.Definition.Kind == DaggerfallActorKinds.Monster))
            && weapon.Skill == DaggerfallMechanicsIds.HandToHand.Value)
        {
            (int total, slots) = MonsterSlots(key, attacker, target, enemy);
            roll = value => value.Damage = Math.Max(0, total);
        }
        else
        {
            int damageModifier = attacker.Id == PlayerId ? ops.PlayerDamageModifier(weapon) : 0;
            Action<DamageEvent> rolled = ops.DamageRoll(key, attacker, target, weapon, enemy, damageModifier);
            double scale = admission.DamageMultiplier * (backstab ? ops.BackstabMultiplier(attacker) : 1d);
            roll = value =>
            {
                rolled(value);
                value.Damage = (int)Math.Round(value.Damage * scale, MidpointRounding.AwayFromZero);
                if (admission.MayCritical && ops.Draw(key, attacker.Id, targetId, CriticalSalt, 1, 100, enemy) <= CriticalChance(attacker))
                    value.Damage = (int)Math.Round(value.Damage * tuning.CriticalDamageMultiplier, MidpointRounding.AwayFromZero);
            };
        }
        DamageEvent damage = ops.Rules.Damage(participants, roll);
        MitigationEvent mitigation = ops.Rules.Mitigate(participants, channel, damage.Damage, value => ops.Mitigation.Mitigate(value, harm));
        if (mitigation.Negation != HarmNegation.None) { CreditNegatedConnect(); Negated(mitigation.Negation); StrikeKick(); Guarded(); return guarded; }
        if (backstab) ops.RecordSkillUse(new DaggerfallSkillUse("backstabbing", DaggerfallSkillUseReason.BackstabbingOpportunity, DaggerfallSkillUseOutcome.Accepted));
        PreparedPhysicalAttack connected = attack with
        {
            Outcome = new AttackOutcome(Hit: true, Allowed: true, Damage: mitigation.Damage),
            Body = body,
            MonsterHits = slots,
            WeaponPoison = admission.WeaponPoison,
            Mitigated = new DaggerfallHarmMitigation(mitigation.Deflected, mitigation.Absorbed),
        };
        ops.ApplyConnectedHarm(request with { TargetId = targetId }, targetId, connected, facts);
        if (weapon.Skill == DaggerfallMechanicsIds.HandToHand.Value && !enemy) ops.DrainFatigue(request, targetId, mitigation.Damage, facts);
        Strike();
        Guarded();
        return guarded;
    }

    /// <summary>
    /// Critical Strike as a percent chance of bonus damage: the attacker's skill, and for the player the
    /// attack-chance shift its held enchantments give.
    /// </summary>
    private double CriticalChance(Combatant attacker) =>
        DaggerfallCombatRules.ReadStat(attacker, new DaggerfallStatId("critical-strike")) * tuning.CriticalChancePerSkillPoint
        + (DaggerfallCombatRules.ReadStat(attacker, DaggerfallMechanicsIds.Luck) - 50) * tuning.CriticalPerLuckAbove50
        + (attacker.Id == PlayerId ? ops.AttackChanceModifier() * tuning.CriticalChancePerAttackChancePoint : 0d);

    /// <summary>
    /// A monster's natural attack: each authored slot lands when it clears the player's
    /// reflexes (the defender's reaction), with its own damage, the career's enemy-type
    /// bonus on a positive slot, and the slot's consequence, in classic's per-slot draw order.
    /// </summary>
    private (int Total, DaggerfallMonsterHit[] Slots) MonsterSlots(ExplicitMeleeRequest key, Combatant attacker, Combatant target, bool enemy)
    {
        if (!ops.TryResolve(PlayerId, out Combatant player))
            throw new InvalidOperationException("A monster's natural attacks measure the player's reflexes, and no player combatant is available to measure.");
        int reflexChance = DaggerfallFormulaPolicy.MonsterAttackReflexChance(DaggerfallCombatRules.ReadStat(player, DaggerfallMechanicsIds.Reflexes));
        int enemyType = ops.EnemyTypeBonus(attacker, target);
        List<DaggerfallMonsterHit> landed = [];
        int total = 0;
        for (int slot = 0; slot < 3; slot++)
        {
            int minimum = slot < attacker.Definition.Attacks.Count ? attacker.Definition.Attacks[slot].MinimumDamage : 0;
            int reflex = ops.Draw(key, attacker.Id, target.Id, CombatRandomKey.MonsterReflexSaltBase + slot, 1, 100, enemy);
            if (reflex > reflexChance || minimum <= 0) continue;
            int slotDamage = ops.Draw(key, attacker.Id, target.Id, CombatRandomKey.MonsterDamageSaltBase + slot, minimum, attacker.Definition.Attacks[slot].MaximumDamage, enemy);
            total = checked(total + slotDamage);
            if (slotDamage <= 0) continue;
            total = checked(total + enemyType);
            int drawSlot = slot;
            landed.Add(new(slot, slotDamage, DaggerfallMonsterHitPolicy.Select(attacker.Definition.MobileId, target.Id == PlayerId,
                (low, high) => ops.Draw(key, attacker.Id, target.Id, CombatRandomKey.MonsterConsequenceSaltBase + drawSlot, low, high, enemy))));
        }
        return (total, [.. landed]);
    }

    /// <summary>A blow that touched no one: no Strikes payload runs, and the swing reports that it met nothing.</summary>
    private static void Whiff(AttackRequest request, PreparedPhysicalAttack attack, FactBuffer<IProductFact> facts) =>
        facts.Append(new AttackWhiffedFact(request.AttackerId, request.TargetId, request.AttackerId != PlayerId, request.Generation, request.SimulationStep) { Feedback = attack.Feedback });

    private sealed class Shot(DeferredAttackImpact release, Vector3 position, Vector3 direction, double remaining, ulong releaseStep)
    {
        internal DeferredAttackImpact Release { get; } = release;
        internal Vector3 Position { get; set; } = position;
        internal Vector3 Direction { get; set; } = direction;
        /// <summary>How it goes on since the player struck it out of the air, in metres a second; null in its own flight.</summary>
        internal Vector3? Turned { get; set; }
        /// <summary>What is left of its flight, in metres, or in seconds once turned.</summary>
        internal double Remaining { get; set; } = remaining;
        internal ulong ReleaseStep { get; } = releaseStep;
    }
}
