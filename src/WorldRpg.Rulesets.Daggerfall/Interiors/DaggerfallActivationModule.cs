using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Interaction;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Targeting;
using WorldRpg.Kit.World;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Interaction;

/// <summary>The named Daggerfall owner selected by an activation query.</summary>
/// <remarks>
/// These are deliberately concrete rather than a string command registry. Door/container/NPC/item
/// policy joins this switch when its real owner lands; an unavailable owner reports that fact and
/// never pretends an action succeeded.
/// </remarks>
internal enum DaggerfallActivationTargetKind { Door, Portal, Container, Npc, Item, Corpse, NoticeBoard }

/// <summary>One live Daggerfall target contributed by its owning domain.</summary>
internal readonly record struct DaggerfallActivationTarget(
    DaggerfallActivationTargetKind Kind,
    DurableIdentityReference Identity,
    EntityId Entity,
    ulong QueryIdentity,
    WorldPoint Position,
    int Precedence,
    string? Label = null,
    double? ReachDistance = null,
    Vector3? SurfaceNormal = null,
    double? SightHeight = null)
{
    internal InteractionTargetCandidate ToKitCandidate() => new(Entity, Identity, QueryIdentity, Position, Precedence,
        Label ?? Kind.ToString(), ReachDistance, SurfaceNormal, SightHeight);
}

/// <summary>
/// Where use reaches from, and how far across the ground. A target that only reports its position (a door) cannot be
/// selected beyond it, so an owner with many targets costly to describe (a city's doors) may leave those out.
/// </summary>
internal readonly record struct DaggerfallActivationReach(WorldPoint From, double Distance);

/// <summary>
/// What use would do to a target, as the HUD's prompt words it: the verb, and a line that says more about the target
/// (a lock's difficulty, a shop's hours) where its owner has one.
/// </summary>
internal sealed record DaggerfallUsePrompt(string Action, string? Detail = null);

/// <summary>The verbs the HUD's prompt promises: what use does to a target, worded by activation.</summary>
internal static class DaggerfallActivationPrompt
{
    /// <summary>
    /// What use does to a target of this kind, as the prompt's verb, where the kind alone decides it. A crouched use
    /// does the ordinary thing to everything but a person and a lock, whose owners word it
    /// (<see cref="IDaggerfallDoorActivationOwner.PromptAction"/>, <see cref="IDaggerfallNpcActivationOwner.PromptAction"/>);
    /// this is their fallback.
    /// </summary>
    internal static string Action(DaggerfallActivationTargetKind kind) => kind switch
    {
        DaggerfallActivationTargetKind.Npc => "Talk to",
        DaggerfallActivationTargetKind.Door => "Open",
        DaggerfallActivationTargetKind.Portal => "Go through",
        DaggerfallActivationTargetKind.Corpse => "Search",
        DaggerfallActivationTargetKind.Item => "Take",
        DaggerfallActivationTargetKind.NoticeBoard => "Read",
        _ => "Open",
    };
}

/// <summary>
/// The target one Engine perception query selected, and whether the player used it crouched: a crouched use picks a
/// locked lock or a person's pocket, where plain use only reports the lock or talks.
/// </summary>
internal sealed record DaggerfallActivationSelection(bool Covert, DaggerfallActivationTarget Target);

/// <summary>Completed or explicitly refused work from the one owner for a selected target kind.</summary>
internal sealed record DaggerfallActivationOutcome(bool Applied, string Message);

// These are deliberately named contracts, rather than registrations in a generic command bus.
// A domain can contribute only the target type it owns and receives only its own activation call.
internal interface IDaggerfallDoorActivationOwner
{
    /// <summary>The resident doors as targets; with <paramref name="reach"/>, only those it could select.</summary>
    IEnumerable<DaggerfallActivationTarget> DoorTargets(DaggerfallActivationReach? reach = null);
    DaggerfallActivationOutcome ActivateDoor(DaggerfallActivationSelection selection);
    /// <summary>
    /// What activating this door would do now, from its own state (open or shut, locked, a building's
    /// entrance), for the HUD's prompt; null when use would do nothing. It changes nothing.
    /// </summary>
    DaggerfallUsePrompt? PromptAction(DaggerfallActivationSelection selection) => new(DaggerfallActivationPrompt.Action(DaggerfallActivationTargetKind.Door));
}

internal interface IDaggerfallPortalActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> PortalTargets();
    DaggerfallActivationOutcome ActivatePortal(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallContainerActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> ContainerTargets();
    DaggerfallActivationOutcome ActivateContainer(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallNpcActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> NpcTargets();
    /// <summary>The people use can reach; a crouched use also reaches those it could rob.</summary>
    IEnumerable<DaggerfallActivationTarget> NpcTargets(bool covert) => NpcTargets();
    DaggerfallActivationOutcome ActivateNpc(DaggerfallActivationSelection selection);
    /// <summary>What activating this person would do (talk, surrender, pickpocket), for the HUD's prompt. It changes nothing.</summary>
    DaggerfallUsePrompt? PromptAction(DaggerfallActivationSelection selection) => new(DaggerfallActivationPrompt.Action(DaggerfallActivationTargetKind.Npc));
}

internal interface IDaggerfallItemActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> ItemTargets();
    DaggerfallActivationOutcome ActivateItem(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallCorpseActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> CorpseTargets();
    DaggerfallActivationOutcome ActivateCorpse(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallNoticeBoardActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> NoticeBoardTargets();
    DaggerfallActivationOutcome ActivateNoticeBoard(DaggerfallActivationSelection selection);
}

/// <summary>Explicitly composed activation owners. A missing owner contributes no target and cannot report success.</summary>
internal sealed class DaggerfallActivationContributions(
    IDaggerfallCorpseActivationOwner corpse,
    IDaggerfallDoorActivationOwner? door = null,
    IDaggerfallPortalActivationOwner? portal = null,
    IDaggerfallContainerActivationOwner? container = null,
    IDaggerfallNpcActivationOwner? npc = null,
    IDaggerfallItemActivationOwner? item = null,
    IDaggerfallNoticeBoardActivationOwner? noticeBoard = null)
{
    private readonly IDaggerfallCorpseActivationOwner _corpse = corpse ?? throw new ArgumentNullException(nameof(corpse));
    private readonly IDaggerfallDoorActivationOwner? _door = door;
    private readonly IDaggerfallPortalActivationOwner? _portal = portal;
    private readonly IDaggerfallContainerActivationOwner? _container = container;
    private readonly IDaggerfallNpcActivationOwner? _npc = npc;
    private readonly IDaggerfallItemActivationOwner? _item = item;
    private readonly IDaggerfallNoticeBoardActivationOwner? _noticeBoard = noticeBoard;

    /// <summary>Every owner's targets; with <paramref name="reach"/>, an owner may leave out targets it could not select.</summary>
    internal IEnumerable<DaggerfallActivationTarget> Targets(bool covert = false, DaggerfallActivationReach? reach = null)
    {
        foreach (DaggerfallActivationTarget target in _corpse.CorpseTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Corpse);
        if (_door is not null) foreach (DaggerfallActivationTarget target in _door.DoorTargets(reach)) yield return RequireKind(target, DaggerfallActivationTargetKind.Door);
        if (_portal is not null) foreach (DaggerfallActivationTarget target in _portal.PortalTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Portal);
        if (_container is not null) foreach (DaggerfallActivationTarget target in _container.ContainerTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Container);
        if (_npc is not null) foreach (DaggerfallActivationTarget target in _npc.NpcTargets(covert)) yield return RequireKind(target, DaggerfallActivationTargetKind.Npc);
        if (_item is not null) foreach (DaggerfallActivationTarget target in _item.ItemTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Item);
        if (_noticeBoard is not null) foreach (DaggerfallActivationTarget target in _noticeBoard.NoticeBoardTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.NoticeBoard);
    }

    /// <summary>What activating the selected target would do, worded by its owner; null when use would do nothing.</summary>
    internal DaggerfallUsePrompt? PromptAction(DaggerfallActivationSelection selection) => selection.Target.Kind switch
    {
        DaggerfallActivationTargetKind.Door => _door?.PromptAction(selection),
        DaggerfallActivationTargetKind.Npc => _npc?.PromptAction(selection),
        _ => new(DaggerfallActivationPrompt.Action(selection.Target.Kind)),
    };

    internal DaggerfallActivationOutcome Activate(DaggerfallActivationSelection selection) => selection.Target.Kind switch
    {
        DaggerfallActivationTargetKind.Corpse => _corpse.ActivateCorpse(selection),
        DaggerfallActivationTargetKind.Door when _door is not null => _door.ActivateDoor(selection),
        DaggerfallActivationTargetKind.Portal when _portal is not null => _portal.ActivatePortal(selection),
        DaggerfallActivationTargetKind.Container when _container is not null => _container.ActivateContainer(selection),
        DaggerfallActivationTargetKind.Npc when _npc is not null => _npc.ActivateNpc(selection),
        DaggerfallActivationTargetKind.Item when _item is not null => _item.ActivateItem(selection),
        DaggerfallActivationTargetKind.NoticeBoard when _noticeBoard is not null => _noticeBoard.ActivateNoticeBoard(selection),
        _ => new(false, $"{selection.Target.Kind} activation is not available in this session."),
    };

    private static DaggerfallActivationTarget RequireKind(DaggerfallActivationTarget target, DaggerfallActivationTargetKind expected) =>
        target.Kind == expected ? target : throw new InvalidOperationException($"The {expected} activation owner contributed a {target.Kind} target.");
}

/// <summary>
/// Daggerfall policy over Kit's Engine-backed interaction selection. It has no domain mutation:
/// the session dispatches a selected door, container, NPC, item, or corpse to the owner named by
/// <see cref="DaggerfallActivationTargetKind"/>.
/// </summary>
internal sealed class DaggerfallActivationModule(InteractionTargetingService targeting, DaggerfallLootInteractionTuning reach, DaggerfallActivationContributions contributions)
{
    private readonly InteractionTargetingService _targeting = targeting ?? throw new ArgumentNullException(nameof(targeting));
    private readonly DaggerfallLootInteractionTuning _reach = (reach ?? throw new ArgumentNullException(nameof(reach))).Validate();
    private readonly DaggerfallActivationContributions _contributions = contributions ?? throw new ArgumentNullException(nameof(contributions));

    internal InteractionTargetingEvidence? LastEvidence => _targeting.LastEvidence;

    /// <summary>Whether the player uses things covertly now: crouched, use picks locks and pockets.</summary>
    internal static bool Covert(PlayerControlState control) => control.Motion.Stance == CharacterStance.Crouched;

    /// <summary>The targets plain use reaches, for inspection.</summary>
    internal IEnumerable<DaggerfallActivationTarget> InspectTargets() => _contributions.Targets();

    internal WorldInteractionReadout? Inspect(EntityId player, PlayerControlState control, LookReceipt look) =>
        control.Position is WorldPoint ? CreateInspection(player, control, look).Inspect() : null;

    /// <summary>
    /// The target ordinary use would act on now: the Engine's preview of what focus would select, so no
    /// focus is acquired and nothing activates. The HUD names it in the interaction prompt.
    /// </summary>
    internal DaggerfallActivationTarget? FocusedTarget(EntityId player, PlayerControlState control, LookReceipt look)
    {
        if (control.Position is not WorldPoint position) return null;
        DaggerfallActivationTarget[] targets = [.. _contributions.Targets(Covert(control), new(position, _reach.MaximumDistance))];
        if (CreateInspection(player, control, look, targets).Preview(0).Selected is not { } selected) return null;
        foreach (DaggerfallActivationTarget target in targets)
            if (target.QueryIdentity == selected.Id) return target;
        return null;
    }

    /// <summary>What use would do to the target, worded by the owner of its kind, crouched or not.</summary>
    internal DaggerfallUsePrompt? PromptAction(DaggerfallActivationTarget target, PlayerControlState control) =>
        _contributions.PromptAction(new(Covert(control), target));

    internal WorldInteraction CreateInspection(EntityId player, PlayerControlState control, LookReceipt look) =>
        CreateInspection(player, control, look, _contributions.Targets(Covert(control)));

    private WorldInteraction CreateInspection(EntityId player, PlayerControlState control, LookReceipt look, IEnumerable<DaggerfallActivationTarget> targets) =>
        _targeting.CreateInspection(player, control.Position ?? throw new InvalidOperationException("Interaction inspection requires a player position."), look.Forward,
            _reach.MaximumDistance, _reach.MinimumFacingCosine, targets.Select(target => target.ToKitCandidate()));

    internal DaggerfallActivationOutcome Activate(
        EntityId player,
        PlayerControlState control,
        LookReceipt look)
    {
        ArgumentNullException.ThrowIfNull(control);
        bool covert = Covert(control);
        DaggerfallActivationTarget[] declared = _contributions.Targets(covert).ToArray();
        Dictionary<DurableIdentityReference, DaggerfallActivationTarget> byIdentity = declared
            .GroupBy(target => target.Identity)
            .ToDictionary(group => group.Key, group => group.Single());
        DaggerfallActivationOutcome? outcome = null;
        InteractionUseReceipt use = _targeting.Activate(
            player,
            control.Position,
            look.Forward,
            _reach.MaximumDistance,
            _reach.MinimumFacingCosine,
            declared.Select(target => target.ToKitCandidate()),
            candidate =>
            {
                if (!byIdentity.TryGetValue(candidate.Identity, out DaggerfallActivationTarget target))
                    return new(false, "The selected target is no longer available.");
                outcome = _contributions.Activate(new DaggerfallActivationSelection(covert, target));
                return new(outcome.Applied, outcome.Message);
            });
        return outcome ?? new(false, use.Reason == InteractionReason.NoCandidate
            ? "No eligible target within reach."
            : use.Message);
    }
}
