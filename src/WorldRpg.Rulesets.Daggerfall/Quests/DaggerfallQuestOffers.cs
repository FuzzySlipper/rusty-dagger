using System.Text.Json.Serialization;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallQuestOfferSave(long Sequence, DaggerfallNpcSite Site, DaggerfallQuestInstanceSave Quest);
internal sealed record DaggerfallQuestOfferView(string Identity, string Text, IReadOnlyList<string> Diagnostics);

internal sealed partial class DaggerfallQuestInstances
{
    internal DaggerfallQuestOfferSave? PendingOffer { get; private set; }
    private long _offerSequence;
    private readonly HashSet<string> _acceptedOneTimeSources = new(StringComparer.Ordinal);

    private Func<DaggerfallQuestTaskOperation, bool>? _offerCapability;
    internal void BindOfferCapabilities(Func<DaggerfallQuestTaskOperation, bool> capability) => _offerCapability = capability;
    private bool OfferActionSupported(DaggerfallQuestTaskOperation operation)
    {
        try
        {
            if (operation.Kind is DaggerfallQuestTaskOperationKind.CastSpellDo or DaggerfallQuestTaskOperationKind.CastSpellOnFoe) _ = QuestSpell(operation);
            if (operation.Kind == DaggerfallQuestTaskOperationKind.CastEffectDo) _ = QuestEffect(operation.Targets[0]);
            return _offerCapability?.Invoke(operation) ?? true;
        }
        catch (NotSupportedException) { return false; }
    }

    private bool OfferDocumentSupported(DaggerfallWorldsQuestDocument doc)
    {
        foreach (WorldsQuestWaitSpec wait in doc.Waits)
        {
            int i = 0;
            foreach (WorldsQuestConditionSpec cond in wait.AllConditions())
            {
                if (cond.Kind is not ("step-logic" or "fact-equals")
                    && !OfferActionSupported(DaggerfallWorldsQuestOps.FromCondition(cond, i)))
                    return false;
                i++;
            }
            if (wait.Actions is { } actions && !OfferActionsSupported(actions)) return false;
        }
        foreach (WorldsQuestLimitSpec limit in doc.Limits)
            if (limit.Actions is { } actions && !OfferActionsSupported(actions)) return false;
        return true;
    }

    private bool OfferActionsSupported(IReadOnlyList<WorldsQuestActionSpec> actions)
    {
        for (int i = 0; i < actions.Count; i++)
        {
            WorldsQuestActionSpec action = actions[i];
            if (action.Kind is "notify-expired" or "notify-step-came" or "set-global") continue;
            if (action.Kind == "if-have-item")
            {
                if (action.ThenActions is { } nested && !OfferActionsSupported(nested)) return false;
                continue;
            }
            if (!OfferActionSupported(DaggerfallWorldsQuestOps.FromAction(action, i))) return false;
        }
        return true;
    }

    internal bool ProviderHasActiveWork(long provider) => _instances.Values.Any(instance =>
        instance.Lifecycle == DaggerfallQuestLifecycle.Active && (instance.QuestorId == provider || instance.Resources.Any(resource => resource.IsQuestor && resource.Binding.ActorIds.Contains(provider))));

    internal DaggerfallQuestOfferSave PrepareWorkOffer(long provider, DaggerfallNpcSite site, int faction,
        bool member, int level, int reputation, int rank, DaggerfallCharacterGender providerGender, int day)
    {
        if (PendingOrFree(provider) is { } existing) return existing;
        var row = SelectOrdinaryWorkOffer(faction, member, level, reputation, rank, providerGender, day)
            ?? throw new NotSupportedException("No supported quest is available from this provider.");
        return PrepareOffer(provider, site, faction, row.Name + ".txt", null);
    }

    /// <summary>Prepares <paramref name="play"/>'s political quest (#11121) as this provider's offer.</summary>
    internal DaggerfallQuestOfferSave PreparePoliticalOffer(long provider, DaggerfallNpcSite site, int faction, DaggerfallPoliticalPlay play) =>
        PendingOrFree(provider) ?? PrepareOffer(provider, site, faction, DaggerfallPoliticalQuests.SourceFile(play.Kind), play);

    /// <summary>
    /// Prepares the compiled quest of <paramref name="sourceFile"/> as this provider's offer in place of their own choice (the
    /// developer's quest.start), when nothing is offered already, it has an offer to make (a story quest such as S0000977 has
    /// none, and an offer with no text could not be shown) and its program can run, as an ordinary offer's must.
    /// </summary>
    internal DaggerfallQuestOfferSave PrepareNamedOffer(long provider, DaggerfallNpcSite site, int faction, string sourceFile)
    {
        if (PendingOffer is not null) throw new NotSupportedException("Answer the current provider offer first.");
        DaggerfallQuestSourceDefinition source = _definitions.QuestSources.Resolve(sourceFile);
        if (!source.Messages.Any(message => message.Id == 1000 && message.Lines.Any(line => !string.IsNullOrWhiteSpace(line))))
            throw new NotSupportedException($"{source.Name} has no offer for anyone to make: it is not work a person gives.");
        _admission?.RequireRunnable(sourceFile);
        return PendingOrFree(provider) ?? PrepareOffer(provider, site, faction, sourceFile, null);
    }

    private DaggerfallQuestOfferSave? PendingOrFree(long provider)
    {
        if (PendingOffer is { } existing)
            return existing.Quest.QuestorId == provider ? existing : throw new NotSupportedException("Answer the current provider offer first.");
        return ProviderHasActiveWork(provider) ? throw new NotSupportedException("This provider already has an active quest.") : null;
    }

    private DaggerfallQuestOfferSave PrepareOffer(long provider, DaggerfallNpcSite site, int faction, string sourceFile, DaggerfallPoliticalPlay? play)
    {
        var source = _definitions.QuestSources.Resolve(sourceFile);
        long sequence = checked(++_offerSequence);
        var prepared = PrepareCore(new($"work:{sequence}", source.SourceFile, source.Name, DaggerfallQuestLifecycle.Active, null, [], [])
            { FactionId = faction, QuestorId = provider, Political = play });
        return PendingOffer = new(sequence, site, prepared);
    }

    internal DaggerfallQuestOfferView? ReadOffer()
    {
        if (PendingOffer is not { } offer) return null;
        var rendered = RenderPreparedOffer(offer.Quest, 1000);
        return new(offer.Quest.InstanceId, rendered.Text, rendered.Diagnostics);
    }

    internal string AnswerOffer(string identity, bool accept, bool providerAvailable)
    {
        if (PendingOffer is not { } offer || offer.Quest.InstanceId != identity) return "That quest offer is no longer available.";
        if (!providerAvailable) { PendingOffer = null; return "The quest provider is no longer available."; }
        var text = RenderPreparedOffer(offer.Quest, accept ? 1002 : 1001);
        if (accept)
        {
            _admission?.RequireRunnable(offer.Quest.SourceFile);
            RegisterPrepared(offer.Quest);
            ShowMessage(identity, 1002);
        }
        PendingOffer = null;
        return text.Text;
    }
}

internal sealed record DaggerfallQuestWorkContact(long Npc, bool Castle, bool Eligible, bool Consumed);
internal sealed record DaggerfallQuestWorkPool(DaggerfallSiteIdSave? Site, long Visit, DaggerfallQuestWorkContact[] Contacts)
{
    internal static DaggerfallQuestWorkPool Empty { get; } = new(null, 0, []);
    internal void Validate()
    {
        Site?.Validate("quest work contact site");
        if (Visit < 0 || Contacts is null || Site is null && Contacts.Length > 0
            || Contacts.Any(contact => contact is null || contact.Npc <= 0)
            || Contacts.Select(contact => contact.Npc).Distinct().Count() != Contacts.Length)
            throw new ArgumentException("Quest work contact selection is malformed.");
    }
}

internal sealed partial class DaggerfallQuestInstances
{
    private DaggerfallQuestWorkPool _workPool = DaggerfallQuestWorkPool.Empty;
    internal void EnterOfferSite(DaggerfallSiteId site, bool enteredDungeon = false)
    {
        if (_workPool.Site?.Require() != site)
            _workPool = new(new(site.Region, site.Index), checked(_workPool.Visit + 1), []);
        else if (enteredDungeon)
            _workPool = _workPool with { Visit = checked(_workPool.Visit + 1), Contacts = [.. _workPool.Contacts.Where(contact => !contact.Castle)] };
    }
    internal bool WorkContactAvailable(long npc, DaggerfallSiteId site, bool castle, int chance)
    {
        EnterOfferSite(site);
        if (PendingOffer?.Quest.QuestorId == npc) return true;
        var contact = _workPool.Contacts.SingleOrDefault(contact => contact.Npc == npc);
        if (contact is null)
        {
            bool eligible = _random.DrawKeyed(new(0, "daggerfall.quest.work-contact", $"{site.Region}:{site.Index}:{_workPool.Visit}:{npc}", 1, 100)).Value <= chance;
            contact = new(npc, castle, eligible, false);
            _workPool = _workPool with { Contacts = [.. _workPool.Contacts, contact] };
        }
        return contact.Eligible && !contact.Consumed;
    }
    internal void ConsumeWorkContact(long npc) => _workPool = _workPool with {
        Contacts = [.. _workPool.Contacts.Select(contact => contact.Npc == npc ? contact with { Consumed = true } : contact)] };
}
