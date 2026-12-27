using Rusty.Engine;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The player's attack around its clock: what the clock asks (the weapon's skill, the chain, the pace, the shot), the
/// step that advances or retires it, the guard's step, admission, the swing's sweep, the blow, and the motion facts
/// presentation follows. A cast is released through Magic's spell release.
/// </summary>
/// <param name="look">The player's look now.</param>
/// <param name="weaponDrawn">Whether the player's weapon is drawn.</param>
/// <param name="environment">The world environment contact queries run against now.</param>
/// <param name="reportCast">How a cast outcome is told to the player.</param>
/// <param name="strikeWorld">A swing admitted along a look meets the world: the environment's actions and doors.</param>
/// <param name="refusals">Where a press that did nothing says why.</param>
internal sealed class DaggerfallPlayerAttack(DaggerfallAttackTuning tuning, DaggerfallCombatRules combat, ActorsState actors,
    PlayerControlState control, Func<LookReceipt> look, Func<bool> weaponDrawn, DaggerfallEffectLifecycle effects,
    IAttackCapabilities<IProductFact> attacks, DaggerfallContactGuard guard, DaggerfallStrikeAim aim, ActorContact contact,
    Func<CharacterStepEnvironment?> environment, DaggerfallCasting casting, DaggerfallSpellRelease spellRelease,
    DaggerfallDefinitions definitions, FactBuffer<IProductFact> facts, Action<DaggerfallCastOutcome> reportCast,
    Action<LookReceipt> strikeWorld, DaggerfallInputRefusals refusals) : IDaggerfallPlayerAttacks
{
    private DaggerfallPlayerAttackClock? _clock;
    private readonly List<AttackImpactNotice> _impacts = [];
    private (ulong Generation, ulong SimulationStep, double Seconds) _step;
    private string? _attack;
    private SwingSweep? _swing;
    // Whether the attack in progress started aimed at a civilian.
    private bool _harmsCivilians;

    /// <summary>The attack clock this owner answers.</summary>
    internal DaggerfallPlayerAttackClock Clock => _clock ??= new(tuning, this);

    /// <summary>How long admission's recovery from the last attack has left, at the last step's length.</summary>
    internal double RecoverySecondsLeft => actors.Player.Actor.Get<AttackState>() is { } state && state.Generation == _step.Generation
        && state.ReadyAtStep > _step.SimulationStep
        ? (state.ReadyAtStep - _step.SimulationStep) * _step.Seconds : 0d;

    /// <summary>The last swing's sweep, for the developer overlay.</summary>
    internal SwingSweep? LastSwing { get; private set; }

    /// <summary>Advances the player's attack by one admitted step, retiring it when the player can no longer fight.</summary>
    internal void Step(double seconds, ulong generation, ulong simulationStep)
    {
        _step = (generation, simulationStep, seconds);
        if (CannotFight(needsWeapon: !Clock.Casting) is { } reason) Retire(generation, reason);
        else Clock.Step(seconds);
    }

    /// <summary>Why the player cannot fight now, or null: a defeat, a restriction on physical attacks, or, where it needs one, a sheathed weapon.</summary>
    private string? CannotFight(bool needsWeapon) =>
        actors.Player.IsDefeated ? "defeated"
        : effects.ControlsFor(DaggerfallActorIdentity.PlayerEntityId).PhysicalAttacks ? "paralysed"
        : needsWeapon && !weaponDrawn() ? "weapon sheathed"
        : null;

    /// <summary>
    /// Ends an attack in progress, interrupting its pending blow under the generation that admitted it; a press still
    /// waiting is dropped for <paramref name="reason"/>.
    /// </summary>
    internal void Retire(ulong generation, string reason)
    {
        if (!Clock.Busy) return;
        Clock.Cancel(reason);
        attacks.InterruptPendingAttack(DaggerfallActorIdentity.PlayerEntityId, generation);
    }

    /// <summary>
    /// Advances the player's guard by <paramref name="seconds"/>, before the step's blows meet it. One that rises ends what
    /// gave way for it (<see cref="DaggerfallPlayerAttackClock.Hands"/>); a swing broken off keeps its cost and its cooldown.
    /// A bow has no guard.
    /// </summary>
    internal void StepGuard(double seconds, ulong generation, ulong simulationStep)
    {
        string? cannot = CannotFight(needsWeapon: true) ?? (combat.PlayerHoldsBow() ? "a bow has no guard" : null);
        GuardHands hands = Clock.Hands(guard.Numbers.CommitsAt);
        // A blow that has met something waits for its impact, however far the arms are.
        if (hands == GuardHands.Free && actors.Player.Actor.Get<AttackState>().Pending is not null) hands = GuardHands.Taken;
        if (guard.Pressed && cannot is null && hands == GuardHands.Taken) Clock.LetWaitingGo();
        if (guard.Step(seconds, canGuard: cannot is null, hands, generation, simulationStep, facts) && Clock.Busy)
        {
            Clock.GiveWay();
            attacks.InterruptPendingAttack(DaggerfallActorIdentity.PlayerEntityId, generation);
        }
        if (guard.KeptDown != KeptDown.Nothing)
            refusals.Refused("Block", cannot ?? (guard.KeptDown == KeptDown.Breath ? "out of stamina" : "a swing in progress"));
    }

    /// <summary>
    /// A refusal admission reported as a fact, when it is the player's: the readout names it, with the time a recovery
    /// has left. Another actor's refusal, and a blow the target's material turned, are not a press refused.
    /// </summary>
    internal void ObserveRejection(AttackRejectedFact rejected)
    {
        if (rejected.ActorId is { } actor && actor != DaggerfallActorIdentity.PlayerEntityId
            || rejected.Reason is AttackRejection.InsufficientWeaponMaterial) return;
        string input = _attack switch { DaggerfallAttackIds.Kick => "Kick", DaggerfallAttackIds.Shot => "Shot", _ => "Attack" };
        refusals.Refused(input, rejected.Reason switch
        {
            AttackRejection.Cooldown => FormattableString.Invariant($"recovering, {RecoverySecondsLeft:0.0} s left"),
            AttackRejection.AttackInProgress => "a blow still waits for its impact",
            AttackRejection.Equipping => "weapon still being readied",
            AttackRejection.Winded => "winded",
            AttackRejection.Incapacitated => "paralysed",
            AttackRejection.EmptyQuiver => "no arrows",
            AttackRejection.TargetDefeated => "target already defeated",
            AttackRejection.MissingPlayerPosition => "no player position",
            AttackRejection.NoAttackPolicy => "no attack for what the hands hold",
            _ => rejected.Reason.ToString(),
        });
    }

    /// <summary>The blows the player's attacks reached since the last call, for the impacts to land.</summary>
    internal AttackImpactNotice[] TakeImpacts()
    {
        AttackImpactNotice[] taken = [.. _impacts];
        _impacts.Clear();
        return taken;
    }

    string IDaggerfallPlayerAttacks.WeaponSkill => combat.PlayerWeaponSkill();

    int IDaggerfallPlayerAttacks.ChainLength => tuning.Combatant.ChainLength(PlayerStat(combat.PlayerWeaponSkill()));

    bool IDaggerfallPlayerAttacks.Winded => combat.PlayerWinded;

    double IDaggerfallPlayerAttacks.TimeScale(string attack)
    {
        DaggerfallCombatantTuning combatant = tuning.Combatant;
        double speed = combatant.SpeedPerPointAbove50 * (PlayerStat(DaggerfallMechanicsIds.Speed.Value) - 50);
        double skill = attack == DaggerfallAttackIds.Cast ? 0d : combatant.SkillAt100 * Math.Clamp(PlayerStat(combat.PlayerWeaponSkill()), 0, 100) / 100d;
        double scale = 1d - speed - skill;
        if (attack == DaggerfallAttackIds.PowerIn) scale -= combatant.StrengthPerPointAbove50 * (PlayerStat(DaggerfallMechanicsIds.Strength.Value) - 50);
        if (combat.PlayerWinded) scale *= combatant.WindedTimeScale;
        scale *= combat.PlayerRushTimeScale;
        return Math.Max(combatant.MinimumTimeScale, scale);
    }

    private int PlayerStat(string stat) => actors.Player.Stats.GetStat(StatId.Parse(stat)).ValueInt;

    DaggerfallShotTuning? IDaggerfallPlayerAttacks.Shot => combat.PlayerHoldsBow() ? tuning.Shot : null;

    bool IDaggerfallPlayerAttacks.ShotReady => combat.InspectPlayerAttackRefusal() is null;

    bool IDaggerfallPlayerAttacks.Start(string attack)
    {
        var (generation, simulationStep, seconds) = _step;
        _harmsCivilians = aim.AimedAtCivilian();
        if (attack == DaggerfallAttackIds.Cast)
        {
            if (!spellRelease.Ready(reportCast, reason => refusals.Refused("Cast", reason))) return false;
            _attack = attack;
            return true;
        }
        LookReceipt current = look();
        int chain = tuning.Combatant.ChainLength(PlayerStat(combat.PlayerWeaponSkill()));
        combat.SelectPlayerAttack(attack, finisher: attack == DaggerfallAttackIds.Fast[chain - 1], _harmsCivilians);
        _attack = attack;
        _swing = null;
        attacks.TryPlayerMelee(control, current, generation, simulationStep, seconds, facts);
        if (actors.Player.Actor.Get<AttackState>().Pending?.Request.SimulationStep != simulationStep) return false;
        strikeWorld(current);
        return true;
    }

    bool IDaggerfallPlayerAttacks.Sweep(double cycle)
    {
        // A shot's flight decides what it meets, a cast meets nothing, and a player with no pose has nothing to sweep from.
        if (_attack is DaggerfallAttackIds.Shot or DaggerfallAttackIds.Cast || aim.StrikePose(DaggerfallActorIdentity.PlayerEntityId) is not { } pose) return true;
        LastSwing = _swing ??= new SwingSweep(contact, DaggerfallActorIdentity.PlayerEntityId, tuning.Arc(_attack!, combat.PlayerWeaponSkill(), combat.PlayerWeaponTemplate()),
            passes: actor => aim.PassesThrough(actor, _harmsCivilians));
        if (_swing.Advance(pose.Eye, pose.Forward, (float)cycle, environment()) is not long struck) return false;
        combat.SetSweptTarget(struck, _swing.Bone);
        return true;
    }

    void IDaggerfallPlayerAttacks.Impact()
    {
        if (_attack == DaggerfallAttackIds.Cast) { spellRelease.Release(look().Forward, _harmsCivilians, reportCast, reason => refusals.Refused("Cast", reason)); return; }
        if (actors.Player.Actor.Get<AttackState>().Pending is not { } pending) return;
        _impacts.Add(new AttackImpactNotice(DaggerfallActorIdentity.PlayerEntityId, pending.Request.TargetId ?? 0,
            pending.Request.Generation, pending.Request.SimulationStep, Expired: false));
    }

    void IDaggerfallPlayerAttacks.Motion(string attack, DaggerfallAttackTiming? timing)
    {
        // The arms leave the guard for it.
        guard.Swings();
        if (attack != DaggerfallAttackIds.Cast) facts.Append(new PlayerAttackMotionFact(attack, timing, _step.Generation, _step.SimulationStep));
        else if (casting.ReadyFor(DaggerfallActorIdentity.PlayerEntityId) is { } ready)
            facts.Append(new PlayerCastMotionFact(definitions.Magic.Spells[ready.SpellKey].Element, timing!.Value, _step.Generation, _step.SimulationStep));
    }

    void IDaggerfallPlayerAttacks.Rest() =>
        facts.Append(new PlayerAttackRestFact(_step.Generation, _step.SimulationStep));

    void IDaggerfallPlayerAttacks.Dropped(string input, string reason) => refusals.Dropped(input, reason);
}
