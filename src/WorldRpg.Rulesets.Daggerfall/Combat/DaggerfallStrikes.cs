using System.Numerics;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Facts;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>
/// What a player's blow does to the body it lands on: the reaction its force earns against the target's weight, and
/// the fact that gives the blow its weight on screen. A stagger, a fall or a shove ends what the target was doing,
/// a blow of its own on the way included. Its flinch lasts the hold, which a sprite shows by playing its hurt frames
/// again while it slides; it has no fallen pose of its own.
/// </summary>
/// <param name="interrupt">Drops the blow an actor has on its way, under the generation that admitted it.</param>
internal sealed class DaggerfallStrikes(DaggerfallStrikeTuning tuning, ActorsState actors, ActorReactions reactions,
    DaggerfallActorActivities activities, Func<WorldPoint?> playerPosition, Func<long, int?> weightOf, Func<long, ActorNavigationMode> modeOf,
    Action<long, ulong> interrupt)
{
    internal void Land(AttackRequest request, long target, string attack, FactBuffer<IProductFact> facts)
    {
        DaggerfallStrikeReaction reaction = default;
        if (actors.TryGet(target, out ActorState victim) && !victim.IsDefeated)
        {
            int strength = actors.Player.Stats.GetStat(StatId.Parse(DaggerfallMechanicsIds.Strength.Value)).ValueInt;
            reaction = tuning.React(attack, strength, weightOf(target));
            if (reaction.Push > 0d || reaction.HoldSeconds > 0d)
            {
                reactions.Begin(target, Away(victim) * (float)reaction.Push, reaction.HoldSeconds, (float)tuning.PushDeceleration, modeOf(target));
                interrupt(target, request.Generation);
                activities.Hold(target, reaction.HoldSeconds);
            }
        }
        facts.Append(new ActorStruckFact(target, reaction, attack, request.Generation, request.SimulationStep));
    }

    private Vector3 Away(ActorState victim)
    {
        if (playerPosition() is not WorldPoint player) return Vector3.Zero;
        Vector3 away = victim.Pose.Position.ToVector() - player.ToVector();
        away.Y = 0f;
        return away.LengthSquared() > 1e-6f ? Vector3.Normalize(away) : Vector3.Zero;
    }
}
