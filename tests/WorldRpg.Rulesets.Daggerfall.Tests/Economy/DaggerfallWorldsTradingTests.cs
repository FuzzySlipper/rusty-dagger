using Rusty.Engine;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using RustyWorlds.Trading;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Banking;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using KitEquipmentAssignment = WorldRpg.Kit.Inventory.EquipmentAssignment;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Wave 3b (#13391) verification for Rusty Worlds Trading (Money, Pricing, Promises, Recipes),
/// Containers.WearsOut, and folded bug #12511 (selling or handing in a currently worn item reports
/// "Unequip it first." rather than "not enough gold", leaving gold and item unchanged).
/// </summary>
public sealed class DaggerfallWorldsTradingTests
{
    [Fact]
    public void Currency_gold_money_uses_worlds_trading_money_counting()
    {
        Assert.True(DaggerfallCurrencyService.GoldMoney.Is(ItemDefinitionId.Parse("gold-piece")));
        long[]? exact = DaggerfallCurrencyService.CountGoldPayment(250UL, 500UL, out Unpaid ok);
        Assert.Equal(Unpaid.No, ok);
        Assert.Equal([250L], exact);

        long[]? shortPay = DaggerfallCurrencyService.CountGoldPayment(600UL, 500UL, out Unpaid shortage);
        Assert.Null(shortPay);
        Assert.Equal(Unpaid.NotEnough, shortage);
    }

    [Fact]
    public void Trade_quotes_build_worlds_trading_price_with_telescoping_parts()
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallRegionalPriceState regional = new(definitions.Factions, SessionRandom.Create(), 1L);
        DaggerfallTradeQuoteService quotes = new(definitions, new DaggerfallItemValuation(definitions), regional);
        DaggerfallItemDefinition sword = definitions.Items.Values.First(i => i.Value > 10 && !i.IsFungible);
        int maxCondition = sword.Template is { HitPoints: > 10 } template ? template.HitPoints : 100;
        DaggerfallItemInstanceMetadata worn = DaggerfallItemInstanceMetadata.Default(sword, DaggerfallItemOwner.Player) with { CurrentCondition = maxCondition / 2, MaximumCondition = maxCondition };

        DaggerfallTradeQuoteResult result = quotes.Quote(
            DaggerfallTradeSide.BuyFromMerchant,
            [new DaggerfallTradeLine(sword, worn, 1UL)],
            shopQuality: 10,
            playerMercantile: 35,
            playerPersonality: 50,
            reaction: 5,
            region: 17);

        Assert.True(result.Accepted);
        Assert.NotNull(result.Quote!.WorldsPrice);
        Assert.Equal((ulong)result.Quote.Total, result.Quote.WorldsPrice!.Total);
        Assert.Equal((long)result.Quote.WorldsPrice.Total, result.Quote.WorldsPrice.Parts.Sum(p => p.Amount));
    }

    [Fact]
    public void Bank_loans_track_and_settle_obligations_through_worlds_trading_promises()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        DaggerfallLoanState loans = session.State.Loans;
        DaggerfallRegionalBankState bank = session.State.Bank;
        DaggerfallLoanSettlementAdapter settlement = DaggerfallLoanSettlementAdapter.ForBank(bank, session.State.Currency);

        DaggerfallLoanIssueDecision issued = loans.Issue(17, level: 3, principal: 1000, session.Calendar, settlement);
        Assert.True(issued.Approved);
        Promise? open = loans.Promises.About("loan:r17");
        Assert.NotNull(open);
        Assert.Equal((double)issued.DueMinute, open!.Due);

        // Give the player enough gold in their account to repay from account.
        Assert.True(bank.TryCreditAccount(17, (ulong)issued.Repayment));
        DaggerfallLoanRepaymentDecision repaid = loans.Repay(17, (ulong)issued.Repayment, fromAccount: true, bank, session.State.Currency, settlement);
        Assert.True(repaid.Applied);
        Assert.Null(loans.Promises.About("loan:r17"));
    }

    [Fact]
    public void Item_condition_service_tracks_wear_break_and_repair_through_worlds_wears_out()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;

        Rusty.Engine.Mechanics.UniqueInventoryItem sword = session.State.Inventory.Read().UniqueItems
            .First(item =>
            {
                ulong durable = session.State.Inventory.GetDurableItemId(item.Entity).Value;
                return session.State.ItemInstances.RequireUnique(durable).MaximumCondition > 10;
            });
        ulong durableId = session.State.Inventory.GetDurableItemId(sword.Entity).Value;
        DaggerfallItemInstanceMetadata before = session.State.ItemInstances.RequireUnique(durableId);
        WorldRpg.Kit.Inventory.UniqueInventoryItem kitItem = new(sword.Entity.Value, new InventoryItemId(sword.Definition.Value));

        DaggerfallItemConditionResult damaged = session.ItemCondition.Damage(kitItem, 5);
        Assert.Equal(DaggerfallItemConditionOutcome.Damaged, damaged.Outcome);
        Assert.Equal(5UL, session.ItemCondition.Wear.Used(new(durableId)));
        Assert.False(session.ItemCondition.Wear.IsBroken(new(durableId), ItemDefinitionId.Parse(before.ItemId)));

        DaggerfallItemConditionResult repaired = session.ItemCondition.Repair(kitItem);
        Assert.Equal(DaggerfallItemConditionOutcome.Repaired, repaired.Outcome);
        Assert.Equal(0UL, session.ItemCondition.Wear.Used(new(durableId)));
    }

    [Fact]
    public void Selling_or_repairing_a_currently_worn_item_reports_unequip_it_first_leaving_gold_and_item_unchanged_12511()
    {
        // #12511: Selling or handing in a currently worn item reports "Unequip it first." rather than
        // "You do not have enough gold.", leaving player gold and the equipped item completely unchanged.
        Assert.Equal("Unequip it first.", DaggerfallMerchantTrade.OutcomeText(new(false, nameof(DaggerfallServiceDenial.ItemEquipped))));
        Assert.Equal("Unequip it first.", DaggerfallServiceOutcomeText.Common(nameof(DaggerfallServiceDenial.ItemEquipped)));

        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.AdvanceElapsedTime(6 * 60 * 60);

        DaggerfallSiteRecord site = session.Site.ActiveSite ?? throw new InvalidOperationException("No active fixture site.");
        DaggerfallNpcSite npcSite = new(site.Id.Region, site.Name, string.Empty);
        (int archive, int record) = session.Sites.Projection.Inputs.BillboardSprites.Keys
            .OrderBy(key => key.Item1).ThenBy(key => key.Item2).First();
        long merchantId = session.State.Npcs.RegisterCivilian(npcSite,
            new DaggerfallNpcAppearance("Breton", "Male", archive, record, 0, 0), "merchant test provider", ["talk", "shop", "repair"]);
        WorldPoint position = session.State.PlayerControl.Position!.Value;
        session.State.Npcs.Place(merchantId, session.Sites.ActiveProfile,
            WorldPoint.From(session.Exterior.LocalToProfile(position.ToVector())));

        DaggerfallServiceProvider shopProvider = new(merchantId, npcSite, "shop");
        DaggerfallMerchantProviderContext shopCtx = new(shopProvider, Quality: 10, BuildingType: 13, BlockX: 0, BlockY: 0, BuildingIndex: 0);

        // Starting kit equips weapon/clothing; pick an equipped weapon (WeaponSmith buildingType=13 buys Weapons/Armor).
        KitEquipmentAssignment equipped = session.State.Equipment.Read().Assignments
            .First(a => session.State.ItemInstances.RequireUnique(session.State.Inventory.GetDurableItemId(new(a.Item.EntityId)).Value).MaximumCondition > 0);
        ulong durableId = session.State.Inventory.GetDurableItemId(new(equipped.Item.EntityId)).Value;
        ulong goldBefore = session.State.Currency.Read().Gold;
        DaggerfallMerchantView view = session.State.Merchants.Read(shopCtx);
        string wornKey = $"unique:{durableId}";

        DaggerfallMerchantResult sellResult = session.State.Merchants.Sell(shopCtx, view.Revision, wornKey, 1UL);
        Assert.False(sellResult.Accepted);
        Assert.Equal(nameof(DaggerfallServiceDenial.ItemEquipped), sellResult.Outcome);
        Assert.Contains("unequip it first", DaggerfallMerchantTrade.OutcomeText(sellResult), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gold", DaggerfallMerchantTrade.OutcomeText(sellResult), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(goldBefore, session.State.Currency.Read().Gold);
        Assert.Contains(session.State.Equipment.Read().Assignments, a => a.Item.EntityId == equipped.Item.EntityId);

        // Also verify RequestRepair refuses a worn damaged item with ItemEquipped.
        _ = session.ItemCondition.Damage(equipped.Item, 2);
        DaggerfallServiceProvider repairProvider = new(merchantId, npcSite, "repair");
        DaggerfallMerchantProviderContext repairCtx = new(repairProvider, Quality: 10, BuildingType: 13, BlockX: 0, BlockY: 0, BuildingIndex: 0);
        DaggerfallMerchantView repairView = session.State.Merchants.Read(repairCtx);
        DaggerfallMerchantResult repairResult = session.State.Merchants.RequestRepair(repairCtx, repairView.Revision, wornKey);
        Assert.False(repairResult.Accepted);
        Assert.Equal(nameof(DaggerfallServiceDenial.ItemEquipped), repairResult.Outcome);
        Assert.Equal(goldBefore, session.State.Currency.Read().Gold);
        Assert.Contains(session.State.Equipment.Read().Assignments, a => a.Item.EntityId == equipped.Item.EntityId);
    }
}
