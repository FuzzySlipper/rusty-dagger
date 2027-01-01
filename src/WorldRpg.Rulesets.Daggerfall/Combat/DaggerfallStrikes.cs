using System.Numerics;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Facts;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>
/// What a player's blow does to the body it lands on, backed by Rusty Worlds <see cref="HitSteps{TOf}"/>,
/// <see cref="Doing"/> and <see cref="ReelValues"/>: the reaction its force earns against the target's weight,
/// and the fact that gives the blow its weight on screen. A stagger, a fall or a shove ends what the target was doing,
/// a blow of its own on the way included.
/// </summary>
/// <param name="interrupt">Drops the blow an actor has on its way, under the generation that admitted it.</param>
internal sealed class DaggerfallStrikes(DaggerfallStrikeTuning tuning, ActorsState actors, ActorReactions reactions,
    DaggerfallActorActivities activities, Func<WorldPoint?> playerPosition, Func<long, int?> weightOf, Func<long, ActorNavigationMode> modeOf,
    Action<long, ulong> interrupt)
{
    private readonly Dictionary<long, Doing> _doings = [];
    private readonly HitSteps<DaggerfallStrikeReaction> _steps = new()
    {
        Push = (ref Impact<DaggerfallStrikeReaction> hit) =>
        {
            hit.Does = hit.Of.Level switch
            {
                DaggerfallStrikeLevel.Knockdown => HitDoes.Fall,
                DaggerfallStrikeLevel.Stagger => HitDoes.Stagger,
                DaggerfallStrikeLevel.Flinch => HitDoes.Flinch,
                _ => HitDoes.Nothing,
            };
        },
    };

    /// <summary>The Rusty Worlds <see cref="Doing"/> state for <paramref name="actor"/>, if struck.</summary>
    internal Doing? DoingOf(long actor) => _doings.TryGetValue(actor, out Doing? doing) ? doing : null;

    internal void Land(AttackRequest request, long target, string attack, FactBuffer<IProductFact> facts)
    {
        DaggerfallStrikeReaction reaction = default;
        if (actors.TryGet(target, out ActorState victim) && !victim.IsDefeated)
        {
            int strength = actors.Player.Stats.GetStat(StatId.Parse(DaggerfallMechanicsIds.Strength.Value)).ValueInt;
            int? rawWeight = weightOf(target);
            reaction = tuning.React(attack, strength, rawWeight);

            if (reaction != default)
            {
                Vector3 away = Away(victim);
                Doing doing = GetDoing(target);
                ReelValues reels = ReelsFor(rawWeight);
                Impact<DaggerfallStrikeReaction> impact = new()
                {
                    Of = reaction,
                    Harm = 1d,
                    Way = away,
                    Push = (float)reaction.Push,
                    Heavy = DaggerfallStrikeTuning.Heavy(attack),
                };
                _steps.Meets(ref impact, doing, reels);
                doing.Takes(impact, reels);
                _ = doing.Goes();
            }

            if (reaction.Push > 0d || reaction.HoldSeconds > 0d)
            {
                reactions.Begin(target, Away(victim) * (float)reaction.Push, reaction.HoldSeconds, (float)tuning.PushDeceleration, modeOf(target));
                interrupt(target, request.Generation);
                activities.Hold(target, reaction.HoldSeconds);
            }
        }
        facts.Append(new ActorStruckFact(target, reaction, attack, request.Generation, request.SimulationStep));
    }

    private Doing GetDoing(long target)
    {
        if (!_doings.TryGetValue(target, out Doing? doing))
            _doings[target] = doing = new Doing();
        return doing;
    }

    private ReelValues ReelsFor(int? rawWeight)
    {
        float mass = MathF.Max(rawWeight ?? tuning.DefaultWeight, tuning.MinimumWeight) / MathF.Max(1f, tuning.DefaultWeight);
        return new ReelValues
        {
            Weight = mass,
            Lightest = tuning.MinimumWeight / MathF.Max(1f, tuning.DefaultWeight),
            Staggers = (float)tuning.StaggerSeconds,
            Lies = (float)tuning.KnockdownSeconds,
        };
    }

    private Vector3 Away(ActorState victim)
    {
        if (playerPosition() is not WorldPoint player) return Vector3.Zero;
        Vector3 away = victim.Pose.Position.ToVector() - player.ToVector();
        away.Y = 0f;
        return away.LengthSquared() > 1e-6f ? Vector3.Normalize(away) : Vector3.Zero;
    }
}
