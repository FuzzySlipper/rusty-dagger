using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Guilds;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Property;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Consumer checks for the Charing bank and knightly-order profiles.  The callers discover the
/// providers through the normal admitted site lifecycle; no registry row, actor, or service is
/// created by the fixture.
/// </summary>
public sealed class SourceBackedGuildBankSessionTests
{
    [Fact]
    public void Source_bank_teller_opens_regional_account_and_persists_source_house_purchase()
    {
        using SourceBackedGuildBankSessionFixture fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.BankProfile);

        DaggerfallNpc teller = SourceNpc(session, faction: 510, service: "banking");
        Assert.Equal("bank teller", teller.Role);
        Assert.Equal(fixture.BankProfile.Site!.Value.Region, teller.Site.Region);
        OpenSourceNpc(session, teller);
        DaggerfallDialogueView dialogue = Assert.IsType<DaggerfallDialogueView>(session.ActivationPanel.View.Dialogue);
        Assert.True(dialogue.BankAvailable);
        Assert.Contains(dialogue.Topics, topic => topic.Id == "directions");

        Submit(session, 1, new { action = "bank-open", revision = dialogue.Revision });
        Assert.True(session.EconomyPanels.ReadPropertyPresentation().BankAvailable);

        AddGold(session, 1_000_000);
        Submit(session, 2, new { action = "currency-deposit-gold", amount = 1_000_000 });
        int region = fixture.BankProfile.Site!.Value.Region;
        Assert.Equal(1_000_000UL, session.State.Bank.BalanceForRegion(region));

        // Charing is a source town with a bank but no port-town byte, so its admitted bank offers
        // the actual local house deeds rather than a fabricated ship deed. The bank remains the
        // ordinary authority for this source property purchase.
        DaggerfallPropertyOfferView house = session.EconomyPanels.ReadPropertyPresentation().Offers
            .First(offer => offer.Key.StartsWith("house/", StringComparison.Ordinal) && offer.CanBuy);
        Assert.DoesNotContain(session.EconomyPanels.ReadPropertyPresentation().Offers, offer => !offer.Key.StartsWith("house/", StringComparison.Ordinal));
        ulong housePrice = ulong.Parse(house.Price, System.Globalization.CultureInfo.InvariantCulture);
        ulong carriedBeforePurchase = session.State.Currency.Read().Gold;
        ulong carriedDebit = Math.Min(carriedBeforePurchase, housePrice);
        ulong expectedAccountDebit = housePrice - carriedDebit;
        Submit(session, 3, new { action = "property-buy", key = house.Key });
        DaggerfallHouseIdentity ownedHouse = Assert.Single(session.State.Property.OwnedHouses);
        Assert.Equal(house.Key, DaggerfallPropertyStorageKey.ForHouse(ownedHouse).Value);
        Assert.Equal(1_000_000UL - expectedAccountDebit, session.State.Bank.BalanceForRegion(region));
        Assert.Equal(carriedBeforePurchase - carriedDebit, session.State.Currency.Read().Gold);

        DaggerfallSavePayload saved = DaggerfallSavePayload.Read(session.CaptureSave());
        using DaggerfallSession restored = fixture.Restore(DaggerfallSavePayload.Encode(saved));
        Assert.Contains(restored.State.Property.OwnedHouses, houseIdentity => houseIdentity == ownedHouse);
        Assert.Equal(1_000_000UL - expectedAccountDebit, restored.State.Bank.BalanceForRegion(region));
        Assert.Equal(carriedBeforePurchase - carriedDebit, restored.State.Currency.Read().Gold);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Leaving_the_banks_page_closes_the_bank_and_play_goes_on(bool pageReplaced)
    {
        using SourceBackedGuildBankSessionFixture fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.BankProfile);
        DaggerfallNpc teller = SourceNpc(session, faction: 510, service: "banking");
        for (ulong step = 1; step <= 11; step += 10)
        {
            OpenSourceNpc(session, teller);
            Submit(session, step, new { action = "bank-open", revision = session.ActivationPanel.View.Dialogue!.Revision });
            Submit(session, step + 1, new { action = "menu", open = true });
            session.ApplyProductMode(ProductMode.Modal);
            AddGold(session, 100);
            Submit(session, step + 2, new { action = "currency-deposit-gold", amount = 100 });
            Assert.True(session.EconomyPanels.ReadPropertyPresentation().BankAvailable);
            Assert.Null(session.PendingModeRequest);

            if (pageReplaced) session.PublishInitial();
            else Submit(session, step + 3, new { action = "menu", open = false });
            Assert.Equal(ProductMode.Playing, session.PendingModeRequest);
            session.ApplyProductMode(ProductMode.Playing);
            Assert.False(session.EconomyPanels.ReadPropertyPresentation().BankAvailable);
            // The teller serves again when asked again; the page alone does not bring the bank back.
            Submit(session, step + 4, new { action = "menu", open = true });
            Assert.False(session.EconomyPanels.ReadPropertyPresentation().BankAvailable);
            Submit(session, step + 5, new { action = "menu", open = false });
        }
        Assert.Equal(200UL, session.State.Bank.BalanceForRegion(fixture.BankProfile.Site!.Value.Region));
    }

    [Fact]
    public void Source_knightly_order_providers_grant_rank_armor_once_and_persist_the_claim()
    {
        using SourceBackedGuildBankSessionFixture fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);

        DaggerfallNpc armorer = SourceNpc(session, faction: 845, service: "armor");
        DaggerfallNpc steward = SourceNpc(session, faction: 848, service: "house");
        DaggerfallNpc quester = SourceNpc(session, faction: 846, service: "quests");
        Assert.Equal("armorer", armorer.Role);
        Assert.Equal("property steward", steward.Role);
        Assert.Contains("talk", quester.Services);
        Assert.Equal(368, fixture.KnightlyProfile.InteriorBuilding!.FactionId);

        // This is the canonical social owner setup used by a real player joining the order. The
        // source provider remains the NPC admitted from KDRAAL01.RMB; no test NPC is registered.
        _ = session.State.Social.JoinGuild(368, 0);
        OpenSourceNpc(session, armorer);
        DaggerfallDialogueView dialogue = Assert.IsType<DaggerfallDialogueView>(session.ActivationPanel.View.Dialogue);
        DaggerfallDialogueTopicOption armorTopic = Assert.Single(dialogue.Topics, topic => topic.Id == "armor");
        Submit(session, 5, new { action = "dialogue-topic", revision = dialogue.Revision, topic = armorTopic.Id });

        dialogue = Assert.IsType<DaggerfallDialogueView>(session.ActivationPanel.View.Dialogue);
        Assert.Contains(dialogue.Topics, topic => topic.Id == "armor");
        DaggerfallDialogueTopicOption armorChoice = dialogue.Topics.First(topic => topic.Id == "armor");
        Assert.False(string.IsNullOrWhiteSpace(armorChoice.Key));
        Submit(session, 6, new { action = "dialogue-topic", revision = dialogue.Revision,
            topic = armorChoice.Id, key = armorChoice.Key });
        string armorDefinition = $"template-{armorChoice.Key}-iron";
        Assert.Contains(session.State.Inventory.Read().UniqueItems,
            item => item.Definition.Value == armorDefinition);
        Assert.True(session.State.KnightlyClaims.Read(368).HasArmorClaim(0));

        DaggerfallSavePayload saved = DaggerfallSavePayload.Read(session.CaptureSave());
        using DaggerfallSession restored = fixture.Restore(DaggerfallSavePayload.Encode(saved));
        Assert.True(restored.State.KnightlyClaims.Read(368).HasArmorClaim(0));
        int uniqueArmorCount = restored.State.Inventory.Read().UniqueItems.Count(
            item => item.Definition.Value == armorDefinition);

        // The same admitted armorer can be revisited after reload, but the canonical claim owner
        // rejects the already-used rank and does not materialize a second reward.
        DaggerfallNpc restoredArmorer = SourceNpc(restored, faction: 845, service: "armor");
        OpenSourceNpc(restored, restoredArmorer);
        DaggerfallDialogueView restoredDialogue = Assert.IsType<DaggerfallDialogueView>(restored.ActivationPanel.View.Dialogue);
        Submit(restored, 7, new { action = "dialogue-topic", revision = restoredDialogue.Revision, topic = "armor" });
        restoredDialogue = Assert.IsType<DaggerfallDialogueView>(restored.ActivationPanel.View.Dialogue);
        Assert.Contains(restoredDialogue.Topics, topic => topic.Id == "armor");
        string? repeatedChoice = restoredDialogue.Topics.First(topic => topic.Id == "armor").Key;
        Submit(restored, 8, new { action = "dialogue-topic", revision = restoredDialogue.Revision,
            topic = "armor", key = repeatedChoice });
        Assert.Equal(uniqueArmorCount, restored.State.Inventory.Read().UniqueItems.Count(
            item => item.Definition.Value == armorDefinition));

        // Rank nine is the source gate for the house entitlement. The existing property owner is
        // then responsible for choosing and persisting the admitted local house.
        for (int day = 1; day <= 9; day++) _ = restored.State.Social.PromoteGuild(368, day);
        DaggerfallNpc restoredSteward = SourceNpc(restored, faction: 848, service: "house");
        OpenSourceNpc(restored, restoredSteward);
        DaggerfallDialogueView houseDialogue = Assert.IsType<DaggerfallDialogueView>(restored.ActivationPanel.View.Dialogue);
        Assert.Contains(houseDialogue.Topics, topic => topic.Id == "house");
        Submit(restored, 9, new { action = "dialogue-topic", revision = houseDialogue.Revision, topic = "house" });
        Assert.NotEmpty(restored.State.Property.OwnedHouses);
        DaggerfallHouseIdentity awardedHouse = Assert.Single(restored.State.Property.OwnedHouses);

        using DaggerfallSession reloaded = fixture.Restore(restored.CaptureSave());
        Assert.Contains(reloaded.State.Property.OwnedHouses, house => house == awardedHouse);

        // A reload must retain the canonical one-time property claim. Revisit the same admitted
        // source steward and exercise the ordinary topic again; the property owner must reject
        // repetition without adding a second local house.
        DaggerfallNpc reloadedSteward = SourceNpc(reloaded, faction: 848, service: "house");
        OpenSourceNpc(reloaded, reloadedSteward);
        DaggerfallDialogueView repeatedHouseDialogue =
            Assert.IsType<DaggerfallDialogueView>(reloaded.ActivationPanel.View.Dialogue);
        Assert.Contains(repeatedHouseDialogue.Topics, topic => topic.Id == "house");
        Submit(reloaded, 10, new { action = "dialogue-topic", revision = repeatedHouseDialogue.Revision,
            topic = "house" });
        Assert.Single(reloaded.State.Property.OwnedHouses);
        Assert.Equal(awardedHouse, Assert.Single(reloaded.State.Property.OwnedHouses));
    }

    [Fact]
    public void Source_mages_buy_spells_and_spellmaker_use_admitted_providers_and_encoded_restore()
    {
        using SourceBackedGuildBankSessionFixture fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.MagesProfile);

        DaggerfallNpc seller = SourceNpc(session, faction: 60, service: "buy-spells");
        DaggerfallNpc maker = SourceNpc(session, faction: 64, service: "make-spells");
        Assert.Equal("spell seller", seller.Role);
        Assert.Equal("spellmaker", maker.Role);
        AddSpellbook(session);
        AddGold(session, 100_000);

        OpenSourceNpc(session, seller);
        DaggerfallSpellbookView initial = session.Spellbook.Read();
        DaggerfallSpellSaleView sale = Assert.IsType<DaggerfallSpellSaleView>(initial.Sale);
        DaggerfallSpellOffer offer = Assert.Single(sale.Offers, value => value.Key == "spell.023");
        Submit(session, 1, new { action = "spell-buy", revision = sale.Revision, key = offer.Key,
            amount = offer.Price, confirm = true });
        Assert.Contains(offer.Key, session.State.Character.KnownSpells);
        Assert.Equal("Spell added to your spellbook.", session.Spellbook.Read().Result);

        FillMagicka(session);
        Submit(session, 2, new { action = "spell-ready", key = offer.Key });
        Assert.Equal(offer.Key, session.Spellbook.Read().Ready);
        DaggerfallSavePayload sellerSave = DaggerfallSavePayload.Read(session.CaptureSave());
        using DaggerfallSession restoredSeller = fixture.Restore(DaggerfallSavePayload.Encode(sellerSave));
        Assert.Contains(offer.Key, restoredSeller.State.Character.KnownSpells);
        Assert.Equal(offer.Key, restoredSeller.Spellbook.Read().Ready);

        // Spellmaking requires the same canonical Mages Guild membership that the concrete source
        // catalog names for faction 64. The provider itself remains the admitted MAGEAA14.RMB NPC.
        _ = restoredSeller.State.Social.JoinGuild(40, 0);
        AddGold(restoredSeller, 100_000);
        DaggerfallNpc restoredMaker = SourceNpc(restoredSeller, faction: 64, service: "make-spells");
        OpenSourceNpc(restoredSeller, restoredMaker);
        DaggerfallSpellMakerView makerView = Assert.IsType<DaggerfallSpellMakerView>(restoredSeller.Spellbook.Read().Maker);
        DaggerfallSpellMakerEffect effect = Assert.Single(makerView.Effects, value => value.Key == "free-action");
        DaggerfallSpellEffectDefinition setting = new(effect.Key, effect.Type, effect.SubType,
            3, 7, 2, 1, 1, 1, 1, 1, 1, 1, 1);
        DaggerfallSpellDraft draft = new("Source freedom", 4, 0, 1, [setting]);
        string draftText = JsonSerializer.Serialize(draft, DaggerfallSpellDraftJsonContext.Default.DaggerfallSpellDraft);
        Submit(restoredSeller, 3, new { action = "spellmaker-draft", revision = makerView.Revision, text = draftText });
        makerView = Assert.IsType<DaggerfallSpellMakerView>(restoredSeller.Spellbook.Read().Maker);
        DaggerfallSpellConstructionQuote quote = Assert.IsType<DaggerfallSpellConstructionQuote>(makerView.Quote);
        Assert.True(quote.Eligible);
        Submit(restoredSeller, 4, new { action = "spellmaker-buy", revision = makerView.Revision,
            key = quote.Key, amount = (ulong)quote.Gold, confirm = true });
        Assert.Equal("Custom spell added to your spellbook.", restoredSeller.Spellbook.Read().Result);
        string customKey = Assert.Single(restoredSeller.State.Character.KnownSpells,
            value => value.StartsWith("custom-spell.", StringComparison.Ordinal));
        Submit(restoredSeller, 5, new { action = "spellmaker-buy", revision = makerView.Revision,
            key = quote.Key, amount = (ulong)quote.Gold, confirm = true });
        Assert.Equal("Check the current spell construction preview before buying.", restoredSeller.Spellbook.Read().Result);

        FillMagicka(restoredSeller);
        Submit(restoredSeller, 6, new { action = "spell-ready", key = customKey });
        Assert.Equal(customKey, restoredSeller.Spellbook.Read().Ready);
        DaggerfallSavePayload makerSave = DaggerfallSavePayload.Read(restoredSeller.CaptureSave());
        Assert.Contains(makerSave.CustomSpells, value => value.Key == customKey && !value.SpellsForSale);
        using DaggerfallSession restoredMakerSession = fixture.Restore(DaggerfallSavePayload.Encode(makerSave));
        Assert.Contains(customKey, restoredMakerSession.State.Character.KnownSpells);
        Assert.Equal(customKey, restoredMakerSession.Spellbook.Read().Ready);
    }

    [Fact]
    public void Source_kynareth_seller_rank_gate_and_paid_blessing_survive_save_then_expire()
    {
        using SourceBackedGuildBankSessionFixture fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KynarethProfile);

        DaggerfallNpc seller = SourceNpc(session, faction: 496, service: "buy-spells");
        DaggerfallNpc priest = SourceNpc(session, faction: 810, service: "donate");
        Assert.Equal("spell seller", seller.Role);
        Assert.Equal("priest", priest.Role);
        AddSpellbook(session);
        AddGold(session, 100_000);

        OpenSourceNpc(session, seller);
        Assert.Null(session.Spellbook.Read().Sale);
        _ = session.State.Social.JoinGuild(36, 0);
        for (int rank = 0; rank < 3; rank++) _ = session.State.Social.PromoteGuild(36, 0);
        OpenSourceNpc(session, seller);
        DaggerfallSpellSaleView sale = Assert.IsType<DaggerfallSpellSaleView>(session.Spellbook.Read().Sale);
        DaggerfallSpellOffer offer = Assert.Single(sale.Offers, value => value.Key == "spell.023");
        Submit(session, 1, new { action = "spell-buy", revision = sale.Revision, key = offer.Key,
            amount = offer.Price, confirm = true });
        Assert.Contains(offer.Key, session.State.Character.KnownSpells);

        using DaggerfallSession restored = fixture.Restore(session.CaptureSave());
        Assert.Contains(offer.Key, restored.State.Character.KnownSpells);
        AddGold(restored, 1);
        DaggerfallNpc restoredPriest = SourceNpc(restored, faction: 810, service: "donate");
        OpenSourceNpc(restored, restoredPriest);
        DaggerfallDialogueView dialogue = Assert.IsType<DaggerfallDialogueView>(restored.ActivationPanel.View.Dialogue);
        Assert.Contains(dialogue.Topics, value => value.Id == "donate");
        Submit(restored, 2, new { action = "dialogue-topic", revision = dialogue.Revision,
            topic = "donate", amount = 1UL });
        DaggerfallTempleBlessingState blessing = DaggerfallTempleBlessingEffects.Read(
            Assert.Single(restored.State.Effects.Active).State);
        Assert.Equal(DaggerfallConcreteGuildCatalog.KynarethFactionId, blessing.DeityFactionId);
        Assert.Equal(DaggerfallTempleBlessingTarget.Endurance, blessing.Target);
        Assert.Equal(1, blessing.DurationMinutes);

        using DaggerfallSession blessingReload = fixture.Restore(restored.CaptureSave());
        Assert.Single(blessingReload.State.Effects.Active);
        _ = blessingReload.AdvanceElapsedTime(59);
        Assert.Single(blessingReload.State.Effects.Active);
        _ = blessingReload.AdvanceElapsedTime(1);
        Assert.Empty(blessingReload.State.Effects.Active);
    }

    private static DaggerfallNpc SourceNpc(DaggerfallSession session, int faction, string service) =>
        Assert.Single(session.State.Npcs.All, npc => npc.Kind == DaggerfallNpcKind.Static
            && npc.Presence == DaggerfallNpcPresence.Active && npc.Appearance.FactionId == faction
            && npc.Services.Contains(service, StringComparer.Ordinal));

    private static void OpenSourceNpc(DaggerfallSession session, DaggerfallNpc npc)
    {
        DaggerfallActivationTarget target = Assert.Single(session.Dialogue.NpcTargets(),
            value => value.Identity.Value == checked((ulong)npc.DurableId));
        DaggerfallActivationOutcome outcome = session.Dialogue.ActivateNpc(
            new(false, target));
        Assert.True(outcome.Applied, outcome.Message);
    }

    private static void Submit(DaggerfallSession session, ulong step, object action) =>
        session.Update(new ProductUpdate(OuterUpdate(step), [Ui(JsonSerializer.Serialize(action))]));

    private static void AddGold(DaggerfallSession session, ulong amount)
    {
        DaggerfallItemFactory factory = new(TestPayload.Definitions, RandomMinimum.Create());
        int suffix = 0;
        InventoryStackId stack;
        do
        {
            stack = InventoryStackId.Parse(suffix == 0
                ? "source.guild-bank.test.gold"
                : $"source.guild-bank.test.gold.{suffix}");
            suffix++;
        }
        while (session.State.Inventory.Read().Stacks.Any(value => value.Id == stack));
        factory.Materialize(factory.Create(new("Currency", "source.guild-bank.test.gold", DaggerfallItemOwner.Player,
            Quantity: amount, TemplateIndex: 276)), session.State.Inventory, session.State.ItemInstances,
            stack);
    }

    private static void AddSpellbook(DaggerfallSession session)
    {
        DaggerfallItemFactory factory = new(TestPayload.Definitions, RandomMinimum.Create());
        factory.Materialize(factory.Create(new("MiscItems", "source.guild-bank.test.spellbook", DaggerfallItemOwner.Player,
            Quantity: 1, TemplateIndex: 132)), session.State.Inventory, session.State.ItemInstances,
            InventoryStackId.Parse("source.guild-bank.test.spellbook"), session.UniqueItemAllocator.AllocateReference());
    }

    private static void FillMagicka(DaggerfallSession session)
    {
        Track magicka = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("magicka"));
        magicka.Maximum.BaseValue = 10_000;
        magicka.SetCurrent(10_000);
    }
}

internal sealed class SourceBackedGuildBankSessionFixture : IDisposable
{
    private readonly DaggerfallDefinitions _definitions;
    private readonly List<DaggerfallSiteProfile> _sites;
    private readonly List<ContentFake> _contents = [];
    private readonly DaggerfallSiteProfiles _profiles;
    private readonly DaggerfallSessionComposition _composition;
    internal IRandomService? Random { get; set; }
    internal IVideoService? Video { get; set; }

    internal DaggerfallSiteProfile BankProfile { get; }
    internal DaggerfallSiteProfile KnightlyProfile { get; }
    internal DaggerfallSiteProfile MagesProfile { get; }
    internal DaggerfallSiteProfile KynarethProfile { get; }
    internal DaggerfallSiteProfile ExteriorProfile { get; }
    internal DaggerfallSiteProfile SmallShipProfile { get; }
    internal EngineContextFake? LastEngine { get; private set; }
    internal DaggerfallSiteProfile StartProfile => _sites[0];

    private SourceBackedGuildBankSessionFixture(
        DaggerfallDefinitions definitions,
        DaggerfallSiteProfile[] sites,
        DaggerfallSiteProfiles profiles,
        DaggerfallSessionComposition composition,
        DaggerfallSiteProfile bank,
        DaggerfallSiteProfile knightly,
        DaggerfallSiteProfile mages,
        DaggerfallSiteProfile kynareth,
        DaggerfallSiteProfile exterior,
        DaggerfallSiteProfile smallShip)
    {
        _definitions = definitions;
        _sites = [.. sites];
        _profiles = profiles;
        _composition = composition;
        BankProfile = bank;
        KnightlyProfile = knightly;
        MagesProfile = mages;
        KynarethProfile = kynareth;
        ExteriorProfile = exterior;
        SmallShipProfile = smallShip;
    }

    internal static SourceBackedGuildBankSessionFixture Create(DaggerfallTuning? tuning = null,
        Func<DaggerfallSessionComposition, DaggerfallSessionComposition>? configure = null)
    {
        string root = TestData.RepositoryRoot;
        ProductContent content = FullContent(root);
        ResolvedGameComposition resolved = TestSessions.Resolve(content,
            new GameBundleId("daggerfall.classic")).RequireComposition();
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile[] sites = [.. SuiteSites()];
        DaggerfallSiteProfiles profiles = new(sites, Assembly.Value);
        DaggerfallSiteProfile bank = SourceProfile(sites, "BANKAL01.RMB", 1, 5, 17, 3, 0);
        DaggerfallSiteProfile knightly = SourceProfile(sites, "KDRAAL01.RMB", 3, 2, 14, 11, 368);
        DaggerfallSiteProfile mages = SourceProfile(sites, "MAGEAA14.RMB", 3, 4, 0, 11, 40);
        DaggerfallSiteProfile kynareth = SourceProfile(sites, "TEMPAAH0.RMB", 3, 1, 13, 14, 35);
        DaggerfallSiteProfile exterior = Assert.Single(sites, profile =>
            profile.ProfileKind == DaggerfallWorldProfileKind.Exterior && profile.Site == bank.Site);
        DaggerfallSiteId smallShipSite = Assert.Single(definitions.Locations.Records,
            location => location.Kind == DaggerfallSiteKind.HomeYourShips
                && location.Id == new DaggerfallSiteId(31, 1)).Id;
        DaggerfallSiteProfile smallShip = Assert.Single(sites, profile =>
            profile.ProfileKind == DaggerfallWorldProfileKind.Exterior && profile.Site == smallShipSite);

        ContentPack blocksPack = resolved.ContentPacks.Single(pack => pack.Role == new ContentPackRoleId("daggerfall.blocks"));
        DaggerfallBlocksSnapshot blocks = DaggerfallBlocksContent.Read(blocksPack.Payload);
        blocks.AdmitLocations(definitions.Locations);
        DaggerfallSessionComposition composition = new(definitions, bank, tuning ?? DaggerfallTuning.Defaults, resolved.Identity)
        {
            Profiles = profiles,
            Blocks = blocks,
        };
        return new(definitions, sites, profiles, configure?.Invoke(composition) ?? composition, bank, knightly, mages, kynareth, exterior, smallShip);
    }

    private static DaggerfallSiteProfile SourceProfile(IEnumerable<DaggerfallSiteProfile> sites, string sourceKey,
        int blockX, int blockY, int buildingIndex, int buildingType, int factionId)
    {
        DaggerfallSiteProfile[] matches = [.. sites.Where(profile =>
            profile.ProfileKind == DaggerfallWorldProfileKind.Interior
            && profile.InteriorBuilding is { } building
            && building.Building.SourceKey == sourceKey
            && building.BlockX == blockX && building.BlockY == blockY
            && building.Building.Index == buildingIndex
            && building.BuildingType == buildingType && building.FactionId == factionId)];
        return Assert.Single(matches);
    }

    internal DaggerfallSiteProfile AdmitProfile(DaggerfallWorldProfileKey key)
    {
        DaggerfallSiteProfile extra = _profiles.Require(key);
        if (!_sites.Any(s => s.ProfileKey == key))
            _sites.Add(extra);
        foreach (ContentFake content in _contents)
            PopulateStreamedContent(content, [extra]);
        return extra;
    }

    internal DaggerfallSession Start(DaggerfallSiteProfile profile, Func<DaggerfallSessionComposition, DaggerfallSessionComposition>? configure = null)
    {
        List<string> releases = [];
        ContentFake content = new(releases);
        _contents.Add(content);
        PopulateStreamedContent(content, _sites);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), random: Random, video: Video);
        LastEngine = engine;
        DaggerfallSessionComposition composition = _composition with { StartSite = profile };
        DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, configure?.Invoke(composition) ?? composition);
        session.LocalWeather.State.Force(DaggerfallWeatherKind.Sunny);
        return session;
    }

    internal DaggerfallSession Restore(RulesetSavePayload saved)
    {
        DaggerfallSavePayload payload = DaggerfallSavePayload.Read(saved);
        DaggerfallSiteProfile active = payload.Site.ActiveProfile is { } profile
            ? _profiles.Require(profile.Require())
            : throw new InvalidOperationException("A source-backed save must name its active world profile.");
        List<string> releases = [];
        ContentFake content = new(releases);
        _contents.Add(content);
        PopulateStreamedContent(content, _sites);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), random: Random, video: Video);
        return DaggerfallSession.Restore(engine.Context, _composition with { StartSite = active }, saved);
    }

    public void Dispose() { }
}
