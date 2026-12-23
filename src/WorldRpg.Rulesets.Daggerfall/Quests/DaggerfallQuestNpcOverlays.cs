using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Quest-scoped NPC relations and HUD faces over the existing selected resource identities.</summary>
internal sealed partial class DaggerfallQuestInstances
{
    private Action<long, string?, int>? _escortFaceChanged;
    internal void BindEscortOverlay(Action<long, string?, int> onEscortFaceChanged) => _escortFaceChanged = onEscortFaceChanged;
    internal bool IsEscortWithParty(long id) => AnyActiveNpcResource(id, resource => resource.EscortFaceMedia is not null);
    internal bool IsNpcMuted(long id) => AnyActiveNpcResource(id, resource => resource.IsMuted);
    internal bool IsQuestor(long id) => AnyActiveNpcResource(id, resource => resource.IsQuestor);
    internal IReadOnlyList<DaggerfallQuestContact> QuestContacts(long id) => ActiveNpcResources(id)
        .Where(value => value.Resource.IsQuestor).Select(value => new DaggerfallQuestContact(value.Instance.InstanceId, value.Resource.Symbol)).ToArray();

    /// <summary>
    /// Reads the actual anyInfo/rumors message references carried by active NPC resources. This is
    /// deliberately derived from the normalized declaration and current binding, so a stale or
    /// unbound quest symbol cannot manufacture a dialogue option.
    /// </summary>
    internal IReadOnlyList<DaggerfallQuestDialogueTopic> DialogueTopics(long id) =>
        DialogueResources()
            .SelectMany(value => DialogueTopics(value.Instance, value.Resource))
            .GroupBy(topic => topic.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(topic => topic.Label, StringComparer.Ordinal)
            .ThenBy(topic => topic.Id, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Answers one source-backed topic through the canonical quest message store.</summary>
    internal bool TryResolveDialogueTopic(long npcId, string topicId,
        out string? text, out IReadOnlyList<string> diagnostics)
    {
        text = null;
        diagnostics = [];
        DaggerfallQuestDialogueTopic? topic = DialogueTopics(npcId).SingleOrDefault(value => value.Id == topicId);
        if (topic is null || !_instances.TryGetValue(topic.InstanceId, out DaggerfallQuestRuntimeInstance? instance)
            || instance.Lifecycle != DaggerfallQuestLifecycle.Active)
            return false;
        DaggerfallQuestResourceState resource = instance.Resources.SingleOrDefault(value => value.Symbol == topic.ResourceSymbol)!;
        if (resource is null) return false;

        if (topic.Diagnostic is { } diagnostic)
        {
            text = "That quest information is unavailable.";
            diagnostics = [diagnostic];
            return true;
        }
        if (topic.PublishesRumor)
            (text, diagnostics) = Messages.PublishRumorAndRender(instance, topic.MessageId, _textContext(instance));
        else
        {
            Messages.Popup(instance, topic.MessageId);
            (text, diagnostics) = Messages.RenderDelivery(instance, Messages.Deliveries.Last(), _textContext(instance));
        }
        return true;
    }

    private IEnumerable<DaggerfallQuestDialogueTopic> DialogueTopics(
        DaggerfallQuestRuntimeInstance instance, DaggerfallQuestResourceState resource)
    {
        DaggerfallQuestResourceDefinition? declaration = _definitions.QuestSources.Resources.SingleOrDefault(value =>
            value.SourceFile == instance.SourceFile && value.CanonicalId == resource.Symbol);
        if (declaration is null) yield break;
        DaggerfallQuestSourceDefinition source = _definitions.QuestSources.Resolve(instance.SourceFile);
        string subject = resource.Text?.Name ?? resource.SelectedPerson?.DisplayName
            ?? declaration.Person?.Named?.Replace('_', ' ')
            ?? declaration.TargetSourceSpelling?.Replace('_', ' ')
            ?? declaration.CanonicalId;

        foreach (var entry in new[] { (Reference: declaration.Item?.AnyInfoMessage ?? MessageParameter(declaration, "anyInfo"), Rumor: false),
            (Reference: MessageParameter(declaration, "rumors"), Rumor: true) })
        {
            if (string.IsNullOrWhiteSpace(entry.Reference)) continue;
            int? direct = int.TryParse(entry.Reference, out int number) ? number : null;
            string? diagnostic = null;
            int message = 0;
            try
            {
                if (!Messages.TryResolveMessage(instance, direct, direct is null ? entry.Reference : null, out message, out diagnostic))
                    diagnostic ??= $"Quest '{instance.InstanceId}' resource '{resource.Symbol}' has unavailable message '{entry.Reference}'.";
            }
            catch (ArgumentException error) { diagnostic = error.Message; }
            yield return new($"quest-{(entry.Rumor ? "rumor" : "info")}:{Uri.EscapeDataString(instance.InstanceId)}:{Uri.EscapeDataString(resource.Symbol)}",
                entry.Rumor ? $"Ask for rumors about {subject}" : $"Ask about {subject}", instance.InstanceId, resource.Symbol, message, entry.Rumor)
                { Diagnostic = diagnostic };
        }
    }

    /// <summary>
    /// What the dialogue's "Where is" directory can point to for each dialogue resource: its name, the people it is
    /// when it is a person, and the one site and building its place (or the person's home) names.
    /// </summary>
    internal IReadOnlyList<DaggerfallDialogueQuestSubject> DialogueSubjects() => [.. DialogueResources().Select(value =>
    {
        DaggerfallQuestResourceState resource = value.Resource;
        DaggerfallQuestResourceBinding binding = resource.SelectedPerson?.Home?.Binding ?? resource.Binding;
        DaggerfallSiteId? site = binding.Kind == DaggerfallQuestResourceBindingKind.Place && binding.Places is [var place]
            && place.Region is int region && place.Index is int index ? new DaggerfallSiteId(region, index) : null;
        return new DaggerfallDialogueQuestSubject(value.Instance.InstanceId, resource.Symbol,
            resource.Text?.Name ?? resource.SelectedPerson?.DisplayName ?? resource.Symbol,
            resource.SelectedPerson is null ? [] : resource.Binding.ActorIds,
            site, binding.Building is { } building ? new DaggerfallSiteBuildingId(building.BlockX, building.BlockY, building.Index) : null);
    })];

    internal IEnumerable<(DaggerfallQuestRuntimeInstance Instance, DaggerfallQuestResourceState Resource)> DialogueResources() =>
        _instances.Values.Where(instance => instance.Lifecycle == DaggerfallQuestLifecycle.Active).OrderBy(instance => instance.InstanceId, StringComparer.Ordinal)
            .SelectMany(instance => instance.Resources.Where(resource => resource.DialogueVisible && !resource.IsHidden && !resource.IsNpcDestroyed
                && (resource.SelectedPerson is not null || resource.SelectedItem is not null || resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Place))
                .Select(resource => (instance, resource)));

    private static string? MessageParameter(DaggerfallQuestResourceDefinition declaration, string key)
    {
        for (int index = 0; index + 1 < declaration.Parameters.Count; index++)
            if (string.Equals(declaration.Parameters[index], key, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(declaration.Parameters[index + 1]))
                return declaration.Parameters[index + 1];
        return null;
    }

    /// <summary>
    /// Whether an active quest binds person <paramref name="id"/> to a resource that <paramref name="matches"/>. Every
    /// person in the scene is asked about on every step, so this builds nothing.
    /// </summary>
    private bool AnyActiveNpcResource(long id, Func<DaggerfallQuestResourceState, bool> matches)
    {
        foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values)
        {
            if (instance.Lifecycle != DaggerfallQuestLifecycle.Active) continue;
            foreach (DaggerfallQuestResourceState resource in instance.Resources)
                if (resource.SelectedPerson is not null && resource.Binding.ActorIds.Contains(id) && matches(resource)) return true;
        }
        return false;
    }

    private IEnumerable<(DaggerfallQuestRuntimeInstance Instance, DaggerfallQuestResourceState Resource)> ActiveNpcResources(long id) =>
        _instances.Values.Where(instance => instance.Lifecycle == DaggerfallQuestLifecycle.Active)
            .SelectMany(instance => instance.Resources.Where(resource => resource.SelectedPerson is not null && resource.Binding.ActorIds.Contains(id))
                .Select(resource => (instance, resource)));
    // The classic HUD shows three escort portraits; all remaining overlays stay durable.
    private DaggerfallQuestEscortFace[] EscortFaces() => _instances.Values.Where(instance => instance.Lifecycle == DaggerfallQuestLifecycle.Active)
        .SelectMany(instance => instance.Resources.Where(resource => resource.EscortFaceMedia is not null)
            .Select(resource => (instance, resource))).OrderBy(value => value.resource.EscortFaceOrder).Take(3)
        .Select(value => new DaggerfallQuestEscortFace(value.instance.InstanceId, value.resource.Symbol,
            value.resource.SelectedPerson?.DisplayName ?? value.resource.Text?.Name ?? value.resource.Symbol, value.resource.EscortFaceMedia!)).ToArray();

    void IDaggerfallQuestTaskLifecycle.RearmMute(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        var resource = OverlayResource(instance, operation);
        SetResource(instance.InstanceId, resource with { IsMuted = false });
    }

    void IDaggerfallQuestTaskLifecycle.NpcOverlay(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        var resource = OverlayResource(instance, operation);
        switch (operation.Kind)
        {
            case DaggerfallQuestTaskOperationKind.AddQuestor:
                SetResource(instance.InstanceId, resource with { IsQuestor = true }); break;
            case DaggerfallQuestTaskOperationKind.DropQuestor:
                SetResource(instance.InstanceId, resource with { IsQuestor = false }); break;
            case DaggerfallQuestTaskOperationKind.MuteNpc:
                SetResource(instance.InstanceId, resource with { IsMuted = true }); break;
            case DaggerfallQuestTaskOperationKind.DropFace:
                SetResource(instance.InstanceId, resource with { EscortFaceMedia = null, EscortFaceOrder = 0 });
                foreach (long actorId in resource.Binding.ActorIds) _escortFaceChanged?.Invoke(actorId, null, 0);
                break;
            case DaggerfallQuestTaskOperationKind.AddFace:
                // Resolve before publishing optional speech, so invalid media cannot leave half an action.
                string media = resource.EscortFaceMedia ?? ResolveEscortFace(instance, resource);
                long order = resource.EscortFaceOrder > 0 ? resource.EscortFaceOrder
                    : checked(_instances.Values.SelectMany(value => value.Resources).Select(value => value.EscortFaceOrder).DefaultIfEmpty().Max() + 1);
                if (operation.MessageId is > 0 and var saying) Messages.Popup(instance, saying);
                SetResource(instance.InstanceId, resource with { EscortFaceMedia = media, EscortFaceOrder = order });
                foreach (long actorId in resource.Binding.ActorIds) _escortFaceChanged?.Invoke(actorId, media, checked((int)order));
                break;
            default: throw new ArgumentException($"'{operation.Kind}' is not an NPC overlay action.");
        }
    }

    private static DaggerfallQuestResourceState OverlayResource(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        string symbol = DaggerfallQuestInstanceSave.Canonical(operation.Targets[0], "NPC overlay");
        var resource = instance.Resources.SingleOrDefault(value => value.Symbol == symbol)
            ?? throw new ArgumentException($"Quest NPC overlay names missing resource '{symbol}'.");
        bool foe = operation.Targets.Length > 1 && operation.Targets[1] == "foe";
        if (foe ? resource.SelectedFoe is null : resource.SelectedPerson is null)
            throw new ArgumentException($"Quest NPC overlay '{symbol}' has the wrong selected resource kind.");
        return resource;
    }

    private string ResolveEscortFace(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestResourceState resource)
    {
        string key = instance.InstanceId + "/" + resource.Symbol + "/escort-face";
        int Draw(int low, int high) => checked((int)_random.DrawKeyed(new(0, "daggerfall.quest.escort-face", key, low, high)).Value);
        string[] eligible = EligibleEscortFaces(_definitions, resource).ToArray();
        if (eligible.Length == 0) throw new NotSupportedException($"Quest escort '{resource.Symbol}' has no published portrait for its selected meaning.");
        return eligible[eligible.Length == 1 ? 0 : Draw(0, eligible.Length - 1)];
    }

    internal static IEnumerable<string> EligibleEscortFaces(DaggerfallDefinitions definitions, DaggerfallQuestResourceState resource)
    {
        var presentation = definitions.CharacterPresentation;
        var person = resource.SelectedPerson;
        var gender = (person?.Gender == "Female" || resource.SelectedFoe?.Female == true)
            ? DaggerfallCharacterGender.Female : DaggerfallCharacterGender.Male;
        if (person?.Individual == true && definitions.Factions.Factions.TryGetValue(person.FactionId, out var faction) && faction.Face is >= 0 and <= 60)
            return presentation.FactionFaces.Where(value => value.Index == faction.Face).Select(value => value.MediaId);
        if (person?.FactionId == 514) // Classic Children faction; portrait has two variants per gender.
            return presentation.ChildFaces.Where(value => value.Index is >= 0 and <= 3 && value.Index % 2 == (gender == DaggerfallCharacterGender.Female ? 1 : 0))
                .OrderBy(value => value.Index).Select(value => value.MediaId);
        string race = person?.Race == "redguard" ? "redguard" : "breton";
        return presentation.RequireRace(race).Heads(gender).Where(value => person is null ? value.HeadIndex is >= 0 and <= 9 : value.HeadIndex == person.HudFace)
            .Select(value => value.MediaId);
    }
}
