using System.Text;
using System.Text.Json;
using Rusty.Engine;
using RustyWorlds.Presentation;
using WorldRpg.Kit;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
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

        // Complete the quest and verify it moves cleanly from Active Quests to Finished Quests.
        session.State.Quests.Complete("journal-live", "done");
        session.Update(new ProductUpdate(OuterUpdate(4), [WorldsIntent(JournalPage.Intent, new { act = "back", number = 3 })]));
        Assert.DoesNotContain(session.WorldsUi.JournalView.Lines, line => line.Id == "quest-active:journal-live");
        Assert.Contains(session.WorldsUi.JournalView.Lines, line => line.Id == "quest-finished:journal-live" && line.Under == "Finished Quests");
    }

    [Fact]
    public void Talk_page_surfaces_and_answers_live_quest_offers_via_worlds_talk_intent()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        session.ApplyProductMode(ProductMode.Playing);

        DaggerfallNpc provider = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368);
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().Single(t => t.Entity == session.State.Actors.Get(provider.DurableId).Actor.Entity);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);

        // Prepare a real converted quest offer from this provider and open Worlds Talk.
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
}
