using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Input;
using Rusty.Engine.Mechanics;
using RustyWorlds.Moving;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>What the player rides, as locomotion reads it: whether the player is on foot or aboard a ship, and the ride's ground speed.</summary>
internal interface IDaggerfallRide
{
    bool IsOnFoot { get; }
    bool OnShip { get; }
    double MovementSpeed(double liveSpeed, double classicToEngineRatio);
}

/// <summary>Ruleset-owned classic walk, run, crouch and fatigue policy over Rusty Worlds <see cref="OnFoot"/> and Engine character-controller receipts.</summary>
internal sealed class DaggerfallLocomotionPolicy : IMoveRules
{
    private const float ReferenceStepSeconds = 1f / 60f;
    private static readonly StatId Speed = StatId.Parse(DaggerfallMechanicsIds.Speed.Value);
    private static readonly StatId Running = StatId.Parse(DaggerfallMechanicsIds.Running.Value);
    private static readonly TrackId Fatigue = TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value);
    private readonly DaggerfallLocomotionTuning _tuning;
    private readonly OnFoot _onFoot;
    private bool _jumpInFlight;
    private bool _pendingJump;
    // A crouch press observed since the last step: each press flips it, and the next step turns the body's stance by it.
    private bool _pendingCrouchToggle;
    /// <summary>The controls as the last observed update left them.</summary>
    internal DaggerfallLocomotionInput ObservedInput { get; private set; }
    private double _runningGameSeconds;
    private double _climbingGameSeconds;
    private double _swimmingGameSeconds;
    private double _movementFatigueMultiplier = 1d;
    private double _idleFatigueFactor = 1d;
    private float _athleticsJumpBonus;

    // Step-local character speed inputs read by IMoveRules.Speeds during OnFoot.Prepare.
    private int _stepSpeed;
    private int _stepRunningSkill;
    private bool _stepCrouching;

    internal DaggerfallLocomotionPolicy(DaggerfallLocomotionTuning tuning)
    {
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        _onFoot = new OnFoot(
            new MoveTuning
            {
                WalkSpeed = WalkSpeed(50),
                SprintSpeed = RunSpeed(50, 0, crouching: false),
                CrouchedSpeed = CrouchSpeed(50),
                CrouchedSprintSpeed = RunSpeed(50, 0, crouching: true),
                StrideLength = 0f,
                KeepSprintWhenStopped = false,
                SprintNeedsForward = false,
            },
            this);
    }

    internal OnFoot OnFoot => _onFoot;

    /// <summary>The resolved <see cref="MoveStep"/> from the last accepted step, for first-person <see cref="RustyWorlds.Holding.BodyMotion"/>.</summary>
    internal MoveStep LastMoveStep { get; private set; }
    internal float LastWalkSpeed { get; private set; } = 4.5f;
    internal float LastSprintSpeed { get; private set; } = 6.5f;

    /// <summary>Focus and product-mode changes must not leave an unseen physical release driving a later movement step.</summary>
    internal void Neutralize()
    {
        _pendingJump = false;
        _pendingCrouchToggle = false;
        ObservedInput = default;
        _onFoot.ReleaseInput();
    }

    internal void Observe(in DaggerfallLocomotionInput input)
    {
        // A clear drops what waits for a step; a press after it in the same update still counts.
        if (input.Cleared)
        {
            _pendingJump = false;
            _pendingCrouchToggle = false;
            _onFoot.ReleaseInput();
        }
        ObservedInput = input;
        _pendingCrouchToggle ^= ObservedInput.CrouchPressed;
        _pendingJump |= ObservedInput.JumpPressed;
    }

    internal bool HasPendingJump => _pendingJump;

    /// <summary>A crouch press waits for a step to turn the body's stance.</summary>
    internal bool HasPendingStanceChange => _pendingCrouchToggle || _onFoot.AboutTo;

    MoveSpeeds IMoveRules.Speeds(in MoveContext context)
    {
        float groundSpeed = context.Sprinting
            ? RunSpeed(_stepSpeed, _stepRunningSkill, _stepCrouching)
            : _stepCrouching ? CrouchSpeed(_stepSpeed) : WalkSpeed(_stepSpeed);
        return MoveSpeeds.Uniform(groundSpeed);
    }

    /// <summary>
    /// Builds one Engine command via Rusty Worlds <see cref="OnFoot.Prepare"/> from observed controls and live player mechanics.
    /// Crouch is a toggle, as the donor's <c>PlayerHeightChanger</c> has it: a press asks for the stance the body is not in,
    /// and a stand the Engine refused for want of headroom is dropped (<c>waitIfBlocked: false</c>). A mount drops crouch.
    /// </summary>
    internal DaggerfallLocomotionStep BeginStep(StatsComponent stats, bool canMove,
        IDaggerfallRide? ride = null, bool enhancedJumping = false, bool slowfall = false, CharacterStance stance = CharacterStance.Standing)
    {
        ArgumentNullException.ThrowIfNull(stats);
        DaggerfallLocomotionInput held = ObservedInput;
        bool jumpPressed = _pendingJump;
        _pendingJump = false;
        bool toggled = _pendingCrouchToggle;
        _pendingCrouchToggle = false;
        // The donor never refuses a run or a jump for fatigue; an empty pool is the exhaustion owner's.
        bool onFoot = ride?.IsOnFoot ?? true;
        bool running = canMove && onFoot && held.RunHeld;

        if (_onFoot.Stance != stance || _onFoot.WantsCrouch != (stance == CharacterStance.Crouched))
            _onFoot.Place(stance);
        if (!onFoot)
            _onFoot.Crouch(false);
        else if (toggled)
            _onFoot.ToggleCrouch(waitIfBlocked: false);
        _onFoot.Sprint(running);

        _stepSpeed = stats.GetStat(Speed).ValueInt;
        _stepRunningSkill = stats.GetStat(Running).ValueInt;
        _stepCrouching = onFoot && _onFoot.WantsCrouch;
        int jumpingSkill = stats.GetStat(StatId.Parse(DaggerfallMechanicsIds.Jumping.Value)).ValueInt;

        CharacterMotion motionBefore = default(CharacterMotion) with { Stance = stance };
        Vector2 wish = running ? new Vector2(0f, held.Forward != 0f ? held.Forward : 1f) : new Vector2(0f, held.Forward);
        MovePlan plan = _onFoot.Prepare(default, motionBefore, wish, SurfaceGrip.Normal, ReferenceStepSeconds, aside: !onFoot);

        float groundSpeed = !onFoot
            ? (float)ride!.MovementSpeed(_stepSpeed, _tuning.ClassicToEngineSpeedRatio)
            : plan.Config.Ground.ForwardSpeed;
        bool crouching = onFoot && plan.CrouchRequested;
        CharacterStepControls controls = new(
            JumpPressed: canMove && onFoot && !slowfall && jumpPressed,
            JumpHeld: canMove && onFoot && !slowfall && held.JumpHeld,
            CrouchRequested: crouching,
            ForwardSpeed: groundSpeed,
            BackwardSpeed: groundSpeed,
            StrafeSpeed: groundSpeed,
            JumpSpeed: JumpSpeed(jumpingSkill, crouching, enhancedJumping));
        return new(controls, running, canMove && onFoot && !slowfall && (jumpPressed || held.JumpHeld),
            held.Forward, held.CrouchHeld, UpHeld: held.JumpHeld, DownHeld: held.CrouchHeld, SprintHeld: held.RunHeld,
            MovePlan: plan, HasMovePlan: true);
    }

    /// <summary>Charges and records only accepted Engine motion, settled through Rusty Worlds <see cref="OnFoot.Settle"/>.</summary>
    internal DaggerfallLanding? CompleteStep(DaggerfallLocomotionStep step, CharacterMotion before, CharacterStepReceipt? receipt, double gameSeconds, StatsComponent stats, Action<DaggerfallSkillUse> recordSkillUse, bool swimming = false)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(recordSkillUse);
        if (!double.IsFinite(gameSeconds) || gameSeconds <= 0d) throw new ArgumentOutOfRangeException(nameof(gameSeconds));
        if (receipt is not { } accepted)
        {
            LastMoveStep = default;
            return null;
        }

        MovePlan plan = step.HasMovePlan
            ? step.MovePlan with { SteppingAside = step.MovePlan.SteppingAside || swimming || step.Climbing }
            : _onFoot.Prepare(default, before, Vector2.Zero, SurfaceGrip.Normal, ReferenceStepSeconds, aside: swimming || step.Climbing);
        MoveStep settled = _onFoot.Settle(plan, before, accepted, ReferenceStepSeconds);
        LastMoveStep = settled;
        LastWalkSpeed = plan.CrouchRequested ? CrouchSpeed(_stepSpeed) : WalkSpeed(_stepSpeed);
        LastSprintSpeed = RunSpeed(_stepSpeed, _stepRunningSkill, plan.CrouchRequested);

        bool moved = settled.Travelled > 0f || accepted.Displacement.X != 0f || accepted.Displacement.Z != 0f;
        if (step.Climbing)
            _climbingGameSeconds += gameSeconds;
        if (step.Running && !step.Climbing && moved)
        {
            _runningGameSeconds += gameSeconds;
            recordSkillUse(new DaggerfallSkillUse(DaggerfallMechanicsIds.Running.Value, DaggerfallSkillUseReason.Running, DaggerfallSkillUseOutcome.Accepted));
        }
        // A gallop tires the rider as a run does, but it is the horse's legs that train.
        if (step.Galloping && moved) _runningGameSeconds += gameSeconds;
        if (swimming && !step.Climbing)
            _swimmingGameSeconds += gameSeconds;

        bool rising = accepted.Motion.ControlledVelocity.Y > 0f && before.ControlledVelocity.Y <= 0f;
        if (!_jumpInFlight && step.JumpRequested && rising)
        {
            Track fatigue = stats.GetTrack(Fatigue);
            _ = fatigue.Spend(Math.Min(fatigue.Current, MovementFatigue(_tuning.JumpFatigueCost)));
            _jumpInFlight = true;
            recordSkillUse(new DaggerfallSkillUse(DaggerfallMechanicsIds.Jumping.Value, DaggerfallSkillUseReason.Jumping, DaggerfallSkillUseOutcome.Accepted));
        }
        if (settled.Grounded || settled.Wedged) _jumpInFlight = false; // Either can be jumped from.
        return !before.Grounded && accepted.Motion.Grounded && before.PeakY > accepted.Transform.Translation.Y
            ? new DaggerfallLanding(before.PeakY - accepted.Transform.Translation.Y)
            : null;
    }

    /// <summary>
    /// A stretch passed off the ground's own steps (the expedition map): its swimming seconds, if it swims, and how many
    /// times the idle rate its other minutes pay, as a march spends more than standing. Both are spent by the next
    /// <see cref="AdvanceCalendarMinutes"/>.
    /// </summary>
    internal void RecordStretch(double swimmingSeconds, double idleFatigueFactor)
    {
        if (!double.IsFinite(swimmingSeconds) || swimmingSeconds < 0) throw new ArgumentOutOfRangeException(nameof(swimmingSeconds));
        if (!double.IsFinite(idleFatigueFactor) || idleFatigueFactor <= 0) throw new ArgumentOutOfRangeException(nameof(idleFatigueFactor));
        _swimmingGameSeconds += swimmingSeconds;
        _idleFatigueFactor = idleFatigueFactor;
    }

    /// <summary>Consumes each calendar minute exactly once; the session calendar remains the only time authority.</summary>
    /// <remarks>
    /// Each minute pays one donor rate (PlayerEntity's per-minute loss): climbing, else running while
    /// moving, else swimming, else idle, each scaled by the athletics multiplier and truncated per minute.
    /// A swimming minute pays the swimming rate only when <paramref name="swimmingFatigueApplies"/> says
    /// that minute's Swimming roll failed; otherwise it pays the idle rate. A missing callback charges
    /// every swimming minute at the swimming rate.
    /// </remarks>
    internal void AdvanceCalendarMinutes(long before, long after, StatsComponent stats, bool includeIdleFatigue = true,
        Func<long, bool>? swimmingFatigueApplies = null)
    {
        if (after < before) throw new ArgumentOutOfRangeException(nameof(after));
        if (after == before) return;
        ArgumentNullException.ThrowIfNull(stats);
        Track fatigue = stats.GetTrack(Fatigue);
        long minutes = checked(after - before);
        long climbingMinutes = Math.Min(minutes, checked((long)Math.Ceiling(_climbingGameSeconds / TimeSpan.SecondsPerMinute)));
        long runningMinutes = Math.Min(minutes - climbingMinutes, checked((long)Math.Ceiling(_runningGameSeconds / TimeSpan.SecondsPerMinute)));
        long swimmingMinutes = Math.Min(minutes - climbingMinutes - runningMinutes,
            checked((long)Math.Ceiling(_swimmingGameSeconds / TimeSpan.SecondsPerMinute)));
        long idleMinutes = includeIdleFatigue ? checked(minutes - climbingMinutes - runningMinutes - swimmingMinutes) : 0;
        long failedSwimmingMinutes = 0;
        for (long index = 0; index < swimmingMinutes; index++)
            if (swimmingFatigueApplies?.Invoke(checked(before + climbingMinutes + runningMinutes + index)) ?? true)
                failedSwimmingMinutes++;
        // A swimming minute whose roll passed is an ordinary minute and pays the idle rate, as the donor's
        // default amount does, unless the caller suppresses newly incurred idle loss.
        long passedSwimmingMinutes = includeIdleFatigue ? swimmingMinutes - failedSwimmingMinutes : 0;
        long spent = checked((climbingMinutes * MovementFatigue(_tuning.ClimbingFatiguePerGameMinute))
            + (runningMinutes * MovementFatigue(_tuning.RunningFatiguePerGameMinute))
            + (failedSwimmingMinutes * MovementFatigue(_tuning.SwimmingFatiguePerGameMinute))
            + (passedSwimmingMinutes * MovementFatigue(_tuning.IdleFatiguePerGameMinute))
            + (idleMinutes * (int)(MovementFatigue(_tuning.IdleFatiguePerGameMinute) * _idleFatigueFactor)));
        _ = fatigue.Spend(Math.Min(fatigue.Current, spent));
        _runningGameSeconds = 0d;
        _climbingGameSeconds = 0d;
        _swimmingGameSeconds = 0d;
        _idleFatigueFactor = 1d;
    }

    /// <summary>
    /// Whether the rider has more fatigue left than <paramref name="reserveShare"/> of their pool, and than a minute's gallop.
    /// An empty pool is a collapse, so a gallop ends well short of it, with time left to rest.
    /// </summary>
    internal bool CanGallop(StatsComponent stats, double reserveShare)
    {
        Track fatigue = stats.GetTrack(Fatigue);
        return fatigue.Current > Math.Max(fatigue.MaximumValue * reserveShare, MovementFatigue(_tuning.RunningFatiguePerGameMinute));
    }

    /// <summary>Refreshes the typed athletics multiplier from the current career and held talent owners.</summary>
    /// <remarks>
    /// The donor slows every fatigue loss to 0.9 for a career with Athleticism, and to 0.8 only when that
    /// career also holds the improved talent; the talent alone changes nothing.
    /// </remarks>
    internal void SetAthletics(bool careerAdvantage, bool improvedHeldTalent)
    {
        _movementFatigueMultiplier = careerAdvantage ? improvedHeldTalent ? .8d : .9d : 1d;
        _athleticsJumpBonus = careerAdvantage ? _tuning.AthleticJumpBonus + (improvedHeldTalent ? _tuning.ImprovedAthleticJumpBonus : 0F) : 0F;
    }

    internal double SwimmingGameSeconds => _swimmingGameSeconds;

    private int MovementFatigue(int baseCost) => (int)(baseCost * _movementFatigueMultiplier);

    internal float WalkSpeed(int liveSpeed)
    {
        float drag = .5f * (100f - Math.Max(_tuning.MinimumWalkSpeedAttribute, liveSpeed));
        return (liveSpeed + _tuning.WalkBase - drag) / _tuning.ClassicToEngineSpeedRatio;
    }

    internal float CrouchSpeed(int liveSpeed) => (liveSpeed + _tuning.CrouchBase) / _tuning.ClassicToEngineSpeedRatio;

    /// <summary>A run, from the crouched base when crouched: the donor's crouched player runs crouched (PlayerSpeedChanger.GetRunSpeed).</summary>
    internal float RunSpeed(int liveSpeed, int runningSkill, bool crouching = false) =>
        ((liveSpeed + (crouching ? _tuning.CrouchBase : _tuning.WalkBase)) / _tuning.ClassicToEngineSpeedRatio)
        * (_tuning.RunBaseMultiplier + (runningSkill / _tuning.RunningSkillDivisor));

    internal float JumpSpeed(int jumpingSkill, bool crouching, bool enhancedJumping = false)
    {
        float speed = _tuning.JumpBaseSpeed * (1f + ((jumpingSkill * _tuning.JumpSkillMultiplier) / 100f) + _athleticsJumpBonus
            + (enhancedJumping ? _tuning.EnhancedJumpBonus : 0f));
        return crouching ? speed * _tuning.CrouchedJumpMultiplier : speed;
    }

    internal DaggerfallLocomotionSave Capture() => new(_runningGameSeconds, _climbingGameSeconds, _swimmingGameSeconds);

    internal void Restore(DaggerfallLocomotionSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate();
        _runningGameSeconds = saved.RunningGameSeconds;
        _climbingGameSeconds = saved.ClimbingGameSeconds;
        _swimmingGameSeconds = saved.SwimmingGameSeconds;
        _jumpInFlight = false;
    }

}

/// <summary>What locomotion reads of one update's controls.</summary>
/// <param name="Forward">How hard the player asks forward, negative backward, with the whole direction no longer than 1.</param>
/// <param name="Cleared">Input went away in the update, with whatever waited for a step.</param>
internal readonly record struct DaggerfallLocomotionInput(float Forward = 0f, bool RunHeld = false, bool JumpHeld = false, bool JumpPressed = false,
    bool CrouchHeld = false, bool CrouchPressed = false, bool Cleared = false)
{
    internal static DaggerfallLocomotionInput Read(PlayerInputSystem input) => new(
        AnalogInput.CombineMovement(input.ObservedPlanarIntent, Vector2.Zero).Y,
        input.Controls.Held(DaggerfallInput.Run),
        input.Controls.Held(DaggerfallInput.Jump), input.Controls.Pressed(DaggerfallInput.Jump),
        input.Controls.Held(DaggerfallInput.Crouch), input.Controls.Pressed(DaggerfallInput.Crouch), input.Cleared);
}

internal readonly record struct DaggerfallLocomotionStep(CharacterStepControls Controls, bool Running, bool JumpRequested,
    float ForwardIntent = 0f, bool CrouchHeld = false, bool Climbing = false, bool UpHeld = false, bool DownHeld = false,
    bool SprintHeld = false, bool Galloping = false, MovePlan MovePlan = default, bool HasMovePlan = false);

/// <summary>
/// One actual airborne-to-supported transition reported by the Engine character controller.
/// The peak belongs to the Engine continuation, so an unloaded session cannot manufacture a fall.
/// </summary>
internal readonly record struct DaggerfallLanding(float Distance)
{
    internal DaggerfallLanding Validate() => float.IsFinite(Distance) && Distance >= 0f
        ? this
        : throw new ArgumentOutOfRangeException(nameof(Distance));
}

/// <summary>Classic authored movement constants retained as one validated ruleset tuning handle.</summary>
internal sealed record DaggerfallLocomotionTuning(
    float ClassicToEngineSpeedRatio,
    float WalkBase,
    float CrouchBase,
    float RunBaseMultiplier,
    float RunningSkillDivisor,
    int MinimumWalkSpeedAttribute,
    int IdleFatiguePerGameMinute,
    int RunningFatiguePerGameMinute,
    int JumpFatigueCost,
    float JumpBaseSpeed,
    float JumpSkillMultiplier,
    float CrouchedJumpMultiplier,
    int ClimbingFatiguePerGameMinute = 22,
    int SwimmingFatiguePerGameMinute = 44,
    float LevitationVerticalSpeed = 4f,
    float AthleticJumpBonus = .1f,
    float ImprovedAthleticJumpBonus = .1f,
    float EnhancedJumpBonus = .6f,
    float SlowfallDescentSpeed = 1.75f)
{
    internal static DaggerfallLocomotionTuning Classic { get; } = new(39.5f, 150f, 50f, 1.35f, 200f, 30, 11, 88, 11, 4.5f, .5f, .8f);

    internal DaggerfallLocomotionTuning Validate()
    {
        if (!float.IsFinite(ClassicToEngineSpeedRatio) || ClassicToEngineSpeedRatio <= 0f) throw new ArgumentOutOfRangeException(nameof(ClassicToEngineSpeedRatio));
        if (!float.IsFinite(WalkBase) || !float.IsFinite(CrouchBase) || !float.IsFinite(RunBaseMultiplier) || !float.IsFinite(RunningSkillDivisor)
            || !float.IsFinite(JumpBaseSpeed) || !float.IsFinite(JumpSkillMultiplier) || !float.IsFinite(CrouchedJumpMultiplier)
            || !float.IsFinite(EnhancedJumpBonus) || !float.IsFinite(SlowfallDescentSpeed)
            || !float.IsFinite(LevitationVerticalSpeed) || !float.IsFinite(AthleticJumpBonus) || !float.IsFinite(ImprovedAthleticJumpBonus)
            || RunningSkillDivisor <= 0f || RunBaseMultiplier <= 0f || JumpBaseSpeed <= 0f || JumpSkillMultiplier < 0f || CrouchedJumpMultiplier <= 0f
            || EnhancedJumpBonus < 0f || SlowfallDescentSpeed <= 0f || LevitationVerticalSpeed <= 0f || AthleticJumpBonus < 0f || ImprovedAthleticJumpBonus < 0f) throw new ArgumentOutOfRangeException(nameof(WalkBase));
        if (MinimumWalkSpeedAttribute < 0 || IdleFatiguePerGameMinute < 0 || RunningFatiguePerGameMinute < 0
            || ClimbingFatiguePerGameMinute < 0 || SwimmingFatiguePerGameMinute < 0 || JumpFatigueCost <= 0)
            throw new ArgumentOutOfRangeException(nameof(MinimumWalkSpeedAttribute));
        return this;
    }

    internal static DaggerfallLocomotionTuning Read(JsonElement section) => new DaggerfallLocomotionTuning(
        section.GetProperty("classicToEngineSpeedRatio").GetSingle(),
        section.GetProperty("walkBase").GetSingle(),
        section.GetProperty("crouchBase").GetSingle(),
        section.GetProperty("runBaseMultiplier").GetSingle(),
        section.GetProperty("runningSkillDivisor").GetSingle(),
        section.GetProperty("minimumWalkSpeedAttribute").GetInt32(),
        section.GetProperty("idleFatiguePerGameMinute").GetInt32(),
        section.GetProperty("runningFatiguePerGameMinute").GetInt32(),
        section.GetProperty("jumpFatigueCost").GetInt32(),
        section.GetProperty("jumpBaseSpeed").GetSingle(),
        section.GetProperty("jumpSkillMultiplier").GetSingle(),
        section.GetProperty("crouchedJumpMultiplier").GetSingle(),
        section.GetProperty("climbingFatiguePerGameMinute").GetInt32(),
        section.TryGetProperty("swimmingFatiguePerGameMinute", out JsonElement swimmingFatigue)
            ? swimmingFatigue.GetInt32() : 44,
        section.GetProperty("levitationVerticalSpeed").GetSingle(),
        section.GetProperty("athleticJumpBonus").GetSingle(),
        section.GetProperty("improvedAthleticJumpBonus").GetSingle(),
        section.GetProperty("enhancedJumpBonus").GetSingle(),
        section.GetProperty("slowfallDescentSpeed").GetSingle()).Validate();
}

/// <summary>Durable movement work awaiting the next calendar-minute fatigue charge; physical held input is deliberately not saved.</summary>
internal sealed record DaggerfallLocomotionSave(double RunningGameSeconds, double ClimbingGameSeconds = 0d, double SwimmingGameSeconds = 0d)
{
    internal void Validate()
    {
        if (!double.IsFinite(RunningGameSeconds) || RunningGameSeconds < 0d
            || !double.IsFinite(ClimbingGameSeconds) || ClimbingGameSeconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(RunningGameSeconds));
        if (!double.IsFinite(SwimmingGameSeconds) || SwimmingGameSeconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(SwimmingGameSeconds));
    }
}
