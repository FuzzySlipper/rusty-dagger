using System.Numerics;
using Rusty.Engine.FirstPerson;
using RustyWorlds.Actors;
using RustyWorlds.Holding;
using RustyWorlds.Moving;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The weight of a fight and first-person gait on screen, built over Rusty Worlds <see cref="BodyMotion"/>.
/// <see cref="BodyMotion"/> drives walking/sprinting eye bob, hand sway, and landing dip from <see cref="OnFoot"/>'s
/// resolved <see cref="MoveStep"/> and records resolved <see cref="BlowCue"/> outcomes; Daggerfall layers its
/// weapon-arc view lean, directional recoil, and hitstop timing on top. Only the drawn view moves, never the aim
/// or what a swing meets, and all view motion scales with the player's camera motion setting.
/// </summary>
/// <param name="worldRate">The rate world time runs at now.</param>
/// <param name="weapon">The skill and item template of the weapon in hand.</param>
/// <param name="standing">Where an actor stands, or null when it is not here.</param>
/// <param name="cameraMotion">The player's camera motion setting, 0 for none to 1.</param>
/// <param name="gait">Optional resolved locomotion step and speeds for Worlds <see cref="BodyMotion"/> gait bob/sway.</param>
internal sealed class DaggerfallStrikeFeel(DaggerfallAttackTuning tuning, FirstPersonCameraSystem camera, PlayerControlState player, Func<double> worldRate,
    Func<(string Skill, int? Template)> weapon, Func<long, Vector3?> standing, Func<double> cameraMotion,
    Func<(MoveStep Move, float WalkSpeed, float SprintSpeed)>? gait = null)
{
    // An attack motion the view follows: which way it cuts (right and up; none for a thrust), the lean at the cut's end,
    // and where the view leaned as it began.
    private sealed record Motion(string Attack, DaggerfallAttackTiming? Timing, DaggerfallStrikeWeight Weight, Vector2 Cut, ViewLean Full, ViewLean From)
    {
        internal double Seconds { get; set; }
        // When a blow met something and stopped the swing, and the share of it the view still follows.
        internal (double Seconds, double Carry)? Met { get; set; }
    }

    private readonly DaggerfallStrikeFeelTuning feel = tuning.Feel;
    private readonly BodyMotion _bodyMotion = new(amounts: new MotionAmounts
    {
        EyeBob = .25f,
        HandSway = .35f,
        LandingDip = .30f,
        IdleBreath = 0f,
        ViewBlow = 0f,
        HandBlow = 0f,
        HitstopScale = 0f,
    });
    private Motion? _motion;
    private ViewLean _swing;
    private ViewLean _knock;
    private Vector3 _arms;
    private int _hitStopSteps;

    /// <summary>The Rusty Worlds <see cref="BodyMotion"/> driving gait bob, hand sway, landing dip and blow cues.</summary>
    internal BodyMotion BodyMotion => _bodyMotion;

    /// <summary>Whether a landed blow is catching world time now.</summary>
    internal bool HitStopped => _hitStopSteps > 0;

    /// <summary>The rate the blow asks world time to run at.</summary>
    internal double TimeRate => _hitStopSteps > 0 ? feel.HitStopRate : _bodyMotion.HitstopRate;

    /// <summary>How far blows and gait sway have moved the held arms from their clip, in camera space.</summary>
    internal Vector3 Arms => _arms + _bodyMotion.RightHand.Position;

    /// <summary>An attack motion began: the view follows it from wherever it leans.</summary>
    internal void Begin(PlayerAttackMotionFact motion) => Begin(motion.Attack, motion.Timing);

    /// <summary>A cast began.</summary>
    internal void Begin(PlayerCastMotionFact motion) => Begin(DaggerfallAttackIds.Cast, motion.Timing);

    private void Begin(string attack, DaggerfallAttackTiming? timing)
    {
        (string skill, int? template) = weapon();
        // A charge leans as the attack it lets go will. Drawing a bow leans nothing, so the arrow leaves along the crosshair.
        string swung = attack is DaggerfallAttackIds.PowerIn or DaggerfallAttackIds.PowerHold ? DaggerfallAttackIds.PowerOut : attack;
        bool drawing = attack == DaggerfallAttackIds.ShotDraw || attack == DaggerfallAttackIds.PowerHold && _motion is { Attack: DaggerfallAttackIds.ShotDraw };
        DaggerfallStrikeWeight weight = drawing ? default : feel.For(swung, skill);
        Vector2 cut = drawing || swung is DaggerfallAttackIds.Shot or DaggerfallAttackIds.Cast ? default : Cut(tuning.Arc(swung, skill, template));
        // A thrust drives the head down after it; a kick, a loosed arrow and a cast rock it back.
        ViewLean full = cut != default ? Along(feel.Swing, cut)
            : new(swung is DaggerfallAttackIds.Kick or DaggerfallAttackIds.Shot or DaggerfallAttackIds.Cast ? feel.Swing.PitchDegrees : -feel.Swing.PitchDegrees, 0d, 0d);
        _motion = new(drawing ? DaggerfallAttackIds.ShotDraw : attack, timing, weight, cut, full * weight.Heft, _swing);
        if (attack is DaggerfallAttackIds.Shot or DaggerfallAttackIds.Cast)
            _bodyMotion.Trigger(new BlowCue(BlowOutcome.Fired, attack == DaggerfallAttackIds.Cast ? Hands.Left : Hands.Right, Vector3.UnitZ, (float)weight.Heft));
    }

    /// <summary>The attack ended, or a guard cut it: the view settles.</summary>
    internal void Rest() => _motion = null;

    /// <summary>The player's blow landed.</summary>
    internal void Landed(ActorStruckFact struck)
    {
        DaggerfallStrikeWeight weight = feel.For(struck.Attack, weapon().Skill);
        Catch(weight);
        Vector3 dir = _motion is { Cut: var cut } && cut != default ? Vector3.Normalize(new Vector3(cut.X, cut.Y, 0f)) : -Vector3.UnitZ;
        _bodyMotion.Trigger(new BlowCue(BlowOutcome.HitFlesh, Hands.Right, dir, (float)weight.Heft, struck.Reaction.Level == DaggerfallStrikeLevel.Knockdown));
        // An arrow lands after the bow has let it go, so it moves no one but its target.
        if (struck.Attack == DaggerfallAttackIds.Shot || _motion is not { } motion) return;
        double carry = struck.Reaction.Level switch { DaggerfallStrikeLevel.Knockdown => feel.KnockdownCarry, DaggerfallStrikeLevel.Stagger => feel.StaggerCarry, _ => feel.LandedCarry };
        Stop(motion, carry);
        Knock(motion.Cut != default ? Along(feel.Landed, motion.Cut) : new(feel.Landed.PitchDegrees, 0d, 0d), weight.Heft);
        _arms += Back(motion.Cut, feel.LandedArms * weight.Heft);
    }

    /// <summary>The target turned the player's blow: it deflected or took it whole, or no such weapon can hurt it.</summary>
    internal void Turned()
    {
        // A kick shoves whatever it meets, and Landed answers that; an arrow and a spell have left the hands.
        if (_motion is not { } motion || motion.Attack is DaggerfallAttackIds.Kick or DaggerfallAttackIds.Shot or DaggerfallAttackIds.Cast) return;
        Catch(motion.Weight);
        Vector3 dir = motion.Cut != default ? Vector3.Normalize(new Vector3(-motion.Cut.X, -motion.Cut.Y, 0f)) : Vector3.UnitZ;
        _bodyMotion.Trigger(new BlowCue(BlowOutcome.Parried, Hands.Right, dir, (float)motion.Weight.Heft));
        Stop(motion, 0d);
        Knock(motion.Cut != default ? Along(feel.Turned, -motion.Cut) : new(feel.Turned.PitchDegrees, 0d, 0d), motion.Weight.Heft);
        _arms += Back(motion.Cut, feel.TurnedArms * motion.Weight.Heft);
    }

    /// <summary>A blow reached the player, costing <paramref name="healthLost"/> of <paramref name="health"/>; one they turned costs none.</summary>
    internal void Taken(long attacker, double healthLost, double health)
    {
        double hard = Math.Clamp(healthLost / Math.Max(1d, health) / feel.TakenFullShare, feel.TakenLeast, 1d);
        (float side, float ahead) = From(attacker);
        _bodyMotion.Trigger(new BlowCue(BlowOutcome.Hurt, Hands.Both, new Vector3(-side, 0f, ahead), (float)hard));
        Shake(side, ahead, hard);
        _arms += new Vector3(-side * .6f, -.4f, ahead * .7f) * (float)(feel.TakenArms * hard);
    }

    /// <summary>
    /// The player's raised guard met a blow. One it stopped drives the arms in and hardly moves the view; one that came
    /// through in part drives them further, over what the harm itself did; a perfect guard goes to meet it. One that went
    /// past the guard adds nothing to its harm.
    /// </summary>
    internal void Guarded(long attacker, DaggerfallGuardAnswer answer)
    {
        if (answer.Stops <= 0d) return;
        (float side, float ahead) = From(attacker);
        _bodyMotion.Trigger(new BlowCue(BlowOutcome.Blocked, Hands.Both, new Vector3(-side, 0f, ahead), (float)answer.Stops));
        if (answer.Stops >= 1d) Shake(side, ahead, feel.TakenLeast * feel.GuardedScale);
        _arms += (answer.Perfect ? new Vector3(side * .6f, .3f, -.9f) : new Vector3(-side * .3f, -.3f, .9f) * (answer.Stops < 1d ? 1.6f : 1f)) * (float)feel.GuardedArms;
    }

    /// <summary>The player's guard broke: the arms are beaten down, and the view goes with them.</summary>
    internal void GuardBroke()
    {
        _bodyMotion.Trigger(new BlowCue(BlowOutcome.Hurt, Hands.Both, Vector3.UnitZ, 1f));
        Knock(new(-feel.Taken.PitchDegrees, 0d, 0d), 1d);
        _arms += new Vector3(.2f, -1f, .4f) * (float)feel.BrokenArms;
    }

    private void Shake(float side, float ahead, double hard) =>
        Knock(new(feel.Taken.PitchDegrees * ahead, -feel.Taken.YawDegrees * side, -feel.Taken.RollDegrees * side), hard);

    private (float Side, float Ahead) From(long attacker)
    {
        // Which side of the view the blow came from, and how far ahead; one from nowhere known comes from ahead.
        (float side, float ahead) = (0f, 1f);
        if (standing(attacker) is { } from && player.Position is { } here)
        {
            Vector3 toward = from - here.ToVector();
            (float sin, float cos) = MathF.SinCos(player.YawRadians);
            Vector2 flat = new(toward.X * cos + toward.Z * sin, toward.X * sin - toward.Z * cos);
            if (flat.LengthSquared() > 1e-6f) (side, ahead) = (flat.X / flat.Length(), flat.Y / flat.Length());
        }
        return (side, ahead);
    }

    /// <summary>One admitted step: gait bob/sway via Worlds <see cref="BodyMotion"/>, attack lean, knock settle and hitstop countdown.</summary>
    internal void Step(double seconds)
    {
        if (gait is not null && seconds > 0d)
        {
            (MoveStep move, float walkSpeed, float sprintSpeed) = gait();
            ActionCalm calm = new(
                RightActing: _motion is not null && _motion.Attack != DaggerfallAttackIds.Cast,
                LeftActing: _motion is { Attack: DaggerfallAttackIds.Cast },
                Crouched: player.Motion.Stance == Rusty.Engine.CharacterStance.Crouched);
            _bodyMotion.Step(move, MathF.Max(.1f, walkSpeed), MathF.Max(.1f, sprintSpeed), (float)seconds, calm);
        }
        if (_motion is { } motion)
        {
            motion.Seconds += seconds;
            _swing = At(motion);
        }
        else _swing *= Math.Exp(-feel.SwingSettleRate * seconds);
        double left = Math.Exp(-feel.KnockSettleRate * seconds);
        _knock *= left;
        _arms *= (float)left;
        if (_hitStopSteps > 0) _hitStopSteps--;
        ViewOffset gaitView = _bodyMotion.ViewOffset;
        ViewLean gaitLean = new(gaitView.PitchDegrees, gaitView.YawDegrees, gaitView.RollDegrees);
        camera.Lean = (_swing + _knock + gaitLean) * cameraMotion();
    }

    // Where the view leans now, met target or not.
    private ViewLean At(Motion motion)
    {
        ViewLean free = Free(motion);
        return motion.Met is not { } met ? free
            : ViewLean.Lerp(default, free * met.Carry, 1d - Math.Exp(-feel.SwingSettleRate * (motion.Seconds - met.Seconds)));
    }

    // Where the view leans through a motion that meets nothing.
    private ViewLean Free(Motion motion)
    {
        ViewLean wound = motion.Full * -feel.WindupShare;
        // A charge held as long as the player likes stays wound.
        if (motion.Timing is not { } timing) return motion.From;
        double at = motion.Seconds;
        if (at < timing.Windup) return ViewLean.Lerp(motion.From, wound, Eased(at / timing.Windup));
        at -= timing.Windup;
        if (at < timing.Commit) return ViewLean.Lerp(wound, motion.Full, Eased(at / timing.Commit));
        // A charge has only its wind-up.
        if (timing.Recovery <= 0d) return wound;
        double held = timing.Recovery * feel.HoldShare;
        return motion.Full * (1d - Eased((at - timing.Commit - held) / (timing.Recovery - held)));
    }

    // The jolt takes the view over from level, so it peaks alike wherever in the cut the blow met: with the view still
    // wound the other way, where it would only undo the wind-up, or almost through, where it would pass the miss's finish.
    private static void Stop(Motion motion, double carry) => motion.Met = (motion.Seconds, carry);

    private void Knock(ViewLean knock, double scale) => _knock += knock * scale;

    private void Catch(DaggerfallStrikeWeight weight)
    {
        if (worldRate() == 1d) _hitStopSteps = weight.HitStopSteps;
    }

    // Which way an arc cuts across the view, right and up, or none for a thrust.
    private Vector2 Cut(SwingArc arc)
    {
        float span = arc.EndDegrees - arc.StartDegrees;
        if (MathF.Abs(span) < feel.ThrustDegrees) return default;
        (float sin, float cos) = MathF.SinCos(float.DegreesToRadians(arc.TiltDegrees));
        return new Vector2(cos, -sin) * MathF.Sign(span);
    }

    private static ViewLean Along(ViewLean lean, Vector2 cut) => new(lean.PitchDegrees * cut.Y, lean.YawDegrees * cut.X, lean.RollDegrees * cut.X);

    // Against the cut and in toward the player; a thrust's only way back is in.
    private static Vector3 Back(Vector2 cut, double metres) => new Vector3(-cut.X, -cut.Y, cut == default ? 1f : .5f) * (float)metres;

    private static double Eased(double share)
    {
        share = Math.Clamp(share, 0d, 1d);
        return share * share * (3d - 2d * share);
    }
}
