using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The one-shots an actor plays, written onto its <see cref="ActorActivityComponent"/> by the owners that decide them:
/// combat's strikes and shots and the flinch a hit costs, magic's casts. A melee strike keeps its body plan's rhythm from
/// <see cref="DaggerfallActivityTuning"/>; an actor's classic sprite picks which of its attack sequences plays and times
/// its shots and flinches where it authors them, and the tuning times the rest. What the actor is drawn as never changes it.
/// <para>
/// An enemy's strike keeps one clock, this one: a melee strike winds up, holds and releases, and its impact comes due as
/// the release ends; a shot's comes due at its authored damage frame, at once with none. The strike's activity carries
/// its beats, which every depiction plays to. Each admitted step sets the clock before anything is decided on it.
/// </para>
/// </summary>
/// <param name="classicSprite">The classic sprite an actor is admitted with, whose sequences time its one-shots; null when it has none.</param>
/// <param name="rhythm">The rhythm an actor's body plan strikes in.</param>
/// <param name="kind">The kind of actor one is, by which a developer tries other rhythms.</param>
internal sealed class DaggerfallActorActivities(DaggerfallActivityTuning tuning, ActorsState actors, IRandomService random,
    Func<long, NormalizedActorSprite?> classicSprite, Func<long, DaggerfallStrikeRhythm> rhythm,
    Func<long, string?>? kind = null)
{
    private readonly List<(AttackImpactNotice Notice, ulong DueStep)> _strikes = [];
    private (ulong Generation, ulong Step, double Seconds) _clock = (0UL, 0UL, 1d / 60d);

    /// <summary>The rhythms tried in place of the tuning's, for this run.</summary>
    internal DaggerfallTriedStrikes Tried { get; } = new();

    private DaggerfallStrikePace? PaceOf(long actor) => Tried.For(kind?.Invoke(actor)) ?? tuning.Strikes.PaceOf(rhythm(actor));

    /// <summary>The beats <paramref name="actor"/> strikes in.</summary>
    internal StrikeBeats BeatsOf(long actor) => PaceOf(actor)?.Beats ?? tuning.Strikes.For(rhythm(actor));

    /// <summary>
    /// How long after an enemy's melee strike begins its next may: its action's <paramref name="cooldown"/>, or, in a
    /// rhythm with an idle of its own, the strike's length and the idle drawn for it.
    /// </summary>
    internal double Cooldown(AttackRequest request, double cooldown) => PaceOf(request.AttackerId) is { } pace
        ? pace.Beats.Seconds + pace.IdleFrom + (pace.IdleTo - pace.IdleFrom) * Draw(request, CombatRandomKey.StrikeIdleScope, CombatRandomKey.StrikeIdleSalt, 0, 1000) / 1000d
        : cooldown;

    /// <summary>The admitted step everything after it this step is decided on.</summary>
    internal void Step(ulong generation, ulong simulationStep, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0d) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "An admitted step lasts some time.");
        _clock = (generation, simulationStep, seconds);
    }

    /// <summary>
    /// An enemy's admitted strike (or <paramref name="ranged"/> shot), on the sequence of its classic sprite it drew. A melee
    /// strike keeps its body plan's rhythm, its impact due as its release ends, and answers the beats it keeps; a shot lasts
    /// its sequence, its impact due at the sequence's damage frame, and answers none.
    /// </summary>
    internal StrikeBeats? Strike(AttackRequest request, bool ranged)
    {
        DaggerfallAuthoredStrike? classic = classicSprite(request.AttackerId) is { } sprite
            ? DaggerfallAuthoredStrike.Classic(sprite, ranged, sequences => Roll(request, sequences)) : null;
        StrikeBeats? beats = ranged ? null : BeatsOf(request.AttackerId);
        (double impact, double seconds) = beats is { } timed ? (timed.ImpactSeconds, timed.Seconds)
            : classic is { } shot ? (shot.ImpactSeconds, shot.Seconds) : (0d, tuning.ShootSeconds);
        Start(request.AttackerId, ranged ? ActorActivityKind.Shoot : ActorActivityKind.Strike, request.Generation, request.SimulationStep,
            Steps(seconds, request.FixedDeltaSeconds), classic?.Variant ?? 0, beats);
        ulong due = checked(request.SimulationStep + Steps(impact, request.FixedDeltaSeconds, atLeastOne: false));
        _strikes.Add((new AttackImpactNotice(request.AttackerId, request.TargetId ?? 0, request.Generation, request.SimulationStep, Expired: false), due));
        return beats;
    }

    /// <summary>The strikes whose impact has come due by this step, and those of a generation that has passed, for execution to land or drop.</summary>
    internal IReadOnlyList<AttackImpactNotice> TakeDueImpacts()
    {
        if (_strikes.Count == 0) return [];
        AttackImpactNotice[] due = [.. _strikes.Where(Due).Select(strike => strike.Notice)];
        _strikes.RemoveAll(Due);
        return due;
        bool Due((AttackImpactNotice Notice, ulong DueStep) strike) => strike.Notice.Generation != _clock.Generation || strike.DueStep <= _clock.Step;
    }

    /// <summary>What <paramref name="actor"/> is doing at this step.</summary>
    internal ActorActivity Now(ActorState actor) => actor.Activity.At(_clock.Generation, _clock.Step);

    /// <summary>Whether a strike at <paramref name="target"/> has yet to reach its damage frame.</summary>
    internal bool HoldsStrikeAt(long target) => _strikes.Any(strike => strike.Notice.TargetId == target);

    /// <summary>
    /// A hit that cost <paramref name="target"/> health: it flinches for its hurt frames. One in the middle of a strike or
    /// a shot goes on with it, since its blow still lands and must be seen coming; only <see cref="Hold"/> ends that.
    /// </summary>
    internal void Flinch(long target)
    {
        if (actors.TryGet(target, out ActorState actor) && Now(actor).Kind is not (ActorActivityKind.Strike or ActorActivityKind.Shoot))
            Hold(target, 0d);
    }

    /// <summary>A blow that takes <paramref name="target"/> out of its own control ends what it was doing: it flinches for <paramref name="seconds"/>, its hurt frames at least.</summary>
    internal void Hold(long target, double seconds) =>
        Start(target, ActorActivityKind.Flinch, _clock.Generation, _clock.Step, Steps(Math.Max(FlinchSeconds(target), seconds), _clock.Seconds));

    /// <summary>A spell <paramref name="caster"/> released: it casts for the tuning's length.</summary>
    internal void Cast(long caster) =>
        Start(caster, ActorActivityKind.Cast, _clock.Generation, _clock.Step, Steps(tuning.CastSeconds, _clock.Seconds));

    private double FlinchSeconds(long actor) =>
        classicSprite(actor) is { } sprite && sprite.States.TryGetValue("hurt", out NormalizedSpriteState? hurt) && hurt.SelectOrientation(0).Count > 0
            ? hurt.SelectOrientation(0).Count / (double)hurt.EffectiveFramesPerSecond
            : tuning.FlinchSeconds;

    private void Start(long actorId, ActorActivityKind kind, ulong generation, ulong step, ulong steps, int variant = 0, StrikeBeats? beats = null)
    {
        if (actorId != DaggerfallActorIdentity.PlayerEntityId && actors.TryGet(actorId, out ActorState actor))
            actor.Activity.Start(kind, generation, step, steps, variant, beats);
    }

    private static ulong Steps(double seconds, double stepSeconds, bool atLeastOne = true)
    {
        ulong steps = (ulong)Math.Ceiling(seconds / stepSeconds - 1e-9);
        return atLeastOne ? Math.Max(1UL, steps) : steps;
    }

    private int Roll(AttackRequest request, int sequences) => sequences == 1 ? 1
        : Draw(request, CombatRandomKey.StrikeVariantScope, CombatRandomKey.StrikeVariantSalt, 1, 100);

    private int Draw(AttackRequest request, string scope, int salt, int from, int to) =>
        checked((int)random.DrawKeyed(new KeyedRngRequest(DaggerfallRandomKey.Seed, scope,
            DaggerfallRandomKey.For(request.Generation, request.SimulationStep, request.AttackerId, request.TargetId ?? 0, salt), from, to)).Value);
}

/// <summary>
/// A strike as its actor's classic sprite authors it: which of its sequences plays, when its damage frame comes, and how
/// long it lasts.
/// </summary>
internal readonly record struct DaggerfallAuthoredStrike(int Variant, double ImpactSeconds, double Seconds)
{
    /// <summary>
    /// The sprite's strike, or null when it authors none: a shot plays its ranged sequence where the sprite has one, and
    /// otherwise, as a close melee strike does, the attack sequence a percentage <paramref name="roll"/> picks by the
    /// alternates' chances. A sequence without a damage frame lands at once.
    /// </summary>
    internal static DaggerfallAuthoredStrike? Classic(NormalizedActorSprite sprite, bool ranged, Func<int, int> roll)
    {
        if (ranged && sprite.RangedAttackSequence is { } shot && sprite.States.TryGetValue(shot.State, out NormalizedSpriteState? shooting))
            return Of(0, shot, shooting);
        if (sprite.AttackSequences.Count == 0 || !sprite.States.TryGetValue("primaryAttack", out NormalizedSpriteState? swinging)) return null;
        int variant = Pick(sprite.AttackSequences, roll(sprite.AttackSequences.Count));
        return Of(variant, sprite.AttackSequences[variant], swinging);
    }

    private static DaggerfallAuthoredStrike Of(int variant, NormalizedAttackSequence sequence, NormalizedSpriteState state)
    {
        // The damage frame is the marker at its place in the sequence: the frames before it have played when it is reached.
        int beat = sequence.SourceFrames.ToList().IndexOf(-1);
        int frames = sequence.SourceFrames.Count(frame => frame != -1);
        double fps = state.EffectiveFramesPerSecond;
        return new(variant, beat < 0 ? 0d : beat / fps, frames / fps);
    }

    /// <summary>The first sequence, unless the roll falls inside an alternate's chance, counted in order.</summary>
    private static int Pick(IReadOnlyList<NormalizedAttackSequence> sequences, int roll)
    {
        int cumulative = 0;
        for (int index = 1; index < sequences.Count; index++)
        {
            cumulative = checked(cumulative + sequences[index].Chance);
            if (roll <= cumulative) return index;
        }
        return 0;
    }
}
