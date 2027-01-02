using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Actors;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Travel;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Property;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class PropertySessionTests
{
    [Fact]
    public void Ordinary_source_place_start_claims_only_its_selected_monthly_house_and_releases_after_save_unload()
    {
        using Fixture f = new(questBuildingScenario: true, automaticQuest: true); f.OpenBank();
        var session = f.Session; var site = session.Site.ActiveSite!;
        var before = session.EconomyPanels.ReadPropertyPresentation().Offers;
        var started = session.State.Quests.Start(new("allocated-house", "allocation.txt", "allocation", DaggerfallQuestLifecycle.Active, null, [], []));
        var resource = Assert.Single(started.Resources); var claim = resource.Binding.Building!;
        var building = site.Exterior!.Buildings[new(claim.BlockX, claim.BlockY, claim.Index)];
        string key = HouseKey(site.Id, building);
        Assert.Contains(before, offer => offer.Key == key);
        Assert.DoesNotContain(session.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key == key);
        Assert.Contains(session.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key == HouseKey(site.Id,
            site.Exterior.Buildings.Values.First(value => value.Source.BuildingType == 1 && value.ModelRadius > 0)));
        Assert.True(session.TryTransitionTo(f.Destination.ProfileKey));
        using var restored = f.Restore(session.CaptureSave());
        Assert.True(restored.State.Quests.ClaimsBuilding(site.Id, building));
        Assert.True(restored.State.Quests.TryGet("allocated-house", out var restoredQuest));
        Assert.Equal(resource.Text, restoredQuest!.Resources[0].Text);
        restored.State.Quests.Complete("allocated-house", "complete");
        Assert.False(restored.State.Quests.ClaimsBuilding(site.Id, building));
        Assert.True(restored.TryTransitionTo(f.Land.ProfileKey)); f.OpenBank(restored);
        Assert.Contains(restored.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key == key);
    }

    [Fact]
    public void Quest_claim_preserves_existing_owned_ordinary_house_entry_and_sale()
    {
        using Fixture f = new(questBuildingScenario: true, ordinaryHouse: true); f.OpenBank();
        var s = f.Session; var site = s.Site.ActiveSite!;
        var house = site.Exterior!.Buildings.Values.Single(building => HouseKey(site.Id, building)
            == DaggerfallPropertyStorageKey.ForHouse(f.HouseIdentity).Value);
        var offer = s.EconomyPanels.ReadPropertyPresentation().Offers.Single(value => value.Key == HouseKey(site.Id, house));
        Assert.True(s.State.Bank.TryCreditAccount(site.Region, ulong.Parse(offer.Price)));
        f.Submit(new { action = "property-buy", key = offer.Key });
        Assert.True(s.State.Property.OwnsHouse(f.HouseIdentity));
        StartBuilding(s, "owned-claim", house);
        Assert.True(s.State.Quests.ClaimsBuilding(site.Id, house));
        Assert.True(s.EconomyPanels.ReadPropertyPresentation().Offers.Single(value => value.Key == offer.Key).CanEnter);
        f.Submit(new { action = "property-enter", key = offer.Key });
        Assert.Equal(f.House.ProfileKey, s.Sites.ActiveProfile);
        using var restored = f.Restore(s.CaptureSave());
        Assert.True(restored.State.Property.OwnsHouse(f.HouseIdentity));
        Assert.True(s.TryTransitionTo(f.Land.ProfileKey)); f.OpenBank();
        f.Submit(new { action = "property-sell", key = offer.Key });
        Assert.False(s.State.Property.OwnsHouse(f.HouseIdentity));
        Assert.All(s.EconomyPanels.ReadPropertyPresentation().Offers.Where(value => value.Key == offer.Key), value =>
        { Assert.False(value.Owned); Assert.False(value.CanSell); Assert.False(value.CanEnter); });
    }

    [Fact]
    public void Quest_building_claim_filters_only_that_monthly_house_and_survives_unload_and_save()
    {
        using Fixture f = new(questBuildingScenario: true); f.OpenBank();
        var s = f.Session; var site = s.Site.ActiveSite!;
        var offers = s.EconomyPanels.ReadPropertyPresentation().Offers;
        var house = site.Exterior!.Buildings.Values.First(building => building.Source.BuildingType is >= 17 and <= 20
            && offers.Any(offer => offer.Key == HouseKey(site.Id, building)));
        var other = site.Exterior.Buildings.Values.First(building => building.Source.BuildingType is >= 17 and <= 20 && building.Id != house.Id);
        StartBuilding(s, "claimed-house", house);
        Assert.True(s.State.Quests.ClaimsBuilding(site.Id, house));
        Assert.False(s.State.Quests.ClaimsBuilding(site.Id, other));
        Assert.DoesNotContain(s.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key == HouseKey(site.Id, house));
        Assert.Contains(s.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key.StartsWith("house/")
            && site.Exterior.Buildings.Values.Any(building => building.Source.BuildingType is >= 17 and <= 20 && HouseKey(site.Id, building) == offer.Key));
        var explicitHouse = site.Exterior.Buildings.Values.Single(building => building.Source.Id == f.HouseIdentity.Building
            && building.Id.BlockX == f.HouseIdentity.BlockX && building.Id.BlockY == f.HouseIdentity.BlockY);
        StartBuilding(s, "claimed-explicit", explicitHouse);
        Assert.Contains(s.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key == HouseKey(site.Id, explicitHouse));
        Assert.True(s.TryTransitionTo(f.Destination.ProfileKey));
        Assert.True(s.State.Quests.ClaimsBuilding(site.Id, house));
        using var restored = f.Restore(s.CaptureSave());
        Assert.True(restored.State.Quests.ClaimsBuilding(site.Id, house));
        Assert.True(restored.TryTransitionTo(f.Land.ProfileKey));
        f.OpenBank(restored);
        Assert.DoesNotContain(restored.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key == HouseKey(site.Id, house));
        restored.State.Quests.Complete("claimed-house", "finished");
        Assert.False(restored.State.Quests.ClaimsBuilding(site.Id, house));
        Assert.Contains(restored.EconomyPanels.ReadPropertyPresentation().Offers, offer => offer.Key == HouseKey(site.Id, house));
        using var finished = f.Restore(restored.CaptureSave());
        Assert.False(finished.State.Quests.ClaimsBuilding(site.Id, house));
        Assert.True(finished.State.Quests.ClaimsBuilding(site.Id, explicitHouse));
    }

    [Fact]
    public void Building_claim_rebinding_and_multiple_active_quests_use_current_resource_owners()
    {
        using Fixture f = new(questBuildingScenario: true); var s = f.Session; var site = s.Site.ActiveSite!;
        var houses = site.Exterior!.Buildings.Values.Where(building => building.Source.BuildingType is >= 17 and <= 20).Take(2).ToArray();
        StartBuilding(s, "first", houses[0]); StartBuilding(s, "second", houses[0]);
        s.State.Quests.SetResource("first", new("house", Binding(s, houses[1])));
        Assert.True(s.State.Quests.ClaimsBuilding(site.Id, houses[0]));
        Assert.True(s.State.Quests.ClaimsBuilding(site.Id, houses[1]));
        s.State.Quests.Complete("second", "finished");
        Assert.False(s.State.Quests.ClaimsBuilding(site.Id, houses[0]));
        s.State.Quests.Fail("first", "failed");
        Assert.False(s.State.Quests.ClaimsBuilding(site.Id, houses[1]));
    }

    [Fact]
    public void Source_building_resolution_handles_origin_key_and_diagnoses_missing_or_malformed_claims()
    {
        using Fixture f = new(); var s = f.Session;
        var originSite = s.Site.Records.First(site => site.Exterior?.Buildings.ContainsKey(new(0, 0, 0)) == true
            && s.Site.Records.Count(other => other.MapId == site.MapId) == 1);
        var binding = DaggerfallQuestResourceBinding.PlaceBuilding(s.Site, originSite.MapId, 1 << 24);
        Assert.Equal(originSite.Id, binding.Places[0].Require());
        Assert.Equal(originSite.Exterior!.Buildings[new(0, 0, 0)].Source.Id.SourceKey, binding.Building!.SourceKey);
        Assert.Equal(0, binding.Building.Index); Assert.Equal(0, binding.Building.BlockX); Assert.Equal(0, binding.Building.BlockY);
        Assert.Contains("resolves to 0", Assert.Throws<ArgumentException>(() => DaggerfallQuestResourceBinding.PlaceBuilding(s.Site, int.MaxValue, 1)).Message);
        Assert.Contains("invalid building key", Assert.Throws<ArgumentException>(() => DaggerfallQuestResourceBinding.PlaceBuilding(s.Site, originSite.MapId, 0)).Message);
        Assert.Contains("no building", Assert.Throws<InvalidOperationException>(() => DaggerfallQuestResourceBinding.PlaceBuilding(s.Site, originSite.MapId, 0xffffff)).Message);
        var house = s.Site.ActiveSite!.Exterior!.Buildings.Values.First(); StartBuilding(s, "malformed", house);
        var saved = DaggerfallSavePayload.Read(s.CaptureSave());
        var quest = saved.Quests.Instances.Single(value => value.InstanceId == "malformed");
        var resource = quest.Resources.Single(value => value.Symbol == "house");
        var bad = saved with { Quests = saved.Quests with { Instances = [quest with { Resources = [resource with
            { Binding = resource.Binding with { Building = resource.Binding.Building! with { SourceKey = "MISSING.RMB" } } }] }] } };
        Assert.Contains("missing building", Assert.Throws<ArgumentException>(() => f.Restore(DaggerfallSavePayload.Encode(bad))).Message);
    }

    private static string HouseKey(DaggerfallSiteId site, DaggerfallSiteBuildingSource building) =>
        DaggerfallPropertyStorageKey.ForHouse(new(site, building.Source.Id, building.Id.BlockX, building.Id.BlockY)).Value;
    private static DaggerfallQuestResourceBinding Binding(DaggerfallSession session, DaggerfallSiteBuildingSource building)
    {
        int key = (building.Id.BlockX << 16) | (building.Id.BlockY << 8) | building.Id.Index;
        return DaggerfallQuestResourceBinding.PlaceBuilding(session.Site, session.Site.ActiveSite!.MapId, key == 0 ? 1 << 24 : key);
    }
    private static void StartBuilding(DaggerfallSession session, string instance, DaggerfallSiteBuildingSource building) =>
        session.State.Quests.Start(new(instance, "allocation.txt", "allocation", DaggerfallQuestLifecycle.Active, null,
            [new("house", Binding(session, building))], []));

    [Fact]
    public void Teleport_ship_anchor_restores_owned_boarding_context_and_refuses_a_sold_ship()
    {
        using Fixture f = new(); f.OpenBank();
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, 100000));
        f.Submit(new { action = "property-buy", key = "ship/small" });
        var landPosition = f.Session.State.PlayerControl.Position;
        f.Submit(new { action = "transport-board-ship" });
        int sequence = 0;
        void Teleport(DaggerfallSession s, string choice)
        {
            var setting = new DaggerfallSpellEffectDefinition("teleport-test", 43, -1, 1, 0, 1, 0, 0, 1, 0, 0, 0, 0, 1);
            s.State.Effects.Start(new($"ship-teleport-{sequence++}", "teleport", "spell.teleport", 1, 1, "teleport", "Magic", null, 1, 1,
                JsonSerializer.SerializeToElement(new DaggerfallCastEffectState(setting, 1, 0, 100), DaggerfallMagicJson.Default.DaggerfallCastEffectState)));
            s.TeleportChoice.Choose(s.TeleportChoice.View!.Revision, choice);
        }
        Teleport(f.Session, "anchor");
        DaggerfallTeleportAnchor anchor = Assert.IsType<DaggerfallTeleportAnchor>(
            DaggerfallSavePayload.Read(f.Session.CaptureSave()).TeleportAnchor);
        Assert.True(anchor.ShipReturn is { OnShip: true });
        f.Submit(new { action = "transport-leave-ship" });
        using var restored = f.Restore(f.Session.CaptureSave());
        Teleport(restored, "recall");
        Assert.Equal("Recalled to the teleport anchor.", restored.Presentation.LastOutcome);
        Assert.True(restored.State.Transport.OnShip); Assert.Equal(f.Small.ProfileKey, restored.Sites.ActiveProfile);
        Assert.Null(restored.Sites.ReturnProfile);
        Assert.Equal(f.Land.ProfileKey, restored.State.Transport.ShipReturnProfile);
        restored.Update(new ProductUpdate(OuterUpdate(80), [Ui("{\"action\":\"transport-leave-ship\"}")]));
        Assert.Equal(landPosition, restored.State.PlayerControl.Position);
        // The other session still has its unspent remembered ship location, but a sale does not
        // let that remembered location stand in for current property ownership.
        f.OpenBank(); f.Submit(new { action = "property-sell", key = "ship/small" });
        Teleport(f.Session, "recall");
        Assert.Contains("no longer owned", f.Session.Presentation.LastOutcome);
        Assert.Equal(f.Land.ProfileKey, f.Session.Sites.ActiveProfile);
        Assert.False(f.Session.State.Transport.OnShip);
        Assert.NotNull(DaggerfallSavePayload.Read(f.Session.CaptureSave()).TeleportAnchor);
        using var sold = f.Restore(f.Session.CaptureSave());
        Assert.False(sold.State.Property.OwnsShip);
    }

    [Theory]
    [InlineData("small", 100000UL)]
    [InlineData("large", 200000UL)]
    public void Ordinary_purchase_boards_actual_owned_ship_stores_and_restores_land_return(string type, ulong price)
    {
        using Fixture f = new();
        string key = $"ship/{type}";
        f.Submit(new { action = "property-buy", key });
        Assert.False(f.Session.State.Property.OwnsShip);
        f.OpenBank(); f.Submit(new { action = "property-buy", key });
        Assert.False(f.Session.State.Property.OwnsShip);
        Assert.Contains("could not cover", f.Session.Presentation.LastOutcome);
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, price));
        var funds = f.Session.State.Currency.Read();
        ulong bank = f.Session.State.Bank.BalanceForRegion(f.Land.Site.Value.Region);
        f.Submit(new { action = "property-buy", key });
        Assert.True(f.Session.State.Property.OwnsShip);
        Assert.Equal(bank + funds.Gold - price, f.Session.State.Bank.BalanceForRegion(f.Land.Site.Value.Region));
        ulong after = f.Session.State.Bank.BalanceForRegion(f.Land.Site.Value.Region);
        f.Submit(new { action = "property-buy", key });
        Assert.Equal(after, f.Session.State.Bank.BalanceForRegion(f.Land.Site.Value.Region));
        WorldPoint landPosition = f.Session.State.PlayerControl.Position!.Value;
        f.Submit(new { action = "transport-board-ship" });
        DaggerfallSiteProfile ship = type == "small" ? f.Small : f.Large;
        Assert.True(f.Session.State.Transport.OnShip);
        Assert.Equal(ship.ProfileKey, f.Session.Sites.ActiveProfile);
        WorldPoint boardingProfilePosition = f.Session.Exterior.ExteriorSitePosition(f.Session.State.PlayerControl.Position!.Value);
        WorldPoint boardingAnchor = ship.RequireAnchor("start").Position;
        Assert.Equal(boardingAnchor.X, boardingProfilePosition.X, 3);
        Assert.Equal(boardingAnchor.Y, boardingProfilePosition.Y, 3);
        Assert.Equal(boardingAnchor.Z, boardingProfilePosition.Z, 3);
        Assert.True(f.Session.Exterior.ExteriorResidencyInitialized);
        // The large ship's authored start is just across the profile cell boundary. The active
        // profile remains the ship while the terrain window follows the cell containing the player.
        DaggerfallExteriorCellResidencySave residency = f.Session.Exterior.CaptureExteriorResidency()!.Value;
        Assert.Equal(f.Session.Exterior.CurrentExteriorCell(), residency.Center);
        f.AddGold(4);
        DaggerfallPropertyStorageView storage = f.Session.EconomyPanels.ReadPropertyPresentation().Storage!;
        string coins = f.Session.State.Inventory.Read().Stacks.First(item => item.Definition.Value == "gold-piece").Id.Value;
        f.Submit(new { action = "property-put", key, item = $"stack:{coins}", amount = 4, revision = storage.Revision });
        Assert.Equal("4", Assert.Single(f.Session.EconomyPanels.ReadPropertyPresentation().Storage!.Items).Quantity);
        Assert.True(Assert.Single(f.Session.EconomyPanels.ReadPropertyPresentation().Storage!.Items).Stackable, "Stored rows are inventory rows, so a part of a stack can be taken.");
        // The store refuses exactly what is worn, and says so, so the screen offers only what it takes.
        string[] worn = [.. f.Session.ReadInventoryPresentation().Items.Where(item => item.EquippedSlots.Length > 0).Select(item => item.Key)];
        Assert.Equal(worn, storage.StoreRefusals.Select(refusal => refusal.Item));
        Assert.All(storage.StoreRefusals, refusal => Assert.Equal("Unequip that item before storing it.", refusal.Reason));
        RulesetSavePayload saved = f.Session.CaptureSave();
        using DaggerfallSession restored = f.Restore(saved);
        Assert.Equal(ship.ProfileKey, restored.Sites.ActiveProfile);
        Assert.Equal("4", Assert.Single(restored.EconomyPanels.ReadPropertyPresentation().Storage!.Items).Quantity);
        restored.Update(new ProductUpdate(OuterUpdate(99), [Ui("{\"action\":\"transport-leave-ship\"}")]));
        Assert.False(restored.State.Transport.OnShip);
        Assert.Equal(f.Land.ProfileKey, restored.Sites.ActiveProfile);
        Assert.Equal(landPosition, restored.State.PlayerControl.Position);
        Assert.Null(restored.EconomyPanels.ReadPropertyPresentation().Storage);
        Assert.True(restored.State.Property.OwnsShip);
        // Storage is property-owned, so leaving does not retire its item contents.
        Assert.Equal(4UL, Assert.Single(restored.Holdings.Storage.Read(new(key)).Stacks).Quantity);
    }

    [Fact]
    public void Property_storage_keeps_the_carried_material_name_after_reload()
    {
        using Fixture f = new(); f.OpenBank(); var s = f.Session;
        var offer = s.EconomyPanels.ReadPropertyPresentation().Offers.Single(value => value.Key == DaggerfallPropertyStorageKey.ForHouse(f.HouseIdentity).Value);
        Assert.True(s.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, ulong.Parse(offer.Price)));
        f.Submit(new { action = "property-buy", key = offer.Key });
        f.Submit(new { action = "property-enter", key = offer.Key });
        var item = s.State.Inventory.Read().UniqueItems.Single(value => value.Definition.Value == "iron-dagger");
        ulong identity = s.State.Inventory.GetDurableItemId(item.Entity).Value;
        var metadata = s.State.ItemInstances.RequireUnique(identity);
        s.State.ItemInstances.ReplaceUnique(identity, metadata with { Material = "dwarven" });
        string label = s.ReadInventoryPresentation().Items.Single(value => value.Definition == "iron-dagger").Label;
        Assert.Contains("Dwarven", label);
        var storage = s.EconomyPanels.ReadPropertyPresentation().Storage!;
        f.Submit(new { action = "property-put", key = offer.Key, item = $"unique:{item.Entity.Value}", amount = 1, revision = storage.Revision });
        Assert.Equal(label, Assert.Single(s.EconomyPanels.ReadPropertyPresentation().Storage!.Items).Label);
        using var restored = f.Restore(s.CaptureSave());
        Assert.Equal(label, Assert.Single(restored.EconomyPanels.ReadPropertyPresentation().Storage!.Items).Label);
    }

    [Fact]
    public void Purchased_house_gates_real_entrance_rest_storage_and_sale_retains_contents()
    {
        using Fixture f = new(); f.OpenBank();
        DaggerfallPropertyOfferView offer = f.Session.EconomyPanels.ReadPropertyPresentation().Offers.Single(value => value.Key == DaggerfallPropertyStorageKey.ForHouse(f.HouseIdentity).Value);
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, ulong.Parse(offer.Price)));
        f.Submit(new { action = "property-buy", key = offer.Key });
        Assert.True(f.Session.State.Property.OwnsHouse(f.HouseIdentity));
        Assert.True(f.Session.EconomyPanels.ReadPropertyPresentation().Offers.Single(value => value.Key == offer.Key).CanEnter);
        f.Submit(new { action = "property-enter", key = offer.Key });
        Assert.Equal(f.House.ProfileKey, f.Session.Sites.ActiveProfile);
        f.AddGold(2);
        var storage = f.Session.EconomyPanels.ReadPropertyPresentation().Storage!;
        string coins = f.Session.State.Inventory.Read().Stacks.First(item => item.Definition.Value == "gold-piece").Id.Value;
        f.Submit(new { action = "property-put", key = offer.Key, item = $"stack:{coins}", amount = 2, revision = storage.Revision });
        var saved = f.Session.CaptureSave();
        using var restored = f.Restore(saved);
        Assert.Equal("2", Assert.Single(restored.EconomyPanels.ReadPropertyPresentation().Storage!.Items).Quantity);
        restored.Update(new ProductUpdate(OuterUpdate(98), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]));
        Assert.Equal(3600, restored.RestPanel.View.ElapsedSeconds);
        Assert.True(f.Session.TryTransitionTo(f.Land.ProfileKey)); f.OpenBank();
        f.Submit(new { action = "property-sell", key = offer.Key });
        Assert.False(f.Session.State.Property.OwnsHouse(f.HouseIdentity));
        Assert.Equal(2UL, Assert.Single(f.Session.Holdings.Storage.Read(new(offer.Key)).Stacks).Quantity);
    }

    [Fact]
    public void House_without_admitted_interior_cannot_be_purchased_or_entered()
    {
        using Fixture f = new(); f.OpenBank();
        var unavailable = f.Session.EconomyPanels.ReadPropertyPresentation().Offers.First(offer => offer.Key.StartsWith("house/")
            && offer.Key != DaggerfallPropertyStorageKey.ForHouse(f.HouseIdentity).Value);
        Assert.False(unavailable.CanBuy);
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, ulong.Parse(unavailable.Price)));
        ulong before = f.Session.State.Bank.BalanceForRegion(f.Land.Site.Value.Region);
        f.Submit(new { action = "property-buy", key = unavailable.Key });
        Assert.Empty(f.Session.State.Property.OwnedHouses);
        Assert.Equal(before, f.Session.State.Bank.BalanceForRegion(f.Land.Site.Value.Region));
        f.Submit(new { action = "property-enter", key = unavailable.Key });
        Assert.Equal(f.Land.ProfileKey, f.Session.Sites.ActiveProfile);
    }

    [Fact]
    public void Missing_ship_profile_and_forged_storage_actions_preserve_location_and_ownership()
    {
        using Fixture f = new(admitShips: false); f.OpenBank();
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, 100000));
        f.Submit(new { action = "property-buy", key = "ship/small" });
        f.Submit(new { action = "transport-board-ship" });
        Assert.False(f.Session.State.Transport.OnShip);
        Assert.Equal(f.Land.ProfileKey, f.Session.Sites.ActiveProfile);
        f.Submit(new { action = "property-put", key = "ship/small", item = "stack:missing", revision = "1", amount = 1 });
        Assert.False(f.Session.State.Property.TryGetStorageContainer(new("ship/small"), out _));
    }

    [Fact]
    public void Bank_open_uses_current_targeted_dialogue_and_rejects_stale_or_removed_provider()
    {
        using Fixture f = new();
        string revision = f.OpenBankDialogue();
        Assert.True(f.Session.ActivationPanel.View.Dialogue!.BankAvailable);
        f.Submit(new { action = "bank-open", revision = "stale" });
        Assert.False(f.Session.EconomyPanels.ReadPropertyPresentation().BankAvailable);
        f.Submit(new { action = "bank-open", revision });
        Assert.True(f.Session.EconomyPanels.ReadPropertyPresentation().BankAvailable);
        Assert.Null(f.Session.ActivationPanel.View.Dialogue);
        f.Session.State.Npcs.SetPresence(f.BankerId, DaggerfallNpcPresence.Removed);
        Assert.False(f.Session.EconomyPanels.ReadPropertyPresentation().BankAvailable);
        f.Submit(new { action = "bank-open", revision });
        Assert.False(f.Session.EconomyPanels.ReadPropertyPresentation().BankAvailable);
    }

    [Fact]
    public void A_boarded_ship_sets_out_from_its_land_on_the_map_comes_ashore_on_entering_and_stays_owned_on_reload()
    {
        using Fixture f = new(); f.OpenBank();
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, 100000));
        f.Submit(new { action = "property-buy", key = "ship/small" });
        f.AddGold(1000);
        f.Session.Site.Discover(f.Destination.Site!.Value);
        DaggerfallTravelMapPixel land = f.Session.MapPosition.Position();
        f.Submit(new { action = "transport-board-ship" });
        Assert.True(f.Session.State.Transport.OnShip);
        // Aboard, the map still starts the party at the land the ship was boarded from, on the player's own ship.
        f.Submit(new { action = "expedition-open" });
        Assert.Equal(land, f.Session.Expedition.Party);
        Assert.Equal(DaggerfallExpeditionShip.Owned, f.Session.Expedition.Ship);
        // Entering comes ashore at the land the ship was boarded from, leaving the deck.
        f.Submit(new { action = "expedition-enter" });
        Assert.False(f.Session.Expedition.Open);
        Assert.False(f.Session.State.Transport.OnShip);
        Assert.Equal(f.Land.ProfileKey, f.Session.Sites.ActiveProfile);
        using var restored = f.Restore(f.Session.CaptureSave());
        Assert.Equal(f.Land.ProfileKey, restored.Sites.ActiveProfile);
        Assert.True(restored.State.Property.OwnsShip);
        Assert.Null(restored.State.Transport.ShipReturnProfile);
    }

    [Fact]
    public void Coming_ashore_far_from_town_loads_terrain_at_the_boarding_cell_and_grounds_the_player()
    {
        using Fixture f = new();
        f.OpenBank();
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, 100000));
        f.Submit(new { action = "property-buy", key = "ship/small" });

        // Move two exterior cells east of the town so coming ashore must admit the wilds cell and stand the player there.
        float offset = 2F * DaggerfallExteriorCellResidency.CellSize;
        WorldPoint start = f.Session.State.PlayerControl.Position!.Value;
        WorldPoint wildsPose = new(start.X + offset, start.Y, start.Z);
        f.Session.State.PlayerControl.MoveTo(wildsPose.ToVector());
        _ = f.Session.Exterior.UpdateExteriorResidency();
        DaggerfallExteriorCellId boardingCell = f.Session.Exterior.CurrentExteriorCell();
        Assert.NotEqual(f.Session.Exterior.ActiveExteriorCell(), boardingCell);

        f.Submit(new { action = "transport-board-ship" });
        Assert.True(f.Session.State.Transport.OnShip);
        Assert.Equal(f.Small.ProfileKey, f.Session.Sites.ActiveProfile);

        // Configure a distinct floor height at the wilds cell so we prove StandArrivingPlayer runs after coming ashore.
        float expectedFloor = wildsPose.Y + 0.5F;
        f.Spatial.FloorHit = request => request.Direction.Y < 0
            ? default(SpatialHit) with { Present = true, Point = new(request.Origin.X, expectedFloor, request.Origin.Z), Normal = System.Numerics.Vector3.UnitY, Converged = true }
            : default;

        f.Submit(new { action = "transport-leave-ship" });
        // Step one update so the newly admitted exterior terrain collider settles and runs deferred arrival grounding.
        f.Session.Update(new ProductUpdate(OuterUpdate(100), []));
        Assert.False(f.Session.State.Transport.OnShip);
        Assert.Equal(f.Land.ProfileKey, f.Session.Sites.ActiveProfile);
        Assert.Null(f.Session.Sites.ReturnProfile);
        DaggerfallExteriorCellResidencySave residency = f.Session.Exterior.CaptureExteriorResidency()!.Value;
        Assert.Equal(boardingCell, residency.Center);
        Assert.True(f.Session.Exterior.ExteriorResidencyInitialized);
        WorldPoint landed = f.Session.Exterior.ExteriorSiteOriginPosition(f.Session.State.PlayerControl.Position!.Value);
        Assert.Equal(wildsPose.X, landed.X, 2);
        Assert.Equal(wildsPose.Z, landed.Z, 2);
        Assert.True(landed.Y > expectedFloor, $"Expected coming ashore to stand the player above floor {expectedFloor}, got {landed.Y}.");
    }

    [Fact]
    public void Restore_rejects_unadmitted_house_and_duplicate_ship_return_authority()
    {
        using Fixture f = new(); f.OpenBank();
        Assert.True(f.Session.State.Bank.TryCreditAccount(f.Land.Site!.Value.Region, 100000));
        f.Submit(new { action = "property-buy", key = "ship/small" });
        f.Submit(new { action = "transport-board-ship" });
        var saved = DaggerfallSavePayload.Read(f.Session.CaptureSave());
        var malformed = saved with { Site = saved.Site with { ReturnAnchor = saved.Transport.ShipReturnProfile!.Site,
            ReturnProfile = saved.Transport.ShipReturnProfile,
            ReturnPose = new(saved.Transport.ShipReturnX!.Value + 1, saved.Transport.ShipReturnY!.Value,
                saved.Transport.ShipReturnZ!.Value, 0, 0) } };
        Assert.Contains("duplicate", Assert.Throws<ArgumentException>(() => f.Restore(DaggerfallSavePayload.Encode(malformed))).Message);
        var badHouse = DaggerfallHouseOwnershipSave.Capture(f.HouseIdentity) with { BuildingSourceKey = "ABSENT.RMB" };
        malformed = saved with { Property = saved.Property with { Houses = [badHouse] } };
        Assert.Contains("admitted house", Assert.Throws<ArgumentException>(() => f.Restore(DaggerfallSavePayload.Encode(malformed))).Message);
        var nonTown = TestPayload.Definitions.Locations.Records.First(site => site.Exterior is not null
            && site.Kind is not (DaggerfallSiteKind.TownCity or DaggerfallSiteKind.TownHamlet or DaggerfallSiteKind.TownVillage)
            && site.Exterior.Buildings.Values.Any(building => building.Source.BuildingType is 1 or >= 17 and <= 20));
        var nonTownBuilding = nonTown.Exterior!.Buildings.Values.First(building => building.Source.BuildingType is 1 or >= 17 and <= 20);
        var invalidHouse = DaggerfallHouseOwnershipSave.Capture(new(nonTown.Id, nonTownBuilding.Source.Id,
            nonTownBuilding.Id.BlockX, nonTownBuilding.Id.BlockY));
        foreach (bool retained in new[] { false, true })
        {
            malformed = saved with { Property = saved.Property with {
                Houses = retained ? [] : [invalidHouse], RetainedHouses = retained ? [invalidHouse] : [] } };
            Assert.Contains("admitted house", Assert.Throws<ArgumentException>(() => f.Resolve(malformed)).Message);
        }
        malformed = saved with { Site = saved.Site with {
            ActiveProfile = saved.Site.ActiveProfile! with { Kind = (int)DaggerfallWorldProfileKind.Dungeon },
            ReturnAnchor = saved.Site.Active, ReturnProfile = saved.Site.ActiveProfile,
            ReturnPose = new(1, 1, 1, 0, 0) },
            // This malformed record is intended to reach the ship-interior relation check. The
            // active profile was changed to a dungeon, so retaining the exterior residency records
            // would correctly fail the newer profile/frame preflight before that relation is read.
            ExteriorResidency = null,
            ExteriorLocationResidency = null };
        Assert.Contains("ship interior", Assert.Throws<ArgumentException>(() => f.Resolve(malformed)).Message);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DaggerfallDefinitions definitions = QuestPlaceAllocationTests.Definitions();
        private readonly List<string> releases = [];
        private readonly DaggerfallSiteProfiles profiles;
        private readonly DaggerfallBlocksSnapshot blocks;
        private readonly ResolvedCompositionIdentity identity;
        private ulong step = 1;
        internal DaggerfallSession Session { get; }
        internal SpatialFake Spatial { get; private set; } = null!;
        internal DaggerfallSiteProfile Land { get; }
        internal DaggerfallSiteProfile House { get; }
        internal DaggerfallSiteProfile Destination { get; }
        internal long BankerId { get; private set; }
        internal DaggerfallSiteProfile Small { get; }
        internal DaggerfallSiteProfile Large { get; }
        internal DaggerfallHouseIdentity HouseIdentity { get; }
        internal Fixture(bool admitShips = true, bool questBuildingScenario = false, bool ordinaryHouse = false, bool automaticQuest = false)
        {
            if (automaticQuest) definitions = QuestPlaceAllocationTests.Definitions();
            string root = TestData.RepositoryRoot;
            var content = FullContent(root); var source = ReadInputs(root);
            identity = TestSessions.Resolve(content, new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
            blocks = DaggerfallBlocksContent.Read(TestContentFiles.ReadCopy(Path.Combine(root, "content/worldrpg/payloads/daggerfall.blocks.json")));
            var site = definitions.Locations.Records.First(value => value.Kind == DaggerfallSiteKind.TownCity
                && value.Exterior is { PortTownAndUnknown: > 0 } exterior
                && exterior.Buildings.Values.Any(building => building.Source.BuildingType == 1 && building.ModelRadius > 0)
                && (!questBuildingScenario || (exterior.Buildings.Values.Count(building => building.Source.BuildingType == 1)
                    < Math.Min(exterior.Buildings.Count / 10, 20)
                    && exterior.Buildings.Values.Count(building => building.Source.BuildingType is >= 17 and <= 20 && building.ModelRadius > 0) >= 2))
                && (!automaticQuest || EligibleLastHouse(value)));
            bool EligibleLastHouse(DaggerfallSiteRecord candidate)
            {
                var last = candidate.Exterior!.Buildings.Values.Where(building => building.Source.BuildingType is >= 17 and <= 20)
                    .OrderBy(building => building.Id.BlockY).ThenBy(building => building.Id.BlockX).ThenBy(building => building.Id.Index).LastOrDefault();
                return last is { ModelRadius: > 0 } && last.Source.FactionId is not (42 or 108)
                    && blocks.QuestMarkers.TryGetValue(new(last.Source.Id.SourceKey, last.Source.Id.Index), out var markers) && markers.Count > 0;
            }
            var ordered = site.Exterior!.Buildings.Values.Where(value => value.ModelRadius > 0
                && (ordinaryHouse ? value.Source.BuildingType is >= 17 and <= 20 : value.Source.BuildingType == 1))
                .OrderBy(value => value.Id.BlockY).ThenBy(value => value.Id.BlockX).ThenBy(value => value.Id.Index);
            var building = ordinaryHouse ? ordered.Last() : ordered.First();
            HouseIdentity = new(site.Id, building.Source.Id, building.Id.BlockX, building.Id.BlockY);
            House = new(new ProjectFacts(new WorldPoint(3, 1, 1), new Dictionary<long, AuthoredActor>()), source.Geometry, source.WorldAppearance, source.InitialLook, source.Materials, new Dictionary<long, NormalizedActorSprite>(),
                source.MobileSprites, source.Audio, source.ClassicPresentation, site.Id, profileKind: DaggerfallWorldProfileKind.Interior,
                logicalProfileId: DaggerfallWorldProfileIds.Interior(site.Id, new(building.Id.BlockX, building.Id.BlockY, building.Id.Index)).LogicalId, interiorBuilding: new(building.Id.BlockX, building.Id.BlockY, building.Source.Id, building.Source.BuildingType, building.Source.FactionId));
            Land = new(new ProjectFacts(new WorldPoint(1, 1, 1), new Dictionary<long, AuthoredActor>()), source.Geometry, source.WorldAppearance, source.InitialLook, source.Materials, new Dictionary<long, NormalizedActorSprite>(),
                source.MobileSprites, source.Audio, source.ClassicPresentation, site.Id, profileKind: DaggerfallWorldProfileKind.Exterior,
                logicalProfileId: DaggerfallWorldProfileIds.Exterior(site.Id).LogicalId, portals: [new("house-entrance", new(1, 1, 1), 2, House.ProfileKey.LogicalId)],
                billboardSprites: source.BillboardSprites, terrainTextures: source.TerrainTextures);
            var destination = definitions.Locations.Records.Where(value => value.Kind == DaggerfallSiteKind.TownCity && value.Id != site.Id)
                .OrderBy(value => Math.Abs(value.MapPixelX - site.MapPixelX) + Math.Abs(value.MapPixelY - site.MapPixelY)).First();
            Destination = new(new ProjectFacts(new WorldPoint(1, 1, 1), new Dictionary<long, AuthoredActor>()), source.Geometry, source.WorldAppearance, source.InitialLook, source.Materials, new Dictionary<long, NormalizedActorSprite>(),
                source.MobileSprites, source.Audio, source.ClassicPresentation, destination.Id,
                profileKind: DaggerfallWorldProfileKind.Exterior, logicalProfileId: DaggerfallWorldProfileIds.Exterior(destination.Id).LogicalId,
                billboardSprites: source.BillboardSprites, terrainTextures: source.TerrainTextures);
            Small = Assembled(DaggerfallWorldProfileIds.Exterior(SmallShip));
            Large = Assembled(DaggerfallWorldProfileIds.Exterior(LargeShip));
            profiles = new(admitShips ? [Land, House, Small, Large, Destination] : [Land, House, Destination]);
            Session = Create(null);
        }
        private DaggerfallSession Create(RulesetSavePayload? saved)
        {
            ContentFake content = new(releases);
            foreach (var profile in new[] { Land, House, Small, Large, Destination })
            {
                PopulateContent(content, profile);
                PopulateTerrainContent(content, profile);
            }
            var spatial = SpatialFake.Create(releases);
            spatial.KeepPosition = true;
            Spatial = spatial;
            var engine = EngineContextFake.Create(content, spatial.Service,
                new AppearanceFake(releases), random: LodgingRandom.Create());
            DaggerfallSkyMedia sky = DaggerfallSkyMedia.Read(TestSessions.Data(FullContent(TestData.RepositoryRoot)));
            DaggerfallSessionComposition composition = new(definitions, Land, DaggerfallTuning.Defaults, identity)
                { Profiles = profiles, Blocks = blocks, Sky = sky };
            return saved is null ? DaggerfallSession.StartNew(engine.Context, composition) : DaggerfallSession.Restore(engine.Context, composition, saved);
        }
        internal void OpenBank(DaggerfallSession? session = null)
        {
            session ??= Session;
            var site = session.Site.ActiveSite!;
            var npcSite = new DaggerfallNpcSite(site.Region, site.Name, string.Empty);
            long id = session.State.Npcs.RegisterStable(DaggerfallNpcKind.Static, "property-test.banker", npcSite,
                new("Breton", "Male", 0, 0, 0, 0), "banker", ["banking"]);
            Assert.True(session.Banking.TryOpen(new(id, npcSite, "banking")));
        }
        internal string OpenBankDialogue()
        {
            var site = Session.Site.ActiveSite!;
            BankerId = Session.State.Npcs.RegisterCivilian(
                new(site.Region, site.Name, string.Empty), new("Breton", "Male", 0, 0, 0, 0), "banker", ["talk", "banking"]);
            WorldPoint position = Session.State.PlayerControl.Position!.Value;
            Session.State.Npcs.Place(BankerId, Session.Sites.ActiveProfile,
                WorldPoint.From(Session.Exterior.LocalToProfile(position.ToVector())));
            Session.Civilians.Materialize(BankerId, new ActorPose(position, 0));
            var target = Session.Dialogue.NpcTargets().Single(value => value.Identity.Value == (ulong)BankerId);
            Assert.True(Session.Dialogue.ActivateNpc(new(false, target)).Applied);
            return Session.ActivationPanel.View.Dialogue!.Revision;
        }
        internal void AddGold(ulong amount)
        {
            var stack = InventoryStackId.Parse($"property.gold.{step}");
            Session.State.Inventory.Grant(new(new InventoryItemId("gold-piece"), stack, amount));
            var item = definitions.RequireItem(new("gold-piece"));
            Session.State.ItemInstances.RegisterStack(DaggerfallItemOwner.Player, stack, DaggerfallItemInstanceMetadata.Default(item, DaggerfallItemOwner.Player));
        }
        internal void Submit(object action) => Session.Update(new ProductUpdate(OuterUpdate(step++), [Ui(JsonSerializer.Serialize(action))]));
        internal DaggerfallSession Restore(RulesetSavePayload save) => Create(save);
        internal void Resolve(DaggerfallSavePayload save) => save.ResolveRestore(definitions, Land, profiles);
        public void Dispose() => Session.Dispose();

        private static void PopulateTerrainContent(ContentFake content, DaggerfallSiteProfile profile)
        {
            foreach (NormalizedTerrainTexture texture in profile.TerrainTextures.Values)
                content.Add(texture.TexturePath, texture.TextureSha256);
        }
    }
}
