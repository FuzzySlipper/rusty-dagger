using Rusty.Engine;
using Rusty.Engine.Entities;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The harm a quest's foes do the player when the quest names a curse for them: none, and instead, at the tuned chance,
/// that disease, past the immunity a level-one character has to a caught one; its saving throw still applies. A player
/// already under the curse is not cursed again by it, so the curses never pile up. The Curse of Daggerfall's spectres
/// carry Caliron's Curse this way, so a new character in Daggerfall's streets at night is cursed rather than killed.
/// Patch: "something to deal with not get insta crushed." Melee and spells alike reach the player through application,
/// which the player carries this contribution for.
/// </summary>
/// <param name="player">The player's durable actor id.</param>
/// <param name="seconds">The game clock, which keys each hit's draw.</param>
/// <param name="chance">The percent chance a cursing foe's hit lays its curse.</param>
internal sealed class DaggerfallQuestFoeCurses(DaggerfallQuestInstances quests, DaggerfallDefinitions definitions,
    DaggerfallDiseases diseases, IRandomService random, long player, Func<double> seconds, int chance) : ICombatContribution
{
    internal const string RandomScope = "daggerfall.quest-foe-curse.v1";

    // Every quest's curse is resolved here, at composition, so a hit never meets a name the game does not know.
    private readonly IReadOnlyDictionary<string, DaggerfallClassicDisease> _curses = definitions.QuestSources.Quests.Values
        .Where(quest => quest.FoeCurse is not null)
        .ToDictionary(quest => quest.SourceFile, quest => DaggerfallQuestDiseases.Named(definitions, quest.FoeCurse!)
            ?? throw new NotSupportedException($"Quest '{quest.SourceFile}' gives its foes the curse '{quest.FoeCurse}', which has no admitted disease identity."),
            StringComparer.Ordinal);

    public void Applying(ApplyHitEvent hit)
    {
        if (hit.Mode != HealthApplicationMode.Damage || hit.Damage <= 0) return;
        if (!hit.Participants.Target.TryGet<DurableEntityIdentity>(out DurableEntityIdentity? target)
            || checked((long)target.Identity.Value) != player) return;
        if (!hit.Participants.Source.TryGet<DurableEntityIdentity>(out DurableEntityIdentity? source)) return;
        long foe = checked((long)source.Identity.Value);
        if (foe == player || quests.FoeQuestSource(foe) is not string quest || !_curses.TryGetValue(quest, out DaggerfallClassicDisease curse)) return;
        hit.Damage = 0;
        if (diseases.Afflicted(curse)) return;
        string key = $"{quest}:{foe}:{seconds().ToString("R", System.Globalization.CultureInfo.InvariantCulture)}";
        if (random.DrawKeyed(new KeyedRngRequest(DaggerfallRandomKey.Seed, RandomScope, key, 1, 100)).Value > chance) return;
        diseases.Inflict(new($"quest-foe-curse:{key}", quest, foe, player, [curse], SparesNewcomers: false));
    }
}
