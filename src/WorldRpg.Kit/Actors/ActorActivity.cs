namespace WorldRpg.Kit.Actors;

/// <summary>What an actor is doing: a rest it holds (idle, moving, dead) or a one-shot it plays for a while.</summary>
/// <summary>
/// What an actor is doing. <see cref="Perch"/> is a flyer resting on the floor; <see cref="TakeOff"/> and <see cref="Land"/> are the
/// one-shots it rises from and sinks to it with. <see cref="Notice"/> is a stationed person looking round at one who has come near.
/// </summary>
public enum ActorActivityKind { Idle, Move, Strike, Shoot, Cast, Flinch, Dead, Perch, TakeOff, Land, Notice }

/// <summary>
/// One activity: its kind; its sequence, new each time an activity starts, so a depiction replays a one-shot begun again;
/// the generation and simulation step it started on; how many steps a one-shot lasts (none for a rest); and which of the
/// actor's authored variants of it plays (a strike's sequence, say).
/// </summary>
public readonly record struct ActorActivity(ActorActivityKind Kind, uint Sequence, ulong Generation, ulong StartedStep, ulong Steps, int Variant)
{
    /// <summary>A strike's beats as the owner that decided it timed them, which every depiction plays to; none for any other activity.</summary>
    public StrikeBeats? Beats { get; init; }

    /// <summary>Whether it lasts its steps and then returns to the rest, rather than holding.</summary>
    public bool OneShot => IsOneShot(Kind);

    /// <summary>Whether an activity of <paramref name="kind"/> lasts its steps rather than holding.</summary>
    public static bool IsOneShot(ActorActivityKind kind) =>
        kind is ActorActivityKind.Strike or ActorActivityKind.Shoot or ActorActivityKind.Cast or ActorActivityKind.Flinch
            or ActorActivityKind.TakeOff or ActorActivityKind.Land or ActorActivityKind.Notice;
}

/// <summary>
/// A strike's rhythm, in seconds from its start: it winds up, holds (the tell a watcher reads), and releases, and its blow
/// lands as the release ends; it then recovers. A depiction plays its anticipation, hold, strike and follow-through to them.
/// </summary>
public readonly record struct StrikeBeats(double WindUpSeconds, double HoldSeconds, double ReleaseSeconds, double RecoverSeconds)
{
    /// <summary>When its blow lands, from its start: as its release ends.</summary>
    public double ImpactSeconds => WindUpSeconds + HoldSeconds + ReleaseSeconds;

    /// <summary>How long the whole strike lasts, from its start.</summary>
    public double Seconds => ImpactSeconds + RecoverSeconds;

    /// <summary>Whether every beat lasts a finite time, none negative, and its release some time.</summary>
    public bool IsValid => double.IsFinite(Seconds) && WindUpSeconds >= 0d && HoldSeconds >= 0d && ReleaseSeconds > 0d && RecoverSeconds >= 0d;
}

/// <summary>
/// An actor's activity as gameplay decides it: the owners that decide what the actor does write it here, and every
/// depiction animates from it. A one-shot returns to the rest on its own once its steps have passed, whatever any
/// depiction is playing. It lasts moments or is rebuilt from what decides it, so it isn't saved.
/// </summary>
public sealed class ActorActivityComponent
{
    private ActorActivity _rest;
    private ActorActivity? _action;
    private uint _sequence;

    /// <summary>The activity at <paramref name="step"/> of <paramref name="generation"/>: a one-shot until its steps have passed, then the rest.</summary>
    public ActorActivity At(ulong generation, ulong step) =>
        _action is { } action && action.Generation == generation && step >= action.StartedStep && step - action.StartedStep < action.Steps
            ? action : _rest;

    /// <summary>The rest a one-shot returns to: idle, moving, or perched on the floor. A dead actor rests dead.</summary>
    public void Rest(ActorActivityKind kind, ulong generation, ulong step)
    {
        if (kind is not (ActorActivityKind.Idle or ActorActivityKind.Move or ActorActivityKind.Perch))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "An actor rests idle, moving or perched.");
        if (_rest.Kind == ActorActivityKind.Dead || _rest.Kind == kind) return;
        _rest = new(kind, ++_sequence, generation, step, 0, 0);
    }

    /// <summary>
    /// Starts a one-shot lasting <paramref name="steps"/>, a strike with the <paramref name="beats"/> it is timed by. The
    /// same kind begun again on the same step is the same one, lasting the longer; a dead actor starts none.
    /// </summary>
    public void Start(ActorActivityKind kind, ulong generation, ulong step, ulong steps, int variant = 0, StrikeBeats? beats = null)
    {
        if (!ActorActivity.IsOneShot(kind)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only a one-shot activity starts for a time.");
        if (beats is { IsValid: false } refused) throw new ArgumentOutOfRangeException(nameof(beats), refused, "A strike's beats last finite times, its release some.");
        if (_rest.Kind == ActorActivityKind.Dead) return;
        if (_action is { } action && action.Kind == kind && action.Generation == generation && action.StartedStep == step)
        {
            _action = action with { Steps = Math.Max(action.Steps, steps) };
            return;
        }
        _action = new(kind, ++_sequence, generation, step, Math.Max(1UL, steps), variant) { Beats = beats };
    }

    /// <summary>Lengthens a one-shot of <paramref name="kind"/> begun on <paramref name="step"/> to at least <paramref name="steps"/>; nothing when none was.</summary>
    public void Extend(ActorActivityKind kind, ulong generation, ulong step, ulong steps)
    {
        if (_action is { } action && action.Kind == kind && action.Generation == generation && action.StartedStep == step)
            _action = action with { Steps = Math.Max(action.Steps, steps) };
    }

    /// <summary>The actor has died: whatever it was doing ends, and it rests dead.</summary>
    public void Die(ulong generation, ulong step)
    {
        if (_rest.Kind == ActorActivityKind.Dead) return;
        _action = null;
        _rest = new(ActorActivityKind.Dead, ++_sequence, generation, step, 0, 0);
    }
}
