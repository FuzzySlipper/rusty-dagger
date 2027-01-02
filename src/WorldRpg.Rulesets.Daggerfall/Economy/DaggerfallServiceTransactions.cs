using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>A selected current item and its minimum usable condition, when a service acts on an item.</summary>
internal sealed record DaggerfallServiceItemReference(ulong DurableItemId, string Definition, int MinimumCondition = 0,
    string? StackId = null, ulong Quantity = 1)
{
    internal void Validate()
    {
        bool unique = DurableItemId != 0;
        bool stack = !string.IsNullOrWhiteSpace(StackId);
        if (unique == stack || string.IsNullOrWhiteSpace(Definition) || MinimumCondition < 0 || Quantity == 0)
            throw new ArgumentException("A service item reference is incomplete.");
        if (unique && Quantity != 1) throw new ArgumentException("A unique service item reference has quantity one.");
    }
}

/// <summary>Daggerfall policy supplied by a concrete service before it asks the shared coordinator for a quote.</summary>
internal sealed record DaggerfallServiceEligibility(
    bool RequiresMembership,
    int MinimumRank = 0,
    int? RequiredFaction = null,
    int OpensAtHour = 0,
    int ClosesAtHour = DaggerfallCalendar.HoursPerDay)
{
    internal void Validate()
    {
        if (MinimumRank < 0 || OpensAtHour is < 0 or >= DaggerfallCalendar.HoursPerDay
            || ClosesAtHour is < 1 or > DaggerfallCalendar.HoursPerDay || RequiredFaction < 0)
            throw new ArgumentOutOfRangeException(nameof(MinimumRank), "Service eligibility has an invalid rank, faction, or hour.");
        if (RequiresMembership && RequiredFaction is null)
            throw new ArgumentException("Membership eligibility requires a faction.");
    }
}

/// <summary>One Daggerfall price in immediately spendable carried gold.</summary>
internal readonly record struct DaggerfallServicePrice(ulong Gold);

/// <summary>Concrete future work which a service has accepted and must retain across save/load.</summary>
internal sealed record DaggerfallServiceQueuedWork(string Id, string Service, DaggerfallServiceProvider Provider, long CompletesAtMinute)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Service))
            throw new ArgumentException("Queued service work is incomplete.");
        Provider.Validate();
        if (!string.Equals(Service, Provider.Service, StringComparison.Ordinal))
            throw new ArgumentException("Queued work must retain its provider service identity.");
    }
}

/// <summary>The service-specific request a UI, dialogue, or world interaction submits.</summary>
internal sealed record DaggerfallServiceRequest(string Id, DaggerfallServiceProvider Provider, DaggerfallServiceItemReference? Item = null)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) throw new ArgumentException("A service request requires an id.");
        Provider.Validate();
        Item?.Validate();
    }
}

/// <summary>The actual result of requesting, quoting, or committing one service.</summary>
internal sealed record DaggerfallServiceOutcome(
    bool Accepted,
    DaggerfallServiceDenial Denial,
    ulong PaidGold = 0,
    DaggerfallServiceQueuedWork? QueuedWork = null)
{
    internal static DaggerfallServiceOutcome Refused(DaggerfallServiceDenial denial) => new(false, denial);
    internal static DaggerfallServiceOutcome Quoted() => new(true, DaggerfallServiceDenial.None);
}

/// <summary>
/// Player wording for the result codes every paid service shares: the payment denials above and the
/// quote/confirmation codes that guild sellers and makers return. A service names its own codes first
/// and defers here, so the player never reads a code token.
/// </summary>
internal static class DaggerfallServiceOutcomeText
{
    internal static string Common(string outcome) => outcome switch
    {
        nameof(DaggerfallServiceDenial.InsufficientFunds) => "You do not have enough gold.",
        nameof(DaggerfallServiceDenial.NotMember) => "You are not a member of the required guild.",
        nameof(DaggerfallServiceDenial.InsufficientRank) => "Your guild rank is too low for this service.",
        nameof(DaggerfallServiceDenial.Closed) => "This service is closed right now.",
        nameof(DaggerfallServiceDenial.WantedOrBanished) => "I do not deal with wanted outlaws.",
        nameof(DaggerfallServiceDenial.UnderScrutiny) => "By order of the local authorities, this service is closed to you right now.",
        nameof(DaggerfallServiceDenial.ItemEquipped) => "Unequip it first.",
        nameof(DaggerfallServiceDenial.MissingItem) or nameof(DaggerfallServiceDenial.ItemChanged) => "The item for this service is no longer available.",
        nameof(DaggerfallServiceDenial.UnknownProvider) or nameof(DaggerfallServiceDenial.ProviderUnavailable)
            or nameof(DaggerfallServiceDenial.ServiceUnavailable) or nameof(DaggerfallServiceDenial.SiteChanged) => "This service is no longer available to you.",
        "ConfirmationRequired" => "Confirm this purchase first.",
        "DraftChanged" or "PriceChanged" or "QuoteChanged" => "The offer changed. Check the current price before buying.",
        _ => "That service cannot be completed right now.",
    };
}

/// <summary>A quote retains typed requirements, not a mutable service callback or UI command.</summary>
/// <param name="Grants">Items the player gets as part of the service.</param>
internal sealed record DaggerfallServiceQuote(
    DaggerfallServiceRequest Request,
    DaggerfallServiceEligibility Eligibility,
    DaggerfallServicePrice Price,
    IReadOnlyList<DaggerfallNewItem> Grants,
    DaggerfallServiceQueuedWork? QueuedWork,
    DaggerfallCalendar QuotedAt);

internal sealed record DaggerfallServiceQuoteResult(DaggerfallServiceQuote? Quote, DaggerfallServiceOutcome Outcome);

/// <summary>Persisted pending service work. Completed service work needs no receipt ledger.</summary>
internal sealed record DaggerfallServiceStateSave(DaggerfallServiceQueuedWork[] Pending)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Pending);
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (DaggerfallServiceQueuedWork work in Pending)
        {
            ArgumentNullException.ThrowIfNull(work);
            work.Validate();
            if (!ids.Add(work.Id)) throw new ArgumentException("Pending service work must have distinct ids.");
        }
    }
}

/// <summary>
/// Shared Daggerfall service admission and transaction coordination. Concrete services provide
/// their own pricing, grants, and queued-work meaning; this owner only refuses stale eligibility
/// and commits the items and the money through the currency owner, in one edit.
/// </summary>
internal sealed class DaggerfallServiceTransactions
{
    private readonly DaggerfallNpcRegistry _npcs;
    private readonly DaggerfallSocialState _social;
    private readonly MechanicsInventoryCoordinator _inventory;
    private readonly DaggerfallItemInstances _instances;
    private readonly DaggerfallCurrencyService _currency;
    private readonly DaggerfallUniqueItemAllocator _uniqueItems;
    private readonly Func<DaggerfallCalendar> _calendar;
    private readonly Func<DaggerfallNpcSite?> _currentSite;
    private Func<DaggerfallNpc, DaggerfallServiceDenial>? _legalServiceDenial;
    private readonly Dictionary<string, DaggerfallServiceQueuedWork> _pending = [];
    private readonly HashSet<string> _submitted = new(StringComparer.Ordinal);

    internal DaggerfallServiceTransactions(DaggerfallNpcRegistry npcs, DaggerfallSocialState social,
        MechanicsInventoryCoordinator inventory, DaggerfallItemInstances instances, DaggerfallCurrencyService currency,
        DaggerfallUniqueItemAllocator uniqueItems, Func<DaggerfallCalendar> calendar, Func<DaggerfallNpcSite?> currentSite,
        DaggerfallServiceStateSave? restored = null)
    {
        _npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
        _social = social ?? throw new ArgumentNullException(nameof(social));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _currency = currency ?? throw new ArgumentNullException(nameof(currency));
        _uniqueItems = uniqueItems ?? throw new ArgumentNullException(nameof(uniqueItems));
        _calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
        _currentSite = currentSite ?? throw new ArgumentNullException(nameof(currentSite));
        if (restored is not null)
        {
            restored.Validate();
            foreach (DaggerfallServiceQueuedWork work in restored.Pending)
                _pending.Add(work.Id, work);
        }
    }

    internal void BindLegalServicePolicy(Func<DaggerfallNpc, bool> isLegallyDenied)
    {
        ArgumentNullException.ThrowIfNull(isLegallyDenied);
        _legalServiceDenial = npc => isLegallyDenied(npc) ? DaggerfallServiceDenial.WantedOrBanished : DaggerfallServiceDenial.None;
    }

    internal void BindServiceScrutinyPolicy(Func<DaggerfallNpc, DaggerfallServiceDenial> evaluate) =>
        _legalServiceDenial = evaluate ?? throw new ArgumentNullException(nameof(evaluate));

    internal IReadOnlyList<DaggerfallServiceQueuedWork> Pending => [.. _pending.Values.OrderBy(work => work.CompletesAtMinute).ThenBy(work => work.Id, StringComparer.Ordinal)];

    internal DaggerfallServiceQuoteResult Quote(DaggerfallServiceRequest request, DaggerfallServiceEligibility eligibility,
        DaggerfallServicePrice price, IEnumerable<DaggerfallNewItem>? grants = null, DaggerfallServiceQueuedWork? queuedWork = null,
        bool playerPays = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(eligibility);
        request.Validate();
        eligibility.Validate();
        if (_submitted.Contains(request.Id) || _pending.ContainsKey(request.Id))
            return new(null, DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.AlreadySubmitted));
        DaggerfallNewItem[] awarded = [.. grants ?? []];
        queuedWork?.Validate();
        if (queuedWork is not null && !string.Equals(queuedWork.Id, request.Id, StringComparison.Ordinal))
            throw new ArgumentException("Queued service work must use its request identity.", nameof(queuedWork));

        DaggerfallServiceDenial denial = Admit(request, eligibility);
        if (denial != DaggerfallServiceDenial.None) return new(null, DaggerfallServiceOutcome.Refused(denial));
        if (playerPays && _currency.Read().Gold < price.Gold) return new(null, DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.InsufficientFunds));
        if (!GrantsAvailable(awarded)) return new(null, DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.GrantUnavailable));
        return new(new(request, eligibility, price, Array.AsReadOnly(awarded), queuedWork, _calendar()), DaggerfallServiceOutcome.Quoted());
    }

    /// <summary>Takes the payment and gives what it pays for, in one edit.</summary>
    /// <param name="changes">What the service does to the player's items besides. When that is refused nothing is paid.</param>
    internal DaggerfallServiceOutcome Commit(DaggerfallServiceQuote quote, Action<DaggerfallContainerEdit>? changes = null)
    {
        DaggerfallServiceDenial denial = Readmit(quote);
        if (denial == DaggerfallServiceDenial.None && !GrantsAvailable(quote.Grants)) denial = DaggerfallServiceDenial.GrantUnavailable;
        if (denial != DaggerfallServiceDenial.None) return DaggerfallServiceOutcome.Refused(denial);
        Action<DaggerfallContainerEdit>? purchase = quote.Grants.Count == 0 ? changes : edit =>
        {
            foreach (DaggerfallNewItem item in quote.Grants) edit.Add(_inventory.Component.Owner, item);
            changes?.Invoke(edit);
        };
        try
        {
            return _currency.TrySpendGold(quote.Price.Gold, purchase) ? Accept(quote)
                : DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.InsufficientFunds);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            // The service gets a denial rather than an exception that a DOM caller could mistake for a completed purchase.
            return DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.GrantUnavailable);
        }
    }

    /// <summary>Hands an item over between the player and a provider for gold, in one edit.</summary>
    /// <param name="playerPays">Whether the player pays the price or gets it.</param>
    internal DaggerfallServiceOutcome CommitTransfer(DaggerfallServiceQuote quote, Container from, Container to,
        DaggerfallContainerSelection selection, bool playerPays)
    {
        DaggerfallServiceDenial denial = Readmit(quote);
        if (denial == DaggerfallServiceDenial.None && quote.Grants.Count != 0) denial = DaggerfallServiceDenial.GrantUnavailable;
        if (denial != DaggerfallServiceDenial.None) return DaggerfallServiceOutcome.Refused(denial);
        try
        {
            if (playerPays ? _currency.TrySpendGold(quote.Price.Gold, HandOver) : _currency.TryReceiveGold(quote.Price.Gold, HandOver))
                return Accept(quote);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            // Never misreport a transfer refusal (such as a currently equipped item) as insufficient gold (#12511).
            if (error.Message.Contains("Worn", StringComparison.OrdinalIgnoreCase)
                || error.Message.Contains("equipped", StringComparison.OrdinalIgnoreCase))
                return DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.ItemEquipped);
            return DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.GrantUnavailable);
        }
        return DaggerfallServiceOutcome.Refused(playerPays
            ? DaggerfallServiceDenial.InsufficientFunds
            : DaggerfallServiceDenial.GrantUnavailable);

        void HandOver(DaggerfallContainerEdit edit) => edit.Move(from, to, selection);
    }

    /// <summary>Whether what was quoted can still be had, once.</summary>
    private DaggerfallServiceDenial Readmit(DaggerfallServiceQuote quote)
    {
        ArgumentNullException.ThrowIfNull(quote);
        quote.Request.Validate();
        quote.Eligibility.Validate();
        quote.QueuedWork?.Validate();
        if (quote.QueuedWork is { } queued && (queued.Id != quote.Request.Id || queued.Provider != quote.Request.Provider
            || !string.Equals(queued.Service, quote.Request.Provider.Service, StringComparison.Ordinal)))
            return DaggerfallServiceDenial.GrantUnavailable;
        return _pending.ContainsKey(quote.Request.Id) || _submitted.Contains(quote.Request.Id)
            ? DaggerfallServiceDenial.AlreadySubmitted : Admit(quote.Request, quote.Eligibility);
    }

    private DaggerfallServiceOutcome Accept(DaggerfallServiceQuote quote)
    {
        if (quote.QueuedWork is { } acceptedWork) _pending.Add(acceptedWork.Id, acceptedWork);
        _submitted.Add(quote.Request.Id);
        return new(true, DaggerfallServiceDenial.None, quote.Price.Gold, quote.QueuedWork);
    }

    internal DaggerfallServiceStateSave Capture() => new([.. Pending]);

    /// <summary>
    /// Completes one accepted concrete service work item only when its own due minute has arrived
    /// and the player is again at the live provider.  Concrete services perform their named final
    /// mutation before calling this removal; this owner never fabricates a repair, training, or cure.
    /// </summary>
    internal DaggerfallServiceOutcome CompletePending(string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (!_pending.TryGetValue(requestId, out DaggerfallServiceQueuedWork? work))
            return DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.WorkUnavailable);
        if (CurrentMinute() < work.CompletesAtMinute)
            return DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.WorkNotReady);
        if (ProviderAvailable(work.Provider) != DaggerfallServiceDenial.None)
            return DaggerfallServiceOutcome.Refused(DaggerfallServiceDenial.WorkUnavailable);
        _pending.Remove(requestId);
        return new(true, DaggerfallServiceDenial.None, QueuedWork: work);
    }

    private DaggerfallServiceDenial Admit(DaggerfallServiceRequest request, DaggerfallServiceEligibility eligibility)
    {
        DaggerfallServiceDenial provider = ProviderAvailable(request.Provider);
        if (provider != DaggerfallServiceDenial.None) return provider;
        if (!OpenAt(_calendar().Hour, eligibility)) return DaggerfallServiceDenial.Closed;
        if (eligibility.RequiresMembership)
        {
            DaggerfallGuildEligibility member = _social.GuildEligibility(eligibility.RequiredFaction!.Value);
            if (!member.IsMember) return DaggerfallServiceDenial.NotMember;
            if (member.Rank < eligibility.MinimumRank) return DaggerfallServiceDenial.InsufficientRank;
        }
        return ItemAvailable(request.Item) ? DaggerfallServiceDenial.None : DaggerfallServiceDenial.ItemChanged;
    }

    /// <summary>Revalidates an already selected provider against the live NPC and site.</summary>
    internal DaggerfallServiceDenial ProviderAvailable(DaggerfallServiceProvider provider)
    {
        DaggerfallNpc npc;
        try { npc = _npcs.Require(provider.NpcId); }
        catch (InvalidOperationException) { return DaggerfallServiceDenial.UnknownProvider; }
        if (!_npcs.IsGameplayActive(npc.DurableId)) return DaggerfallServiceDenial.ProviderUnavailable;
        if (npc.Site != provider.Site) return DaggerfallServiceDenial.SiteChanged;
        if (!npc.Services.Contains(provider.Service, StringComparer.Ordinal)) return DaggerfallServiceDenial.ServiceUnavailable;
        DaggerfallNpcSite? current = _currentSite();
        bool atHomeSite = current is { } site && site.Region == provider.Site.Region
            && string.Equals(site.Location, provider.Site.Location, StringComparison.Ordinal)
            && (provider.Site.ProfileId is null || StringComparer.Ordinal.Equals(site.ProfileId, provider.Site.ProfileId));
        bool relocatedHere = !atHomeSite
            && current is { ProfileId: { } currentProfileId }
            && npc.Profile is { } liveProfile
            && StringComparer.Ordinal.Equals(liveProfile.LogicalId, currentProfileId);
        if (!atHomeSite && !relocatedHere)
            return DaggerfallServiceDenial.SiteChanged;
        return _legalServiceDenial?.Invoke(npc) ?? DaggerfallServiceDenial.None;
    }

    private long CurrentMinute()
    {
        DaggerfallCalendar value = _calendar();
        return checked((value.DayNumber * DaggerfallCalendar.HoursPerDay * DaggerfallCalendar.MinutesPerHour)
            + (value.Hour * DaggerfallCalendar.MinutesPerHour) + value.Minute);
    }

    private bool ItemAvailable(DaggerfallServiceItemReference? required)
    {
        if (required is null) return true;
        if (required.DurableItemId != 0)
        {
            Rusty.Engine.Mechanics.UniqueInventoryItem[] items = _inventory.Read().UniqueItems.Where(item =>
                _inventory.GetDurableItemId(item.Entity).Value == required.DurableItemId).ToArray();
            if (items.Length != 1 || !string.Equals(items[0].Definition.Value, required.Definition, StringComparison.Ordinal)) return false;
            DaggerfallItemInstanceMetadata metadata;
            try { metadata = _instances.RequireUnique(required.DurableItemId); }
            catch (InvalidOperationException) { return false; }
            return metadata.Owner == DaggerfallItemOwner.Player && metadata.CurrentCondition >= required.MinimumCondition;
        }

        InventoryStackId stack = InventoryStackId.Parse(required.StackId!);
        InventoryStack[] current = _inventory.Read().Stacks.Where(item => item.Id == stack
            && string.Equals(item.Definition.Value, required.Definition, StringComparison.Ordinal)).ToArray();
        if (current.Length != 1 || current[0].Quantity < required.Quantity) return false;
        try { return _instances.RequireStack(DaggerfallItemOwner.Player, stack).CurrentCondition >= required.MinimumCondition; }
        catch (InvalidOperationException) { return false; }
    }

    private bool GrantsAvailable(IEnumerable<DaggerfallNewItem> grants)
    {
        HashSet<DurableIdentityReference> unique = [];
        HashSet<InventoryStackId> stacks = [];
        foreach (DaggerfallNewItem grant in grants)
        {
            if (grant.Unique is { } identity)
            {
                if (!unique.Add(identity) || !_uniqueItems.ReservedEntityIds.Contains(identity.Value)
                    || _inventory.Entities.TryResolve(identity, out _) || _instances.ContainsUnique(identity.Value)) return false;
            }
            else if (!stacks.Add(grant.Stack!) || _inventory.Read().Stacks.Any(stack => stack.Id == grant.Stack)) return false;
        }
        return true;
    }

    private static bool OpenAt(int hour, DaggerfallServiceEligibility eligibility)
    {
        if (eligibility.OpensAtHour == 0 && eligibility.ClosesAtHour == DaggerfallCalendar.HoursPerDay) return true;
        return eligibility.OpensAtHour < eligibility.ClosesAtHour
            ? hour >= eligibility.OpensAtHour && hour < eligibility.ClosesAtHour
            : hour >= eligibility.OpensAtHour || hour < eligibility.ClosesAtHour;
    }
}
