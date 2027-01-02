using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using RustyWorlds.Trading;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.Progression;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Rulesets.Daggerfall.Guilds;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.World;

using EngineUniqueInventoryItem = Rusty.Engine.Mechanics.UniqueInventoryItem;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>One row projected from an Engine-backed merchant or player container.</summary>
/// <remarks>
/// <see cref="RepairCost"/> and <see cref="IdentifyCost"/> are the provider's current quote for a
/// player row this provider would repair or identify, and null where the action would be refused.
/// </remarks>
internal sealed record DaggerfallMerchantItemView(
    string Key,
    string Definition,
    string Label,
    ulong Quantity,
    ulong UnitPrice,
    int CurrentCondition,
    int MaximumCondition,
    bool Identified,
    bool Stolen,
    bool CanBuy,
    bool CanSell,
    ulong? RepairCost = null,
    ulong? IdentifyCost = null,
    DaggerfallItemInstanceMetadata? IconMetadata = null,
    string? Refusal = null,
    DaggerfallPriceBreakdown? PriceBreakdown = null,
    DaggerfallPriceBreakdown? RepairPriceBreakdown = null,
    DaggerfallPriceBreakdown? IdentifyPriceBreakdown = null)
{
    /// <summary>The icon the row's item draws in the pack, resolved from its definition and <see cref="IconMetadata"/> by the inventory presentation.</summary>
    internal string? Icon { get; init; }

    /// <summary>The tint a refreshed dyed or metal icon is drawn in, or null.</summary>
    internal Presentation.PaperDollTint? IconTint { get; init; }

    /// <summary>Whether the item is enchanted, so it shimmers with the magic glint.</summary>
    internal bool Enchanted => IconMetadata?.HasEnchantment == true;
}

internal sealed record DaggerfallRepairView(
    string RequestId,
    ulong DurableItemId,
    string Definition,
    long DueMinute,
    bool Ready,
    string Label = "",
    string Status = "");

/// <summary>Provider-facing merchant projection. Contents and quantities are read from Kit owners.</summary>
internal sealed record DaggerfallMerchantView(
    string Revision,
    string Provider,
    int Quality,
    ulong PlayerGold,
    bool CanBuy,
    bool CanSell,
    bool CanRepair,
    bool CanIdentify,
    IReadOnlyList<DaggerfallMerchantItemView> Stock,
    IReadOnlyList<DaggerfallMerchantItemView> PlayerItems,
    IReadOnlyList<DaggerfallRepairView> Repairs,
    string Result = "", bool CanShoplift = true)
{
    /// <summary>The ruleset's price for the amount the player last chose on a row, when it is for this revision.</summary>
    internal DaggerfallMerchantQuoteView? Quote { get; init; }
}

/// <summary>
/// The gold a chosen amount of one row costs or pays, by the same quote Buy and Sell charge. A stack's
/// price is not its unit price times the amount: the trade formula rounds the whole line once.
/// </summary>
internal sealed record DaggerfallMerchantQuoteView(string Revision, string Item, bool Buying, ulong Amount, long Total,
    DaggerfallPriceBreakdown? PriceBreakdown = null)
{
    /// <summary>Whether the trade is large enough that the player confirms it first.</summary>
    internal bool NeedsConfirmation => Total >= DaggerfallMerchantService.LargeTradeGold;
}

internal sealed record DaggerfallMerchantResult(bool Accepted, string Outcome, ulong PaidGold = 0);

/// <summary>Provider context resolved by the live dialogue/site owner.</summary>
internal sealed record DaggerfallMerchantProviderContext(
    DaggerfallServiceProvider Provider,
    int Quality,
    int BuildingType,
    int BlockX,
    int BlockY,
    int BuildingIndex,
    int? PricingRegion = null,
    int? PricingOriginRegion = null,
    bool IsRoadCaravan = false)
{
    internal string Key => $"{Provider.NpcId}:{Provider.Site.Region}:{Provider.Site.Location}:{Provider.Site.Building}:{BlockX}:{BlockY}:{BuildingIndex}";
}

internal sealed record DaggerfallMerchantRepairSave(
    string RequestId,
    ulong DurableItemId,
    string Definition,
    long DueMinute,
    ulong PaidGold);

/// <summary>Persisted merchant-owned and repair-custody containers for one provider.</summary>
internal sealed record DaggerfallMerchantSave(
    string Key,
    long ProviderNpcId,
    int ProviderRegion,
    string ProviderLocation,
    string ProviderBuilding,
    string Service,
    int BuildingType,
    int BlockX,
    int BlockY,
    int BuildingIndex,
    int Quality,
    long MerchantContainerId,
    long CustodyContainerId,
    long StockedDay,
    DaggerfallInventorySave Inventory,
    DaggerfallInventorySave Custody,
    string[] GeneratedStacks,
    ulong[] GeneratedUniqueItems,
    DaggerfallMerchantRepairSave[] Repairs)
{
    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Key);
        if (ProviderNpcId <= 0 || ProviderRegion is < 0 or > 61 || string.IsNullOrWhiteSpace(ProviderLocation)
            || BuildingType is < 0 or > 255 || BlockX is < 0 or > 255 || BlockY is < 0 or > 255 || BuildingIndex < 0
            || Quality is < DaggerfallRegionalEconomyPolicy.MinimumShopQuality or > DaggerfallRegionalEconomyPolicy.MaximumShopQuality
            || MerchantContainerId <= 0 || CustodyContainerId <= 0 || MerchantContainerId == CustodyContainerId || StockedDay < 0)
            throw new ArgumentException("Saved merchant provider identity or stock state is invalid.");
        ArgumentException.ThrowIfNullOrWhiteSpace(Service);
        ArgumentNullException.ThrowIfNull(Inventory);
        ArgumentNullException.ThrowIfNull(Custody);
        Inventory.Validate();
        Custody.Validate();
        ArgumentNullException.ThrowIfNull(GeneratedStacks);
        ArgumentNullException.ThrowIfNull(GeneratedUniqueItems);
        ArgumentNullException.ThrowIfNull(Repairs);
        if (GeneratedStacks.Any(string.IsNullOrWhiteSpace) || GeneratedStacks.Distinct(StringComparer.Ordinal).Count() != GeneratedStacks.Length
            || GeneratedUniqueItems.Any(value => value == 0) || GeneratedUniqueItems.Distinct().Count() != GeneratedUniqueItems.Length)
            throw new ArgumentException("Saved merchant generated identities must be explicit and unique.");
        if (GeneratedStacks.Any(id => !Inventory.Stacks.Any(stack => stack.StackId == id))
            || GeneratedUniqueItems.Any(id => !Inventory.UniqueItems.Any(item => item.EntityId == id)))
            throw new ArgumentException("Saved merchant generated identities must still be present in merchant stock.");
        HashSet<string> requests = new(StringComparer.Ordinal);
        foreach (DaggerfallMerchantRepairSave repair in Repairs)
        {
            ArgumentNullException.ThrowIfNull(repair);
            ArgumentException.ThrowIfNullOrWhiteSpace(repair.RequestId);
            ArgumentException.ThrowIfNullOrWhiteSpace(repair.Definition);
            if (repair.DurableItemId == 0 || repair.DueMinute < 0 || !requests.Add(repair.RequestId)
                || !Custody.UniqueItems.Any(item => item.EntityId == repair.DurableItemId && item.ItemId == repair.Definition))
                throw new ArgumentException("Saved repair orders must have distinct positive identities and due times.");
        }
    }
}

/// <summary>
/// Daggerfall's merchant provider owner. Inventory remains in the Engine-backed containers;
/// this service owns only stock policy, quote callers, provider custody, and item meaning changes.
/// </summary>
internal sealed class DaggerfallMerchantService : IPromiseRules
{
    /// <summary>A purchase or sale totalling this many gold or more is confirmed before it is made.</summary>
    internal const long LargeTradeGold = 500;
    private const int OpenHour = 6;
    private const int CloseHour = 18;
    private const long RandomSeed = 0;
    private const string RandomScope = "daggerfall.merchant-stock.v1";

    // The source's DaggerfallLootDataTables itemGroups* pairs: donor group id, chance modifier.
    private static readonly IReadOnlyDictionary<int, (string Category, int Chance)[]> StockPools =
        new Dictionary<int, (string, int)[]>
        {
            [0] = [("Gems", 0x1E), ("PlantIngredients1", 0x32), ("PlantIngredients2", 0x32),
                ("CreatureIngredients1", 0x1E), ("CreatureIngredients2", 0x14), ("CreatureIngredients3", 0x14),
                ("MiscellaneousIngredients1", 0x3C), ("MetalIngredients", 0x28), ("MiscellaneousIngredients2", 0x1E)],
            [2] = [("Armor", 0x50), ("Weapons", 0x14)],
            [5] = [("Books", 0x28), ("Maps", 0x05)],
            [6] = [("MensClothing", 0x32), ("WomensClothing", 0x32)],
            [8] = [("Gems", 0x28), ("Jewellery", 0x32)],
            [9] = [("Weapons", 0x14), ("MensClothing", 0x0A), ("Books", 0x0A), ("UselessItems2", 0x32),
                ("Transportation", 0x00), ("WomensClothing", 0x0A), ("MagicItems", 0x00)],
            [12] = [("Armor", 0x0A), ("Weapons", 0x0A), ("MagicItems", 0x0A), ("Books", 0x0A),
                ("UselessItems2", 0x14), ("Paintings", 0x05), ("Gems", 0x0A), ("Jewellery", 0x0A),
                ("UselessItems1", 0x0A)],
            [13] = [("Armor", 0x1E), ("Weapons", 0x46)],
            [7] = [("Furniture", 0x14)],
        };

    private readonly DaggerfallDefinitions _definitions;
    private readonly DaggerfallQuestItemExits _exits;
    private readonly IRandomService _random;
    private readonly DaggerfallNpcRegistry _npcs;
    private readonly DaggerfallSocialState _social;
    private readonly StatsComponent _playerStats;
    private readonly DaggerfallCharacterState _character;
    private readonly ProgressionState _progression;
    private readonly MechanicsInventoryCoordinator _inventory;
    private readonly DaggerfallContainers _containers;
    private readonly DaggerfallItemInstances _instances;
    private readonly DaggerfallUniqueItemAllocator _uniqueItems;
    private readonly DurableIdentityAllocator _identities;
    private readonly DaggerfallCurrencyService _currency;
    private readonly DaggerfallServiceTransactions _services;
    private readonly DaggerfallConcreteGuildServiceRuntime _concreteGuildServices;
    private readonly DaggerfallTradeQuoteService _tradeQuotes;
    private readonly DaggerfallRegionalPriceState _regionalPrices;
    private readonly DaggerfallItemConditionService _conditions;
    private readonly DaggerfallSkillUseReactions _skillUses;
    private readonly DaggerfallCrimeState _crime;
    private readonly Func<DaggerfallCrimeWitnessEvidence> _crimeWitnesses;
    private readonly Func<string, DaggerfallCrimeKind, DaggerfallCrimeVictimContext?, DaggerfallCrimeWitnessEvidence, DaggerfallCrimeWitnessEvidence>? _evaluateWitnesses;
    private readonly Func<DaggerfallCalendar> _calendar;
    private readonly Func<int, int, int>? _magicServicePrice;
    private readonly Func<int, int, string, (int Price, DaggerfallPriceBreakdown Breakdown)>? _magicServiceQuote;
    private readonly Func<DaggerfallNpcSite?> _currentSite;
    private readonly Dictionary<string, Binding> _bindings = new(StringComparer.Ordinal);
    private readonly Promises _repairPromises;
    private long _nextRequest;

    /// <summary>Rusty Worlds <see cref="Promises"/> tracking active repair custody orders (DEC-14).</summary>
    internal Promises RepairPromises => _repairPromises;

    Falls IPromiseRules.Due(Promise its, double at) => Falls.Kept;

    private sealed class Binding
    {
        internal required DaggerfallMerchantProviderContext Context;
        internal required long MerchantContainerId;
        internal required long CustodyContainerId;
        internal required EntityId MerchantOwner;
        internal required EntityId CustodyOwner;
        internal long StockedDay;
        internal string? PotionVisit;
        internal long PotionStockRoll;
        internal HashSet<string> GeneratedStacks { get; } = new(StringComparer.Ordinal);
        internal HashSet<ulong> GeneratedUniqueItems { get; } = [];
        internal Dictionary<string, DaggerfallMerchantRepairSave> Repairs { get; } = new(StringComparer.Ordinal);
    }

    internal DaggerfallMerchantService(
        DaggerfallDefinitions definitions,
        IRandomService random,
        DaggerfallNpcRegistry npcs,
        DaggerfallSocialState social,
        StatsComponent playerStats,
        DaggerfallCharacterState character,
        ProgressionState progression,
        MechanicsInventoryCoordinator inventory,
        DaggerfallContainers containers,
        DaggerfallItemInstances instances,
        DaggerfallUniqueItemAllocator uniqueItems,
        DurableIdentityAllocator identities,
        DaggerfallCurrencyService currency,
        DaggerfallServiceTransactions services,
        DaggerfallConcreteGuildServiceRuntime concreteGuildServices,
        DaggerfallTradeQuoteService tradeQuotes,
        DaggerfallRegionalPriceState regionalPrices,
        DaggerfallItemConditionService conditions,
        DaggerfallSkillUseReactions skillUses,
        DaggerfallCrimeState crime,
        DaggerfallQuestItemExits exits,
        Func<DaggerfallCalendar> calendar,
        Func<DaggerfallNpcSite?> currentSite,
        IEnumerable<DaggerfallMerchantSave>? restored = null,
        Func<DaggerfallCrimeWitnessEvidence>? crimeWitnesses = null,
        Func<string, DaggerfallCrimeKind, DaggerfallCrimeVictimContext?, DaggerfallCrimeWitnessEvidence, DaggerfallCrimeWitnessEvidence>? evaluateWitnesses = null,
        Func<int, int, int>? magicServicePrice = null,
        Func<int, int, string, (int Price, DaggerfallPriceBreakdown Breakdown)>? magicServiceQuote = null)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
        _social = social ?? throw new ArgumentNullException(nameof(social));
        _playerStats = playerStats ?? throw new ArgumentNullException(nameof(playerStats));
        _character = character ?? throw new ArgumentNullException(nameof(character));
        _progression = progression ?? throw new ArgumentNullException(nameof(progression));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _uniqueItems = uniqueItems ?? throw new ArgumentNullException(nameof(uniqueItems));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _currency = currency ?? throw new ArgumentNullException(nameof(currency));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _concreteGuildServices = concreteGuildServices ?? throw new ArgumentNullException(nameof(concreteGuildServices));
        _tradeQuotes = tradeQuotes ?? throw new ArgumentNullException(nameof(tradeQuotes));
        _regionalPrices = regionalPrices ?? throw new ArgumentNullException(nameof(regionalPrices));
        _conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
        _skillUses = skillUses ?? throw new ArgumentNullException(nameof(skillUses));
        _crime = crime ?? throw new ArgumentNullException(nameof(crime));
        _exits = exits ?? throw new ArgumentNullException(nameof(exits));
        _crimeWitnesses = crimeWitnesses ?? (() => DaggerfallCrimeWitnessEvidence.NotQueried);
        _evaluateWitnesses = evaluateWitnesses;
        _calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
        _currentSite = currentSite ?? throw new ArgumentNullException(nameof(currentSite));
        _magicServicePrice = magicServicePrice;
        _magicServiceQuote = magicServiceQuote;
        _repairPromises = DaggerfallTradingPromises.Create(this);
        foreach (DaggerfallMerchantSave save in restored ?? []) MaterializeSaved(save);
    }

    internal IReadOnlyList<DaggerfallMerchantSave> Capture() => _bindings.Values.OrderBy(value => value.Context.Key, StringComparer.Ordinal)
        .Select(value => Capture(value)).ToArray();

    internal DaggerfallMerchantView Read(DaggerfallMerchantProviderContext context, string result = "", string? dialogueRevision = null)
    {
        Binding binding = Ensure(context);
        if (context.Provider.Service == "buy-potions" && dialogueRevision is not null && binding.PotionVisit != dialogueRevision)
        {
            binding.PotionVisit = dialogueRevision;
            binding.PotionStockRoll = checked(++_nextRequest);
            Restock(binding);
        }
        return Project(binding, result, dialogueRevision);
    }

    /// <summary>The quote (total and line-by-line breakdown) for this many of a row, or null when it cannot be quoted (#11158).</summary>
    internal DaggerfallTradeQuote? TradeQuote(DaggerfallMerchantProviderContext context, string revision, string itemKey, bool buying, ulong quantity)
    {
        Binding binding = Ensure(context);
        if (!RevisionMatches(binding, revision)) return null;
        DaggerfallItemOwner owner = buying ? DaggerfallItemOwner.Merchant(binding.MerchantContainerId) : DaggerfallItemOwner.Player;
        if (!TrySelection(owner, itemKey, quantity, out _, out DaggerfallTradeLine line)) return null;
        return Quote(binding, buying ? DaggerfallTradeSide.BuyFromMerchant : DaggerfallTradeSide.SellToMerchant, line);
    }

    /// <summary>The total a trade of this many of a row costs (buying) or pays (selling), or null when it cannot be quoted.</summary>
    internal long? TradeTotal(DaggerfallMerchantProviderContext context, string revision, string itemKey, bool buying, ulong quantity) =>
        TradeQuote(context, revision, itemKey, buying, quantity)?.Total;

    /// <param name="confirmed">
    /// Whether the player confirmed the trade. A trade of <see cref="LargeTradeGold"/> or more is refused unconfirmed,
    /// so the confirmation does not rest on the screen's arithmetic.
    /// </param>
    internal DaggerfallMerchantResult Buy(DaggerfallMerchantProviderContext context, string revision, string itemKey, ulong quantity, bool confirmed = true)
    {
        var guildService = BuyGuildService(context.Provider.Service);
        var potionGuild = guildService is { } serviceId ? ConcreteGuildProvider(context, serviceId) : null;
        if (guildService is not null && potionGuild is not { CanUse: true }) return Refused("ProviderUnavailable");
        Binding binding = Ensure(context);
        if (!RevisionMatches(binding, revision)) return Refused("Stale");
        DaggerfallItemOwner merchantOwner = DaggerfallItemOwner.Merchant(binding.MerchantContainerId);
        if (!TrySelection(merchantOwner, itemKey, quantity, out DaggerfallContainerSelection selection, out DaggerfallTradeLine line))
            return Refused("ItemUnavailable");
        if (line.Definition.Id.Value == "template-274" && guildService is not null
            && ConcreteGuildProvider(context with { Provider = context.Provider with { Service = "buy-soulgems" } }, DaggerfallConcreteGuildService.BuySoulgems) is not { CanUse: true })
            return Refused("InsufficientRank");
        DaggerfallTradeQuote? trade = Quote(binding, DaggerfallTradeSide.BuyFromMerchant, line);
        if (trade is null) return Refused("QuoteUnavailable");
        if (!confirmed && trade.Total >= LargeTradeGold) return Refused("ConfirmationRequired");
        DaggerfallServiceRequest request = new(RequestId(binding, "buy", itemKey, revision), binding.Context.Provider);
        DaggerfallServiceEligibility eligibility = binding.Context.IsRoadCaravan ? RoadCaravanEligibility : OpenEligibility;
        if (potionGuild is not null)
        {
            potionGuild.Definition.TryGetService(guildService!.Value, out var service);
            eligibility = new(service.RequiresMembership, service.MinimumRank ?? 0, potionGuild.Definition.FactionId);
        }
        DaggerfallServiceQuoteResult quote = _services.Quote(request, eligibility, new(checked((ulong)Math.Max(0, trade.Total))));
        if (quote.Quote is null) return Refused(quote.Outcome.Denial.ToString());
        DaggerfallServiceOutcome payment = _services.CommitTransfer(quote.Quote, new DaggerfallContainer(binding.MerchantOwner),
            Purchases(binding, "daggerfall.player.purchase", joins: true), selection, playerPays: true);
        if (!payment.Accepted) return Refused(payment.Denial.ToString());
        RetireGeneratedSelection(binding, selection);
        RecordTradeSkill();
        return new(true, "Purchased", payment.PaidGold);
    }

    internal DaggerfallMerchantResult Sell(DaggerfallMerchantProviderContext context, string revision, string itemKey, ulong quantity, bool confirmed = true)
    {
        Binding binding = Ensure(context);
        if (!RevisionMatches(binding, revision)) return Refused("Stale");
        if (!TrySelection(DaggerfallItemOwner.Player, itemKey, quantity, out DaggerfallContainerSelection selection, out DaggerfallTradeLine line))
            return Refused("ItemUnavailable");
        if (selection.UniqueEntityId is ulong wornSellEntity && _containers.IsEquipped(_inventory.Component.Owner, new EntityId(wornSellEntity)))
            return Refused(nameof(DaggerfallServiceDenial.ItemEquipped));
        if (_exits.Refusal(line.Metadata) is not null) return Refused("QuestItem");
        if (!CanSellToProvider(binding.Context, line.Metadata)) return Refused("ItemNotAccepted");
        DaggerfallTradeQuote? trade = Quote(binding, DaggerfallTradeSide.SellToMerchant, line);
        if (trade is null) return Refused("QuoteUnavailable");
        if (!confirmed && trade.Total >= LargeTradeGold) return Refused("ConfirmationRequired");
        DaggerfallServiceItemReference item = line.Metadata.Owner == DaggerfallItemOwner.Player && selection.UniqueEntityId is ulong uniqueEntity
            ? new(_containers.Entities.IdentityOf(new EntityId(uniqueEntity)).Value, line.Definition.Id.Value, line.Metadata.CurrentCondition)
            : new(0, line.Definition.Id.Value, line.Metadata.CurrentCondition, selection.Stack!.Value, quantity);
        DaggerfallServiceRequest request = new(RequestId(binding, "sell", itemKey, revision), binding.Context.Provider, item);
        DaggerfallServiceEligibility eligibility = binding.Context.IsRoadCaravan ? RoadCaravanEligibility : OpenEligibility;
        if (context.Provider.Service == "sell-magic-items")
        {
            var guild = ConcreteGuildProvider(context, DaggerfallConcreteGuildService.SellMagicItems)!;
            guild.Definition.TryGetService(DaggerfallConcreteGuildService.SellMagicItems, out var service);
            eligibility = new(service.RequiresMembership, service.MinimumRank ?? 0, guild.Definition.FactionId);
        }
        DaggerfallServiceQuoteResult quote = _services.Quote(request, eligibility, new(checked((ulong)Math.Max(0, trade.Total))), playerPays: false);
        if (quote.Quote is null) return Refused(quote.Outcome.Denial.ToString());
        DaggerfallServiceOutcome payment = _services.CommitTransfer(quote.Quote, new DaggerfallContainer(_inventory.Component.Owner),
            new Arrivals(this, binding.MerchantOwner, $"daggerfall.merchant.{binding.MerchantContainerId}.acquired", joins: false), selection, playerPays: false);
        if (!payment.Accepted) return Refused(payment.Denial.ToString());
        RecordTradeSkill();
        return new(true, "Sold", payment.PaidGold);
    }

    internal DaggerfallMerchantResult RequestRepair(DaggerfallMerchantProviderContext context, string revision, string itemKey)
    {
        Binding binding = Ensure(context);
        if (!RevisionMatches(binding, revision)) return Refused("Stale");
        if (!TrySelection(DaggerfallItemOwner.Player, itemKey, 1, out DaggerfallContainerSelection selection, out DaggerfallTradeLine line)
            || selection.UniqueEntityId is not ulong itemEntity || line.Metadata.MaximumCondition == 0)
            return Refused("ItemUnavailable");
        if (_containers.IsEquipped(_inventory.Component.Owner, new EntityId(itemEntity)))
            return Refused(nameof(DaggerfallServiceDenial.ItemEquipped));
        if (_exits.Refusal(line.Metadata) is not null) return Refused("QuestItem");
        ulong itemId = _containers.Entities.IdentityOf(new EntityId(itemEntity)).Value;
        if (line.Metadata.CurrentCondition == line.Metadata.MaximumCondition) return Refused("AlreadyRepaired");
        DaggerfallConcreteGuildServiceRuntimeDecision? guild = ConcreteGuildProvider(context, DaggerfallConcreteGuildService.Repair);
        // Generic Armorer, GeneralStore, and WeaponSmith providers use this same transaction
        // contract without Fighters membership. Guild repair remains the richer path below, with
        // its canonical membership gate and rank-based price reduction.
        if (guild is null && !IsGenericRepairProvider(context)) return Refused("ProviderUnavailable");
        if (guild is { CanUse: false }) return Refused(GuildRefusal(guild));
        int cost = RepairCost(binding, line.Definition, line.Metadata, guild);
        long due = checked(CurrentMinute() + Math.Max(1, (DaggerfallRegionalEconomyPolicy.CalculateItemRepairTime(
            line.Metadata.CurrentCondition, line.Metadata.MaximumCondition) + DaggerfallCalendar.SecondsPerMinute - 1) / DaggerfallCalendar.SecondsPerMinute));
        string requestId = RequestId(binding, "repair", itemKey, revision);
        DaggerfallServiceRequest request = new(requestId, binding.Context.Provider,
            new(itemId, line.Definition.Id.Value, line.Metadata.CurrentCondition));
        DaggerfallServiceQueuedWork work = new(requestId, binding.Context.Provider.Service, binding.Context.Provider, due);
        DaggerfallServiceQuoteResult quote = _services.Quote(request, OpenEligibility, new(checked((ulong)Math.Max(0, cost))), queuedWork: work);
        if (quote.Quote is null) return Refused(quote.Outcome.Denial.ToString());
        DaggerfallServiceOutcome accepted = _services.CommitTransfer(quote.Quote, new DaggerfallContainer(_inventory.Component.Owner),
            new DaggerfallContainer(binding.CustodyOwner), selection, playerPays: true);
        if (!accepted.Accepted) return Refused(accepted.Denial.ToString());
        binding.Repairs[requestId] = new(requestId, itemId, line.Definition.Id.Value, due, accepted.PaidGold);
        _repairPromises.Give($"repair {line.Definition.Id.Value}", Owner.Of($"shop:{binding.Context.Key}"), Owner.Of("player"),
            CurrentMinute(), due, $"repair:{requestId}");
        RecordTradeSkill();
        return new(true, "RepairAccepted", accepted.PaidGold);
    }

    internal DaggerfallMerchantResult CollectRepair(DaggerfallMerchantProviderContext context, string revision, string requestId)
    {
        Binding binding = Ensure(context);
        if (!RevisionMatches(binding, revision)) return Refused("Stale");
        if (string.IsNullOrWhiteSpace(requestId) || !binding.Repairs.TryGetValue(requestId, out DaggerfallMerchantRepairSave? order))
            return Refused("RepairUnavailable");
        DaggerfallServiceQueuedWork? pending = _services.Pending.SingleOrDefault(value => value.Id == requestId);
        if (pending is null) return Refused("RepairUnavailable");
        if (CurrentMinute() < pending.CompletesAtMinute) return Refused("RepairNotReady");
        DaggerfallServiceDenial availability = _services.ProviderAvailable(pending.Provider);
        if (availability != DaggerfallServiceDenial.None) return Refused(availability.ToString());
        DaggerfallItemInstanceMetadata metadata = _instances.RequireUnique(order.DurableItemId);
        if (metadata.Owner != DaggerfallItemOwner.RepairCustody(binding.CustodyContainerId)) return Refused("RepairUnavailable");
        _ = _conditions.Repair(order.DurableItemId, metadata.Owner);
        using (DaggerfallContainerEdit edit = _containers.Edit())
        {
            edit.MoveUnique(new DaggerfallContainer(binding.CustodyOwner), new DaggerfallContainer(_inventory.Component.Owner),
                _containers.Entities.Resolve(new(DurableIdentityKind.Item, order.DurableItemId)));
            if (!edit.Publish()) return Refused("RepairUnavailable");
        }
        DaggerfallServiceOutcome completed = _services.CompletePending(requestId);
        if (!completed.Accepted) return Refused(completed.Denial.ToString());
        _repairPromises.SettleAt(CurrentMinute());
        if (_repairPromises.About($"repair:{requestId}") is { } promise)
            _repairPromises.End(promise.Number);
        binding.Repairs.Remove(requestId);
        return new(true, "RepairCollected");
    }

    internal DaggerfallMerchantResult Identify(DaggerfallMerchantProviderContext context, string revision, string itemKey)
    {
        Binding binding = Ensure(context);
        if (!RevisionMatches(binding, revision)) return Refused("Stale");
        if (!TrySelection(DaggerfallItemOwner.Player, itemKey, 1, out DaggerfallContainerSelection selection, out DaggerfallTradeLine line))
            return Refused("ItemUnavailable");
        if (selection.UniqueEntityId is not ulong itemEntity || !line.Metadata.HasEnchantment || line.Metadata.Identified)
            return Refused("AlreadyIdentified");
        ulong itemId = _containers.Entities.IdentityOf(new EntityId(itemEntity)).Value;
        DaggerfallConcreteGuildServiceRuntimeDecision? guild = ConcreteGuildProvider(context, DaggerfallConcreteGuildService.Identify);
        if (guild is null) return Refused("ProviderUnavailable");
        if (guild is { CanUse: false }) return Refused(GuildRefusal(guild));
        int cost = IdentifyCost(binding, line.Definition, line.Metadata);
        string requestId = RequestId(binding, "identify", itemKey, revision);
        DaggerfallServiceRequest request = new(requestId, binding.Context.Provider,
            new(itemId, line.Definition.Id.Value, line.Metadata.CurrentCondition));
        DaggerfallServiceQuoteResult quote = _services.Quote(request, OpenEligibility, new(checked((ulong)Math.Max(0, cost))));
        if (quote.Quote is null) return Refused(quote.Outcome.Denial.ToString());
        DaggerfallServiceOutcome paid = _services.Commit(quote.Quote);
        if (!paid.Accepted) return Refused(paid.Denial.ToString());
        _ = _conditions.Identify(new WorldRpg.Kit.Inventory.UniqueInventoryItem(itemEntity, new InventoryItemId(line.Definition.Id.Value)));
        RecordTradeSkill();
        return new(true, "Identified", paid.PaidGold);
    }

    internal DaggerfallMerchantResult Shoplift(DaggerfallMerchantProviderContext context, string revision, string itemKey, ulong quantity)
    {
        if (BuyGuildService(context.Provider.Service) is not null) return Refused("ServiceUnavailable");
        Binding binding = Ensure(context);
        if (!RevisionMatches(binding, revision)) return Refused("Stale");
        DaggerfallItemOwner merchantOwner = DaggerfallItemOwner.Merchant(binding.MerchantContainerId);
        if (!TrySelection(merchantOwner, itemKey, quantity, out DaggerfallContainerSelection selection, out DaggerfallTradeLine line))
            return Refused("ItemUnavailable");
        // DaggerfallTradeWindow only attempts a theft when the current buy-mode cost is
        // positive.  Recompute that quote for the selected quantity before consuming the
        // pickpocket attempt or moving any property; a zero quote is not a stealable item.
        DaggerfallTradeQuote? trade = Quote(binding, DaggerfallTradeSide.BuyFromMerchant, line);
        if (trade is null || trade.Total <= 0) return Refused("QuoteUnavailable");
        string operation = RequestId(binding, "shoplift", itemKey, revision);
        if (_crime.HasAttempt(operation)) return Refused("AlreadyAttempted");
        int pickpocket = Math.Clamp(_playerStats.GetStat(StatId.Parse("pickpocket")).ValueInt, 0, 100);
        int chance = DaggerfallCrimePolicy.CalculateShopliftingChance(pickpocket, binding.Context.Quality,
            DaggerfallCrimePolicy.TheftWeight(line.Definition) * quantity, 1);
        int roll = checked((int)_random.DrawKeyed(new KeyedRngRequest(RandomSeed, RandomScope,
            $"{binding.Context.Key}:{revision}:{itemKey}", 0, 99)).Value);
        long minute = CurrentMinute();
        _ = _skillUses.Record(new("pickpocket", DaggerfallSkillUseReason.ShopliftingAttempt, DaggerfallSkillUseOutcome.Attempted));
        bool caught = roll < chance;
        DaggerfallCrimeWitnessEvidence witnesses = _crimeWitnesses();
        DaggerfallNpc? shopkeeper = _npcs.TryGet(binding.Context.Provider.NpcId, out DaggerfallNpc? foundShopkeeper) ? foundShopkeeper : null;
        DaggerfallCrimeVictimContext victim = new(
            ActorId: binding.Context.Provider.NpcId,
            FactionId: shopkeeper is { Appearance.FactionId: > 0 } ? shopkeeper.Appearance.FactionId : null,
            BuildingKey: $"{binding.Context.BlockX}/{binding.Context.BlockY}/{binding.Context.BuildingIndex}",
            DisplayName: shopkeeper?.DisplayName,
            Region: binding.Context.Provider.Site.Region,
            Location: binding.Context.Provider.Site.Location,
            BuildingType: binding.Context.BuildingType);
        DaggerfallCrimeWitnessEvidence reportingWitnesses = _evaluateWitnesses is not null
            ? _evaluateWitnesses(operation, DaggerfallCrimeKind.Theft, victim, witnesses)
            : witnesses;
        if (caught)
        {
            _crime.RecordAttempt(new(operation, DaggerfallCrimeAction.Shoplifting, DaggerfallActorIdentity.PlayerEntityId,
                binding.MerchantContainerId, binding.Context.Provider.Site.Region, minute,
                DaggerfallCrimeAttemptOutcome.Failed, witnesses));
            _crime.RecordIncident(new(operation, DaggerfallCrimeKind.Theft, DaggerfallCrimeStage.Attempted,
                DaggerfallActorIdentity.PlayerEntityId, binding.MerchantContainerId, binding.Context.Provider.Site.Region,
                minute, DaggerfallCrimeTargetKind.Other, reportingWitnesses, DaggerfallCrimeGuildCredit.None, Reported: true));
            return Refused("Caught");
        }
        using (DaggerfallContainerEdit edit = _containers.Edit())
        {
            ContainerMove stolen = edit.Move(new DaggerfallContainer(binding.MerchantOwner), Purchases(binding, "daggerfall.player.stolen", joins: false), selection);
            if (!edit.Publish())
            {
                _crime.RecordAttempt(new(operation, DaggerfallCrimeAction.Shoplifting, DaggerfallActorIdentity.PlayerEntityId,
                    binding.MerchantContainerId, binding.Context.Provider.Site.Region, minute,
                    DaggerfallCrimeAttemptOutcome.Failed, witnesses));
                return Refused("Capacity");
            }
            MarkStolen(stolen);
        }
        RetireGeneratedSelection(binding, selection);
        _crime.RecordAttempt(new(operation, DaggerfallCrimeAction.Shoplifting, DaggerfallActorIdentity.PlayerEntityId,
            binding.MerchantContainerId, binding.Context.Provider.Site.Region, minute,
            DaggerfallCrimeAttemptOutcome.PropertyTransferred, witnesses));
        _ = _crime.RecordIncident(new(operation, DaggerfallCrimeKind.Theft, DaggerfallCrimeStage.Completed,
            DaggerfallActorIdentity.PlayerEntityId, binding.MerchantContainerId, binding.Context.Provider.Site.Region, minute,
            DaggerfallCrimeTargetKind.Other, reportingWitnesses, DaggerfallCrimeGuildCredit.Thieving));
        return new(true, "Stolen");
    }

    private static DaggerfallMerchantResult Refused(string outcome) => new(false, outcome);

    private const int WitchesFestival = 43;

    private DaggerfallConcreteGuildServiceRuntimeDecision? ConcreteGuildProvider(
        DaggerfallMerchantProviderContext context, DaggerfallConcreteGuildService service)
    {
        DaggerfallNpc npc = _npcs.Require(context.Provider.NpcId);
        DaggerfallConcreteGuildDefinition? guild = DaggerfallConcreteGuildCatalog.All
            .Where(candidate => candidate.TryGetService(service, out DaggerfallConcreteGuildServiceDefinition? definition)
                && definition.ProviderFactionId == npc.Appearance.FactionId)
            .SingleOrDefault();
        return guild is null
            ? null
            : _concreteGuildServices.Evaluate(guild.FactionId, service,
                checked((int)_calendar().DayNumber),
                new DaggerfallConcreteGuildServiceInput(context.Provider, context.Provider.Site.Region));
    }

    private bool IsGenericRepairProvider(DaggerfallMerchantProviderContext context) =>
        StringComparer.Ordinal.Equals(context.Provider.Service, "repair") && OffersGenericRepair(context);

    /// <summary>
    /// Whether this provider repairs without a guild: a generic repair shop whose NPC offers repair. The
    /// merchant window is opened as the shop's trade service, so the quote asks this rather than which
    /// service the window was opened for.
    /// </summary>
    private bool OffersGenericRepair(DaggerfallMerchantProviderContext context) =>
        DaggerfallNpcServiceFacts.IsGenericRepairShop(context.BuildingType)
        && _npcs.Require(context.Provider.NpcId).Services.Contains("repair", StringComparer.Ordinal);

    /// <summary>The price this provider asks to repair an item, with a Fighters Guild member's rank reduction and exact breakdown (#11158).</summary>
    private (int Cost, DaggerfallPriceBreakdown Breakdown) QuoteRepair(Binding binding, DaggerfallItemDefinition definition,
        DaggerfallItemInstanceMetadata metadata, DaggerfallConcreteGuildServiceRuntimeDecision? guild)
    {
        int region = binding.Context.Provider.Site.Region;
        int regionalFactor = _regionalPrices.AdjustmentForRegion(region);
        int neutralCost = DaggerfallRegionalEconomyPolicy.CalculateItemRepairCost(definition.Value, binding.Context.Quality,
            metadata.CurrentCondition, metadata.MaximumCondition, region, DaggerfallRegionalEconomyPolicy.NeutralRegionalAdjustment);
        int regionalCost = DaggerfallRegionalEconomyPolicy.CalculateItemRepairCost(definition.Value, binding.Context.Quality,
            metadata.CurrentCondition, metadata.MaximumCondition, region, regionalFactor);
        int cost = regionalCost;
        List<DaggerfallPriceLine> steps = [];
        if (regionalCost != neutralCost)
        {
            string place = _definitions.BuildingNames.RegionName(region);
            string label = string.IsNullOrWhiteSpace(place) ? "regional market" : $"regional market in {place.Trim()}";
            steps.Add(new(label, regionalCost - neutralCost,
                DaggerfallPriceBreakdown.FormatSignedPercentFromThousandths(regionalFactor - DaggerfallRegionalEconomyPolicy.NeutralRegionalAdjustment)));
        }
        if (guild is { Definition.FactionId: DaggerfallConcreteGuildCatalog.FightersFactionId, CanUse: true })
        {
            int discounted = DaggerfallConcreteGuildPolicy.FightersRepairCost(cost, guild.Membership.Rank);
            if (discounted != cost)
                steps.Add(new("Fighters Guild member discount", discounted - cost));
            cost = discounted;
        }
        return (cost, new DaggerfallPriceBreakdown("Base repair fee", neutralCost, steps, cost));
    }

    private int RepairCost(Binding binding, DaggerfallItemDefinition definition, DaggerfallItemInstanceMetadata metadata,
        DaggerfallConcreteGuildServiceRuntimeDecision? guild) =>
        QuoteRepair(binding, definition, metadata, guild).Cost;

    /// <summary>
    /// The price this provider asks to identify an item, with exact breakdown (#11158). The donor makes identification
    /// free during Witches Festival. Mages Guild does not override ReducedIdentifyCost, so its canonical service
    /// admission changes eligibility and provider identity while leaving the ordinary cost unchanged outside that holiday.
    /// </summary>
    private (int Cost, DaggerfallPriceBreakdown Breakdown) QuoteIdentify(Binding binding, DaggerfallItemDefinition definition,
        DaggerfallItemInstanceMetadata metadata)
    {
        int region = binding.Context.Provider.Site.Region;
        int baseCost = DaggerfallRegionalEconomyPolicy.CalculateItemIdentifyCost(IdentifySourceValue(definition, metadata));
        if (_calendar().GetHolidayId(region) == WitchesFestival)
        {
            DaggerfallPriceLine[] holidaySteps = baseCost != 0
                ? [new DaggerfallPriceLine("Witches Festival (free identification)", -baseCost, "\u2212100%")]
                : [];
            return (0, new DaggerfallPriceBreakdown("Base identification fee", baseCost, holidaySteps, 0));
        }
        if (_magicServiceQuote is not null)
            return _magicServiceQuote(region, baseCost, "Base identification fee");
        int finalCost = _magicServicePrice?.Invoke(region, baseCost) ?? baseCost;
        DaggerfallPriceLine[] steps = finalCost != baseCost
            ? [new DaggerfallPriceLine("Magic service surcharge", finalCost - baseCost)]
            : [];
        return (finalCost, new DaggerfallPriceBreakdown("Base identification fee", baseCost, steps, finalCost));
    }

    private int IdentifyCost(Binding binding, DaggerfallItemDefinition definition, DaggerfallItemInstanceMetadata metadata) =>
        QuoteIdentify(binding, definition, metadata).Cost;

    private static string GuildRefusal(DaggerfallConcreteGuildServiceRuntimeDecision decision) =>
        !decision.Policy.Eligible ? decision.Policy.Denial.ToString()
        : decision.ProviderDenial != DaggerfallServiceDenial.None ? decision.ProviderDenial.ToString()
        : "ServiceUnavailable";

    private DaggerfallMerchantView Project(Binding binding, string result, string? dialogueRevision)
    {
        InventoryView stock = _containers.Read(binding.MerchantOwner);
        InventoryView player = _inventory.Read();
        DaggerfallNpc npc = _npcs.Require(binding.Context.Provider.NpcId);
        DaggerfallMerchantItemView[] stockRows = Rows(stock, DaggerfallItemOwner.Merchant(binding.MerchantContainerId), binding, buying: true);
        if (binding.Context.Provider.Service == "buy-magic-items"
            && ConcreteGuildProvider(binding.Context with { Provider = binding.Context.Provider with { Service = "buy-soulgems" } }, DaggerfallConcreteGuildService.BuySoulgems) is not { CanUse: true })
            stockRows = stockRows.Where(row => row.Definition != "template-274").ToArray();
        bool repairService = npc.Services.Contains("repair", StringComparer.Ordinal);
        bool identifyService = npc.Services.Contains("identify", StringComparer.Ordinal);
        DaggerfallConcreteGuildServiceRuntimeDecision? repairGuild = repairService ? ConcreteGuildProvider(binding.Context, DaggerfallConcreteGuildService.Repair) : null;
        DaggerfallMerchantItemView[] playerRows = Rows(player, DaggerfallItemOwner.Player, binding, buying: false,
            // A cost is quoted where the matching action would be admitted: a guild repairer the player
            // may use or a generic repair shop, and an identifier whose guild service admits the player.
            quoteRepair: repairService && (repairGuild is { CanUse: true } || repairGuild is null && OffersGenericRepair(binding.Context)),
            repairGuild: repairGuild,
            quoteIdentify: identifyService && ConcreteGuildProvider(binding.Context, DaggerfallConcreteGuildService.Identify) is { CanUse: true });
        long now = CurrentMinute();
        DaggerfallRepairView[] repairs = binding.Repairs.Values.OrderBy(value => value.DueMinute).ThenBy(value => value.RequestId, StringComparer.Ordinal)
            .Select(value => new DaggerfallRepairView(value.RequestId, value.DurableItemId, value.Definition, value.DueMinute,
                now >= value.DueMinute, RepairLabel(value), now >= value.DueMinute ? "Ready to collect"
                    : "Ready in " + DaggerfallCalendar.DescribeDuration(checked((value.DueMinute - now) * DaggerfallCalendar.SecondsPerMinute)))).ToArray();
        string merchantRevision = MakeRevision(binding);
        string revision = string.IsNullOrWhiteSpace(dialogueRevision) ? merchantRevision : $"{dialogueRevision}|{merchantRevision}";
        bool canBuy = npc.Services.Any(value => value is "shop" or "merchant" or "buy-items")
            || BuyGuildService(binding.Context.Provider.Service) is { } buyService && ConcreteGuildProvider(binding.Context, buyService) is { CanUse: true };
        bool canSell = npc.Services.Any(value => value is "shop" or "merchant" or "sell-items")
            || binding.Context.Provider.Service == "sell-magic-items" && ConcreteGuildProvider(binding.Context, DaggerfallConcreteGuildService.SellMagicItems) is { CanUse: true };
        bool canRepair = repairService;
        bool canIdentify = identifyService;
        return new(revision, npc.DisplayName ?? npc.Role, binding.Context.Quality, _currency.Read().Gold,
            canBuy, canSell, canRepair, canIdentify, stockRows, playerRows, repairs, result, BuyGuildService(binding.Context.Provider.Service) is null && binding.Context.Provider.Service != "sell-magic-items");
    }

    /// <summary>The name a repair order shows: the item in custody, as the merchant rows name items.</summary>
    private string RepairLabel(DaggerfallMerchantRepairSave order)
    {
        DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(order.Definition));
        try { return ItemLabel(definition, _instances.RequireUnique(order.DurableItemId)); }
        catch (InvalidOperationException) { return definition.Template?.Name ?? definition.Id.Value; }
    }

    private DaggerfallMerchantItemView[] Rows(InventoryView inventory, DaggerfallItemOwner owner, Binding binding, bool buying,
        bool quoteRepair = false, DaggerfallConcreteGuildServiceRuntimeDecision? repairGuild = null, bool quoteIdentify = false)
    {
        // Costs and their breakdowns are quoted only for the player's rows, and only for services this provider offers.
        (ulong? Cost, DaggerfallPriceBreakdown? Breakdown) Repair(DaggerfallItemDefinition definition, DaggerfallItemInstanceMetadata metadata)
        {
            if (!quoteRepair || metadata.MaximumCondition <= 0 || metadata.CurrentCondition >= metadata.MaximumCondition)
                return (null, null);
            (int cost, DaggerfallPriceBreakdown breakdown) = QuoteRepair(binding, definition, metadata, repairGuild);
            return (checked((ulong)Math.Max(0, cost)), breakdown);
        }
        (ulong? Cost, DaggerfallPriceBreakdown? Breakdown) Identify(DaggerfallItemDefinition definition, DaggerfallItemInstanceMetadata metadata)
        {
            if (!quoteIdentify || !metadata.HasEnchantment || metadata.Identified)
                return (null, null);
            (int cost, DaggerfallPriceBreakdown breakdown) = QuoteIdentify(binding, definition, metadata);
            return (checked((ulong)Math.Max(0, cost)), breakdown);
        }
        List<DaggerfallMerchantItemView> rows = [];
        foreach (InventoryStack stack in inventory.Stacks.OrderBy(value => value.Id.Value, StringComparer.Ordinal))
        {
            DaggerfallItemInstanceMetadata metadata = _instances.RequireStack(owner, stack.Id);
            DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(stack.Definition.Value));
            // The player's gold is the purse the trade is paid from, stated as the gold carried, never an item on offer.
            if (!buying && DaggerfallEncumbrancePolicy.IsGold(definition)) continue;
            // The projection field is UnitPrice. The caller supplies its selected quantity to
            // Quote during the action, so a stack row must price one item here rather than
            // displaying the total for the complete stock beside a one-item control.
            DaggerfallTradeQuote? tradeQuote = Quote(binding, buying ? DaggerfallTradeSide.BuyFromMerchant : DaggerfallTradeSide.SellToMerchant,
                new(definition, metadata, 1));
            ulong price = tradeQuote is { Total: >= 0 } ? checked((ulong)tradeQuote.Total) : 0;
            string? refusal = buying ? null : _exits.Refusal(metadata);
            rows.Add(new("stack:" + stack.Id.Value, definition.Id.Value, ItemLabel(definition, metadata), stack.Quantity, price,
                metadata.CurrentCondition, metadata.MaximumCondition, metadata.Identified, metadata.Stolen,
                buying, !buying && refusal is null && CanSellToProvider(binding.Context, metadata),
                IconMetadata: metadata, Refusal: refusal, PriceBreakdown: tradeQuote?.Breakdown));
        }
        foreach (EngineUniqueInventoryItem item in inventory.UniqueItems.OrderBy(value => value.Entity.Value))
        {
            ulong id = _containers.Entities.IdentityOf(item.Entity).Value;
            DaggerfallItemInstanceMetadata metadata = _instances.RequireUnique(id);
            DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(item.Definition.Value));
            DaggerfallTradeQuote? tradeQuote = Quote(binding, buying ? DaggerfallTradeSide.BuyFromMerchant : DaggerfallTradeSide.SellToMerchant,
                new(definition, metadata, 1));
            ulong price = tradeQuote is { Total: >= 0 } ? checked((ulong)tradeQuote.Total) : 0;
            // A quest item its quest keeps can be neither sold nor handed over for repair; the row says why.
            string? refusal = buying ? null : _exits.Refusal(metadata);
            (ulong? repairCost, DaggerfallPriceBreakdown? repairBreakdown) = refusal is null ? Repair(definition, metadata) : (null, null);
            (ulong? identifyCost, DaggerfallPriceBreakdown? identifyBreakdown) = Identify(definition, metadata);
            rows.Add(new("unique:" + id, definition.Id.Value, ItemLabel(definition, metadata), 1, price,
                metadata.CurrentCondition, metadata.MaximumCondition, metadata.Identified, metadata.Stolen,
                buying, !buying && refusal is null && CanSellToProvider(binding.Context, metadata),
                repairCost, identifyCost, metadata, refusal, tradeQuote?.Breakdown, repairBreakdown, identifyBreakdown));
        }
        return [.. rows];
    }

    private string ItemLabel(DaggerfallItemDefinition definition, DaggerfallItemInstanceMetadata metadata) =>
        Presentation.DaggerfallItemNames.Label(_definitions, definition, metadata);

    private DaggerfallTradeQuote? Quote(Binding binding, DaggerfallTradeSide side, DaggerfallTradeLine line)
    {
        DaggerfallNpc npc = _npcs.Require(binding.Context.Provider.NpcId);
        DaggerfallTradeReactionBreakdown reaction = _social.DescribeTradeReactionForNpc(npc);
        int pricingRegion = binding.Context.PricingRegion ?? binding.Context.Provider.Site.Region;
        DaggerfallTradeQuoteResult quote = _tradeQuotes.Quote(side, [line], binding.Context.Quality,
            Math.Clamp(_playerStats.GetStat(StatId.Parse("mercantile")).ValueInt, 0, 100),
            Math.Clamp(_playerStats.GetStat(StatId.Parse("personality")).ValueInt, 0, 100), reaction.Total,
            pricingRegion, binding.Context.PricingOriginRegion, reaction);
        return quote.Quote;
    }

    private ulong Price(Binding binding, DaggerfallTradeSide side, DaggerfallTradeLine line) =>
        Quote(binding, side, line) is { Total: >= 0 } quote ? checked((ulong)quote.Total) : 0;

    private static DaggerfallConcreteGuildService? BuyGuildService(string service) => service switch
    {
        "buy-potions" => DaggerfallConcreteGuildService.BuyPotions,
        "buy-magic-items" => DaggerfallConcreteGuildService.BuyMagicItems,
        "buy-soulgems" => DaggerfallConcreteGuildService.BuySoulgems,
        _ => null,
    };

    private bool CanSellToProvider(DaggerfallMerchantProviderContext context, DaggerfallItemInstanceMetadata metadata)
    {
        if (context.Provider.Service == "sell-magic-items")
            return metadata.HasEnchantment && ConcreteGuildProvider(context, DaggerfallConcreteGuildService.SellMagicItems) is { CanUse: true };
        int buildingType = context.BuildingType;
        // Pawn shops are the admitted fence for stolen goods; weapon smiths retain their
        // ordinary armor/weapon buying policy and do not launder stolen provenance.
        if (metadata.Stolen && buildingType != 12) return false;
        DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(metadata.ItemId));
        string[] accepted = buildingType switch
        {
            0 => ["Gems", "CreatureIngredients1", "CreatureIngredients2", "CreatureIngredients3", "PlantIngredients1", "PlantIngredients2", "MiscellaneousIngredients1", "MiscellaneousIngredients2", "MetalIngredients"],
            2 => ["Armor", "Weapons"],
            5 => ["Books"],
            6 => ["MensClothing", "WomensClothing"],
            7 => ["Furniture"],
            8 => ["Gems", "Jewellery"],
            9 => ["Books", "MensClothing", "WomensClothing", "Transportation", "Jewellery", "Weapons", "UselessItems2"],
            12 => ["Armor", "Books", "MensClothing", "WomensClothing", "Gems", "Jewellery", "ReligiousItems", "Weapons", "UselessItems2", "Paintings"],
            13 => ["Armor", "Weapons"],
            _ => [],
        };
        return definition.Template?.Groups.Any(group => accepted.Contains(group, StringComparer.Ordinal)) == true;
    }

    private bool TrySelection(DaggerfallItemOwner owner, string itemKey, ulong quantity,
        out DaggerfallContainerSelection selection, out DaggerfallTradeLine line)
    {
        selection = null!;
        line = null!;
        if (string.IsNullOrWhiteSpace(itemKey) || quantity == 0) return false;
        EntityId entity = owner == DaggerfallItemOwner.Player ? _inventory.Component.Owner : OwnerEntity(owner);
        InventoryView view;
        try { view = _containers.Read(entity); }
        catch (InvalidOperationException) { return false; }
        if (itemKey.StartsWith("stack:", StringComparison.Ordinal))
        {
            InventoryStackId stack = InventoryStackId.Parse(itemKey[6..]);
            InventoryStack? found = view.Stacks.SingleOrDefault(value => value.Id == stack);
            if (found is not { } selected || selected.Quantity < quantity) return false;
            DaggerfallItemInstanceMetadata metadata;
            try { metadata = _instances.RequireStack(owner, stack); }
            catch (InvalidOperationException) { return false; }
            DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(selected.Definition.Value));
            selection = new(new InventoryItemId(selected.Definition.Value), quantity, Stack: stack);
            line = new(definition, metadata, quantity);
            return true;
        }
        if (!itemKey.StartsWith("unique:", StringComparison.Ordinal) || !ulong.TryParse(itemKey[7..], out ulong id)) return false;
        EntityId uniqueEntity;
        try { uniqueEntity = _containers.Entities.Resolve(new(DurableIdentityKind.Item, id)); }
        catch (KeyNotFoundException) { return false; }
        EngineUniqueInventoryItem? item = view.UniqueItems.SingleOrDefault(value => value.Entity == uniqueEntity);
        if (item is not { } selectedUnique || quantity != 1) return false;
        DaggerfallItemInstanceMetadata uniqueMetadata;
        try { uniqueMetadata = _instances.RequireUnique(id); }
        catch (InvalidOperationException) { return false; }
        if (uniqueMetadata.Owner != owner) return false;
        DaggerfallItemDefinition uniqueDefinition = _definitions.RequireItem(new DaggerfallItemId(selectedUnique.Definition.Value));
        selection = new(new InventoryItemId(selectedUnique.Definition.Value), 1, UniqueEntityId: uniqueEntity.Value);
        line = new(uniqueDefinition, uniqueMetadata, 1);
        return true;
    }

    /// <summary>The player's pack as this shop's goods arrive in it.</summary>
    private Arrivals Purchases(Binding binding, string prefix, bool joins) =>
        new(this, _inventory.Component.Owner, $"{prefix}.{binding.MerchantContainerId}", joins);

    /// <summary>Where a trade's goods arrive. A stack's new id counts up, as lists show stacks in the order of their ids.</summary>
    /// <param name="joins">Whether a stack goes to the first one like it, when there is one.</param>
    private sealed class Arrivals(DaggerfallMerchantService merchants, EntityId owner, string prefix, bool joins) : DaggerfallContainer(owner)
    {
        public override IEnumerable<InventoryStackId> FillOrder(InventoryView contents, InventoryStack arriving)
        {
            if (joins)
                foreach (InventoryStack held in contents.Stacks.Where(held => held.Definition == arriving.Definition).OrderBy(held => held.Id.Value, StringComparer.Ordinal))
                    yield return held.Id;
            InventoryStackId next;
            do next = InventoryStackId.Parse($"{prefix}.{checked(++merchants._nextRequest)}");
            while (contents.Stacks.Any(held => held.Id == next));
            yield return next;
        }
    }

    private void MarkStolen(ContainerMove taken)
    {
        DaggerfallItemOwner player = DaggerfallItemOwner.Player;
        foreach (StackMove stack in taken.Stacks) _instances.ReplaceStack(player, stack.To, _instances.RequireStack(player, stack.To) with { Stolen = true });
        foreach (EngineUniqueInventoryItem item in taken.UniqueItems)
        {
            ulong id = _containers.Entities.IdentityOf(item.Entity).Value;
            _instances.ReplaceUnique(id, _instances.RequireUnique(id) with { Stolen = true });
        }
    }

    private void RetireGeneratedSelection(Binding binding, DaggerfallContainerSelection selection)
    {
        if (selection.UniqueEntityId is ulong entity)
        {
            ulong unique = _containers.Entities.IdentityOf(new EntityId(entity)).Value;
            binding.GeneratedUniqueItems.Remove(unique);
            return;
        }
        if (selection.Stack is not InventoryStackId stack) return;
        if (!_containers.Read(binding.MerchantOwner).Stacks.Any(value => value.Id == stack))
            binding.GeneratedStacks.Remove(stack.Value);
    }

    private void RecordTradeSkill() => _ = _skillUses.Record(new("mercantile", DaggerfallSkillUseReason.MercantileTrade, DaggerfallSkillUseOutcome.Accepted));

    private DaggerfallMerchantProviderContext ContextFor(Binding binding) => binding.Context;

    private Binding Ensure(DaggerfallMerchantProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Provider.Validate();
        if (context.Quality is < DaggerfallRegionalEconomyPolicy.MinimumShopQuality or > DaggerfallRegionalEconomyPolicy.MaximumShopQuality)
            throw new ArgumentOutOfRangeException(nameof(context), "Merchant quality is outside the admitted range.");
        if (_bindings.TryGetValue(context.Key, out Binding? existing))
        {
            existing.Context = context;
            if (_calendar().DayNumber > existing.StockedDay) Restock(existing);
            return existing;
        }
        Binding binding = CreateEmpty(context, null);
        _bindings.Add(context.Key, binding);
        GenerateStock(binding);
        binding.StockedDay = _calendar().DayNumber;
        return binding;
    }

    private Binding CreateEmpty(DaggerfallMerchantProviderContext context, DaggerfallMerchantSave? saved)
    {
        long merchantId = saved?.MerchantContainerId ?? checked((long)_identities.Allocate(DurableIdentityKind.Container).Value);
        long custodyId = saved?.CustodyContainerId ?? checked((long)_identities.Allocate(DurableIdentityKind.Container).Value);
        return new()
        {
            Context = context,
            MerchantContainerId = merchantId,
            CustodyContainerId = custodyId,
            MerchantOwner = _containers.Create(ContainerIdentity(merchantId), DaggerfallItemContainers.Merchant),
            CustodyOwner = _containers.Create(ContainerIdentity(custodyId), DaggerfallItemContainers.RepairCustody),
            StockedDay = saved?.StockedDay ?? 0,
        };
    }

    private static DurableIdentityReference ContainerIdentity(long id) => new(DurableIdentityKind.Container, checked((ulong)id));

    private void GenerateStock(Binding binding)
    {
        List<DaggerfallNewItem> stock = [];
        string stockKey = $"{binding.Context.Key}:{_calendar().DayNumber}";
        if (binding.Context.Provider.Service == "buy-potions") stockKey += $":{binding.PotionStockRoll}";
        if (binding.Context.Provider.Service == "buy-potions")
        {
            for (int index = 0; index <= binding.Context.Quality; index++)
            {
                string key = $"{stockKey}:potion:{index}";
                int recipe = _definitions.Magic.ChoosePotionRecipe((low, high) => checked((int)_random.DrawKeyed(new KeyedRngRequest(RandomSeed, RandomScope, key + ":recipe", low, high)).Value));
                ulong quantity = checked((ulong)_random.DrawKeyed(new KeyedRngRequest(RandomSeed, RandomScope, key + ":quantity", 1, 4)).Value);
                var item = CreateItem(binding, "UselessItems1", 83, key, recipe) with { Quantity = quantity };
                AddGenerated(binding, item, stock, $"potion:{index}");
            }
        }
        else if (binding.Context.Provider.Service is "buy-magic-items" or "buy-soulgems")
        {
            int count = binding.Context.Quality / 2 + 2;
            if (binding.Context.Provider.Service == "buy-magic-items")
            {
                for (int index = 0; index < count; index++)
                {
                    var item = CreateItem(binding, "Magic", null, $"{stockKey}:magic:{index}");
                    AddGenerated(binding, item with { Metadata = item.Metadata with { Identified = true } }, stock, $"magic:{index}");
                }
                AddGenerated(binding, CreateItem(binding, "MiscItems", 132, stockKey + ":spellbook"), stock, "spellbook");
            }
            if (binding.Context.Provider.Service == "buy-soulgems"
                || DaggerfallConcreteGuildCatalog.All.Any(guild => guild.TryGetService(DaggerfallConcreteGuildService.BuySoulgems, out var service)
                    && service.ProviderFactionId == _npcs.Require(binding.Context.Provider.NpcId).Appearance.FactionId))
            {
                int[] souls = Enumerable.Range(0, 43).Where(value => value is not (39 or 34)).ToArray();
                for (int index = 0; index < count; index++)
                {
                    string key = $"{stockKey}:soul:{index}";
                    var item = CreateItem(binding, "MiscItems", 274, key);
                    int? soul = Roll(key + ":filled", 25) ? souls[checked((int)_random.DrawKeyed(new KeyedRngRequest(RandomSeed, RandomScope, key + ":mobile", 0, souls.Length - 1)).Value)] : null;
                    AddGenerated(binding, item with { Metadata = item.Metadata with { CapturedSoulMobileId = soul } }, stock, $"soul:{index}");
                }
            }
        }
        else if (StockPools.TryGetValue(binding.Context.BuildingType, out (string Category, int Chance)[]? pools))
        {
            foreach ((string category, int chance) in pools)
            {
                if (category is "Furniture" or "UselessItems1")
                    continue;
                if (category == "MagicItems")
                {
                    // The donor's MagicItems enum has one synthetic slot. Its stock roll admits
                    // one random regular magic item; it does not roll every MAGIC.DEF template.
                    if (Roll($"{stockKey}:MagicItems:0", chance * 5))
                    {
                        DaggerfallCreatedItem item = CreateItem(binding, "Magic", null,
                            $"{stockKey}:MagicItems:0");
                        AddGenerated(binding, item, stock, "magic:0");
                    }
                    continue;
                }
                if (category == "Books")
                {
                    int qualityMod = (binding.Context.Quality + 3) / 5;
                    if (qualityMod >= 4) qualityMod--;
                    qualityMod++;
                    for (int index = 0; index <= qualityMod; index++)
                    {
                        DaggerfallCreatedItem book = CreateItem(binding, category, null, $"{stockKey}:{category}:{index}");
                        AddGenerated(binding, book, stock, $"{category}:{index}");
                    }
                    continue;
                }
                string actualCategory = DaggerfallItemFactory.PlayerGroup(category, _character.Identity.Gender.ToString().ToLowerInvariant());
                DaggerfallItemTemplateDefinition[] templates = _definitions.ItemTemplateCatalog.Templates.Values
                    .Where(template => template.Groups.Contains(actualCategory, StringComparer.Ordinal) && template.Rarity <= binding.Context.Quality)
                    .OrderBy(template => template.Index).ToArray();
                foreach (DaggerfallItemTemplateDefinition template in templates)
                {
                    int stockChance = checked(chance * 5 * (21 - template.Rarity) / 100);
                    if (!Roll($"{stockKey}:{category}:{template.Index}", stockChance)) continue;
                    DaggerfallCreatedItem item = CreateItem(binding, actualCategory, template.Index,
                        $"{stockKey}:{category}:{template.Index}");
                    AddGenerated(binding, item, stock, $"{category}:{template.Index}");
                }
            }
        }
        if (binding.Context.Provider.Service != "buy-potions" && binding.Context.BuildingType == 9)
        {
            AddGenerated(binding, CreateItem(binding, "Transportation", 94, stockKey + ":horse"), stock, "horse");
            AddGenerated(binding, CreateItem(binding, "Transportation", 93, stockKey + ":cart"), stock, "cart");
        }
        if (binding.Context.Provider.Service != "buy-potions" && binding.Context.BuildingType == 0 && Roll(stockKey + ":potion-recipe", 25))
        {
            int recipe = _definitions.Magic.ChoosePotionRecipe((low, high) =>
                checked((int)_random.DrawKeyed(new KeyedRngRequest(RandomSeed, RandomScope, stockKey + ":potion-recipe:key", low, high)).Value));
            DaggerfallCreatedItem recipeItem = CreateItem(binding, "MiscItems", 4, stockKey + ":potion-recipe:item", recipe);
            AddGenerated(binding, recipeItem, stock, "potion-recipe");
        }
        _containers.Add(binding.MerchantOwner, stock);
        foreach (DaggerfallNewItem item in stock)
            if (item.Unique is { } unique) binding.GeneratedUniqueItems.Add(unique.Value);
            else binding.GeneratedStacks.Add(item.Stack!.Value);
    }

    private DaggerfallCreatedItem CreateItem(Binding binding, string category, int? template, string key, int? recipe = null,
        string? magicKey = null) =>
        new DaggerfallItemFactory(_definitions, _random).Create(new(category, key,
            DaggerfallItemOwner.Merchant(binding.MerchantContainerId), Quantity: null, TemplateIndex: template,
            Level: Math.Max(1, _progression.Level),
            Race: DaggerfallItemFactory.TakesAppearance(category) ? _character.Identity.RaceId : null,
            Gender: DaggerfallItemFactory.TakesAppearance(category) ? _character.Identity.Gender.ToString().ToLowerInvariant() : null,
            PotionRecipeKey: recipe, MagicItemKey: magicKey));

    private void AddGenerated(Binding binding, DaggerfallCreatedItem item, List<DaggerfallNewItem> stock, string key) => stock.Add(item.Stackable
        ? new(item.Metadata, InventoryStackId.Parse($"daggerfall.merchant.{binding.MerchantContainerId}.stock.{key.Replace(':', '.')}"), item.Quantity)
        : new(item.Metadata, _uniqueItems.AllocateReference()));

    private void Restock(Binding binding)
    {
        RetireGenerated(binding);
        GenerateStock(binding);
        binding.StockedDay = _calendar().DayNumber;
    }

    private void RetireGenerated(Binding binding)
    {
        InventoryView contents = _containers.Read(binding.MerchantOwner);
        using DaggerfallContainerEdit edit = _containers.Edit();
        foreach (InventoryStack stack in contents.Stacks.Where(stack => binding.GeneratedStacks.Contains(stack.Id.Value)))
            edit.UseStack(binding.MerchantOwner, stack, stack.Quantity);
        DurableIdentityReference[] retired = [.. contents.UniqueItems.Select(item => item.Entity)
            .Where(item => binding.GeneratedUniqueItems.Contains(_containers.Entities.IdentityOf(item).Value)).Select(edit.Destroy)];
        if (!edit.Publish()) throw new InvalidOperationException($"The stock of '{binding.Context.Key}' could not be replaced: {edit.Refusal}.");
        foreach (DurableIdentityReference item in retired) _uniqueItems.Remove(item);
        binding.GeneratedStacks.Clear();
        binding.GeneratedUniqueItems.Clear();
    }

    private void MaterializeSaved(DaggerfallMerchantSave save)
    {
        save.Validate();
        if (_bindings.ContainsKey(save.Key)) throw new InvalidOperationException($"Merchant '{save.Key}' appears more than once.");
        if (_identities.Classify(ContainerIdentity(save.MerchantContainerId)) != DurableIdentityClassification.Live
            || _identities.Classify(ContainerIdentity(save.CustodyContainerId)) != DurableIdentityClassification.Live)
            throw new ArgumentException($"Saved merchant '{save.Key}' names a container identity that is not live.", nameof(save));
        DaggerfallNpc providerNpc = _npcs.Require(save.ProviderNpcId);
        DaggerfallMerchantProviderContext context = new(new(save.ProviderNpcId,
            new(save.ProviderRegion, save.ProviderLocation, save.ProviderBuilding, providerNpc.Site.ProfileId), save.Service), save.Quality,
            save.BuildingType, save.BlockX, save.BlockY, save.BuildingIndex);
        Binding binding = CreateEmpty(context, save);
        _containers.Add(binding.MerchantOwner, DaggerfallNewItem.Of(save.Inventory.Stacks, save.Inventory.UniqueItems));
        _containers.Add(binding.CustodyOwner, DaggerfallNewItem.Of(save.Custody.Stacks, save.Custody.UniqueItems));
        binding.GeneratedStacks.UnionWith(save.GeneratedStacks);
        binding.GeneratedUniqueItems.UnionWith(save.GeneratedUniqueItems);
        foreach (DaggerfallMerchantRepairSave order in save.Repairs)
        {
            binding.Repairs.Add(order.RequestId, order);
            _repairPromises.Give($"repair {order.Definition}", Owner.Of($"shop:{binding.Context.Key}"), Owner.Of("player"),
                Math.Min(CurrentMinute(), order.DueMinute), order.DueMinute, $"repair:{order.RequestId}");
        }
        _bindings.Add(save.Key, binding);
    }

    private DaggerfallMerchantSave Capture(Binding binding)
    {
        string service = PersistedProviderService(binding);
        return new(binding.Context.Key, binding.Context.Provider.NpcId, binding.Context.Provider.Site.Region,
            binding.Context.Provider.Site.Location, binding.Context.Provider.Site.Building, service,
            binding.Context.BuildingType, binding.Context.BlockX, binding.Context.BlockY, binding.Context.BuildingIndex,
            binding.Context.Quality, binding.MerchantContainerId, binding.CustodyContainerId, binding.StockedDay,
            _containers.Capture(binding.MerchantOwner), _containers.Capture(binding.CustodyOwner),
            [.. binding.GeneratedStacks.Order(StringComparer.Ordinal)], [.. binding.GeneratedUniqueItems.Order()],
            [.. binding.Repairs.Values.OrderBy(value => value.RequestId, StringComparer.Ordinal)]);
    }

    private string PersistedProviderService(Binding binding)
    {
        if (binding.Repairs.Count == 0) return binding.Context.Provider.Service;

        DaggerfallServiceQueuedWork[] pending = _services.Pending
            .Where(value => binding.Repairs.ContainsKey(value.Id))
            .ToArray();
        if (pending.Length != binding.Repairs.Count
            || pending.Any(value => value.Provider.NpcId != binding.Context.Provider.NpcId
                || value.Provider.Site != binding.Context.Provider.Site))
            throw new InvalidOperationException($"Merchant '{binding.Context.Key}' has repair custody without matching provider work.");

        string? service = pending.Select(value => value.Provider.Service)
            .Distinct(StringComparer.Ordinal).SingleOrDefault();
        if (!StringComparer.Ordinal.Equals(service, "repair"))
            throw new InvalidOperationException($"Merchant '{binding.Context.Key}' has repair work with an invalid provider service.");
        return service;
    }

    private bool RevisionMatches(Binding binding, string revision)
    {
        string expected = MakeRevision(binding);
        int separator = revision.IndexOf('|');
        return string.Equals(separator < 0 ? revision : revision[(separator + 1)..], expected, StringComparison.Ordinal);
    }

    private string MakeRevision(Binding binding) =>
        $"{binding.Context.Key}:{_containers.Read(binding.MerchantOwner).InventoryRevision}:{_containers.Read(binding.CustodyOwner).InventoryRevision}:{CurrentMinute()}";

    private string RequestId(Binding binding, string operation, string itemKey, string revision) =>
        $"merchant:{binding.Context.Key}:{operation}:{itemKey}:{revision}";

    private long CurrentMinute()
    {
        DaggerfallCalendar value = _calendar();
        return checked(value.DayNumber * DaggerfallCalendar.HoursPerDay * DaggerfallCalendar.MinutesPerHour
            + value.Hour * DaggerfallCalendar.MinutesPerHour + value.Minute);
    }

    private static DaggerfallServiceEligibility OpenEligibility { get; } = new(false, OpensAtHour: OpenHour, ClosesAtHour: CloseHour);
    private static DaggerfallServiceEligibility RoadCaravanEligibility { get; } = new(false, OpensAtHour: 0, ClosesAtHour: DaggerfallCalendar.HoursPerDay);

    /// <summary>
    /// Cleanly retires any merchant bindings for <paramref name="npcId"/> that carry no pending repairs
    /// (used when a traveling road caravan returns home so transient containers and identities do not leak).
    /// </summary>
    internal bool RetireProvider(long npcId)
    {
        List<string> keys = [.. _bindings
            .Where(pair => pair.Value.Context.Provider.NpcId == npcId && pair.Value.Repairs.Count == 0)
            .Select(pair => pair.Key)];
        if (keys.Count == 0) return false;
        foreach (string key in keys)
        {
            Binding binding = _bindings[key];
            _bindings.Remove(key);
            using DaggerfallContainerEdit edit = _containers.Edit();
            DurableIdentityReference[] items = [.. edit.Retire(new DaggerfallContainer(binding.MerchantOwner), ended: true),
                .. edit.Retire(new DaggerfallContainer(binding.CustodyOwner), ended: true)];
            if (!edit.Publish()) throw new InvalidOperationException($"The stock of '{key}' could not be retired: {edit.Refusal}.");
            foreach (DurableIdentityReference item in items) _uniqueItems.Remove(item);
            foreach (DurableIdentityReference container in new[] { ContainerIdentity(binding.MerchantContainerId), ContainerIdentity(binding.CustodyContainerId) })
            {
                _containers.Entities.Destroy(container);
                _identities.Remove(container);
            }
        }
        return true;
    }

    private bool Roll(string key, int chance)
    {
        int roll = checked((int)_random.DrawKeyed(new KeyedRngRequest(RandomSeed, RandomScope, key, 0, 99)).Value);
        return roll < Math.Clamp(chance, 0, 100);
    }

    private EntityId OwnerEntity(DaggerfallItemOwner owner) => owner.Scope switch
    {
        "merchant" => _bindings.Values.Single(binding => binding.MerchantContainerId == owner.Id).MerchantOwner,
        "repair-custody" => _bindings.Values.Single(binding => binding.CustodyContainerId == owner.Id).CustodyOwner,
        _ => throw new ArgumentException($"No merchant entity maps item owner '{owner.Scope}'.", nameof(owner)),
    };

    private int IdentifySourceValue(DaggerfallItemDefinition definition, DaggerfallItemInstanceMetadata metadata)
    {
        if (metadata.Enchantment is not { } enchantment) return definition.Value;
        string suffix = "-magic-" + enchantment.Replace('.', '-');
        if (!definition.Id.Value.EndsWith(suffix, StringComparison.Ordinal)) return definition.Value;
        string baseId = definition.Id.Value[..^suffix.Length];
        return _definitions.TryResolveItem(new DaggerfallItemId(baseId), out DaggerfallItemDefinition baseDefinition)
            ? baseDefinition.Value : definition.Value;
    }
}
