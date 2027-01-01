using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Policies;
using Worlds = RustyWorlds.Walking;
using WorldsActors = RustyWorlds.Actors;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Behavior;

/// <summary>The menu a scored tactic chooses from: an intelligent enemy's whole kit, or a beast's few moves.</summary>
internal enum DaggerfallScoredPreset
{
    /// <summary>Every weapon it carries, every spell it can afford, moving for a lane, fleeing; its record's tendencies.</summary>
    Intelligent,
    /// <summary>Its bite, a lunge at a gap, circling when blocked, fleeing; fixed tendencies.</summary>
    Beast,
}

/// <summary>What a scored option does.</summary>
internal enum DaggerfallTacticOptionKind
{
    /// <summary>Strikes with one attack it carries, closing first when out of reach.</summary>
    Strike,
    /// <summary>A beast's fast close and strike at a target that has left a gap.</summary>
    Lunge,
    /// <summary>Releases one spell.</summary>
    Spell,
    /// <summary>Moves around its target for a clear lane, or a beast circling a body in its way.</summary>
    Reposition,
    /// <summary>Runs away and then leaves the target alone for a while.</summary>
    Flee,
}

/// <summary>
/// One option a scored tactic weighed: what it does, its score, why it could not be taken (null when it could), and
/// the considerations behind the score. A strike names its attack and a spell its key.
/// </summary>
internal sealed record DaggerfallTacticOption(DaggerfallTacticOptionKind Kind, string Name, double Score, string? Unavailable,
    DaggerfallGateValue[] Considerations)
{
    internal string? Attack { get; init; }
    internal string? Spell { get; init; }
    internal double Reach { get; init; }
    internal bool Ranged { get; init; }
}

/// <summary>
/// A scored tactic's memory of one actor, kept in its perception memory: transient, never saved.
/// Option selection runs through Rusty Worlds' <see cref="WorldsActors.Chooser{T}"/> and morale through
/// <see cref="WorldsActors.Courage"/>.
/// </summary>
internal sealed class DaggerfallEnemyTacticMemory
{
    internal static readonly WorldsActors.CourageValues DefaultCourageValues = new()
    {
        Wavers = 0f,
        Breaks = 0f,
        Clearly = .01f,
        WaversFor = 0f,
        Rests = 0f,
        Returns = int.MaxValue,
    };

    /// <summary>This actor's heart in a fight, owned by Rusty Worlds' <see cref="WorldsActors.Courage"/>.</summary>
    internal WorldsActors.Courage Courage { get; private set; } = new(DefaultCourageValues);

    /// <summary>The option chosen in the step stamped beside it, which the step's action carries out.</summary>
    internal DaggerfallTacticOption? Chosen;
    internal ulong ChosenGeneration;
    internal ulong ChosenStep;
    /// <summary>Seconds before its next spell.</summary>
    internal float CastCooldown;
    internal int RepositionDirection = 1;
    /// <summary>The flee under way, if any: from whom, to where, the direction tried and the time left.</summary>
    internal long? FleeingFrom;
    internal WorldPoint FleeDestination;
    internal int FleeAttempt;
    internal float FleeSecondsLeft;
    internal bool FleeStarted;
    /// <summary>Flights already finished; each halves the next flee's worth, so a beaten enemy fights when it returns.</summary>
    internal int Fled;

    internal string? MenuSignature;
    internal object? Chooser;
    internal object? Choices;

    internal void Clear()
    {
        Chosen = null;
        CastCooldown = 0f;
        FleeingFrom = null;
        Fled = 0;
        Courage = new(DefaultCourageValues);
        MenuSignature = null;
        Chooser = null;
        Choices = null;
    }
}

/// <summary>
/// One decision core backed by Rusty Worlds' <see cref="WorldsActors.Chooser{T}"/>, <see cref="WorldsActors.Choice{T}"/>,
/// <see cref="WorldsActors.Worth"/> and <see cref="WorldsActors.Courage"/>, in two presets
/// (<see cref="DaggerfallScoredPreset"/>). The intelligent preset lists each weapon it carries (a bow while it has
/// arrows and an unbroken bow, its melee weapon), each spell on its list it can afford, moving around for a clear lane
/// and fleeing; the beast preset its bite, a lunge at a gap, circling when blocked and fleeing. Nobody marks an enemy
/// melee or ranged: what it carries is what it can do. Each option is weighed as a Worlds <see cref="WorldsActors.Worth"/>
/// from distance and reach, the lane, its own and its target's health, the resources it has left and the allies fighting
/// beside it, weighed by the tendencies its record authors (courage and discipline), the beast's fixed ones, and the
/// tuning's rule numbers. A traced enemy's every option is a gate: its score, considerations and why it lost.
/// <para>Fleeing is an intent <see cref="WorldsActors.Courage"/> triggers and holds: it runs to a navigated point away
/// from the target, turning aside when the Engine cannot walk a way, stands and fights if cornered
/// (<see cref="WorldsActors.Courage.Stands"/>), and otherwise leaves that target alone for a while unless struck.</para>
/// </summary>
internal sealed class DaggerfallScoredEnemyTactic : IDaggerfallEnemyTactic
{
    internal const string IntelligentName = "intelligent";
    internal const string BeastName = "beast";
    /// <summary>The policy name a traced enemy's tactic gates carry.</summary>
    internal const string Policy = "tactic";
    /// <summary>Health-threshold share lost for each ally witnessed falling in this fight.</summary>
    private const double AllyFellPenalty = 0.08d;

    private readonly DaggerfallScoredPreset _preset;
    private readonly Func<long, IReadOnlyList<DaggerfallEnemyAttackOption>> _attacks;
    private readonly Func<long, long, bool> _lineOfFire;
    private readonly Func<ActorState, PursuitTarget, IReadOnlyList<DaggerfallEnemySpellOption>> _spells;
    private readonly Func<ActorState, string, PursuitTarget, DaggerfallEnemySpellAttempt?> _aim;
    private readonly Func<long, DaggerfallTacticTendencies?> _tendencies;
    private readonly DaggerfallContactEngagement _engagement;
    private readonly DaggerfallPursuitManeuverTuning _maneuvers;
    private readonly DaggerfallEnemyTacticTuning _tuning;
    private readonly IRandomService _random;
    private readonly WorldsActors.ChooserValues _chooserValues;

    /// <param name="attacks">The attacks each enemy carries now (combat's).</param>
    /// <param name="lineOfFire">Whether an enemy's shot at a target would meet it first: the line a bow holds fire on (combat's).</param>
    /// <param name="spells">The spells an enemy could cast at a target now, with their costs; empty while a cast is pending.</param>
    /// <param name="aim">A chosen spell aimed from where the enemy stands, or null when it cannot be aimed.</param>
    /// <param name="tendencies">The tendencies an enemy's mobile record authors, or null.</param>
    internal DaggerfallScoredEnemyTactic(DaggerfallScoredPreset preset,
        Func<long, IReadOnlyList<DaggerfallEnemyAttackOption>> attacks, Func<long, long, bool> lineOfFire,
        Func<ActorState, PursuitTarget, IReadOnlyList<DaggerfallEnemySpellOption>> spells,
        Func<ActorState, string, PursuitTarget, DaggerfallEnemySpellAttempt?> aim,
        Func<long, DaggerfallTacticTendencies?> tendencies,
        DaggerfallContactEngagement engagement, DaggerfallPursuitManeuverTuning maneuvers, DaggerfallEnemyTacticTuning tuning, IRandomService random)
    {
        _preset = preset;
        _attacks = attacks ?? throw new ArgumentNullException(nameof(attacks));
        _lineOfFire = lineOfFire ?? throw new ArgumentNullException(nameof(lineOfFire));
        _spells = spells ?? throw new ArgumentNullException(nameof(spells));
        _aim = aim ?? throw new ArgumentNullException(nameof(aim));
        _tendencies = tendencies ?? throw new ArgumentNullException(nameof(tendencies));
        _engagement = engagement ?? throw new ArgumentNullException(nameof(engagement));
        _maneuvers = maneuvers ?? throw new ArgumentNullException(nameof(maneuvers));
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        _random = random ?? throw new ArgumentNullException(nameof(random));
        // Chooser.Nearly lets Worlds' own Dice vary among options within the tuned noise margin of the best.
        _chooserValues = new WorldsActors.ChooserValues
        {
            Nearly = _tuning.Noise == 0d ? 1f : (float)Math.Clamp(1d - _tuning.Noise, .5d, 1d),
            Clearly = 1f,
            Every = .01f,
            Answers = 0f,
        };
    }

    public bool WeighsTendencies => _preset == DaggerfallScoredPreset.Intelligent;

    private sealed record TacticChoice(string Name, DaggerfallTacticOptionKind Kind, WorldsActors.Weighs<TacticMoment> Weighs,
        Func<TacticMoment, DaggerfallGateValue[]> Considerations, string? Attack = null, string? Spell = null,
        double Reach = 0d, bool Ranged = false) : WorldsActors.Choice<TacticMoment>(Name, Weighs);

    private readonly record struct TacticMoment(
        DaggerfallEnemyMoveObservation Seen,
        DaggerfallTacticTendencies Tendencies,
        bool InSight,
        IReadOnlyList<DaggerfallEnemyAttackOption> Attacks,
        IReadOnlyList<DaggerfallEnemySpellOption> Spells,
        double Magicka,
        double MostMagicka,
        float CastCooldown,
        int Allies,
        double FleeThreshold,
        int Fled,
        WorldsActors.Heart Heart,
        bool LaneWanted,
        bool BeastBlocked,
        double MeleeReach,
        string? MeleeAttack);

    public PursuitPolicy Move(DaggerfallEnemyMoveObservation seen, List<DaggerfallDecisionGate>? gates)
    {
        DaggerfallEnemyPerceptionMemory senses = seen.Actor.Actor.Get<DaggerfallEnemyPerceptionMemory>();
        DaggerfallEnemyTacticMemory memory = senses.Tactic;
        memory.CastCooldown = Math.Max(0f, memory.CastCooldown - seen.DeltaSeconds);
        memory.Chosen = null;
        bool inSight = seen.Senses?.InSight ?? seen.Pursuit.Visible;
        bool known = seen.Pursuit.Visible && (inSight || seen.Senses?.InEarshot == true);
        PursuitPolicy movement = seen.Movement with { AllowAttack = false, TargetObserved = known, SearchLastKnownPosition = seen.MaySearch,
            SearchDistance = _maneuvers.SearchDistance, SearchStep = _maneuvers.SearchStep };

        if (senses.LeavesAlone(seen.Target.DurableId, seen.GameMinute))
        {
            memory.Courage.Step(seen.DeltaSeconds, isSafe: true);
            gates?.Add(new(Policy, "intent", DaggerfallGateOutcome.Chose, "leave-alone", new DaggerfallGateValue("untilMinute", senses.DisengagedUntilMinute),
                new DaggerfallGateValue("minute", seen.GameMinute)));
            return movement with { Maneuver = PursuitState.Idle, TargetObserved = false, SearchLastKnownPosition = false };
        }
        if (memory.FleeingFrom is long fleeing && fleeing != seen.Target.DurableId) memory.FleeingFrom = null;
        if (memory.FleeingFrom is not null && Fleeing(seen, senses, memory, movement, gates) is { } flight) return flight;

        DaggerfallTacticTendencies tendencies = _preset == DaggerfallScoredPreset.Beast ? _tuning.Beast.Tendencies
            : _tendencies(seen.Actor.DurableId) ?? _tuning.Intelligent;

        int allies = Math.Min(3, seen.Allies.Count(ally => System.Numerics.Vector3.Distance(ally.ToVector(), seen.Actor.Position.ToVector()) <= _tuning.Flee.AllyRadius));
        double baseThreshold = _tuning.Flee.Health * Math.Max(0d, 1d - tendencies.Courage - _tuning.Flee.AllyCourage * allies);
        int alliesFell = memory.Courage.Of(WorldsActors.Loss.Fell);
        double lossShift = tendencies.Courage >= 1d ? 0d : AllyFellPenalty * alliesFell;
        double threshold = Math.Clamp(baseThreshold + lossShift, 0d, 1d);

        // Rusty Worlds' Courage owns steady / broken / cornered-standing heart state from the live reasons.
        memory.Courage.Step(seen.DeltaSeconds, isSafe: false);
        WorldsActors.Worth heartWorth = WorldsActors.Worth.Of((float)seen.Health, "health")
            .And(-(float)baseThreshold, "threshold")
            .And(-(float)lossShift, "allies-fell");
        memory.Courage.Look(heartWorth);

        IReadOnlyList<DaggerfallEnemyAttackOption> attacks = _attacks(seen.Actor.DurableId);
        IReadOnlyList<DaggerfallEnemySpellOption> spells = _preset == DaggerfallScoredPreset.Intelligent ? _spells(seen.Actor, seen.Target) : [];
        double magicka = 0d, most = 1d;
        if (spells.Count > 0 && seen.Actor.Stats.TryGetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value), out Track? track))
            (magicka, most) = (track.Current, Math.Max(1d, track.Maximum.Value));

        bool laneWanted = false;
        double meleeReach = 0d;
        string? meleeAttack = null;
        double distance = seen.Pursuit.Distance;
        foreach (DaggerfallEnemyAttackOption attack in attacks)
        {
            double reach = _engagement.EngageReach(attack.Reach, attack.Ranged);
            if (!attack.Ranged)
            {
                meleeReach = reach;
                meleeAttack = attack.Action;
                continue;
            }
            if (attack.Ammunition != 0 && inSight && distance > attack.MinimumDistance && distance < attack.Reach
                && !_lineOfFire(seen.Actor.DurableId, seen.Target.DurableId))
                laneWanted = true;
        }
        if (_preset == DaggerfallScoredPreset.Intelligent)
        {
            foreach (DaggerfallEnemySpellOption spell in spells)
            {
                bool ranged = spell.Target is DaggerfallSpellTarget.SingleTargetAtRange or DaggerfallSpellTarget.AreaAtRange;
                if (ranged && spell.Cost <= magicka && !spell.AlreadyOnTarget && inSight && memory.CastCooldown <= 0f
                    && distance > DaggerfallEnemyMagicModule.MinimumRangedDistance && distance < DaggerfallEnemyMagicModule.MaximumRangedDistance
                    && !seen.LaneClear.Value)
                    laneWanted = true;
            }
        }
        bool beastBlocked = _preset == DaggerfallScoredPreset.Beast && meleeAttack is not null
            && (seen.Actor.Pursuit.State == PursuitState.Blocked
                || inSight && distance > meleeReach && !_lineOfFire(seen.Actor.DurableId, seen.Target.DurableId));

        TacticMoment moment = new(seen, tendencies, inSight, attacks, spells, magicka, most, memory.CastCooldown,
            allies, threshold, memory.Fled, memory.Courage.Is, laneWanted, beastBlocked, meleeReach, meleeAttack);

        (WorldsActors.Chooser<TacticMoment> chooser, TacticChoice[] choices) = ResolveChooser(seen.Actor.DurableId, memory, attacks, spells);
        chooser.Step(seen.DeltaSeconds);
        chooser.Happens();
        chooser.Look(in moment);

        TacticChoice? best = chooser.Chosen as TacticChoice;
        if (gates is not null)
        {
            for (int i = 0; i < choices.Length; i++)
            {
                TacticChoice choice = choices[i];
                WorldsActors.Worth worth = chooser.WorthOf(i);
                bool picked = ReferenceEquals(choice, best);
                gates.Add(new(Policy, choice.Name, picked ? DaggerfallGateOutcome.Chose : DaggerfallGateOutcome.Refused,
                    worth.WhyNot ?? (picked ? "best" : "outscored"),
                    [new("score", worth.Number), .. choice.Considerations(moment)]));
            }
        }
        if (best is null) return movement with { Maneuver = PursuitState.Chase };

        double bestScore = 0d;
        for (int i = 0; i < choices.Length; i++)
            if (ReferenceEquals(choices[i], best)) { bestScore = chooser.WorthOf(i).Number; break; }
        memory.Chosen = new(best.Kind, best.Name, bestScore, null, [])
        {
            Attack = best.Attack,
            Spell = best.Spell,
            Reach = best.Reach,
            Ranged = best.Ranged,
        };
        memory.ChosenGeneration = seen.Generation;
        memory.ChosenStep = seen.Step;
        return best.Kind switch
        {
            DaggerfallTacticOptionKind.Flee => StartFlee(seen, memory, movement, gates),
            DaggerfallTacticOptionKind.Reposition => movement with { Maneuver = PursuitState.Strafe, SpeedMultiplier = .5f,
                StrafeDirection = Reposition(seen, memory) },
            DaggerfallTacticOptionKind.Lunge => movement with { Maneuver = PursuitState.Chase, AllowAttack = inSight,
                SpeedMultiplier = _tuning.Beast.LungeSpeedMultiplier, AttackReach = best.Reach },
            DaggerfallTacticOptionKind.Strike when _preset == DaggerfallScoredPreset.Beast =>
                movement with { Maneuver = PursuitState.Chase, AllowAttack = inSight, AttackReach = best.Reach },
            DaggerfallTacticOptionKind.Strike => Motor(seen, best.Reach, best.Ranged, inSight, known, gates) with { AttackReach = best.Reach },
            // A spell takes the action; the motor only spaces the caster for it, and no blow follows.
            _ => Motor(seen, best.Ranged ? null : DaggerfallEnemyMagicModule.MeleeDistance, best.Ranged, inSight, known, gates) with { AllowAttack = false },
        };
    }

    public DaggerfallEnemyActionChoice Act(DaggerfallEnemyActionObservation seen, List<DaggerfallDecisionGate>? gates)
    {
        DaggerfallEnemyTacticMemory memory = seen.Actor.Actor.Get<DaggerfallEnemyPerceptionMemory>().Tactic;
        if (memory.Chosen is not { } chosen || memory.ChosenGeneration != seen.Generation || memory.ChosenStep != seen.Step)
            return new(null, false);
        if (!seen.ActionOpen)
        {
            gates?.Add(new(Policy, "action", DaggerfallGateOutcome.Refused, "action-taken-this-update"));
            return new(null, false);
        }
        switch (chosen.Kind)
        {
            case DaggerfallTacticOptionKind.Strike or DaggerfallTacticOptionKind.Lunge:
                return new(null, true, chosen.Attack);
            case DaggerfallTacticOptionKind.Spell:
                DaggerfallEnemySpellAttempt? attempt = _aim(seen.Actor, chosen.Spell!, seen.Target);
                if (attempt is null) gates?.Add(new(Policy, "action", DaggerfallGateOutcome.Refused, "no-aim"));
                return new(attempt, false);
            default:
                return new(null, false);
        }
    }

    public void Admitted(ActorState actor, DaggerfallEnemyActionChoice choice, DaggerfallEnemyAdmission admission)
    {
        if (admission == DaggerfallEnemyAdmission.Cast)
            actor.Actor.Get<DaggerfallEnemyPerceptionMemory>().Tactic.CastCooldown = _tuning.CastIntervalSeconds;
    }

    /// <summary>Builds or reuses the actor's Worlds <see cref="WorldsActors.Chooser{T}"/> when its weapon/spell menu changes.</summary>
    private (WorldsActors.Chooser<TacticMoment> Chooser, TacticChoice[] Choices) ResolveChooser(
        long actorId, DaggerfallEnemyTacticMemory memory,
        IReadOnlyList<DaggerfallEnemyAttackOption> attacks, IReadOnlyList<DaggerfallEnemySpellOption> spells)
    {
        string signature = BuildSignature(attacks, spells);
        if (memory.MenuSignature == signature && memory.Chooser is WorldsActors.Chooser<TacticMoment> cached
            && memory.Choices is TacticChoice[] cachedChoices)
            return (cached, cachedChoices);

        TacticChoice[] choices = BuildChoices(attacks, spells);
        WorldsActors.Chooser<TacticMoment> chooser;
        if (memory.Chooser is WorldsActors.Chooser<TacticMoment> existing)
        {
            existing.List = choices;
            chooser = existing;
        }
        else
        {
            uint seed = unchecked((uint)_random.DrawKeyed(new KeyedRngRequest(DaggerfallRandomKey.Seed, "daggerfall.enemy-tactic",
                $"actor:{actorId}:dice", 1, int.MaxValue)).Value);
            chooser = new(choices, _chooserValues, new WorldsActors.Dice(seed));
        }
        memory.MenuSignature = signature;
        memory.Chooser = chooser;
        memory.Choices = choices;
        return (chooser, choices);
    }

    private string BuildSignature(IReadOnlyList<DaggerfallEnemyAttackOption> attacks, IReadOnlyList<DaggerfallEnemySpellOption> spells)
    {
        System.Text.StringBuilder sb = new();
        sb.Append((int)_preset);
        for (int i = 0; i < attacks.Count; i++)
            sb.Append('|').Append(attacks[i].Action).Append(':').Append(attacks[i].Ranged ? 'R' : 'M').Append(':').Append(attacks[i].Reach);
        for (int i = 0; i < spells.Count; i++)
            sb.Append(';').Append(spells[i].SpellKey).Append(':').Append((int)spells[i].Target);
        return sb.ToString();
    }

    private TacticChoice[] BuildChoices(IReadOnlyList<DaggerfallEnemyAttackOption> attacks, IReadOnlyList<DaggerfallEnemySpellOption> spells)
    {
        DaggerfallEnemyTacticWeights weights = _tuning.Weights;
        List<TacticChoice> list = [];
        bool hasMelee = false;
        double meleeReach = 0d;
        string? meleeAttack = null;

        for (int index = 0; index < attacks.Count; index++)
        {
            int attackIndex = index;
            DaggerfallEnemyAttackOption template = attacks[attackIndex];
            double reach = _engagement.EngageReach(template.Reach, template.Ranged);
            if (template.Ranged)
            {
                list.Add(new($"strike:{template.Action}", DaggerfallTacticOptionKind.Strike,
                    (in TacticMoment m) =>
                    {
                        DaggerfallEnemyAttackOption attack = m.Attacks[attackIndex];
                        double distance = m.Seen.Pursuit.Distance;
                        if (attack.Ammunition == 0) return WorldsActors.Worth.Cannot("no-arrows");
                        if (!m.InSight) return WorldsActors.Worth.Cannot("not-in-sight");
                        if (distance <= attack.MinimumDistance) return WorldsActors.Worth.Cannot("too-close");
                        if (distance >= attack.Reach) return WorldsActors.Worth.Cannot("too-far");
                        if (!_lineOfFire(m.Seen.Actor.DurableId, m.Seen.Target.DurableId)) return WorldsActors.Worth.Cannot("lane-blocked");
                        double resources = attack.Ammunition is int arrows ? arrows / (arrows + 1d) : 1d;
                        double finisher = weights.Finisher * (1d - m.Seen.TargetHealth);
                        return WorldsActors.Worth.Of((float)(weights.Bow * (.5d + .5d * resources)), "bow")
                            .And((float)finisher, "finisher");
                    },
                    m =>
                    {
                        DaggerfallEnemyAttackOption attack = m.Attacks[attackIndex];
                        return [new("distance", m.Seen.Pursuit.Distance), new("reach", attack.Reach), new("minimum", attack.MinimumDistance),
                            new("ammunition", attack.Ammunition ?? -1), new("targetHealth", m.Seen.TargetHealth)];
                    },
                    Attack: template.Action, Reach: reach, Ranged: true));
            }
            else
            {
                hasMelee = true;
                meleeReach = reach;
                meleeAttack = template.Action;
                list.Add(new($"strike:{template.Action}", DaggerfallTacticOptionKind.Strike,
                    (in TacticMoment m) =>
                    {
                        bool inReach = m.Seen.Pursuit.Distance <= reach;
                        double finisher = weights.Finisher * (1d - m.Seen.TargetHealth);
                        return WorldsActors.Worth.Of((float)(weights.Melee * (inReach ? 1d : weights.Closing)), inReach ? "in-reach" : "closing")
                            .And((float)finisher, "finisher");
                    },
                    m => [new("distance", m.Seen.Pursuit.Distance), new("reach", reach), new("inReach", m.Seen.Pursuit.Distance <= reach ? 1 : 0),
                        new("targetHealth", m.Seen.TargetHealth)],
                    Attack: template.Action, Reach: reach));
            }
        }

        if (_preset == DaggerfallScoredPreset.Intelligent)
        {
            for (int index = 0; index < spells.Count; index++)
            {
                int spellIndex = index;
                DaggerfallEnemySpellOption template = spells[spellIndex];
                bool ranged = template.Target is DaggerfallSpellTarget.SingleTargetAtRange or DaggerfallSpellTarget.AreaAtRange;
                list.Add(new($"spell:{template.SpellKey}", DaggerfallTacticOptionKind.Spell,
                    (in TacticMoment m) =>
                    {
                        DaggerfallEnemySpellOption spell = m.Spells[spellIndex];
                        double distance = m.Seen.Pursuit.Distance;
                        if (spell.Cost > m.Magicka) return WorldsActors.Worth.Cannot("magicka");
                        if (spell.AlreadyOnTarget) return WorldsActors.Worth.Cannot("already-on-target");
                        if (!m.InSight) return WorldsActors.Worth.Cannot("not-in-sight");
                        if (m.CastCooldown > 0f) return WorldsActors.Worth.Cannot("cast-interval");
                        if (ranged)
                        {
                            if (distance <= DaggerfallEnemyMagicModule.MinimumRangedDistance) return WorldsActors.Worth.Cannot("too-close");
                            if (distance >= DaggerfallEnemyMagicModule.MaximumRangedDistance) return WorldsActors.Worth.Cannot("too-far");
                            if (!m.Seen.LaneClear.Value) return WorldsActors.Worth.Cannot("lane-blocked");
                        }
                        else if (spell.Target is not DaggerfallSpellTarget.CasterOnly && distance > DaggerfallEnemyMagicModule.MeleeDistance)
                            return WorldsActors.Worth.Cannot("out-of-touch");

                        double left = Math.Max(0d, m.Magicka - spell.Cost) / m.MostMagicka;
                        double baseWorth = weights.Spell * (.5d + .5d * left) * (spell.Target is DaggerfallSpellTarget.CasterOnly ? .75d : 1d);
                        double finisher = spell.Target is DaggerfallSpellTarget.CasterOnly ? 0d : weights.Finisher * (1d - m.Seen.TargetHealth);
                        return WorldsActors.Worth.Of((float)baseWorth, "spell").And((float)finisher, "finisher");
                    },
                    m =>
                    {
                        DaggerfallEnemySpellOption spell = m.Spells[spellIndex];
                        double left = Math.Max(0d, m.Magicka - spell.Cost) / m.MostMagicka;
                        return [new("distance", m.Seen.Pursuit.Distance), new("cost", spell.Cost), new("magicka", m.Magicka),
                            new("left", left), new("targetHealth", m.Seen.TargetHealth)];
                    },
                    Spell: template.SpellKey, Ranged: ranged));
            }
            list.Add(new("reposition", DaggerfallTacticOptionKind.Reposition,
                (in TacticMoment m) => m.LaneWanted
                    ? WorldsActors.Worth.Of((float)(weights.Reposition * m.Tendencies.Discipline), "discipline")
                    : WorldsActors.Worth.Cannot("lane-not-wanted"),
                m => [new("discipline", m.Tendencies.Discipline)]));
        }
        else if (hasMelee)
        {
            list.Add(new("lunge", DaggerfallTacticOptionKind.Lunge,
                (in TacticMoment m) =>
                {
                    double distance = m.Seen.Pursuit.Distance;
                    bool gap = m.Seen.Motor.TargetParalyzed || m.Seen.Motor.TargetBackTurned || m.Seen.Motor.TargetBowOrSheathed;
                    if (!m.InSight) return WorldsActors.Worth.Cannot("not-in-sight");
                    if (distance <= m.MeleeReach) return WorldsActors.Worth.Cannot("in-reach");
                    if (distance > _tuning.Beast.LungeDistance) return WorldsActors.Worth.Cannot("too-far");
                    if (!gap) return WorldsActors.Worth.Cannot("no-gap");
                    double finisher = weights.Finisher * (1d - m.Seen.TargetHealth);
                    return WorldsActors.Worth.Of((float)weights.Melee, "lunge").And((float)finisher, "finisher");
                },
                m =>
                {
                    bool gap = m.Seen.Motor.TargetParalyzed || m.Seen.Motor.TargetBackTurned || m.Seen.Motor.TargetBowOrSheathed;
                    return [new("distance", m.Seen.Pursuit.Distance), new("lungeDistance", _tuning.Beast.LungeDistance), new("gap", gap ? 1 : 0)];
                },
                Attack: meleeAttack, Reach: meleeReach));

            list.Add(new("circle", DaggerfallTacticOptionKind.Reposition,
                (in TacticMoment m) => m.BeastBlocked
                    ? WorldsActors.Worth.Of((float)weights.Reposition, "blocked")
                    : WorldsActors.Worth.Cannot("not-blocked"),
                m => [new("blocked", m.BeastBlocked ? 1 : 0)]));
        }

        list.Add(new("flee", DaggerfallTacticOptionKind.Flee,
            (in TacticMoment m) =>
            {
                if (m.Heart != WorldsActors.Heart.Broken || m.FleeThreshold <= 0d)
                    return WorldsActors.Worth.Cannot("steady");
                double worth = weights.Flee * (1d + (m.FleeThreshold - m.Seen.Health) / m.FleeThreshold) * Math.Pow(.5d, m.Fled);
                return WorldsActors.Worth.Of((float)worth, "broken-heart");
            },
            m => [new("health", m.Seen.Health), new("threshold", m.FleeThreshold), new("courage", m.Tendencies.Courage),
                new("allies", m.Allies), new("fled", m.Fled)]));

        return [.. list];
    }

    /// <summary>Starts a flee from the target: the first navigated destination straight away from it, held for the tuned time.</summary>
    private PursuitPolicy StartFlee(DaggerfallEnemyMoveObservation seen, DaggerfallEnemyTacticMemory memory, PursuitPolicy movement,
        List<DaggerfallDecisionGate>? gates)
    {
        memory.FleeingFrom = seen.Target.DurableId;
        memory.FleeAttempt = 0;
        memory.FleeSecondsLeft = _tuning.Flee.Seconds;
        memory.FleeStarted = false;
        memory.FleeDestination = WorldPoint.From(Worlds.Fleeing.Refuge(seen.Actor.Position.ToVector(), seen.Target.Position.ToVector(), _tuning.Flee.Distance, 0));
        return FleeTo(memory, movement, seen, gates);
    }

    /// <summary>
    /// A flee under way: on to its destination, turned aside after a step the Engine could not walk, and done on arriving
    /// or when its time runs out, when the actor leaves the target alone for a while. Out of directions it is cornered,
    /// stands its ground (<see cref="WorldsActors.Courage.Stands"/>) and fights (null: the options decide).
    /// </summary>
    private PursuitPolicy? Fleeing(DaggerfallEnemyMoveObservation seen, DaggerfallEnemyPerceptionMemory senses, DaggerfallEnemyTacticMemory memory,
        PursuitPolicy movement, List<DaggerfallDecisionGate>? gates)
    {
        memory.FleeSecondsLeft -= seen.DeltaSeconds;
        if (memory.FleeStarted && seen.Actor.Pursuit.NavigationFailures > 0 && ++memory.FleeAttempt < Worlds.Fleeing.Ways)
            memory.FleeDestination = WorldPoint.From(Worlds.Fleeing.Refuge(seen.Actor.Position.ToVector(), seen.Target.Position.ToVector(), _tuning.Flee.Distance, memory.FleeAttempt));
        memory.FleeStarted = true;
        if (memory.FleeAttempt >= Worlds.Fleeing.Ways)
        {
            memory.FleeingFrom = null;
            memory.Fled++;
            memory.Courage.Stands();
            gates?.Add(new(Policy, "intent", DaggerfallGateOutcome.Refused, "flee:cornered", new DaggerfallGateValue("attempts", memory.FleeAttempt)));
            return null;
        }
        System.Numerics.Vector3 remaining = memory.FleeDestination.ToVector() - seen.Actor.Position.ToVector();
        remaining.Y = 0f;
        if (remaining.Length() <= _tuning.Flee.Arrival || memory.FleeSecondsLeft <= 0f)
        {
            memory.FleeingFrom = null;
            memory.Fled++;
            senses.DisengagedFrom = seen.Target.DurableId;
            senses.DisengagedUntilMinute = seen.GameMinute + _tuning.Flee.DisengageMinutes;
            gates?.Add(new(Policy, "intent", DaggerfallGateOutcome.Passed, remaining.Length() <= _tuning.Flee.Arrival ? "flee:arrived" : "flee:time",
                new DaggerfallGateValue("untilMinute", senses.DisengagedUntilMinute)));
            return movement with { Maneuver = PursuitState.Idle, TargetObserved = false, SearchLastKnownPosition = false };
        }
        return FleeTo(memory, movement, seen, gates);
    }

    private PursuitPolicy FleeTo(DaggerfallEnemyTacticMemory memory, PursuitPolicy movement, DaggerfallEnemyMoveObservation seen, List<DaggerfallDecisionGate>? gates)
    {
        System.Numerics.Vector3 remaining = memory.FleeDestination.ToVector() - seen.Actor.Position.ToVector();
        remaining.Y = 0f;
        gates?.Add(new(Policy, "intent", DaggerfallGateOutcome.Chose, "flee", new DaggerfallGateValue("remaining", remaining.Length()),
            new DaggerfallGateValue("secondsLeft", memory.FleeSecondsLeft), new DaggerfallGateValue("attempt", memory.FleeAttempt)));
        return movement with { Maneuver = PursuitState.Flee, Destination = memory.FleeDestination, SpeedMultiplier = _tuning.Flee.SpeedMultiplier,
            SearchLastKnownPosition = false };
    }

    /// <summary>Which way it moves around its target for a lane: the way it went, turned back after a step it could not walk.</summary>
    private static int Reposition(DaggerfallEnemyMoveObservation seen, DaggerfallEnemyTacticMemory memory)
    {
        if (seen.Actor.Pursuit.NavigationFailures > 0) memory.RepositionDirection = -memory.RepositionDirection;
        return memory.RepositionDirection;
    }

    /// <summary>The donor's EnemyMotor spacing for an attack at <paramref name="reach"/> (holding its band for a shot or ranged spell).</summary>
    private PursuitPolicy Motor(DaggerfallEnemyMoveObservation seen, double? reach, bool ranged, bool inSight, bool known, List<DaggerfallDecisionGate>? gates)
    {
        DaggerfallEnemyMotorMemory memory = seen.Actor.Actor.Get<DaggerfallEnemyPerceptionMemory>().Motor;
        long actor = seen.Actor.DurableId, target = seen.Target.DurableId;
        return DaggerfallEnemyMotorPolicy.Select(memory, seen.Movement, _maneuvers, seen.Motor, seen.Pursuit with { Reach = reach }, ranged, inSight, known,
            seen.MaySearch, seen.DeltaSeconds,
            (key, min, max) => checked((int)_random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.enemy-motor",
                $"actor:{actor}:target:{target}:generation:{seen.Generation}:step:{seen.Step}:decision:{memory.Decision}:{key}", min, max)).Value),
            gates);
    }
}
