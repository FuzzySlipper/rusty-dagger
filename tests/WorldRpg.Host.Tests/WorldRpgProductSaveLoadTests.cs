using System.Reflection;
using Rusty.Engine;
using Rusty.Engine.Persistence;
using RustyWorlds.Loading;
using WorldRpg.Host;
using WorldRpg.Kit;
using WorldRpg.Kit.Presentation;
using Xunit;

namespace WorldRpg.Host.Tests;

/// <summary>
/// Ordinary menu save/load requests: a failure while adopting a loaded session keeps the
/// current session and reports honestly instead of throwing out of the product update.
/// </summary>
public sealed class WorldRpgProductSaveLoadTests
{
    [Fact]
    public void Named_slot_actions_save_select_overwrite_load_and_delete_real_payloads()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();

        session.SaveValue = 11;
        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Before the dungeon"));
        product.Update(Update(1));
        Assert.Contains("Before the dungeon", session.Outcome, StringComparison.Ordinal);
        SaveSlotSummary first = Assert.Single(session.SaveSlots);
        Assert.Equal("slot-1", first.Key);
        // The slot keeps what the ruleset said about the game when it was saved.
        Assert.Equal(new SaveDescription("Hero 11", 11, "Test town", "Day one", 660d), first.Description);

        session.SaveValue = 22;
        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "After the dungeon"));
        product.Update(Update(2));
        Assert.Equal(2, session.SaveSlots.Count);
        SaveSlotSummary second = Assert.Single(session.SaveSlots, value => value.Key == "slot-2");

        session.SaveValue = 33;
        session.ArmSlotRequest(new(SaveSlotOperation.Save, first.Key, "Revisited dungeon"));
        product.Update(Update(3));
        Assert.Contains(first.Key, session.Outcome, StringComparison.Ordinal);
        Assert.Equal("Before the dungeon", Assert.Single(session.SaveSlots, value => value.Key == first.Key).Label);

        session.ArmSlotRequest(new(SaveSlotOperation.Save, first.Key, "Revisited dungeon", Confirm: true));
        product.Update(Update(4));
        Assert.Equal("Revisited dungeon", Assert.Single(session.SaveSlots, value => value.Key == first.Key).Label);
        Assert.Equal("Hero 33", Assert.Single(session.SaveSlots, value => value.Key == first.Key).Description?.Character);

        session.ArmSlotRequest(new(SaveSlotOperation.Load, second.Key));
        product.Update(Update(5));
        FinishLoading(product, 5);
        LoadTestSession restored = Assert.IsType<LoadTestSession>(ruleset.Replacement);
        Assert.Equal((byte)22, restored.SaveValue);
        Assert.Contains("loaded", restored.Outcome, StringComparison.OrdinalIgnoreCase);

        restored.ArmSlotRequest(new(SaveSlotOperation.Delete, second.Key));
        product.Update(Update(6));
        Assert.Contains(second.Key, restored.Outcome, StringComparison.Ordinal);
        restored.ArmSlotRequest(new(SaveSlotOperation.Delete, second.Key, Confirm: true));
        product.Update(Update(7));
        Assert.Single(restored.SaveSlots);
        using WorldRpgSaveSlots reopened = new(Context(persistence).Engine, "worldrpg.saves");
        (RulesetSavePayload? deleted, WorldRpgSlotLoadDiagnostic? diagnostic) = reopened.LoadSlot(second.Key, "test");
        Assert.Null(deleted);
        Assert.Equal("missing", diagnostic!.Kind);
    }

    [Fact]
    public void Quick_save_overwrites_one_quick_slot_and_quick_load_reads_it()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();

        session.ArmSlotRequest(new(SaveSlotOperation.QuickLoad));
        product.Update(Update(1));
        Assert.Equal("There is no quick save to load.", session.Outcome);
        Assert.Same(session, ruleset.RequireCurrent());

        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Named slot"));
        product.Update(Update(2));
        session.SaveValue = 11;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(3));
        session.SaveValue = 22;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(4));
        Assert.Equal("Quick saved.", session.Outcome);
        SaveSlotSummary quick = Assert.Single(session.SaveSlots, value => value.Label == "Quick save");
        Assert.Equal(2, session.SaveSlots.Count);

        session.ArmSlotRequest(new(SaveSlotOperation.QuickLoad));
        product.Update(Update(5));
        FinishLoading(product, 5);
        LoadTestSession restored = Assert.IsType<LoadTestSession>(ruleset.Replacement);
        Assert.Equal((byte)22, restored.SaveValue);
        Assert.Equal("quick", quick.Key);
    }

    [Fact]
    public void Quit_is_offered_where_the_window_can_close_and_ends_the_product_as_closing_it_does()
    {
        IHostService window = WindowHost(exitAvailable: true);
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(new InMemoryPersistenceService(), window), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        Assert.True(session.QuitAvailable);
        Assert.Equal(1, session.Kept);

        product.Update(Update(1));
        Assert.Equal(0, Exits(window));
        session.QuitArmed = true;
        product.Update(Update(2));
        Assert.Equal(1, Exits(window));
    }

    [Fact]
    public void A_streamed_product_offers_no_quit_and_drops_one_asked_anyway()
    {
        IHostService streamed = WindowHost(exitAvailable: false);
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(new InMemoryPersistenceService(), streamed), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        Assert.False(session.QuitAvailable);

        session.QuitArmed = true;
        product.Update(Update(1));
        Assert.Equal(0, Exits(streamed));
        Assert.Same(session, ruleset.RequireCurrent());
    }

    [Fact]
    public void A_written_save_or_a_loaded_game_is_kept_for_quit_and_a_failed_save_is_not()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence, WindowHost(exitAvailable: true)), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        Assert.Equal(1, session.Kept);

        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(1));
        Assert.Equal(2, session.Kept);
        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Named"));
        product.Update(Update(2));
        Assert.Equal(3, session.Kept);

        persistence.ThrowOnNextSave = true;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(3));
        Assert.Equal(3, session.Kept);

        session.ArmSlotRequest(new(SaveSlotOperation.QuickLoad));
        product.Update(Update(4));
        FinishLoading(product, 4);
        LoadTestSession restored = Assert.IsType<LoadTestSession>(ruleset.Replacement);
        Assert.Equal(1, restored.Kept);
        Assert.True(restored.QuitAvailable);
    }

    [Fact]
    public void A_save_is_listed_and_said_once_it_is_written_and_a_load_and_a_quit_asked_meanwhile_wait_for_it()
    {
        InMemoryPersistenceService persistence = new();
        IHostService window = WindowHost(exitAvailable: true);
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence, window), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.SaveValue = 11;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(1));
        persistence.Queues = true;

        session.SaveValue = 22;
        session.Outcome = null;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(2));
        session.ArmSlotRequest(new(SaveSlotOperation.QuickLoad));
        session.QuitArmed = true;
        product.Update(Update(3));
        // The list names the new save only once its payload is written.
        Assert.Equal("slots/quick/2", persistence.WriteNext());
        product.Update(Update(4));
        Assert.Null(session.Outcome);
        Assert.Null(ruleset.Replacement);
        Assert.Equal(0, Exits(window));
        Assert.Equal(WorldRpgSaveSlots.IndexKey, persistence.WriteNext());

        product.Update(Update(5));
        Assert.Equal("Quick saved.", session.Outcome);
        Assert.Equal(1, Exits(window));
        FinishLoading(product, 5);
        Assert.Equal((byte)22, Assert.IsType<LoadTestSession>(ruleset.Replacement).SaveValue);
        // What it replaced went while the loading screen stood.
        Assert.DoesNotContain("slots/quick/1", persistence.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_save_that_cannot_be_written_leaves_the_older_one_whole_tells_the_player_and_takes_back_a_quit(bool failsAtTheList)
    {
        InMemoryPersistenceService persistence = new();
        IHostService window = WindowHost(exitAvailable: true);
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence, window), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.SaveValue = 11;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(1));
        int kept = session.Kept;
        persistence.Queues = true;

        session.SaveValue = 22;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(2));
        session.QuitArmed = true;
        if (failsAtTheList)
        {
            persistence.WriteNext();
            product.Update(Update(3));
        }
        persistence.WriteNext(fails: true);
        product.Update(Update(4));
        Assert.Equal("The game couldn't be saved. What was saved before is still there.", session.Outcome);
        Assert.Equal(kept, session.Kept);
        product.Update(Update(5));
        Assert.Equal(0, Exits(window));
        Assert.Single(session.SaveSlots);

        persistence.Queues = false;
        session.ArmSlotRequest(new(SaveSlotOperation.QuickLoad));
        product.Update(Update(6));
        FinishLoading(product, 6);
        Assert.Equal((byte)11, Assert.IsType<LoadTestSession>(ruleset.Replacement).SaveValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Closing_the_window_while_a_save_is_written_ends_it_first(int written)
    {
        InMemoryPersistenceService persistence = new() { Queues = true };
        LoadTestRuleset ruleset = new();
        using (WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle")))
        {
            product.Start();
            LoadTestSession session = ruleset.RequireCurrent();
            session.SaveValue = 33;
            session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
            product.Update(Update(1));
            for (int write = 0; write < written; write++) persistence.WriteNext();
            product.Update(Update(2));
        }
        using WorldRpgSaveSlots reopened = new(Context(persistence).Engine, "worldrpg.saves");
        Assert.Equal([33], reopened.LoadSlot("quick", "test").Payload!.Bytes.ToArray());
    }

    [Fact]
    public void The_games_own_saves_go_round_three_slots_and_never_to_one_of_the_players()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        ulong step = 0;
        session.SaveValue = 100;
        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Mine"));
        product.Update(Update(++step));
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(++step));
        for (byte value = 1; value <= 4; value++)
        {
            session.SaveValue = value;
            session.TakesItself("Autosave while playing");
            product.Update(Update(++step));
            Assert.True(session.AutosaveWritten);
        }
        using WorldRpgSaveSlots slots = new(Context(persistence).Engine, "worldrpg.saves");
        Assert.Equal([4, 2, 3, 100, 100], new[] { "auto-1", "auto-2", "auto-3", "slot-1", "quick" }
            .Select(key => (int)slots.LoadSlot(key, "test").Payload!.Bytes.Span[0]));
        Assert.Equal(["auto-1", "auto-2", "auto-3"], session.SaveSlots.Where(slot => slot.Automatic).Select(slot => slot.Key).Order());

        session.ArmSlotRequest(new(SaveSlotOperation.Save, "auto-1", "Mine too", Confirm: true));
        product.Update(Update(++step));
        Assert.Contains("keeps that one for itself", session.Outcome);
        Assert.Equal([4], slots.LoadSlot("auto-1", "test").Payload!.Bytes.ToArray());
    }

    [Fact]
    public void Quitting_saves_first_and_closes_once_that_is_written()
    {
        InMemoryPersistenceService persistence = new() { Queues = true };
        IHostService window = WindowHost(exitAvailable: true);
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence, window), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.SavesOnQuitting = true;
        session.QuitArmed = true;
        product.Update(Update(1));
        persistence.WriteNext();
        product.Update(Update(2));
        Assert.Equal(0, Exits(window));
        persistence.WriteNext();
        product.Update(Update(3));
        Assert.Equal(1, Exits(window));
        Assert.Equal(1, session.Captures);
        product.Shutdown();
        Assert.Equal(1, session.Captures);
    }

    [Fact]
    public void A_game_that_cannot_be_taken_as_it_stands_plays_on_with_its_saves_as_they_were_and_stays_open_on_quitting()
    {
        InMemoryPersistenceService persistence = new();
        IHostService window = WindowHost(exitAvailable: true);
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence, window), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.SaveValue = 7;
        session.TakesItself("Autosave while playing");
        product.Update(Update(1));
        (session.Refuses, session.SaveValue) = (true, 8);
        session.TakesItself("Autosave while playing");
        product.Update(Update(2));
        Assert.False(session.AutosaveWritten);
        session.SavesOnQuitting = true;
        session.QuitArmed = true;
        product.Update(Update(3));
        Assert.Equal(0, Exits(window));
        int updates = session.Updates;
        product.Update(Update(4));
        Assert.Equal(updates + 1, session.Updates);
        using (WorldRpgSaveSlots slots = new(Context(persistence).Engine, "worldrpg.saves"))
        {
            Assert.Equal("auto-1", Assert.Single(slots.List()).Key);
            Assert.Equal([7], slots.LoadSlot("auto-1", "test").Payload!.Bytes.ToArray());
        }
        session.Refuses = false;
        session.TakesItself("Autosave while playing");
        product.Update(Update(5));
        Assert.True(session.AutosaveWritten);
    }

    [Fact]
    public void A_last_save_that_cannot_be_written_keeps_the_game_open()
    {
        InMemoryPersistenceService persistence = new() { Queues = true };
        IHostService window = WindowHost(exitAvailable: true);
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence, window), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.SavesOnQuitting = true;
        session.QuitArmed = true;
        product.Update(Update(1));
        persistence.WriteNext(fails: true);
        product.Update(Update(2));
        Assert.False(session.AutosaveWritten);
        Assert.Equal(0, Exits(window));
        // Asked first this time, the player quits all the same.
        session.SavesOnQuitting = false;
        session.QuitArmed = true;
        product.Update(Update(3));
        Assert.Equal(1, Exits(window));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closing_the_window_saves_a_running_game_and_never_one_that_broke_down(bool breaks)
    {
        InMemoryPersistenceService persistence = new() { Queues = true };
        LoadTestRuleset ruleset = new();
        using (WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle")))
        {
            product.Start();
            LoadTestSession session = ruleset.RequireCurrent();
            session.SavesOnQuitting = true;
            product.Update(Update(1));
            session.Breaks = breaks;
            if (breaks) Assert.Throws<InvalidOperationException>(() => product.Update(Update(2)));
        }
        using WorldRpgSaveSlots reopened = new(Context(persistence).Engine, "worldrpg.saves");
        Assert.Equal(breaks ? 0 : 1, reopened.List().Count);
    }

    [Fact]
    public void Entering_a_game_takes_the_slow_first_save_while_the_loading_screen_stands_and_keeps_nothing_of_it()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.ArmSlotRequest(new(SaveSlotOperation.QuickSave));
        product.Update(Update(1));
        session.ArmSlotRequest(new(SaveSlotOperation.QuickLoad));
        product.Update(Update(2));
        FinishLoading(product, 2);
        LoadTestSession entered = ruleset.Replacement!;
        Assert.Equal(1, entered.Captures);
        entered.ArmSlotRequest(new(SaveSlotOperation.QuickLoad));
        product.Update(Update(3));
        FinishLoading(product, 3);
        Assert.NotSame(entered, ruleset.Replacement);
        Assert.Equal(1, ruleset.Replacement!.Captures);
        Assert.Equal(["slots/index", "slots/quick/1"], persistence.Keys);
    }

    [Fact]
    public void Named_slot_load_and_catalog_failures_keep_the_live_session_and_publish_diagnostics()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Before the dungeon"));
        product.Update(Update(1));

        // The catalog names a revision whose payload was never stored.
        persistence.Put(WorldRpgSaveSlots.IndexKey, System.Text.Encoding.UTF8.GetBytes(
            """[{"Key":"slot-1","Label":"Before the dungeon","SavedAtUtc":"2026-09-22T00:00:00Z","Ruleset":"test","Revision":5}]"""));
        session.ArmSlotRequest(new(SaveSlotOperation.Load, "slot-1"));
        product.Update(Update(2));
        Assert.Same(session, ruleset.RequireCurrent());
        Assert.Null(ruleset.Replacement);
        Assert.StartsWith("Load failed:", session.Outcome, StringComparison.Ordinal);

        persistence.Put(WorldRpgSaveSlots.IndexKey, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes("not-json"));
        session.ArmSlotRequest(new(SaveSlotOperation.List));
        product.Update(Update(3));
        Assert.Same(session, ruleset.RequireCurrent());
        Assert.Empty(session.SaveSlots);
        Assert.Contains("slot catalog", session.SaveSlotDiagnostic, StringComparison.Ordinal);
        Assert.StartsWith("Save slots unavailable:", session.Outcome, StringComparison.Ordinal);
    }


    [Fact]
    public void A_load_is_acknowledged_on_the_loading_screen_in_the_accepting_update_and_restored_on_the_updates_after()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession session = ruleset.RequireCurrent();
        session.SaveValue = 7;
        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Before"));
        product.Update(Update(1));
        int sessionUpdates = session.Updates;

        // The accepting update shows the screen and restores nothing yet.
        session.ArmSlotRequest(new(SaveSlotOperation.Load, "slot-1"));
        product.Update(Update(2));
        Assert.Equal(new LoadingFacts("Loading the saved game", "Restoring the saved world", 0d), product.Loading);
        Assert.Null(ruleset.Replacement);

        // The next update restores the save; the session it replaces neither steps nor reads input meanwhile.
        product.Update(Update(3));
        Assert.NotNull(ruleset.Replacement);
        Assert.Same(session, ruleset.Current);
        Assert.False(session.Disposed);
        Assert.Equal(new LoadingFacts("Loading the saved game", "Entering the world", .5d), product.Loading);

        // Then it is adopted, and the screen stays up, full, for the update that draws it.
        product.Update(Update(4));
        Assert.True(session.Disposed);
        Assert.Equal(ProductMode.Playing, product.Mode);
        Assert.Equal(new LoadingFacts("Loading the saved game", "Entering the world", 1d), product.Loading);
        Assert.Equal(sessionUpdates + 1, session.Updates);
        Assert.Equal(0, ruleset.Replacement!.Updates);

        // The next update clears the screen and is the restored game's own.
        product.Update(Update(5));
        Assert.Null(product.Loading);
        Assert.Equal(1, ruleset.Replacement.Updates);
        Assert.Equal((byte)7, ruleset.Replacement.SaveValue);
    }

    [Fact]
    public void A_load_that_fails_to_restore_clears_the_screen_and_leaves_the_game_it_came_from_running_with_the_reason()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        product.Begin();
        LoadTestSession session = ruleset.RequireCurrent();
        session.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Before"));
        product.Update(Update(1));

        ruleset.RestoreFailure = "the saved world names a missing site";
        session.ArmSlotRequest(new(SaveSlotOperation.Load, "slot-1"));
        product.Update(Update(2));
        Assert.NotNull(product.Loading);
        product.Update(Update(3));
        Assert.Null(product.Loading);
        Assert.Same(session, ruleset.Current);
        Assert.False(session.Disposed);
        Assert.Equal(ProductMode.Playing, product.Mode);
        Assert.Equal("Load failed: the saved world names a missing site", session.Outcome);
    }

    [Fact]
    public void Choosing_a_game_is_acknowledged_on_the_loading_screen_and_a_game_that_cannot_open_leaves_the_title_running()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession title = ruleset.RequireCurrent();

        ruleset.CreateFailure = "the game's content could not be read";
        title.ArmBundleRequest(new GameBundleId("test.second"));
        product.Update(Update(1));
        Assert.Equal(new LoadingFacts("Opening test.second", "Reading test.second", 0d), product.Loading);
        Assert.Same(title, ruleset.RequireCurrent());
        product.Update(Update(2));
        Assert.Null(product.Loading);
        Assert.Same(title, ruleset.RequireCurrent());
        Assert.False(title.Disposed);
        Assert.Equal("The game 'test.second' could not be opened: the game's content could not be read", title.BundleOutcome);

        ruleset.CreateFailure = null;
        title.ArmBundleRequest(new GameBundleId("test.second"));
        product.Update(Update(3));
        FinishLoading(product, 4);
        Assert.NotSame(title, ruleset.RequireCurrent());
        Assert.Equal(new GameBundleId("test.second"), ruleset.RequireCurrent().Bundles!.Current);
    }

    [Fact]
    public void A_chosen_game_that_fails_once_it_runs_stays_the_game_and_hears_why_instead_of_the_title_it_replaced()
    {
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(new InMemoryPersistenceService()), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession title = ruleset.RequireCurrent();

        ruleset.PublishFailure = "the title could not be drawn";
        title.ArmBundleRequest(new GameBundleId("test.second"));
        product.Update(Update(1));
        FinishLoading(product, 1);

        LoadTestSession chosen = ruleset.RequireCurrent();
        Assert.NotSame(title, chosen);
        Assert.Equal((true, null), (title.Disposed, title.BundleOutcome));
        Assert.Equal((false, "the title could not be drawn"), (chosen.Disposed, chosen.BundleOutcome));

        // It is the chosen game that runs, so choosing it again has nothing to open.
        chosen.ArmBundleRequest(new GameBundleId("test.second"));
        product.Update(Update(2));
        Assert.Null(product.Loading);
        Assert.Same(chosen, ruleset.RequireCurrent());
    }

    [Fact]
    public void A_load_whose_previous_session_fails_disposal_runs_the_loaded_game_and_warns()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        List<string> warnings = [];
        using WorldRpgProduct product = new(Context(persistence, warnings: warnings), ruleset, new GameBundleId("test.bundle"));
        product.Start();

        LoadTestSession previous = ruleset.RequireCurrent();
        previous.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Before the failure"));
        product.Update(Update(1));
        previous.ThrowOnDispose = true;
        string? told = previous.Outcome;
        int updates = previous.Updates;
        previous.ArmSlotRequest(new(SaveSlotOperation.Load, "slot-1"));
        product.Update(Update(2));
        FinishLoading(product, 2);

        // The disposed session is never run or spoken to again: the loaded game is the product's.
        Assert.True(previous.Disposed);
        Assert.Equal((told, updates + 1), (previous.Outcome, previous.Updates));
        LoadTestSession loaded = ruleset.Replacement!;
        Assert.Equal(1, loaded.Updates);
        Assert.False(loaded.Disposed);
        Assert.Equal("Game loaded.", loaded.Outcome);
        Assert.Contains("boom", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void A_loaded_game_whose_arrival_fails_runs_on_and_hears_why_instead_of_the_game_it_replaced()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new() { ArrivalFailure = "the ground was refused" };
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession previous = ruleset.RequireCurrent();
        previous.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "Before"));
        product.Update(Update(1));
        string? told = previous.Outcome;

        previous.ArmSlotRequest(new(SaveSlotOperation.Load, "slot-1"));
        product.Update(Update(2));
        FinishLoading(product, 2);

        LoadTestSession loaded = ruleset.Replacement!;
        Assert.Equal((true, told), (previous.Disposed, previous.Outcome));
        Assert.Equal((false, "the ground was refused"), (loaded.Disposed, loaded.Outcome));
        product.Update(Update(3));
        Assert.Equal(1, loaded.Updates);
    }

    [Fact]
    public void The_entry_screen_offers_every_bundle_that_composes_and_switches_to_the_chosen_one_and_remembers_it()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using (WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle")))
        {
            product.Start();
            LoadTestSession title = ruleset.RequireCurrent();
            GameBundleChoices offered = title.Bundles!;
            Assert.Equal(new GameBundleId("test.bundle"), offered.Current);
            // A bundle that does not compose (its pack is missing) is not offered.
            Assert.Equal(["test.bundle", "test.second"], offered.Options.Select(option => option.Id.Value));
            Assert.Equal("Test bundle", offered.Options[0].Title);
            Assert.Equal("test.second", offered.Options[1].Title);

            title.ArmBundleRequest(new GameBundleId("test.second"));
            product.Update(Update(1));
            FinishLoading(product, 1);

            LoadTestSession switched = ruleset.RequireCurrent();
            Assert.NotSame(title, switched);
            Assert.True(title.Disposed);
            Assert.Equal(ProductMode.Title, product.Mode);
            Assert.Equal(new GameBundleId("test.second"), switched.Bundles!.Current);
            switched.ArmSlotRequest(new(SaveSlotOperation.Save, Label: "In the second game"));
            product.Update(Update(2));
        }

        LoadTestRuleset restarted = new();
        using (WorldRpgProduct product = new(Context(persistence), restarted, new GameBundleId("test.bundle")))
        {
            product.Start();
            LoadTestSession title = restarted.RequireCurrent();
            Assert.Equal(new GameBundleId("test.second"), title.Bundles!.Current);
            Assert.Null(title.BundleOutcome);
            // The remembered game loads its own save.
            title.ArmSlotRequest(new(SaveSlotOperation.Load, "slot-1"));
            product.Update(Update(1));
            FinishLoading(product, 1);
            Assert.NotNull(restarted.Replacement);
        }
    }

    [Fact]
    public void Beginning_under_a_chosen_game_switches_to_it_and_begins_there()
    {
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(new InMemoryPersistenceService()), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession title = ruleset.RequireCurrent();

        title.ArmBundleRequest(new GameBundleId("test.second"), GameBundleStart.Begin);
        product.Update(Update(1));
        // The title stays up while the chosen game opens; Begin is done in that game, not this one.
        Assert.Equal(ProductMode.Title, product.Mode);
        FinishLoading(product, 2);

        LoadTestSession switched = ruleset.RequireCurrent();
        Assert.NotSame(title, switched);
        Assert.Equal(new GameBundleId("test.second"), switched.Bundles!.Current);
        Assert.Equal(ProductMode.Playing, product.Mode);
    }

    [Fact]
    public void A_bundle_choice_outside_the_entry_screen_or_for_an_unoffered_bundle_is_refused()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset ruleset = new();
        using WorldRpgProduct product = new(Context(persistence), ruleset, new GameBundleId("test.bundle"));
        product.Start();
        LoadTestSession title = ruleset.RequireCurrent();
        // A bundle whose pack is missing does not compose, so it is never offered.
        Assert.Equal(["test.bundle", "test.second"], title.Bundles!.Options.Select(option => option.Id.Value));
        title.ArmBundleRequest(new GameBundleId("test.broken"));
        product.Update(Update(1));
        Assert.Same(title, ruleset.RequireCurrent());
        Assert.Equal("The game 'test.broken' is not available.", title.BundleOutcome);

        product.Begin();
        Assert.Equal(ProductMode.Playing, product.Mode);
        title.ArmBundleRequest(new GameBundleId("test.bundle"));
        product.Update(Update(2));
        Assert.Same(title, ruleset.RequireCurrent());
        Assert.Equal("The game can be changed only from the title screen.", title.BundleOutcome);
    }

    [Fact]
    public void A_remembered_bundle_that_no_longer_composes_starts_the_default_and_says_so()
    {
        InMemoryPersistenceService persistence = new();
        LoadTestRuleset first = new();
        using (WorldRpgProduct product = new(Context(persistence), first, new GameBundleId("test.bundle")))
        {
            product.Start();
            first.RequireCurrent().ArmBundleRequest(new GameBundleId("test.second"));
            product.Update(Update(1));
            FinishLoading(product, 1);
        }

        // The second game's bundle is gone from the content the product starts with next time.
        LoadTestRuleset second = new();
        using WorldRpgProduct restarted = new(new ProductCreateContext(Engine(persistence), Content(second: false), EmptyInput()), second, new GameBundleId("test.bundle"));
        restarted.Start();
        LoadTestSession title = second.RequireCurrent();
        Assert.Equal(new GameBundleId("test.bundle"), title.Bundles!.Current);
        Assert.Equal("The remembered game 'test.second' is unavailable; the default is active.", title.BundleOutcome);
    }

    private static ProductUpdate Update(ulong step) =>
        new(new ProductUpdateFacts(ProductLifecycleState.Running, step, step, step, step, 60, 1, 0, 1d / 60d), ReadOnlySpan<ProductInputEvent>.Empty);

    /// <summary>Gives the product the updates its loading screen runs a load or a game change on, until it is done.</summary>
    private static void FinishLoading(WorldRpgProduct product, ulong step)
    {
        for (int update = 0; update < 8 && product.Loading is not null; update++) product.Update(Update(step));
        Assert.Null(product.Loading);
    }

    private static ProductCreateContext Context(IPersistenceService persistence, IHostService? host = null, List<string>? warnings = null) =>
        new(Engine(persistence, host, warnings), Content(), EmptyInput());

    private static ProductContent Content(bool second = true) => new(new ReadOnlyMemory<ProductContentFile>(
    [
        new ProductContentFile(System.Text.Encoding.UTF8.GetBytes("worldrpg/bundles/test.bundle.json"), System.Text.Encoding.UTF8.GetBytes("""{"kind":"worldrpg.game-bundle","id":"test.bundle","title":"Test bundle","ruleset":"test","contentPacks":[{"id":"test.pack"}],"tuning":{"id":"test.tuning"}}""")),
        .. second ? [new ProductContentFile(System.Text.Encoding.UTF8.GetBytes("worldrpg/bundles/test.second.bundle.json"), System.Text.Encoding.UTF8.GetBytes("""{"kind":"worldrpg.game-bundle","id":"test.second","ruleset":"test","contentPacks":[{"id":"test.pack"}],"tuning":{"id":"test.tuning"}}"""))] : Array.Empty<ProductContentFile>(),
        new ProductContentFile(System.Text.Encoding.UTF8.GetBytes("worldrpg/bundles/test.broken.bundle.json"), System.Text.Encoding.UTF8.GetBytes("""{"kind":"worldrpg.game-bundle","id":"test.broken","ruleset":"test","contentPacks":[{"id":"test.absent"}],"tuning":{"id":"test.tuning"}}""")),
        new ProductContentFile(System.Text.Encoding.UTF8.GetBytes("worldrpg/packs/test/pack.json"), System.Text.Encoding.UTF8.GetBytes("""{"kind":"worldrpg.content-pack","id":"test.pack","ruleset":"test","role":"test.content","dependencies":[],"payload":"payload/content.json"}""")),
        new ProductContentFile(System.Text.Encoding.UTF8.GetBytes("worldrpg/tuning/test/tuning.json"), System.Text.Encoding.UTF8.GetBytes("""{"kind":"worldrpg.tuning-profile","id":"test.tuning","ruleset":"test","payload":"payload/values.json"}""")),
        new ProductContentFile(System.Text.Encoding.UTF8.GetBytes("payload/content.json"), System.Text.Encoding.UTF8.GetBytes("{}")),
        new ProductContentFile(System.Text.Encoding.UTF8.GetBytes("payload/values.json"), System.Text.Encoding.UTF8.GetBytes("{}")),
    ]));

    private static ProductInputConfiguration EmptyInput() => new(
        new InputBinding(1, 1, 1),
        new InputContext("test"u8.ToArray()),
        Array.Empty<ProductInputDescriptor>(), Array.Empty<ProductInputMapping>());

    private static IEngineContext Engine(IPersistenceService persistence, IHostService? host = null, List<string>? warnings = null)
    {
        IEngineContext context = DispatchProxy.Create<IEngineContext, PersistenceContextProxy>();
        ((PersistenceContextProxy)(object)context).PersistenceService = persistence;
        ((PersistenceContextProxy)(object)context).HostService = host ?? WindowHost(exitAvailable: false);
        IDiagnosticsService diagnostics = DispatchProxy.Create<IDiagnosticsService, DiagnosticsProxy>();
        ((DiagnosticsProxy)(object)diagnostics).Warnings = warnings ?? [];
        ((PersistenceContextProxy)(object)context).DiagnosticsService = diagnostics;
        return context;
    }

    private class DiagnosticsProxy : DispatchProxy
    {
        internal List<string> Warnings { get; set; } = [];
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IDiagnosticsService.Publish)) throw new NotSupportedException(targetMethod?.Name);
            Warnings.Add(((DiagnosticsPublishRequest)args![0]!).Message);
            return null;
        }
    }

    /// <summary>The Engine's host: whether the product has a window a quit can close, and the exits asked of it.</summary>
    private static IHostService WindowHost(bool exitAvailable)
    {
        IHostService host = DispatchProxy.Create<IHostService, WindowHostProxy>();
        ((WindowHostProxy)(object)host).ExitAvailable = exitAvailable;
        return host;
    }

    private static int Exits(IHostService host) => ((WindowHostProxy)(object)host).Exits;

    private class WindowHostProxy : DispatchProxy
    {
        internal bool ExitAvailable { get; set; }
        internal int Exits { get; private set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "Read": return new HostReadout(ExitAvailable);
                case "RequestExit":
                    if (!ExitAvailable) throw new InvalidOperationException("A streamed product has no window to close.");
                    Exits++;
                    return null;
                default: throw new NotSupportedException($"Unexpected host member '{targetMethod?.Name}'.");
            }
        }
    }

    private sealed class LoadTestRuleset : ISaveableGameRuleset
    {
        public RulesetId Id => new("test");

        internal LoadTestSession? Current { get; private set; }

        internal LoadTestSession? Replacement { get; private set; }

        /// <summary>Why the next fresh session cannot be created, or null when it can.</summary>
        internal string? CreateFailure { get; set; }

        /// <summary>Why the next save cannot be restored, or null when it can.</summary>
        internal string? RestoreFailure { get; set; }

        /// <summary>Why a restored game cannot arrive once it runs, or null when it can.</summary>
        internal string? ArrivalFailure { get; set; }

        /// <summary>Why a fresh session cannot publish itself as it takes over, or null when it can.</summary>
        internal string? PublishFailure { get; set; }

        public IGameSession CreateSession(GameSessionContext context) => CreateFailure is { } failure
            ? throw new InvalidOperationException(failure)
            : Track(new LoadTestSession { PublishFailure = PublishFailure });

        public IGameSession CreateSession(GameSessionContext context, RulesetSavePayload saved) => RestoreFailure is { } failure
            ? throw new InvalidOperationException(failure)
            : Track(new LoadTestSession { SaveValue = saved.Bytes.Span[0], ArrivalFailure = ArrivalFailure }, replacement: true);

        internal LoadTestSession RequireCurrent() =>
            Current ?? throw new InvalidOperationException("The ruleset did not create a session.");

        private LoadTestSession Track(LoadTestSession session, bool replacement = false)
        {
            if (replacement) Replacement = session;
            else Current = session;
            return session;
        }
    }

    private sealed class LoadTestSession : IAutosavingGameSession, ISaveRequestingGameSession, IModeAwareGameSession, IGameBundleChoiceSession, ISaveDescribingGameSession, IQuitRequestingGameSession, IArrivalSession
    {
        internal string? ArrivalFailure { get; init; }
        internal string? PublishFailure { get; init; }

        public LoadingShare AwaitArrival(double elapsedSeconds) => ArrivalFailure is { } failure ? throw new InvalidOperationException(failure) : LoadingShare.Over;

        /// <summary>Whether the Host offered Quit, and how often it said the game as it stands is kept.</summary>
        internal bool? QuitAvailable { get; private set; }
        internal int Kept { get; private set; }
        internal bool QuitArmed { get; set; }

        public void ReportQuitAvailable(bool available) => QuitAvailable = available;

        public void ReportKept() => Kept++;

        public void ReportNotKept() => Kept--;

        public bool TakeQuitRequest()
        {
            bool armed = QuitArmed;
            QuitArmed = false;
            return armed;
        }

        /// <summary>Describes the game by its save value, so a test can tell which description a slot kept.</summary>
        public SaveDescription DescribeSave() => new($"Hero {SaveValue}", SaveValue, "Test town", "Day one", SaveValue * 60d);

        private SaveSlotRequest? _saveSlotRequest;
        private GameBundleRequest? _bundleRequest;

        internal GameBundleChoices? Bundles { get; private set; }

        internal string? BundleOutcome { get; private set; }

        internal void ArmBundleRequest(GameBundleId bundle, GameBundleStart start = GameBundleStart.CreateCharacter) => _bundleRequest = new(bundle, start);

        public void ReportBundles(GameBundleChoices choices) => Bundles = choices;

        public GameBundleRequest? TakeBundleRequest()
        {
            GameBundleRequest? request = _bundleRequest;
            _bundleRequest = null;
            return request;
        }

        public void ReportBundleOutcome(string message) => BundleOutcome = message;

        public bool StartChosen(GameBundleStart start) => start == GameBundleStart.Begin;

        internal bool ThrowOnDispose { get; set; }

        internal bool Disposed { get; private set; }

        internal string? Outcome { get; set; }

        internal byte SaveValue { get; set; } = 1;

        internal IReadOnlyList<SaveSlotSummary> SaveSlots { get; private set; } = [];

        internal string? SaveSlotDiagnostic { get; private set; }

        internal void ArmSlotRequest(SaveSlotRequest request) => _saveSlotRequest = request;

        public void PublishInitial()
        {
            if (PublishFailure is { } failure) throw new InvalidOperationException(failure);
        }

        /// <summary>The updates the Host gave this session.</summary>
        internal int Updates { get; private set; }

        public ProductUpdateResult Update(ProductUpdate update)
        {
            Updates++;
            if (Breaks) throw new InvalidOperationException("boom");
            return ProductUpdateResult.None;
        }

        /// <summary>The session decides to save itself in the next update.</summary>
        internal void TakesItself(string label) => _autosave = Taken(label);

        /// <summary>Whether the game can't be taken as it stands when it saves itself.</summary>
        internal bool Refuses { get; set; }

        private SessionAutosave Taken(string label) =>
            Refuses ? new(label, null, null, "It stands nowhere.") : new(label, CaptureSave(), DescribeSave());
        private SessionAutosave? _autosave;
        internal bool SavesOnQuitting { get; set; }
        internal bool Breaks { get; set; }
        internal bool? AutosaveWritten { get; private set; }

        public SessionAutosave? TakeAutosave()
        {
            SessionAutosave? taken = _autosave;
            _autosave = null;
            return taken;
        }

        public SessionAutosave? TakeQuittingSave() => SavesOnQuitting ? Taken("Autosave on quitting") : null;

        public void ReportAutosave(bool written) => AutosaveWritten = written;

        internal int Captures { get; private set; }

        public RulesetSavePayload CaptureSave()
        {
            Captures++;
            return new(new RulesetId("test"), [SaveValue]);
        }

        public SaveSlotRequest? TakeSaveSlotRequest()
        {
            SaveSlotRequest? request = _saveSlotRequest;
            _saveSlotRequest = null;
            return request;
        }

        public void ReportSaveOutcome(string message) => Outcome = message;

        public void ReportSaveSlots(IReadOnlyList<SaveSlotSummary> slots, string? diagnostic)
        {
            SaveSlots = slots.ToArray();
            SaveSlotDiagnostic = diagnostic;
        }

        public ProductMode? PendingModeRequest => null;

        public bool PendingModeRequestClosesModal => false;

        public void ApplyProductMode(ProductMode mode)
        {
        }

        public void Dispose()
        {
            Disposed = true;
            if (ThrowOnDispose) throw new InvalidOperationException("boom");
        }
    }

    private class PersistenceContextProxy : DispatchProxy
    {
        internal IPersistenceService? PersistenceService { get; set; }
        internal IHostService? HostService { get; set; }
        internal IDiagnosticsService? DiagnosticsService { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_Persistence" => PersistenceService,
            "get_Host" => HostService,
            "get_Diagnostics" => DiagnosticsService,
            _ => throw new NotSupportedException($"Unexpected Engine service member '{targetMethod?.Name}'."),
        };
    }

    private sealed class InMemoryPersistenceService : IPersistenceService
    {
        private readonly Dictionary<(string Scope, string Key), Entry> _values = [];
        private readonly Dictionary<ulong, Entry?> _blobs = [];
        private ulong _nextBlob;

        internal bool ThrowOnNextSave { get; set; }

        internal void Put(string key, byte[] payload) => _values[("1", key)] = new(1, payload.ToArray());

        public PersistenceStore OpenStore(PersistenceOpenRequest request) => new(new PersistenceStoreHandle(1), static () => { });
        /// <summary>Whether a deferred save waits for <see cref="WriteNext"/>; otherwise it is written as it is asked for.</summary>
        internal bool Queues { get; set; }
        private readonly Queue<(ulong Ticket, string Key, byte[] Payload)> _queued = [];
        private ulong _issued, _finished, _failed, _lastFailed;

        /// <summary>The writer writes the oldest queued save, or fails to, and returns its key.</summary>
        internal string WriteNext(bool fails = false)
        {
            (ulong ticket, string key, byte[] payload) = _queued.Dequeue();
            _finished = ticket;
            if (fails) (_failed, _lastFailed) = (_failed + 1, ticket);
            else _values[("1", key)] = new(Revision(key) + 1, payload);
            return key;
        }

        internal IEnumerable<string> Keys => _values.Keys.Select(value => value.Key).Order(StringComparer.Ordinal);
        private ulong Revision(string key) => _values.TryGetValue(("1", key), out Entry? value) ? value.Revision : 0;
        public PersistenceSaveReadout ReadSaves(PersistenceStore store) => new(_issued, _finished, _failed, _lastFailed);
        public ReadOnlyMemory<byte> ReadSaveFailure(PersistenceStore store) => "No space left on device"u8.ToArray();
        public PersistenceSaveReceipt Save(PersistenceSaveRequest request)
        {
            if (request.Deferred && Queues)
            {
                _queued.Enqueue((++_issued, request.Key, request.Payload.ToArray()));
                return new PersistenceSaveReceipt(PersistenceSaveOutcome.Queued, Revision(request.Key) + 1, _issued);
            }
            // The Engine writes what is queued before it writes this.
            while (_queued.Count > 0) WriteNext();
            if (ThrowOnNextSave)
            {
                ThrowOnNextSave = false;
                throw new InvalidOperationException("Injected persistence save fault.");
            }

            ulong revision = _values.TryGetValue((request.Store.Handle.Value.ToString(), request.Key), out Entry? existing)
                ? checked(existing!.Revision + 1) : 1;
            _values[(request.Store.Handle.Value.ToString(), request.Key)] = new(revision, request.Payload.ToArray());
            return new PersistenceSaveReceipt(revision);
        }
        public PersistenceDeleteReceipt Delete(PersistenceDeleteRequest request)
        {
            (string Scope, string Key) key = (request.Store.Handle.Value.ToString(), request.Key);
            bool present = _values.TryGetValue(key, out Entry? existing);
            if ((request.RevisionGuard == PersistenceRevisionGuard.Absent && present)
                || (request.RevisionGuard == PersistenceRevisionGuard.Exact && (!present || existing!.Revision != request.ExpectedRevision)))
                return new(PersistenceDeleteOutcome.RevisionConflict, existing?.Revision ?? 0);
            if (!present) return new(PersistenceDeleteOutcome.Missing, 0);
            _values.Remove(key);
            return new(PersistenceDeleteOutcome.Deleted, existing!.Revision);
        }
        public PersistenceBlob Load(PersistenceLoadRequest request)
        {
            Entry? value = _values.TryGetValue((request.Store.Handle.Value.ToString(), request.Key), out Entry? found) ? found : null;
            ulong handle = ++_nextBlob;
            _blobs.Add(handle, value);
            return new(new PersistenceBlobHandle(handle), static () => { });
        }
        public PersistenceBlobInfo DescribeBlob(PersistenceBlob blob)
        {
            Entry? value = Require(blob);
            return value is null ? new(false, 0, 0) : new(true, value.Revision, checked((nuint)value.Payload.Length));
        }
        public void CopyBlob(PersistenceCopyBlobRequest request) => Require(request.Blob)?.Payload.CopyTo(request.Destination);
        public ReadOnlyMemory<byte> ReadBlobBytes(PersistenceBlob blob) => Require(blob)?.Payload.ToArray() ?? [];
        private Entry? Require(PersistenceBlob blob) => _blobs.TryGetValue(blob.Handle.Value, out Entry? value)
            ? value : throw new InvalidOperationException("Unknown persistence blob.");
        private sealed record Entry(ulong Revision, byte[] Payload);
    }
}
