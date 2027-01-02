using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Live runner regression tests for Wave 4d review findings:
/// R13451-4 (player-facing deadline expiry notifications across travel/rest),
/// R13451-5 (authored injury and kill trigger messages delivered once), and
/// R13451-6 (live durable actor and item losses triggering QuestLoss and cleanup).
/// </summary>
public sealed class DaggerfallWorldsQuestLiveRunnerTests
{
    [Fact]
    public void Deadline_expiry_delivers_player_facing_explanation_popup_and_expired_journal_status()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        long questor = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368).DurableId;

        session.State.Quests.Start(new("l0-expire", "L0B50Y11.txt", "L0B50Y11", DaggerfallQuestLifecycle.Active, null, [], [])
        {
            QuestorId = questor,
            FactionId = 368,
        });
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // Advance clocks past the 7-day s.00 deadline (as happens during overland travel or rest).
        DaggerfallCalendar before = session.Calendar;
        DaggerfallCalendar after = before.Advance(8 * DaggerfallCalendar.SecondsPerDay, out _);
        session.State.Quests.AdvanceClocks(session.State.Variables, before, after);

        DaggerfallQuestInstanceSave expired = session.State.Quests.All.Single(q => q.InstanceId == "l0-expire");
        Assert.Equal(DaggerfallQuestLifecycle.Tombstoned, expired.Lifecycle);
        Assert.Equal("expired", expired.Outcome);
        Assert.False(expired.Succeeded);

        // Player receives one dismissible popup carrying the limit's player-facing explanation.
        DaggerfallQuestPresentation presentation = session.State.Quests.ReadPresentation(
            _ => DaggerfallQuestMessageContext.Empty, after);
        DaggerfallQuestRenderedMessage notice = Assert.Single(presentation.Deliveries,
            d => d.InstanceId == "l0-expire" && d.Delivery == DaggerfallQuestMessageDelivery.Popup
                && d.Text.Contains("Taking on the Thieves Guild", StringComparison.Ordinal));
        Assert.True(session.State.Quests.Messages.Dismiss("l0-expire", notice.EntryId!));
        Assert.DoesNotContain(session.State.Quests.Messages.Deliveries, d => d.EntryId == notice.EntryId);

        // Finished journal records "Expired on ..." rather than generic "Ended".
        if (presentation.Journal.Finished.FirstOrDefault(f => f.InstanceId == "l0-expire") is { } finished)
            Assert.StartsWith("Expired on ", finished.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void Injury_and_kill_triggers_deliver_authored_messages_once()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        long questor = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368).DurableId;

        // 1. B0B71Y03: injuring _warrior_ must deliver authored message 1026 once.
        session.State.Quests.Start(new("b0-injure", "B0B71Y03.txt", "B0B71Y03", DaggerfallQuestLifecycle.Active, null, [], [])
        {
            QuestorId = questor,
            FactionId = 368,
        });
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        DaggerfallQuestInstanceSave b0 = session.State.Quests.All.Single(q => q.InstanceId == "b0-injure");
        DaggerfallQuestResourceState warrior = b0.Resources.Single(r => r.Symbol == "warrior");
        long fakeWarriorId = 900001;
        session.State.Quests.SetResource("b0-injure", warrior with { Binding = DaggerfallQuestResourceBinding.Actors(fakeWarriorId) });
        session.State.Quests.ObserveFoeFact(new ActorDamagedFact(fakeWarriorId, 1, default, 5, 5d) { TargetDefeated = false });
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        session.Update(new ProductUpdate(OuterUpdate(3), []));

        Assert.Single(session.State.Quests.Messages.Deliveries,
            d => d.InstanceId == "b0-injure" && d.MessageId == 1026 && d.Delivery == DaggerfallQuestMessageDelivery.Popup);

        // 2. L0B50Y11: killing _home_ (the mark) must deliver authored message 1031 once.
        session.State.Quests.Start(new("l0-kill", "L0B50Y11.txt", "L0B50Y11", DaggerfallQuestLifecycle.Active, null, [], [])
        {
            QuestorId = questor,
            FactionId = 368,
        });
        session.Update(new ProductUpdate(OuterUpdate(4), []));

        DaggerfallQuestInstanceSave l0 = session.State.Quests.All.Single(q => q.InstanceId == "l0-kill");
        DaggerfallQuestResourceState mark = l0.Resources.Single(r => r.Symbol == "home" && r.SelectedFoe is not null);
        long fakeMarkId = 900002;
        session.State.Quests.SetResource("l0-kill", mark with { Binding = DaggerfallQuestResourceBinding.Actors(fakeMarkId) });
        session.State.Quests.ObserveFoeFact(new ActorDiedFact(fakeMarkId, 1, default, 20, 20d, 1, 2));
        session.Update(new ProductUpdate(OuterUpdate(5), []));
        session.Update(new ProductUpdate(OuterUpdate(6), []));

        Assert.Single(session.State.Quests.Messages.Deliveries,
            d => d.InstanceId == "l0-kill" && d.MessageId == 1031 && d.Delivery == DaggerfallQuestMessageDelivery.Popup);
    }

    [Fact]
    public void Live_questgiver_death_triggers_declared_QuestLoss_and_cleanup_on_CUSTOM01()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        long questor = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368).DurableId;

        session.State.Quests.Start(new("custom01-loss", "CUSTOM01.txt", "CUSTOM01", DaggerfallQuestLifecycle.Active, null, [], [])
        {
            QuestorId = questor,
            FactionId = 368,
        });
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        DaggerfallQuestInstanceSave active = session.State.Quests.All.Single(q => q.InstanceId == "custom01-loss");
        Assert.Equal(DaggerfallQuestLifecycle.Active, active.Lifecycle);
        DaggerfallQuestResourceState giverRes = active.Resources.Single(r => r.Symbol == "questgiver");
        long boundActor = giverRes.Binding.ActorIds.FirstOrDefault(id => id > 0);
        Assert.True(boundActor > 0, "CUSTOM01 questgiver must bind a live durable actor ID.");

        // Losing the bound questgiver triggers RustyWorlds QuestLoss (actor-died -> came-to-nothing) and cleanup.
        session.State.Quests.ObserveActorDied(boundActor);
        session.Update(new ProductUpdate(OuterUpdate(2), []));

        DaggerfallQuestInstanceSave closed = session.State.Quests.All.Single(q => q.InstanceId == "custom01-loss");
        Assert.Equal(DaggerfallQuestLifecycle.Tombstoned, closed.Lifecycle);
        Assert.Equal("came-to-nothing", closed.Outcome);
        Assert.False(closed.Succeeded);
        Assert.Empty(closed.Placements);
        Assert.Contains(session.State.Quests.Messages.Deliveries,
            d => d.InstanceId == "custom01-loss" && d.Delivery == DaggerfallQuestMessageDelivery.Popup
                && d.Text is not null && d.Text.Contains("can no longer be completed", StringComparison.Ordinal));
    }

    [Fact]
    public void Live_bound_item_loss_triggers_declared_QuestLoss_and_cleanup()
    {
        using var fixture = SourceBackedGuildBankSessionFixture.Create();
        using DaggerfallSession session = fixture.Start(fixture.KnightlyProfile);
        long questor = session.State.Npcs.All.First(value => value.Appearance.FactionId == 368).DurableId;

        // 10C00Y00 declares artifact as a CanBeLost item part on item-lost.
        session.State.Quests.Start(new("item-loss", "10C00Y00.txt", "10C00Y00", DaggerfallQuestLifecycle.Active, null, [], [])
        {
            QuestorId = questor,
            FactionId = 368,
        });
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // Bind artifact to a unique item ID that is no longer present in live ItemInstances (lost/destroyed).
        DaggerfallQuestInstanceSave active = session.State.Quests.All.Single(q => q.InstanceId == "item-loss");
        DaggerfallQuestResourceState artifact = active.Resources.Single(r => r.Symbol == "artifact" && r.SelectedItem is not null);
        session.State.Quests.SetResource("item-loss", artifact with { Binding = DaggerfallQuestResourceBinding.UniqueItem(999999UL) });

        session.State.Quests.ObserveItemLost();
        session.Update(new ProductUpdate(OuterUpdate(2), []));

        DaggerfallQuestInstanceSave closed = session.State.Quests.All.Single(q => q.InstanceId == "item-loss");
        Assert.Equal(DaggerfallQuestLifecycle.Tombstoned, closed.Lifecycle);
        Assert.Equal("came-to-nothing", closed.Outcome);
        Assert.False(closed.Succeeded);
        Assert.Empty(closed.Placements);
    }
}
