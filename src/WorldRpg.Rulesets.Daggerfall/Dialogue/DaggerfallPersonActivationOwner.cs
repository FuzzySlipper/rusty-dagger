using WorldRpg.Kit.Actors;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// What using a person does: a click on a quest's person goes to the quest, use on a guard handling the player's case
/// surrenders, a crouched use on someone who can be robbed is a pickpocket attempt, and otherwise use talks. People are
/// the dialogue's targets, the quests' bound people, the guards handling the case and, crouched, actors that can be robbed.
/// </summary>
/// <param name="spokenTo">Told of a person who answers the player, in a conversation, a passing word or a quest's click.</param>
/// <param name="name">What the prompt calls a person the dialogue does not name (a guard, a creature that can be robbed).</param>
internal sealed class DaggerfallPersonActivationOwner(DaggerfallDialogueService dialogue, ActorsState actors,
    Func<long, bool> eligible, Func<long, DaggerfallActivationOutcome> pickpocket,
    Func<long, bool> lawGuard, Func<long, DaggerfallActivationOutcome> surrender, Func<long, bool> questActor, Func<long, bool> questClick,
    Func<long, double?> sightHeight, Action<long> spokenTo, Func<long, string> name) : IDaggerfallNpcActivationOwner
{
    public IEnumerable<DaggerfallActivationTarget> NpcTargets() => NpcTargets(covert: false);
    public IEnumerable<DaggerfallActivationTarget> NpcTargets(bool covert) => People(covert).Select(Sighted);
    // A person stands where their position is; they are sighted at the middle of their body.
    private DaggerfallActivationTarget Sighted(DaggerfallActivationTarget person) =>
        person with { SightHeight = sightHeight(checked((long)person.Identity.Value)) };
    private IEnumerable<DaggerfallActivationTarget> People(bool covert)
    {
        HashSet<long> included = [];
        foreach (var person in dialogue.NpcTargets()) { included.Add(checked((long)person.Identity.Value)); yield return person; }
        foreach (var person in dialogue.QuestNpcTargets(questActor))
            if (included.Add(checked((long)person.Identity.Value))) yield return person;
        foreach (var actor in actors.All.Where(actor => !actor.IsDefeated && actor.DurableId != DaggerfallActorIdentity.PlayerEntityId
            && (questActor(actor.DurableId) || lawGuard(actor.DurableId) || covert && eligible(actor.DurableId))
            && included.Add(actor.DurableId)))
            yield return Target(actor);
    }
    private DaggerfallActivationTarget Target(ActorState actor) =>
        new(DaggerfallActivationTargetKind.Npc, ActorsState.Identity(actor.DurableId), actor.Actor.Entity,
            checked((ulong)actor.DurableId), actor.Position, 1, Label: name(actor.DurableId), ReachDistance: 3.2);

    public DaggerfallUsePrompt PromptAction(DaggerfallActivationSelection selection)
    {
        long id = checked((long)selection.Target.Identity.Value);
        return new(lawGuard(id) ? "Surrender to" : selection.Covert && eligible(id) ? "Pickpocket" : "Talk to");
    }

    public DaggerfallActivationOutcome ActivateNpc(DaggerfallActivationSelection selection)
    {
        long id = checked((long)selection.Target.Identity.Value);
        if (!(actors.TryGet(id, out var actor) && !actor.IsDefeated && actor.Actor.Entity == selection.Target.Entity)
            && !dialogue.IsCurrentNpcSelection(selection))
            return new(false, "That person is no longer available here.");
        if (questClick(id))
        {
            spokenTo(id);
            return new(true, "You address them.");
        }
        if (lawGuard(id)) return surrender(id);
        if (selection.Covert && eligible(id)) return pickpocket(id);
        DaggerfallActivationOutcome answered = dialogue.ActivateNpc(selection);
        if (answered.Applied) spokenTo(id);
        return answered;
    }
}
