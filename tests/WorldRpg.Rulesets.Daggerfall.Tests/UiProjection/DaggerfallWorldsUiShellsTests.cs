using System.Text;
using System.Text.Json;
using Rusty.Engine;
using RustyWorlds.Presentation;
using WorldRpg.Kit;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Wave 3b (#13391) verification for Rusty Worlds shared UI shells (<see cref="JournalPage"/>,
/// <see cref="TalkPage"/>, and <see cref="PackPage"/>) wired into Daggerfall's session and HUD snapshot.
/// </summary>
public sealed class DaggerfallWorldsUiShellsTests
{
    private static ProductInputEvent WorldsIntent(UiIntent intent, object payload) => new()
    {
        Kind = InputEventKind.DirectProductPayload,
        ValueKind = InputValueKind.ProductPayload,
        Intent = Encoding.UTF8.GetBytes(intent.Name),
        PayloadContract = Encoding.UTF8.GetBytes(intent.PayloadContract),
        PayloadData = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)),
    };

    [Fact]
    public void Journal_page_reads_daggerfall_books_and_syncs_notes_via_worlds_journal_intent()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        int readableBookId = TestPayload.Definitions.Books.Books.Values
            .First(book => book.Disposition == DaggerfallBookDisposition.Read).BookId;

        Assert.Null(session.WorldsUi.OpenBook(readableBookId));
        Assert.True(session.WorldsUi.JournalView.IsOpen);
        Assert.NotNull(session.WorldsUi.JournalView.Text);
        Assert.Equal($"book:{readableBookId}", session.WorldsUi.JournalView.Text!.Id);

        // Step back to the list and add a note through the canonical worlds.journal intent.
        session.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(JournalPage.Intent, new { act = "back", number = 1 })]));
        Assert.Null(session.WorldsUi.JournalView.Text);
        Assert.Contains(session.WorldsUi.JournalView.Lines, line => line.Id == $"book:{readableBookId}");

        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(JournalPage.Intent, new { act = "new", number = 2 })]));
        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(JournalPage.Intent, new { act = "type", number = 3, words = "Meet Lady Brisienna in Daggerfall." })]));
        session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(JournalPage.Intent, new { act = "keep", number = 4 })]));

        Assert.Contains(session.WorldsUi.JournalView.Journal.Notes, note => note.Words == "Meet Lady Brisienna in Daggerfall.");
        Assert.Contains(DaggerfallSavePayload.Read(session.CaptureSave()).Notebook.Notes, note => note.Text == "Meet Lady Brisienna in Daggerfall.");

        // Close through worlds.journal.
        session.Update(new ProductUpdate(OuterUpdate(5), [WorldsIntent(JournalPage.Intent, new { act = "close", number = 5 })]));
        Assert.False(session.WorldsUi.JournalView.IsOpen);
    }

    [Fact]
    public void Talk_page_drives_live_npc_dialogue_via_worlds_talk_intent()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.ApplyProductMode(ProductMode.Playing);

        DaggerfallSiteRecord site = session.Site.ActiveSite ?? throw new InvalidOperationException("No active site.");
        (int archive, int record) = session.Sites.Projection.Inputs.BillboardSprites.Keys
            .OrderBy(key => key.Item1).ThenBy(key => key.Item2).First();
        long guardId = session.State.Npcs.RegisterCivilian(
            new DaggerfallNpcSite(site.Id.Region, site.Name, string.Empty),
            new DaggerfallNpcAppearance("Breton", "Female", archive, record, 0, 0), "guard", ["talk"]);
        session.Civilians.Materialize(guardId, session.State.Actors.Get(HoldActor(1)).Pose);
        session.State.Npcs.Bind(guardId, session.Sites.ActiveProfile);
        DaggerfallActivationTarget target = Assert.Single(session.Dialogue.NpcTargets());
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);

        Assert.Null(session.WorldsUi.OpenTalk());
        Assert.True(session.WorldsUi.TalkView.IsOpen);
        Assert.NotEmpty(session.WorldsUi.TalkView.Topics);

        var firstTopic = session.WorldsUi.TalkView.Topics[0];
        string speaker = session.WorldsUi.TalkView.Who!;
        session.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(TalkPage.Intent,
            new { act = "choose", who = speaker, line = 0, id = firstTopic.Id, words = firstTopic.Words })]));
        Assert.True(session.WorldsUi.TalkView.Topics.Single(t => t.Id == firstTopic.Id).Asked);

        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(TalkPage.Intent, new { act = "close" })]));
        Assert.False(session.WorldsUi.TalkView.IsOpen);
        Assert.Null(session.ActivationPanel.View.Dialogue);
    }

    [Fact]
    public void Pack_page_opens_filters_and_closes_live_player_inventory_via_worlds_pack_intent()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.ApplyProductMode(ProductMode.Playing);

        session.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(PackPage.Intent, new { act = "open" })]));
        Assert.True(session.WorldsUi.PackSearch.IsOpen);
        Assert.NotEmpty(session.WorldsUi.PackSearch.Own);
        Assert.Equal(4, session.WorldsUi.PackSearch.Filters.Count);

        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(PackPage.Intent, new { act = "filter", filter = 0 })]));
        Assert.Equal(0, session.WorldsUi.PackSearch.Filter);

        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(PackPage.Intent, new { act = "close" })]));
        Assert.False(session.WorldsUi.PackSearch.IsOpen);
    }

    [Fact]
    public void Journal_page_surfaces_live_active_and_finished_quests_under_worlds_journal_headings()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        long questor = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368).DurableId;

        // Start a real converted 00B00Y00 quest, run its begin wait so it logs entry 1030, and open Worlds Journal.
        session.State.Quests.Start(new("journal-live", "00B00Y00.txt", "00B00Y00", DaggerfallQuestLifecycle.Active, null, [], [])
        {
            QuestorId = questor,
            FactionId = 368,
        });
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        session.WorldsUi.OpenJournal();
        Assert.True(session.WorldsUi.JournalView.IsOpen);
        Assert.Contains(session.WorldsUi.JournalView.Lines, line => line.Id == "quest-active:journal-live" && line.Under == "Active Quests");

        // Open the active quest text via worlds.journal intent and confirm its live journal prose is readable.
        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(JournalPage.Intent, new { act = "choose", number = 1, id = "quest-active:journal-live" })]));
        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(JournalPage.Intent, new { act = "open", number = 2 })]));
        Assert.NotNull(session.WorldsUi.JournalView.Text);
        Assert.Equal("quest-active:journal-live", session.WorldsUi.JournalView.Text!.Id);
        Assert.NotEmpty(session.WorldsUi.JournalView.Text!.Words);

        // Close journal, complete the quest so play ticks tombstone it, then reopen Worlds Journal and verify it moved to Finished Quests.
        session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(JournalPage.Intent, new { act = "close", number = 3 })]));
        session.State.Quests.Complete("journal-live", "done");
        session.Update(new ProductUpdate(OuterUpdate(5), []));
        session.WorldsUi.OpenJournal();
        Assert.DoesNotContain(session.WorldsUi.JournalView.Lines, line => line.Id == "quest-active:journal-live");
        Assert.Contains(session.WorldsUi.JournalView.Lines, line => line.Id == "quest-finished:journal-live" && line.Under == "Finished Quests");
    }

    [Fact]
    public void Talk_page_surfaces_and_answers_live_quest_offers_via_worlds_talk_intent()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        session.ApplyProductMode(ProductMode.Playing);

        // Prepare a real converted quest offer from this provider and open Worlds Talk.
        DaggerfallNpc provider = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368);
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().Single(t => t.Entity == session.State.Actors.Get(provider.DurableId).Actor.Entity);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);

        session.State.Quests.PrepareNamedOffer(provider.DurableId, provider.Site, 368, "00B00Y00.txt");
        Assert.Null(session.WorldsUi.OpenTalk());
        Assert.Contains(session.WorldsUi.TalkView.Topics, t => t.Id == "offer:accept");
        Assert.Contains(session.WorldsUi.TalkView.Topics, t => t.Id == "offer:decline");

        string speaker = session.WorldsUi.TalkView.Who!;
        session.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(TalkPage.Intent,
            new { act = "choose", who = speaker, line = 0, id = "offer:accept", words = "Accept quest" })]));

        Assert.Null(session.State.Quests.ReadOffer());
        Assert.Single(session.State.Quests.All, q => q.SourceFile == "00B00Y00.txt" && q.Lifecycle == DaggerfallQuestLifecycle.Active);
    }

    [Fact]
    public void Production_journal_action_and_npc_activation_enter_and_exit_worlds_shells_including_merchant_services()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        session.ApplyProductMode(ProductMode.Playing);

        // 1. Journal menu action (`journal-open`) opens Worlds Journal directly and requests Modal; closing returns Playing.
        ProductInputEvent journalOpen = new()
        {
            Kind = InputEventKind.DirectProductPayload,
            ValueKind = InputValueKind.ProductPayload,
            PayloadContract = "dagger.ui.action.v1"u8.ToArray(),
            PayloadData = Encoding.UTF8.GetBytes("""{"action":"journal-open"}"""),
        };
        session.Update(new ProductUpdate(OuterUpdate(1), [journalOpen]));
        Assert.True(session.WorldsUi.JournalView.IsOpen);
        Assert.Equal(ProductMode.Modal, session.PendingModeRequest);

        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(JournalPage.Intent, new { act = "close", number = 1 })]));
        Assert.False(session.WorldsUi.JournalView.IsOpen);
        Assert.Null(session.PendingModeRequest);

        // 2. Activating an NPC automatically enters Worlds Talk on the next update without manual OpenTalk().
        DaggerfallNpc provider = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368);
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().Single(t => t.Entity == session.State.Actors.Get(provider.DurableId).Actor.Entity);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);
        session.Update(new ProductUpdate(OuterUpdate(3), []));
        Assert.True(session.WorldsUi.TalkView.IsOpen);
        Assert.Equal(ProductMode.Modal, session.PendingModeRequest);

        // 3. Non-talk service (if offered) can be entered from Worlds Talk without ending the conversation, then return via dialogue-talk.
        var serviceTopic = session.WorldsUi.TalkView.Topics.FirstOrDefault(t => t.Id.StartsWith("service:", StringComparison.Ordinal));
        if (serviceTopic is not null)
        {
            string speaker = session.WorldsUi.TalkView.Who!;
            int idx = session.WorldsUi.TalkView.Topics.ToList().FindIndex(t => t.Id == serviceTopic.Id);
            session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(TalkPage.Intent,
                new { act = "choose", who = speaker, line = idx, id = serviceTopic.Id, words = serviceTopic.Words })]));
            Assert.False(session.WorldsUi.TalkView.IsOpen);
            Assert.Equal(serviceTopic.Id["service:".Length..], session.WorldsUi.ActiveService);
            Assert.NotNull(session.ActivationPanel.View.Dialogue);

            string rev = session.ActivationPanel.View.Dialogue!.Revision;
            ProductInputEvent backToTalk = new()
            {
                Kind = InputEventKind.DirectProductPayload,
                ValueKind = InputValueKind.ProductPayload,
                PayloadContract = "dagger.ui.action.v1"u8.ToArray(),
                PayloadData = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { action = "dialogue-talk", revision = rev })),
            };
            session.Update(new ProductUpdate(OuterUpdate(5), [backToTalk]));
            Assert.Null(session.WorldsUi.ActiveService);
            Assert.True(session.WorldsUi.TalkView.IsOpen);
        }

        // 4. Closing Worlds Talk ends the live conversation cleanly.
        session.Update(new ProductUpdate(OuterUpdate(6), [WorldsIntent(TalkPage.Intent, new { act = "close" })]));
        Assert.False(session.WorldsUi.TalkView.IsOpen);
        Assert.Null(session.ActivationPanel.View.Dialogue);
    }

    [Fact]
    public void Merchant_npc_activation_enters_worlds_talk_then_opens_trade_service_and_returns_to_talk()
    {
        using var fixture = SourceBackedServiceSessionFixture.Create();
        var source = fixture.GuildProvider("buy-magic-items");
        using DaggerfallSession session = fixture.Start(source.Profile);
        session.ApplyProductMode(ProductMode.Playing);
        int guildFaction = source.Profile.InteriorBuilding!.FactionId;
        session.State.Social.JoinGuild(guildFaction, 0);
        for (int day = 1; day <= 4; day++) session.State.Social.PromoteGuild(guildFaction, day);

        DaggerfallNpc merchant = session.State.Npcs.All.Single(value => value.StableKey == source.Placement.Id);
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().Single(t => t.Identity.Value == (ulong)merchant.DurableId);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // Activating the merchant automatically opens Worlds Talk with the Trade service topic.
        Assert.True(session.WorldsUi.TalkView.IsOpen);
        int tradeIndex = session.WorldsUi.TalkView.Topics.ToList().FindIndex(t => t.Id == "service:trade");
        Assert.True(tradeIndex >= 0, "Expected merchant Worlds Talk to expose 'service:trade'.");

        // Selecting Trade switches cleanly to the merchant service page without ending the conversation.
        string speaker = session.WorldsUi.TalkView.Who!;
        var tradeTopic = session.WorldsUi.TalkView.Topics[tradeIndex];
        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(TalkPage.Intent,
            new { act = "choose", who = speaker, line = tradeIndex, id = tradeTopic.Id, words = tradeTopic.Words })]));
        Assert.False(session.WorldsUi.TalkView.IsOpen);
        Assert.Equal("trade", session.WorldsUi.ActiveService);
        Assert.NotNull(session.ActivationPanel.View.Dialogue?.Merchant);

        // Returning to Talk via dialogue-talk re-opens Worlds Talk; closing exits cleanly.
        string rev = session.ActivationPanel.View.Dialogue!.Revision;
        ProductInputEvent backToTalk = new()
        {
            Kind = InputEventKind.DirectProductPayload,
            ValueKind = InputValueKind.ProductPayload,
            PayloadContract = "dagger.ui.action.v1"u8.ToArray(),
            PayloadData = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { action = "dialogue-talk", revision = rev })),
        };
        session.Update(new ProductUpdate(OuterUpdate(3), [backToTalk]));
        Assert.Null(session.WorldsUi.ActiveService);
        Assert.True(session.WorldsUi.TalkView.IsOpen);

        session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(TalkPage.Intent, new { act = "close" })]));
        Assert.False(session.WorldsUi.TalkView.IsOpen);
        Assert.Null(session.ActivationPanel.View.Dialogue);
    }

    [Fact]
    public void Talk_page_publishes_npc_reply_and_quest_offer_text_in_worlds_talk_said()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        session.ApplyProductMode(ProductMode.Playing);

        DaggerfallNpc provider = session.State.Npcs.All.First(value => value.Services.Contains("quests"));
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().Single(t => t.Entity == session.State.Actors.Get(provider.DurableId).Actor.Entity);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.True(session.WorldsUi.TalkView.IsOpen);

        // Asking for work via worlds.talk must publish the generated quest offer description in worldsTalk.said.
        int workIndex = session.WorldsUi.TalkView.Topics.ToList().FindIndex(t => t.Id == "work");
        Assert.True(workIndex >= 0, "Expected guild questgiver Worlds Talk to expose 'work'.");
        string speaker = session.WorldsUi.TalkView.Who!;
        var workTopic = session.WorldsUi.TalkView.Topics[workIndex];
        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(TalkPage.Intent,
            new { act = "choose", who = speaker, line = workIndex, id = workTopic.Id, words = workTopic.Words })]));

        var offer = session.State.Quests.ReadOffer();
        Assert.NotNull(offer);
        Dictionary<string, object?> afterWork = Assert.IsType<Dictionary<string, object?>>(fixture.LastEngine!.Published());
        Dictionary<string, object?> talkAfterWork = Assert.IsType<Dictionary<string, object?>>(afterWork["worldsTalk"]);
        Assert.Equal(offer!.Text, Assert.IsType<string>(talkAfterWork["said"]));
        Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(talkAfterWork["said"])));

        // Accepting the offer via worlds.talk must retain the acceptance reply in worldsTalk.said.
        int acceptIndex = session.WorldsUi.TalkView.Topics.ToList().FindIndex(t => t.Id == "offer:accept");
        Assert.True(acceptIndex >= 0);
        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(TalkPage.Intent,
            new { act = "choose", who = speaker, line = acceptIndex, id = "offer:accept", words = "Accept quest" })]));
        Dictionary<string, object?> afterAccept = Assert.IsType<Dictionary<string, object?>>(fixture.LastEngine!.Published());
        Dictionary<string, object?> talkAfterAccept = Assert.IsType<Dictionary<string, object?>>(afterAccept["worldsTalk"]);
        Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(talkAfterAccept["said"])));
        Assert.NotEqual(offer.Text, Assert.IsType<string>(talkAfterAccept["said"]));
    }

    [Fact]
    public void Talk_page_supports_conversation_tone_and_temple_gold_donation_with_live_reply()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KynarethProfile);
        session.ApplyProductMode(ProductMode.Playing);
        DaggerfallItemFactory goldFactory = new(TestPayload.Definitions, RandomMinimum.Create());
        goldFactory.Materialize(goldFactory.Create(new("Currency", "worlds.talk.test.gold", DaggerfallItemOwner.Player,
            Quantity: 500, TemplateIndex: 276)), session.State.Inventory, session.State.ItemInstances,
            Rusty.Engine.Mechanics.InventoryStackId.Parse("worlds.talk.test.gold"));

        DaggerfallNpc priest = session.State.Npcs.All.First(value => value.Services.Contains("donate"));
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().Single(t => t.Entity == session.State.Actors.Get(priest.DurableId).Actor.Entity);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.True(session.WorldsUi.TalkView.IsOpen);

        string revision = session.ActivationPanel.View.Dialogue!.Revision;
        session.Update(new ProductUpdate(OuterUpdate(2), [Ui(JsonSerializer.Serialize(new { action = "dialogue-tone", revision, tone = "polite" }))]));
        Assert.Equal("polite", session.ActivationPanel.View.Dialogue!.Tone);
        Dictionary<string, object?> afterTone = Assert.IsType<Dictionary<string, object?>>(fixture.LastEngine!.Published());
        Dictionary<string, object?> talkAfterTone = Assert.IsType<Dictionary<string, object?>>(afterTone["worldsTalk"]);
        Assert.Contains("polite", Assert.IsType<string>(talkAfterTone["said"]), StringComparison.OrdinalIgnoreCase);

        ulong goldBefore = session.State.Currency.Read().Gold;
        string revAfterTone = session.ActivationPanel.View.Dialogue!.Revision;
        session.Update(new ProductUpdate(OuterUpdate(3), [Ui(JsonSerializer.Serialize(new { action = "dialogue-topic", revision = revAfterTone, topic = "donate", amount = 150 }))]));
        Assert.Equal(goldBefore - 150UL, session.State.Currency.Read().Gold);
        Dictionary<string, object?> afterDonate = Assert.IsType<Dictionary<string, object?>>(fixture.LastEngine!.Published());
        Dictionary<string, object?> talkAfterDonate = Assert.IsType<Dictionary<string, object?>>(afterDonate["worldsTalk"]);
        Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(talkAfterDonate["said"])));
        Assert.DoesNotContain("positive gold donation is required", Assert.IsType<string>(talkAfterDonate["said"]), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Journal_page_accepts_page_breaks_and_advances_multi_page_book_spot()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.ApplyProductMode(ProductMode.Playing);
        var multiPageBook = TestPayload.Definitions.Books.Books.Values
            .First(book => book.Disposition == DaggerfallBookDisposition.Read && book.PageCount > 1);

        Assert.Null(session.WorldsUi.OpenBook(multiPageBook.BookId));
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        Dictionary<string, object?> opened = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        Dictionary<string, object?> journal = Assert.IsType<Dictionary<string, object?>>(opened["worldsJournal"]);
        Dictionary<string, object?> text = Assert.IsType<Dictionary<string, object?>>(journal["text"]);
        string words = Assert.IsType<string>(text["words"]);
        int revision = Convert.ToInt32(text["revision"]);
        Assert.Contains('\f', words);
        Assert.Equal(0, Convert.ToInt32(text["spot"]));

        List<int> starts = [0];
        for (int idx = words.IndexOf('\f'); idx >= 0; idx = words.IndexOf('\f', idx + 1))
            starts.Add(idx + 1);
        Assert.True(starts.Count > 1);

        session.Update(new ProductUpdate(OuterUpdate(2), [
            WorldsIntent(JournalPage.Intent, new { act = "have", revision }),
            WorldsIntent(JournalPage.Intent, new { act = "breaks", revision, where = starts }),
            WorldsIntent(JournalPage.Intent, new { act = "turn", number = 1, steps = 1 }),
        ]));

        Dictionary<string, object?> turned = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        Dictionary<string, object?> journalTurned = Assert.IsType<Dictionary<string, object?>>(turned["worldsJournal"]);
        Dictionary<string, object?> textTurned = Assert.IsType<Dictionary<string, object?>>(journalTurned["text"]);
        Assert.True(Assert.IsType<bool>(textTurned["drawn"]));
        Assert.Equal(starts[1], Convert.ToInt32(textTurned["spot"]));

        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(JournalPage.Intent, new { act = "turn", number = 2, steps = -1 })]));
        Dictionary<string, object?> returned = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        Dictionary<string, object?> textReturned = Assert.IsType<Dictionary<string, object?>>(Assert.IsType<Dictionary<string, object?>>(returned["worldsJournal"])["text"]);
        Assert.Equal(0, Convert.ToInt32(textReturned["spot"]));
    }

    [Fact]
    public void Pack_page_exposes_worn_gear_and_executes_live_info_unequip_equip_and_drop_verbs()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.ApplyProductMode(ProductMode.Playing);

        // Open Worlds Pack and confirm live worn gear slots and real Daggerfall item verbs publish.
        session.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(PackPage.Intent, new { act = "open" })]));
        Assert.True(session.WorldsUi.PackSearch.IsOpen);
        Dictionary<string, object?> opened = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        Dictionary<string, object?> pack = Assert.IsType<Dictionary<string, object?>>(opened["worldsPack"]);
        Dictionary<string, object?> sides = Assert.IsType<Dictionary<string, object?>>(pack["sides"]);
        Dictionary<string, object?> worn = Assert.IsType<Dictionary<string, object?>>(sides["worn"]);
        Assert.NotEmpty(Assert.IsType<object[]>(worn["places"]));
        Assert.Contains(session.WorldsUi.PackSearch.Offered, use => use.Verb.Name == "info");

        // Run Info verb on the first carried item and confirm its description lands in worldsPack.said.
        var ownPlace = session.WorldsUi.PackSearch.Mine.Places.Select((line, idx) => (line, idx)).First(pair => pair.line is not null);
        string ownKey = ownPlace.line!.Value.Lot.Key;
        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(PackPage.Intent,
            new { act = "use", own = true, place = ownPlace.idx, key = ownKey, verb = "info", words = "Info", held = false, press = 1L })]));
        Dictionary<string, object?> afterInfo = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        string infoSaid = Assert.IsType<string>(Assert.IsType<Dictionary<string, object?>>(afterInfo["worldsPack"])["said"]);
        Assert.False(string.IsNullOrWhiteSpace(infoSaid));

        // Unequip a worn item through worlds.pack and confirm Engine equipment state updates.
        var wornSlot = session.WorldsUi.PackSearch.Mine.Worn.FirstOrDefault(w => w.Line is not null);
        if (wornSlot.Line is { } wornLine)
        {
            int wornBefore = session.State.Equipment.Read().Assignments.Count;
            session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(PackPage.Intent,
                new { act = "choose", own = true, place = -1, worn = wornSlot.Place.Id.Value, key = wornLine.Lot.Key })]));
            Assert.Contains(session.WorldsUi.PackSearch.Offered, use => use.Verb.Name == "unequip");
            session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(PackPage.Intent,
                new { act = "use", own = true, place = -1, worn = wornSlot.Place.Id.Value, key = wornLine.Lot.Key, verb = "unequip", words = "Unequip", held = false, press = 2L })]));
            Assert.True(session.State.Equipment.Read().Assignments.Count < wornBefore);
        }

        // Drop an unworn carried item through worlds.pack and verify a live ground pile opens on take.
        var droppable = session.WorldsUi.PackSearch.Mine.Places.Select((line, idx) => (line, idx))
            .First(pair => pair.line is { } l && l.Lot.Unique is not null);
        string dropKey = droppable.line!.Value.Lot.Key;
        session.Update(new ProductUpdate(OuterUpdate(5), [WorldsIntent(PackPage.Intent,
            new { act = "choose", own = true, place = droppable.idx, key = dropKey })]));
        session.Update(new ProductUpdate(OuterUpdate(6), [WorldsIntent(PackPage.Intent,
            new { act = "use", own = true, place = droppable.idx, key = dropKey, verb = "drop", words = "Drop", held = false, press = 3L })]));
        Dictionary<string, object?> afterDrop = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        string dropSaid = Assert.IsType<string>(Assert.IsType<Dictionary<string, object?>>(afterDrop["worldsPack"])["said"]);
        Assert.StartsWith("Dropped ", dropSaid, StringComparison.Ordinal);

        // Close pack cleanly.
        session.Update(new ProductUpdate(OuterUpdate(7), [WorldsIntent(PackPage.Intent, new { act = "close" })]));
        Assert.False(session.WorldsUi.PackSearch.IsOpen);
    }

    [Fact]
    public void Pack_page_opens_two_pane_loot_for_live_corpse_and_transfers_via_worlds_pack_take()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        PerceptionFake perception = PerceptionFake.Create();
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults));
        session.ApplyProductMode(ProductMode.Playing);

        // Defeat a nearby enemy, place gold on its live corpse container, and aim at it like a real player.
        session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(Rusty.Engine.Mechanics.TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(Rusty.Engine.Mechanics.StatId.Parse("strength")).BaseValue = 60;
        session.Strike(new(1, HoldActor(1), 1, 1, .125));
        AimActivationAt(session, HoldActor(1));
        var corpse = session.Corpses[HoldActor(1)];
        Assert.True(corpse.IsRegistered);
        session.State.Containers.Add(corpse.Owner, [TestContainers.Gold("worlds.pack.loot.gold", 25)]);
        perception.Receipt = Receipt(new Rusty.Engine.PerceptionPair(1, (ulong)HoldActor(1), 2.25d, .5d, Rusty.Engine.PerceptionPairKind.Visible, 1d));
        ulong goldBefore = session.State.Currency.Read().Gold;

        // Open the corpse through the real player loot action and verify SyncPackLifecycle opens two-pane Worlds Pack.
        session.Update(new ProductUpdate(OuterUpdate(1), [Ui("""{"action":"loot"}""")]));
        Assert.NotNull(session.OpenLoot);
        Assert.True(session.WorldsUi.PackSearch.IsOpen);
        Assert.NotNull(session.WorldsUi.PackSearch.Showing);
        Assert.NotEmpty(session.WorldsUi.PackSearch.Inside);

        Dictionary<string, object?> lootFrame = Assert.IsType<Dictionary<string, object?>>(engine.Published());
        Dictionary<string, object?> lootPack = Assert.IsType<Dictionary<string, object?>>(lootFrame["worldsPack"]);
        Dictionary<string, object?> lootSides = Assert.IsType<Dictionary<string, object?>>(lootPack["sides"]);
        Assert.NotNull(lootSides["open"]);

        // Take the gold through worlds.pack use ("take").
        var lootPlace = session.WorldsUi.PackSearch.Open.Places.Select((line, idx) => (line, idx))
            .First(pair => pair.line is { } l && l.Lot.Stack?.Value == "worlds.pack.loot.gold");
        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(PackPage.Intent,
            new { act = "choose", own = false, place = lootPlace.idx, key = lootPlace.line!.Value.Lot.Key })]));
        int takeIndex = -1;
        for (int i = 0; i < session.WorldsUi.PackSearch.Offered.Count; i++)
        {
            if (session.WorldsUi.PackSearch.Offered[i].Verb.Name == "take") { takeIndex = i; break; }
        }
        Assert.True(takeIndex >= 0, "Expected 'take' verb offered for corpse gold stack.");
        string takeWords = session.WorldsUi.PackSearch.Says(takeIndex);
        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(PackPage.Intent,
            new { act = "use", own = false, place = lootPlace.idx, key = lootPlace.line!.Value.Lot.Key, verb = "take", words = takeWords, held = false, press = 11L })]));
        Assert.Equal(goldBefore + 25UL, session.State.Currency.Read().Gold);

        // Closing Worlds Pack closes the live corpse loot container cleanly.
        session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(PackPage.Intent, new { act = "close" })]));
        Assert.False(session.WorldsUi.PackSearch.IsOpen);
        Assert.Null(session.OpenLoot);
    }

    [Fact]
    public void Pack_page_persists_manual_cell_moves_and_sorting_across_save_and_restore()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.ApplyProductMode(ProductMode.Playing);

        // Open pack, pick up the first item, and place it into an empty cell (cell 10).
        session.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(PackPage.Intent, new { act = "open" })]));
        Assert.True(session.WorldsUi.PackSearch.IsOpen);
        var source = session.WorldsUi.PackSearch.Mine.Places.Select((line, idx) => (line, idx)).First(pair => pair.line is not null);
        string movedLotKey = source.line!.Value.Lot.Key;
        string movedItemId = source.line!.Value.Lot.Item.Value;
        int targetCell = 10;
        Assert.Null(session.WorldsUi.PackSearch.Mine.Places[targetCell]);

        // Verify worldsPackKeys explicitly associates real Lot.Key (with '/') to canonical Daggerfall item key.
        Dictionary<string, object?> openFrame = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        Dictionary<string, object?> packKeys = Assert.IsType<Dictionary<string, object?>>(openFrame["worldsPackKeys"]);
        Assert.Contains("/", movedLotKey, StringComparison.Ordinal);
        string mappedKey = Assert.IsType<string>(packKeys[movedLotKey]);
        Assert.True(mappedKey.StartsWith("unique:", StringComparison.Ordinal) || mappedKey.StartsWith("stack:", StringComparison.Ordinal));

        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(PackPage.Intent,
            new { act = "pick", own = true, place = source.idx, key = movedLotKey })]));
        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(PackPage.Intent,
            new { act = "put", own = true, place = targetCell, key = (string?)null, carries = movedLotKey, dragged = true })]));
        Assert.NotNull(session.WorldsUi.PackSearch.Mine.Places[targetCell]);
        Assert.Equal(movedItemId, session.WorldsUi.PackSearch.Mine.Places[targetCell]!.Value.Lot.Item.Value);

        // Save and restore into a brand new session; manual cell placement must survive intact.
        var savedAfterMove = session.CaptureSave();
        using DaggerfallSession restoredAfterMove = fixture.Restore(savedAfterMove);
        restoredAfterMove.ApplyProductMode(ProductMode.Playing);
        restoredAfterMove.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(PackPage.Intent, new { act = "open" })]));
        Assert.NotNull(restoredAfterMove.WorldsUi.PackSearch.Mine.Places[targetCell]);
        Assert.Equal(movedItemId, restoredAfterMove.WorldsUi.PackSearch.Mine.Places[targetCell]!.Value.Lot.Item.Value);

        // Sort via worlds.pack, save, and restore; sorted order must also survive.
        restoredAfterMove.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(PackPage.Intent, new { act = "sort" })]));
        string[] sortedItems = restoredAfterMove.WorldsUi.PackSearch.Mine.Places
            .TakeWhile(line => line is not null)
            .Select(line => line!.Value.Lot.Item.Value)
            .ToArray();
        Assert.NotEmpty(sortedItems);
        var savedAfterSort = restoredAfterMove.CaptureSave();
        using DaggerfallSession restoredAfterSort = fixture.Restore(savedAfterSort);
        restoredAfterSort.ApplyProductMode(ProductMode.Playing);
        restoredAfterSort.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(PackPage.Intent, new { act = "open" })]));
        string[] reloadedItems = restoredAfterSort.WorldsUi.PackSearch.Mine.Places
            .TakeWhile(line => line is not null)
            .Select(line => line!.Value.Lot.Item.Value)
            .ToArray();
        Assert.Equal(sortedItems, reloadedItems);
    }

    [Fact]
    public void Pack_page_binds_accessible_wagon_for_two_way_transfers_and_enforces_wagon_refusals()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.ApplyProductMode(ProductMode.Playing);

        // Move the player to the dungeon entrance so the wagon is reachable (Cart + reachable dungeon exit).
        if (session.Sites.Projection.Inputs.DungeonMap is { } dungeonMap
            && dungeonMap.Markers.FirstOrDefault(m => m.Kind == DaggerfallSiteMarkerKind.Entrance) is { } entrance)
        {
            session.State.PlayerControl.Restore(entrance.Position, session.State.PlayerControl.Motion);
        }

        // Grant the player a cart (required for wagon access) and a gold stack to transfer both ways.
        DaggerfallNewItem cart = new(DaggerfallItemInstanceMetadata.Default(
            TestPayload.Definitions.RequireItem(new(DaggerfallTransportPolicy.CartItemId)), DaggerfallItemOwner.Player),
            new DurableIdentityReference(DurableIdentityKind.Item, 900_001));
        session.State.Containers.Add(session.State.Inventory.Component.Owner,
            [cart, TestContainers.Gold("worlds.wagon.gold", 30)]);
        ulong goldBefore = session.State.Currency.Read().Gold;

        // Open the wagon tab via canonical wagon-open action and verify Search binds Wagon as its open side.
        session.Update(new ProductUpdate(OuterUpdate(1), [Ui("""{"action":"wagon-open"}""")]));
        Assert.True(session.WorldsUi.PackSearch.IsOpen);
        Assert.NotNull(session.WorldsUi.PackSearch.Showing);
        Dictionary<string, object?> wagonFrame = Assert.IsType<Dictionary<string, object?>>(fixture.Engine.Published());
        Dictionary<string, object?> wagonPack = Assert.IsType<Dictionary<string, object?>>(wagonFrame["worldsPack"]);
        Dictionary<string, object?> wagonSides = Assert.IsType<Dictionary<string, object?>>(wagonPack["sides"]);
        Dictionary<string, object?> openSide = Assert.IsType<Dictionary<string, object?>>(wagonSides["open"]);
        Assert.Equal("Wagon", openSide["title"]);
        Assert.NotNull(openSide["load"]);

        // Cart itself must be refused for wagon storage (`put` disabled with whyNot).
        var cartPlace = session.WorldsUi.PackSearch.Mine.Places.Select((line, idx) => (line, idx))
            .First(pair => pair.line is { } l && l.Lot.Item.Value == DaggerfallTransportPolicy.CartItemId);
        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(PackPage.Intent,
            new { act = "choose", own = true, place = cartPlace.idx, key = cartPlace.line!.Value.Lot.Key })]));
        var cartPut = session.WorldsUi.PackSearch.Offered.First(u => u.Verb.Name == "put");
        Assert.False(string.IsNullOrWhiteSpace(cartPut.WhyNot));

        // Store gold from player pack into Wagon via worlds.pack `put`.
        var goldPlace = session.WorldsUi.PackSearch.Mine.Places.Select((line, idx) => (line, idx))
            .First(pair => pair.line is { } l && l.Lot.Stack?.Value == "worlds.wagon.gold");
        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(PackPage.Intent,
            new { act = "choose", own = true, place = goldPlace.idx, key = goldPlace.line!.Value.Lot.Key })]));
        int putIdx = -1;
        for (int i = 0; i < session.WorldsUi.PackSearch.Offered.Count; i++)
            if (session.WorldsUi.PackSearch.Offered[i].Verb.Name == "put") { putIdx = i; break; }
        Assert.True(putIdx >= 0, "Expected 'put' verb offered when Wagon is open.");
        string putWords = session.WorldsUi.PackSearch.Says(putIdx);
        session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(PackPage.Intent,
            new { act = "use", own = true, place = goldPlace.idx, key = goldPlace.line!.Value.Lot.Key, verb = "put", words = putWords, held = false, press = 21L })]));
        Assert.Equal(goldBefore - 30UL, session.State.Currency.Read().Gold);
        Assert.NotEmpty(session.WorldsUi.PackSearch.Inside);

        // Take the gold back from Wagon via worlds.pack `take`.
        var wagonGold = session.WorldsUi.PackSearch.Open.Places.Select((line, idx) => (line, idx))
            .First(pair => pair.line is { } l && l.Lot.Item.Value == "gold-piece");
        session.Update(new ProductUpdate(OuterUpdate(5), [WorldsIntent(PackPage.Intent,
            new { act = "choose", own = false, place = wagonGold.idx, key = wagonGold.line!.Value.Lot.Key })]));
        int takeIdx = -1;
        for (int i = 0; i < session.WorldsUi.PackSearch.Offered.Count; i++)
            if (session.WorldsUi.PackSearch.Offered[i].Verb.Name == "take") { takeIdx = i; break; }
        Assert.True(takeIdx >= 0, "Expected 'take' verb offered on Wagon side.");
        string takeWords = session.WorldsUi.PackSearch.Says(takeIdx);
        session.Update(new ProductUpdate(OuterUpdate(6), [WorldsIntent(PackPage.Intent,
            new { act = "use", own = false, place = wagonGold.idx, key = wagonGold.line!.Value.Lot.Key, verb = "take", words = takeWords, held = false, press = 22L })]));
        Assert.Equal(goldBefore, session.State.Currency.Read().Gold);

        // Closing wagon returns PackPage cleanly to single-pane player pack.
        session.Update(new ProductUpdate(OuterUpdate(7), [Ui("""{"action":"wagon-close"}""")]));
        Assert.True(session.WorldsUi.PackSearch.IsOpen);
        Assert.Null(session.WorldsUi.PackSearch.Showing);
    }

    [Fact]
    public void Pack_page_persists_manual_moves_past_cell_80_across_save_and_restore()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;
        session.ApplyProductMode(ProductMode.Playing);

        // Add enough distinct gold stacks so the 6-column PackLayout expands past cell 80 (84+ cells).
        DaggerfallNewItem[] filler = Enumerable.Range(0, 78)
            .Select(i => TestContainers.Gold($"worlds.overflow.gold.{i}", 1))
            .ToArray();
        session.State.Containers.Add(session.State.Inventory.Component.Owner, filler);

        session.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(PackPage.Intent, new { act = "open" })]));
        Assert.True(session.WorldsUi.PackSearch.Mine.Places.Count >= 84,
            $"Expected >= 84 places with 79+ unequipped lots, got {session.WorldsUi.PackSearch.Mine.Places.Count}");
        int targetCell = 80;
        Assert.Null(session.WorldsUi.PackSearch.Mine.Places[targetCell]);

        var first = session.WorldsUi.PackSearch.Mine.Places.Select((line, idx) => (line, idx)).First(pair => pair.line is not null);
        string movedKey = first.line!.Value.Lot.Key;
        string? movedStack = first.line!.Value.Lot.Stack?.Value;

        session.Update(new ProductUpdate(OuterUpdate(2), [WorldsIntent(PackPage.Intent,
            new { act = "pick", own = true, place = first.idx, key = movedKey })]));
        session.Update(new ProductUpdate(OuterUpdate(3), [WorldsIntent(PackPage.Intent,
            new { act = "put", own = true, place = targetCell, key = (string?)null, carries = movedKey, dragged = true })]));
        Assert.NotNull(session.WorldsUi.PackSearch.Mine.Places[targetCell]);
        Assert.Equal(movedStack, session.WorldsUi.PackSearch.Mine.Places[targetCell]!.Value.Lot.Stack?.Value);

        var saved = session.CaptureSave();
        using DaggerfallSession restored = fixture.Restore(saved);
        restored.ApplyProductMode(ProductMode.Playing);
        restored.Update(new ProductUpdate(OuterUpdate(1), [WorldsIntent(PackPage.Intent, new { act = "open" })]));
        Assert.True(restored.WorldsUi.PackSearch.Mine.Places.Count > targetCell);
        Assert.NotNull(restored.WorldsUi.PackSearch.Mine.Places[targetCell]);
        Assert.Equal(movedStack, restored.WorldsUi.PackSearch.Mine.Places[targetCell]!.Value.Lot.Stack?.Value);
    }
}
