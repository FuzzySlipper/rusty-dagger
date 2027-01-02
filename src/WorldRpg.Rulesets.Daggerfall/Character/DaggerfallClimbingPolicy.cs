using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using RustyWorlds.Moving;
using RustyWorlds.Walking;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Wall climbing backed by Rusty Worlds <see cref="Climbing"/>, <see cref="ClimbHolds"/>,
/// <see cref="RayClimbHoldQuery"/>, and <see cref="ClimbStamina"/> (DEC-14).
/// Real surface hold scanning and climbing stamina replace the retired flat-wall timer rolls, while Daggerfall's
/// Climbing skill, Luck, Khajiit claws, and Enhance Climbing spell improve grip, stamina drain efficiency, and climb speed.
/// </summary>
internal sealed class DaggerfallClimbingPolicy : IClimbRules
{
    private const float SkillCheckDistanceMetres = 1.5f;
    private static readonly StatId ClimbingStat = StatId.Parse(DaggerfallMechanicsIds.Climbing.Value);
    private static readonly StatId LuckStat = StatId.Parse(DaggerfallMechanicsIds.Luck.Value);

    private readonly DaggerfallClimbingTuning _tuning;
    private readonly IClimbHoldQuery _holdQuery;
    private readonly ClimbStamina _stamina;
    private readonly Climbing _climbing;

    private bool _rappelling;
    private float _startSeconds;
    private float _climbedSinceSkillCheck;
    private long _operationSequence;
    private long _completedOperationSequence;

    // Per-step rule context read by IClimbRules callbacks inside Climbing.Prepare (single-threaded admitted update).
    private float _stepEffectiveSkill;
    private float _stepBaseSpeed;
    private bool _stepEnhanced;
    private bool _stepCanClimb;

    internal DaggerfallClimbingPolicy(DaggerfallClimbingTuning tuning, IClimbHoldQuery? holdQuery = null)
    {
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        _holdQuery = holdQuery ?? NullHoldQuery.Instance;
        _stamina = new ClimbStamina(new ClimbStaminaTuning
        {
            Maximum = 100f,
            ClimbDrainPerSecond = 10f,
            HangDrainPerSecond = 5f,
            RecoveryPerSecond = 18f,
            TakeHoldShare = 0.2f,
            PoorestGrip = 0.1f,
        });
        _climbing = new Climbing(
            _holdQuery,
            new ClimbTuning
            {
                Speed = 2.5f,
                Reach = 0.6f,
                TakeHoldWindowSeconds = 0.25f,
                MovingIntentThreshold = 0.1f,
                AllowCrouched = false,
                ReleaseOnJump = true,
                ReleaseOnGroundDescent = true,
            },
            this,
            _stamina);
    }

    internal bool IsAttached => _climbing.Attached;
    internal ClimbStamina Stamina => _stamina;
    internal Climbing WorldsClimbing => _climbing;
    internal float EffectiveGrip => _climbing.Grip;
    internal ClimbStop LastStop => _climbing.Stop;

    /// <summary>Computes Daggerfall's effective climbing skill (0..100) from Climbing skill, Luck, Khajiit claws, and Enhance Climbing.</summary>
    internal static float EffectiveSkill(StatsComponent stats, bool khajiit, bool enhancedClimbing)
    {
        int skill = stats.GetStat(ClimbingStat).ValueInt;
        int luck = stats.GetStat(LuckStat).ValueInt;
        float effective = skill + (khajiit ? 30f : 0f) + (enhancedClimbing ? 30f : 0f) + ((luck - 50f) * 0.1f);
        return Math.Clamp(effective, 0f, 100f);
    }

    /// <summary>Prepares one climbing step through Rusty Worlds <see cref="Climbing.Prepare"/> over real wall holds and stamina.</summary>
    internal DaggerfallClimbStep BeginStep(
        Vector3 feet,
        BodySize body,
        Vector3 forward,
        DaggerfallLocomotionStep input,
        CharacterMotion motion,
        bool canMove,
        StatsComponent stats,
        bool khajiit,
        bool enhancedClimbing,
        float seconds)
    {
        ArgumentNullException.ThrowIfNull(stats);
        if (!float.IsFinite(seconds) || seconds <= 0f) throw new ArgumentOutOfRangeException(nameof(seconds));

        if (!canMove || input.CrouchHeld || input.JumpRequested)
        {
            _rappelling = false;
            _startSeconds = 0f;
            _climbing.Release();
            _stepCanClimb = false;
            ClimbPlan released = _climbing.Prepare(feet, body, forward, 0f, seconds, in motion, jumpPressed: input.JumpRequested, aside: true);
            return new(released, 0f, seconds, false, checked(++_operationSequence));
        }

        _stepEffectiveSkill = EffectiveSkill(stats, khajiit, enhancedClimbing);
        _stepEnhanced = enhancedClimbing;
        float forwardSpeed = Math.Max(0f, input.Controls.ForwardSpeed.GetValueOrDefault());
        _stepBaseSpeed = forwardSpeed > 0f
            ? forwardSpeed / _tuning.SpeedDivisor * (enhancedClimbing ? _tuning.EnhancedSpeedMultiplier : 1f)
            : 2.5f;
        _stepCanClimb = true;

        bool wantsForward = input.ForwardIntent > 0f;
        bool wantsBackward = input.ForwardIntent < 0f;
        bool startRappel = !_climbing.Attached && wantsBackward && !motion.Grounded && motion.ControlledVelocity.Y < 0f;

        if (_climbing.Attached && _rappelling && wantsForward)
            _rappelling = false;
        else if (startRappel)
            _rappelling = true;
        else if (!_climbing.Attached)
            _rappelling = false;

        Vector3 probeForward = _rappelling ? -forward : forward;
        float verticalIntent = _rappelling
            ? (wantsBackward ? -1f : 0f)
            : input.ForwardIntent != 0f
                ? Math.Clamp(input.ForwardIntent, -1f, 1f)
                : input.UpHeld ? 1f : input.DownHeld ? -1f : 0f;

        // Walk-into-wall grab: airborne grabs and ledge rappels take hold at once; while grounded, pushing into a
        // climbable hold for StartCheckSeconds starts climbing so brief contact with interior/dungeon walls stays on the floor.
        if (!_climbing.Attached)
        {
            if (startRappel || (wantsForward && !motion.Grounded))
            {
                _startSeconds = 0f;
                _climbing.RequestClimb();
            }
            else if (wantsForward && _holdQuery.FindHold(new ClimbQueryContext(feet, body, motion.Stance, probeForward, verticalIntent, ClimbGrip.Taking)).Holdable)
            {
                _startSeconds += seconds;
                if (_startSeconds >= _tuning.StartCheckSeconds)
                {
                    _startSeconds = 0f;
                    _climbing.RequestClimb();
                }
            }
            else
            {
                _startSeconds = 0f;
            }
        }
        else
        {
            _startSeconds = 0f;
        }

        // Letting go while grounded on a wall cleanly releases rather than gluing the player to the face.
        if (_climbing.Attached && motion.Grounded && MathF.Abs(verticalIntent) < 0.05f)
        {
            _rappelling = false;
            _climbing.Release();
        }

        ClimbPlan plan = _climbing.Prepare(feet, body, probeForward, verticalIntent, seconds, in motion, jumpPressed: input.JumpRequested);
        return new(plan, verticalIntent, seconds, _rappelling && plan.Climbing, checked(++_operationSequence));
    }

    /// <summary>Settles authoritative climbing attachment and stamina from the Engine's <see cref="CharacterStepReceipt"/>.</summary>
    internal ClimbStep CompleteStep(DaggerfallClimbStep step, CharacterStepReceipt? receipt, Action<DaggerfallSkillUse> record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (receipt is null || step.OperationId == 0 || step.OperationId <= _completedOperationSequence) return default;
        _completedOperationSequence = step.OperationId;

        ClimbPlan plan = step.Plan;
        CharacterStepReceipt accepted = receipt.Value;
        ClimbStep settled = _climbing.Settle(in plan, in accepted, step.VerticalIntent, step.Seconds);
        if (!settled.Attached)
        {
            _rappelling = false;
            _climbedSinceSkillCheck = 0f;
            return settled;
        }

        if (settled.Grabbed)
        {
            record(new DaggerfallSkillUse(DaggerfallMechanicsIds.Climbing.Value,
                DaggerfallSkillUseReason.ClimbingCheck, DaggerfallSkillUseOutcome.Attempted));
        }

        if (step.Rappelling && settled.VerticalDelta < 0f)
        {
            record(new DaggerfallSkillUse(DaggerfallMechanicsIds.Climbing.Value,
                DaggerfallSkillUseReason.Rappelling, DaggerfallSkillUseOutcome.Accepted));
        }
        else if (settled.ClimbedMetres > 0f)
        {
            _climbedSinceSkillCheck += settled.ClimbedMetres;
            if (_climbedSinceSkillCheck >= SkillCheckDistanceMetres)
            {
                _climbedSinceSkillCheck -= SkillCheckDistanceMetres;
                record(new DaggerfallSkillUse(DaggerfallMechanicsIds.Climbing.Value,
                    DaggerfallSkillUseReason.ClimbingCheck, DaggerfallSkillUseOutcome.Attempted));
            }
        }

        return settled;
    }

    /// <summary>Shifts cached climb rail coordinates when the exterior world origin rebases.</summary>
    internal void MoveOrigin(Vector3 delta) => _climbing.MoveOrigin(delta);

    internal DaggerfallClimbingSave Capture()
    {
        ClimbSaveState climb = _climbing.Read();
        ClimbStaminaState stamina = _stamina.Read();
        return new(climb.Attached, climb.TakeHoldSeconds, climb.LastGrip, (int)climb.LastStop,
            stamina.Current, stamina.Maximum, stamina.Blocked, _rappelling);
    }

    internal void Restore(DaggerfallClimbingSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate();
        _stamina.Restore(new ClimbStaminaState(saved.StaminaCurrent, saved.StaminaMaximum, saved.StaminaBlocked));
        _climbing.Restore(new ClimbSaveState(saved.Attached, saved.TakeHoldSeconds, saved.LastGrip, (ClimbStop)saved.LastStop));
        _rappelling = saved.Attached && saved.Rappelling;
        _startSeconds = 0f;
        _climbedSinceSkillCheck = 0f;
    }

    internal void Detach()
    {
        _climbing.Place(attached: false);
        _rappelling = false;
        _startSeconds = 0f;
        _climbedSinceSkillCheck = 0f;
    }

    // --- IClimbRules ---

    bool IClimbRules.CanClimb(ClimbGrip grip, CharacterStance stance) => _stepCanClimb && stance != CharacterStance.Crouched;

    bool IClimbRules.CanHold(in ClimbContext context) => _stepCanClimb;

    float? IClimbRules.EffectiveGrip(in ClimbContext context)
    {
        float skillScale = 0.35f + 0.65f * (_stepEffectiveSkill / 100f);
        return Math.Clamp(context.Hold.Grip * skillScale, 0.1f, 1f);
    }

    float? IClimbRules.DrainScale(in ClimbContext context)
    {
        float skillDrain = Math.Clamp(1.35f - 0.85f * (_stepEffectiveSkill / 100f), 0.35f, 1.35f);
        return _stepEnhanced ? skillDrain * 0.5f : skillDrain;
    }

    float? IClimbRules.ClimbSpeed(in ClimbContext context)
    {
        float skillSpeed = 0.85f + 0.3f * (_stepEffectiveSkill / 100f);
        return _stepBaseSpeed * skillSpeed;
    }

    private sealed class NullHoldQuery : IClimbHoldQuery
    {
        internal static NullHoldQuery Instance { get; } = new();
        public ClimbHold FindHold(in ClimbQueryContext context) => ClimbHold.None(ClimbStop.NoFace);
    }
}

internal readonly record struct DaggerfallClimbStep(
    ClimbPlan Plan,
    float VerticalIntent,
    float Seconds,
    bool Rappelling,
    long OperationId)
{
    internal bool Climbing => Plan.Climbing;
    internal CharacterMovementRequest? Movement => Plan.Climbing ? Plan.Movement : null;
}

internal sealed record DaggerfallClimbingSave(
    bool Attached,
    float TakeHoldSeconds = 0f,
    float LastGrip = 0f,
    int LastStop = 0,
    float StaminaCurrent = 100f,
    float StaminaMaximum = 100f,
    bool StaminaBlocked = false,
    bool Rappelling = false)
{
    internal void Validate()
    {
        if (Rappelling && !Attached
            || !float.IsFinite(TakeHoldSeconds) || TakeHoldSeconds < 0f
            || !float.IsFinite(LastGrip) || LastGrip < 0f || LastGrip > 1f
            || !Enum.IsDefined((ClimbStop)LastStop)
            || !float.IsFinite(StaminaMaximum) || StaminaMaximum <= 0f
            || !float.IsFinite(StaminaCurrent) || StaminaCurrent < 0f || StaminaCurrent > StaminaMaximum)
            throw new ArgumentException("Saved climbing state is invalid.");
    }
}

/// <summary>Named climbing speed and scaling tuning, in seconds and Engine world-speed units.</summary>
internal sealed record DaggerfallClimbingTuning(float StartCheckSeconds, float ContinueCheckSeconds,
    float RegainCheckSeconds, int StartBaseChance, int GraspBaseChance, int ContinueBaseChance,
    int RegainBaseChance, float SpeedDivisor, float EnhancedSpeedMultiplier)
{
    private const float ClassicSystemTickSeconds = .0549254f;
    internal static DaggerfallClimbingTuning Classic { get; } = new(
        14f * ClassicSystemTickSeconds, 15f * ClassicSystemTickSeconds, 5f * ClassicSystemTickSeconds,
        70, 40, 50, 20, 3f, 2f);

    internal DaggerfallClimbingTuning Validate()
    {
        if (!float.IsFinite(StartCheckSeconds) || StartCheckSeconds <= 0f
            || !float.IsFinite(ContinueCheckSeconds) || ContinueCheckSeconds <= 0f
            || !float.IsFinite(RegainCheckSeconds) || RegainCheckSeconds <= 0f
            || !float.IsFinite(SpeedDivisor) || SpeedDivisor <= 0f
            || !float.IsFinite(EnhancedSpeedMultiplier) || EnhancedSpeedMultiplier <= 0f
            || StartBaseChance is < 0 or > 100 || GraspBaseChance is < 0 or > 100
            || ContinueBaseChance is < 0 or > 100 || RegainBaseChance is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(DaggerfallClimbingTuning));
        return this;
    }

    internal static DaggerfallClimbingTuning Read(JsonElement section) => new DaggerfallClimbingTuning(
        section.GetProperty("startCheckSeconds").GetSingle(),
        section.GetProperty("continueCheckSeconds").GetSingle(),
        section.GetProperty("regainCheckSeconds").GetSingle(),
        section.GetProperty("startBaseChance").GetInt32(),
        section.GetProperty("graspBaseChance").GetInt32(),
        section.GetProperty("continueBaseChance").GetInt32(),
        section.GetProperty("regainBaseChance").GetInt32(),
        section.GetProperty("speedDivisor").GetSingle(),
        section.GetProperty("enhancedSpeedMultiplier").GetSingle()).Validate();
}
