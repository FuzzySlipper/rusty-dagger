using Rusty.Engine.Debugging;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The developer's quest start: the named compiled quest offered as the nearest questgiver's work and accepted, through
/// the same offer and answer as their dialogue, answering the places it chose so they can be travelled to (rusty-dagger #11345).
/// </summary>
internal sealed class DaggerfallDeveloperQuests(DaggerfallQuestWork work, DaggerfallQuestInstances quests, DaggerfallNpcRegistry npcs, ActorsState actors, PlayerControlState player)
    : IDeveloperQuestCommands
{
    public DebugCommandResult Start(string name)
    {
        if (player.Position?.ToVector() is not { } at) return DaggerfallDeveloperReplies.Refused("The player is not in the world.");
        DaggerfallNpc? giver = npcs.All
            .Where(npc => npc.Presence == DaggerfallNpcPresence.Active && actors.TryGet(npc.DurableId, out _))
            .OrderBy(npc => { actors.TryGet(npc.DurableId, out ActorState actor); return System.Numerics.Vector3.Distance(actor.Position.ToVector(), at); })
            .FirstOrDefault(npc => work.OffersWork(npc.DurableId));
        if (giver is null) return DaggerfallDeveloperReplies.Refused("No one here offers work now.");
        (string? identity, string text) = work.OfferNamed(giver.DurableId, name);
        if (identity is null) return DaggerfallDeveloperReplies.Refused(text);
        string answer = work.Answer(identity, accept: true);
        return DaggerfallDeveloperReplies.Json(w =>
        {
            w.WriteStartObject();
            w.WriteString("quest", identity);
            w.WriteNumber("giver", giver.DurableId);
            w.WriteString("offer", text);
            w.WriteString("answer", answer);
            w.WriteStartArray("places");
            if (quests.TryGet(identity, out DaggerfallQuestInstanceSave? started))
                foreach (DaggerfallQuestResourceState place in started!.Resources.Where(r => r.Binding.Kind == DaggerfallQuestResourceBindingKind.Place))
                {
                    w.WriteStartObject();
                    w.WriteString("symbol", place.Symbol);
                    w.WriteString("site", string.Join(",", place.Binding.Places.Select(site => $"{site.Region}/{site.Index}")));
                    if (place.Binding.Building is { } building) w.WriteString("building", $"{building.BlockX}/{building.BlockY}/{building.Index}");
                    w.WriteEndObject();
                }
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }
}
