using Rusty.Engine.Input;
using RustyWorlds.Actors;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>What the attack clock asks of the player's attack around one admitted step.</summary>
internal interface IDaggerfallPlayerAttacks
{
    /// <summary>The skill of the weapon in hand, whose class sets the timing.</summary>
    string WeaponSkill { get; }

    /// <summary>How many fast attacks the character can chain with this weapon.</summary>
    int ChainLength { get; }

    /// <summary>Whether the character is too winded for a power attack.</summary>
    bool Winded { get; }

    /// <summary>What the character's attributes, skill and state scale an attack's time by.</summary>
    double TimeScale(string attack);

    /// <summary>How a bow's shot is drawn and loosed, or null when the hands hold no bow.</summary>
    DaggerfallShotTuning? Shot { get; }

    /// <summary>Whether a shot could leave now, so that drawing one means something.</summary>
    bool ShotReady { get; }

    /// <summary>Starts an attack through admission; false when it was refused and no motion plays.</summary>
    bool Start(string attack);

    /// <summary>Sweeps the started attack on to <paramref name="cycle"/> (0 to 1) of its hit window; true once it has met something.</summary>
    bool Sweep(double cycle);

    /// <summary>The started attack's hit window is over or it met something: its blow resolves now.</summary>
    void Impact();

    /// <summary>A motion began: presentation plays it. A null timing is an untimed hold.</summary>
    void Motion(string attack, DaggerfallAttackTiming? timing);

    /// <summary>The last motion ended with nothing after it: presentation returns to rest.</summary>
    void Rest();

    /// <summary>A press waiting on the clock, or a charge it held, was let go unplayed: <paramref name="input"/> and why.</summary>
    void Dropped(string input, string reason);
}

/// <summary>
/// What the attack clock is doing, for the developer's readout: the attack in motion, its phase and how far into it,
/// the press waiting to start one, and the fast attack the chain is at.
/// </summary>
/// <param name="Phase">wind-up, swing, recovery, charging, holding or drawing; ready at rest.</param>
/// <param name="Duration">The motion's whole time, or null for an untimed hold.</param>
/// <param name="Waiting">The press waiting to start a motion (attack, attack held, kick or cast), or null.</param>
internal readonly record struct DaggerfallAttackClockReading(string? Attack, string Phase, double Seconds, double? Duration, string? Waiting, int Chain);

/// <summary>
/// The player's attack and cast clock, backed by Rusty Worlds <see cref="Doing"/> and <see cref="BlowTimes"/>.
/// With a bow a press draws, and the arrow leaves once it is drawn and let go. Otherwise a press released before the
/// power threshold is a fast attack and one held past it charges a power attack, which holds until release.
/// A press during a recovery chains the next fast attack at once, and one made earlier in a swing waits for the
/// recovery; a swing that runs out, or a guard raised in its recovery, resets the chain.
/// </summary>
internal sealed class DaggerfallPlayerAttackClock(DaggerfallAttackTuning tuning, IDaggerfallPlayerAttacks attacks)
{
    private sealed record Playing(string Attack, Hands Hand, DaggerfallAttackTiming? Timing, bool Delivers)
    {
        internal double Seconds { get; set; }
        internal bool Landed { get; set; }
        internal bool InRecovery(Doing doing) => Timing is { } timing
            && (doing.Of(Hand).Is is DoingIs.Recovery or DoingIs.Free || Seconds >= timing.Windup + timing.Commit);
    }

    private readonly Doing _doing = new();
    private Playing? _playing;
    private bool _held;
    // How long the unresolved press has been down; null with no press waiting.
    private double? _press;
    // A press that became a power attack: repeats of the held button are the same press.
    private bool _pressSpent;
    private bool _kick;
    private bool _cast;
    private int _chain;
    // A motion ended with a press about to follow, so the rest it owed waits on whether that press starts.
    private bool _restOwed;
    // What a drawn shot or charged power attack plays when let go, as it started.
    private (string Attack, DaggerfallAttackTiming Timing)? _release;

    /// <summary>The Rusty Worlds <see cref="Doing"/> timeline backing player attacks and casts.</summary>
    internal Doing Doing => _doing;

    /// <summary>Whether a motion is playing or a press is waiting to become one.</summary>
    internal bool Busy => _playing is not null || _press is not null || _kick || _cast;

    /// <summary>Whether a cast is playing or waiting to start, which needs no weapon drawn.</summary>
    internal bool Casting => _cast || _playing is { Attack: DaggerfallAttackIds.Cast };

    /// <summary>Whether a new attack could start this step.</summary>
    internal bool Free => _playing is null
        || _playing.Attack is not (DaggerfallAttackIds.Shot or DaggerfallAttackIds.Cast) && _playing.InRecovery(_doing);

    /// <summary>
    /// What the arms are at, as a guard sees it. A swing's recovery leaves them free, and a guard cuts it short as the next
    /// fast attack can. A charge, a press still waiting, and a swing up to <paramref name="commits"/> of its wind-up give
    /// way to a guard asked for only now. From there a swing holds them until its recovery, and a cast and a shot to their end.
    /// </summary>
    internal GuardHands Hands(double commits)
    {
        if (_playing is { Attack: DaggerfallAttackIds.Shot or DaggerfallAttackIds.Cast }) return GuardHands.Taken;
        if (_playing is null || _playing.InRecovery(_doing))
            return _press is not null || _kick || _cast ? GuardHands.GiveWay : GuardHands.Free;
        if (_playing.Attack is DaggerfallAttackIds.PowerIn or DaggerfallAttackIds.PowerHold or DaggerfallAttackIds.ShotDraw)
            return GuardHands.GiveWay;
        if (_playing.Timing is { } timing && _playing.Seconds <= commits * timing.Windup)
            return GuardHands.GiveWay;
        return GuardHands.Taken;
    }

    /// <summary>A guard rose: what the clock was at is over and the chain resets, and a button still down is no new press.</summary>
    internal void GiveWay()
    {
        Cancel(ForGuard);
        _pressSpent = _held;
    }

    /// <summary>A guard was asked for that has to wait for the blow in progress: it comes before the presses that waited for that too.</summary>
    internal void LetWaitingGo()
    {
        DropWaiting(ForGuard);
        _pressSpent = _held;
    }

    private const string ForGuard = "a guard asked for after it";

    /// <summary>Takes in what became of the attack action in one update.</summary>
    internal void Observe(IEnumerable<ActionEdge> edges)
    {
        foreach (ActionEdge edge in edges)
        {
            if (edge == ActionEdge.Dropped) Dropped();
            else if (edge == ActionEdge.Pressed) _held = true;
            else Release();
        }
    }

    // Input went away with the button still down, which is no release: a charge is abandoned rather than loosed.
    private void Dropped()
    {
        Release();
        if (_press is not null) attacks.Dropped("Attack", "input cleared before it started");
        _press = null;
        if (_playing is not { Attack: DaggerfallAttackIds.PowerIn or DaggerfallAttackIds.PowerHold or DaggerfallAttackIds.ShotDraw }) return;
        attacks.Dropped("Attack", _playing.Attack == DaggerfallAttackIds.ShotDraw ? "input cleared while drawing" : "input cleared while charging");
        _playing = null;
        _doing.State = default;
        attacks.Rest();
    }

    private void Release()
    {
        _held = false;
        _pressSpent = false;
    }

    /// <summary>The attack in motion, or null at rest.</summary>
    internal string? Current => _playing?.Attack;

    /// <summary>The clock now, as the developer's readout shows it.</summary>
    internal DaggerfallAttackClockReading Read() => new(_playing?.Attack, _playing switch
    {
        null => "ready",
        { Attack: DaggerfallAttackIds.PowerIn } => "charging",
        { Attack: DaggerfallAttackIds.PowerHold } => "holding",
        { Attack: DaggerfallAttackIds.ShotDraw } => "drawing",
        var p when p.Timing is { } timing => _doing.Of(p.Hand).Is switch
        {
            DoingIs.Warning or DoingIs.Committed => "wind-up",
            DoingIs.Strike => "swing",
            DoingIs.Recovery or DoingIs.Free => "recovery",
            _ => p.Seconds < timing.Windup ? "wind-up" : p.Seconds < timing.Windup + timing.Commit ? "swing" : "recovery",
        },
        _ => "ready",
    }, _playing?.Seconds ?? 0d, _playing?.Timing?.Duration,
        _cast ? "cast" : _kick ? "kick" : _press is not null ? _held ? "attack held" : "attack" : null, _chain);

    /// <summary>The attack was requested this step.</summary>
    internal void Press()
    {
        if (!_pressSpent) _press ??= 0d;
    }

    /// <summary>The kick was requested this step.</summary>
    internal void PressKick() => _kick = true;

    /// <summary>A cast was requested this step.</summary>
    internal void PressCast() => _cast = true;

    /// <summary>Advances one admitted step: the motion in progress on Worlds <see cref="Doing"/>, then whatever the input now starts.</summary>
    internal void Step(double seconds)
    {
        bool struck = false;
        if (_playing is { } playing)
        {
            playing.Seconds += seconds;
            if (playing.Timing is not null) StepDoing((float)seconds);
            if (playing.Delivers && !playing.Landed && playing.Seconds >= playing.Timing!.Value.Windup)
            {
                double cycle = playing.Timing.Value.Commit > 0d
                    ? Math.Min(1d, (playing.Seconds - playing.Timing.Value.Windup) / playing.Timing.Value.Commit)
                    : 1d;
                if (attacks.Sweep(cycle) || cycle >= 1d)
                {
                    playing.Landed = struck = true;
                    attacks.Impact();
                }
            }
            if (playing.Attack == DaggerfallAttackIds.PowerHold)
            {
                if (!_held) Loose();
            }
            else if (playing.Seconds >= playing.Timing!.Value.Duration)
            {
                if (playing.Attack is DaggerfallAttackIds.PowerIn or DaggerfallAttackIds.ShotDraw) Charged();
                else
                {
                    _playing = null;
                    _doing.State = default;
                    _chain = 0;
                    if (Waiting) _restOwed = true;
                    else attacks.Rest();
                }
            }
        }
        if (_press is double down && _held) _press = down + seconds;
        // A blow resolves at the head of the next update, and the rules admit nothing until it has.
        if (!Free || struck) return;
        if (_cast) StartCast();
        else if (_kick) StartKick();
        else if (_press is double press && (!_held || press >= tuning.PowerThresholdSeconds && !attacks.Winded || attacks.Shot is not null)) StartPressed(!_held);
    }

    private void StepDoing(float seconds)
    {
        for (float left = seconds; left > 1e-6f;)
        {
            DoingStep step = _doing.Step(left);
            if (step.Ends) _doing.Next();
            if (step.Left >= left) break;
            left = step.Left;
        }
    }

    /// <summary>Whether a press or kick is about to start a motion, so the rest between them is skipped.</summary>
    private bool Waiting => _cast || _kick || _press is not null && !_held;

    private void StartCast()
    {
        _cast = false;
        Begin(DaggerfallAttackIds.Cast, tuning.Cast, delivers: true);
    }

    private void StartKick()
    {
        _kick = false;
        Begin(DaggerfallAttackIds.Kick, tuning.Kick, delivers: true);
    }

    private void StartPressed(bool tapped)
    {
        _press = null;
        if (attacks.Shot is { } shot)
        {
            _pressSpent = _held;
            // A shot that couldn't leave isn't drawn: the refusal says why.
            if (!attacks.ShotReady) { Begin(DaggerfallAttackIds.Shot, shot.Release, delivers: true); return; }
            _restOwed = false;
            _release = (DaggerfallAttackIds.Shot, shot.Release);
            DaggerfallAttackTiming drawTiming = Scaled(DaggerfallAttackIds.ShotDraw, new(shot.Draw, 0d, 0d));
            StartMotion(DaggerfallAttackIds.ShotDraw, RustyWorlds.Actors.Hands.Right, drawTiming, delivers: false);
            attacks.Motion(DaggerfallAttackIds.ShotDraw, drawTiming);
            return;
        }
        DaggerfallWeaponClassAttacks weapon = tuning.For(attacks.WeaponSkill);
        if (tapped)
        {
            if (_chain >= attacks.ChainLength) _chain = 0;
            if (Begin(DaggerfallAttackIds.Fast[_chain], weapon.Fast, delivers: true)) _chain = (_chain + 1) % attacks.ChainLength;
            return;
        }
        _pressSpent = true;
        _chain = 0;
        _release = (DaggerfallAttackIds.PowerOut, weapon.PowerRelease);
        DaggerfallAttackTiming chargeTiming = Scaled(DaggerfallAttackIds.PowerIn, new(weapon.PowerCharge, 0d, 0d));
        StartMotion(DaggerfallAttackIds.PowerIn, RustyWorlds.Actors.Hands.Right, chargeTiming, delivers: false);
        attacks.Motion(DaggerfallAttackIds.PowerIn, chargeTiming);
    }

    private void Charged()
    {
        if (!_held) { Loose(); return; }
        _doing.State = default;
        _playing = new(DaggerfallAttackIds.PowerHold, RustyWorlds.Actors.Hands.Right, null, Delivers: false);
        attacks.Motion(DaggerfallAttackIds.PowerHold, null);
    }

    private void Loose() => Begin(_release!.Value.Attack, _release.Value.Timing, delivers: true);

    /// <summary>
    /// Starts a delivering motion through admission. A refused attack leaves the swing it would have cut to finish, and
    /// a refused release leaves the arms at rest.
    /// </summary>
    private bool Begin(string attack, DaggerfallAttackTiming timing, bool delivers)
    {
        bool owed = _restOwed;
        _restOwed = false;
        if (!attacks.Start(attack))
        {
            if (_playing is { Attack: DaggerfallAttackIds.PowerIn or DaggerfallAttackIds.PowerHold or DaggerfallAttackIds.ShotDraw })
            {
                _playing = null;
                _doing.State = default;
                attacks.Rest();
            }
            else if (owed) attacks.Rest();
            return false;
        }
        Hands hand = attack == DaggerfallAttackIds.Cast ? RustyWorlds.Actors.Hands.Left : RustyWorlds.Actors.Hands.Right;
        DaggerfallAttackTiming scaled = Scaled(attack, timing);
        StartMotion(attack, hand, scaled, delivers);
        attacks.Motion(attack, scaled);
        return true;
    }

    private void StartMotion(string attack, Hands hand, DaggerfallAttackTiming timing, bool delivers)
    {
        _doing.State = default;
        _doing.Begin(new BlowTimes((float)timing.Windup, (float)timing.Commit, (float)timing.Recovery), hand);
        _playing = new(attack, hand, timing, delivers);
    }

    private DaggerfallAttackTiming Scaled(string attack, DaggerfallAttackTiming timing)
    {
        double scale = attacks.TimeScale(attack);
        return new(timing.Windup * scale, timing.Commit * scale, timing.Recovery * scale);
    }

    /// <summary>
    /// Retires what is in progress without landing it: a site change, a held press lost, or the player's defeat. A press
    /// still waiting is dropped for <paramref name="reason"/>.
    /// </summary>
    internal void Cancel(string reason)
    {
        DropWaiting(reason);
        bool playing = _playing is not null || _restOwed;
        _playing = null;
        _doing.State = default;
        _restOwed = false;
        _chain = 0;
        if (playing) attacks.Rest();
    }

    private void DropWaiting(string reason)
    {
        if (_press is not null) attacks.Dropped("Attack", reason);
        if (_kick) attacks.Dropped("Kick", reason);
        if (_cast) attacks.Dropped("Cast", reason);
        (_press, _kick, _cast) = (null, false, false);
    }
}
