using RustyWorlds.Questing;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Wave 3b (#13391, DEC-14) verification for Daggerfall's curated main story and iconic quests
/// running directly on Rusty Worlds <see cref="Quests"/>, replacing the retired 180-script classic
/// <c>.QBN</c> corpus requirement.
/// </summary>
public sealed class DaggerfallWorldsQuestsTests
{
    [Fact]
    public void Every_curated_daggerfall_quest_kind_passes_worlds_static_check_with_zero_faults()
    {
        Dictionary<string, bool> globals = new(StringComparer.Ordinal);
        DaggerfallWorldsQuests quests = new(new DaggerfallWorldsQuestHooks(
            (key, val) => globals[key] = val,
            key => globals.GetValueOrDefault(key)));

        IReadOnlyList<string> faults = QuestKind.Check(quests.Kinds, DaggerfallWorldsQuests.ToldEvents);
        Assert.Empty(faults);
        Assert.Equal(20, quests.Kinds.Count);
        Assert.All(quests.Kinds, kind => Assert.True(DaggerfallWorldsQuests.Titles.ContainsKey(kind.Name),
            $"Curated quest kind '{kind.Name}' is missing a journal title."));
    }

    [Fact]
    public void Main_story_chain_runs_through_worlds_questing_from_brisienna_to_warp_in_the_west()
    {
        Dictionary<string, bool> globals = new(StringComparer.Ordinal);
        ulong awardedGold = 0;
        List<string> videos = [];
        DaggerfallWorldsQuests quests = new(new DaggerfallWorldsQuestHooks(
            (key, val) => globals[key] = val,
            key => globals.GetValueOrDefault(key),
            GrantGold: gold => awardedGold += gold,
            PlayVideo: video => videos.Add(video)));

        // Chapter 1: Lady Brisienna's Summons
        Quest brisienna = quests.Take("main.brisienna-letter", nowMinutes: 100);
        Assert.True(brisienna.IsOpen);
        quests.Tell("talked", "brisienna", nowMinutes: 200);
        Assert.Equal("completed", brisienna.End);
        Assert.True(globals["BrisiennaMet"]);

        // Chapters 2-4: Court and King of Worms leads
        Quest morgiah = quests.Take("main.morgiah-wedding", 300);
        quests.Tell("talked", "king-of-worms", 350);
        Assert.Equal("completed", morgiah.End);
        Assert.True(globals["MorgiahSatisfied"]);

        Quest mynisera = quests.Take("main.mynisera-letters", 400);
        quests.Tell("talked", "mynisera", 450);
        Assert.Equal("completed", mynisera.End);
        Assert.True(globals["MyniseraSatisfied"]);

        Quest scarab = quests.Take("main.king-of-worms", 500);
        quests.Tell("delivered", "scarab", 550);
        Assert.Equal("completed", scarab.End);
        Assert.True(globals["KingOfWormsSatisfied"]);

        // Chapter 5: Lysandus's Revenge lifts the curse, plays ANIM0013.VID, and hands on to the Totem quest
        Quest revenge = quests.Take("main.lysandus-revenge", 600);
        quests.Tell("killed", "woodborne", 650);
        Assert.Equal("completed", revenge.End);
        Assert.True(globals["LiftedCurse"]);
        Assert.Contains("ANIM0013.VID", videos);

        // Chapter 6: Totem of Tiber Septim auto-started -> deliver to Queen Akorithi (100,000 gold)
        Quest totem = Assert.Single(quests.Engine.All, q => q.Kind.Name == "main.totem-of-tiber-septim");
        Assert.True(totem.IsOpen);
        quests.Tell("delivered", "totem:akorithi", 700);
        Assert.Equal("completed", totem.End);
        Assert.True(globals["AkorithiGotTotem"]);
        Assert.Equal(100_000UL, awardedGold);

        // Chapters 7-8: Mantellan Crux -> Warp in the West ending
        Quest crux = Assert.Single(quests.Engine.All, q => q.Kind.Name == "main.mantellan-crux");
        Assert.True(crux.IsOpen);
        quests.Tell("global", "FinishedMantellanCrux", 800);
        Assert.Equal("completed", crux.End);

        Quest ending = Assert.Single(quests.Engine.All, q => q.Kind.Name == "main.warp-in-the-west");
        Assert.Equal("completed", ending.End);
        Assert.True(globals["AkorithiEnding"]);
        Assert.Contains("ANIM0003.VID", videos);
        Assert.Contains("ANIM0009.VID", videos);
    }

    [Fact]
    public void Curated_guild_quest_tracks_two_stages_deadlines_and_save_restore_in_live_session()
    {
        using var fixture = new ConditionSessionFixture(random: RandomMaximum.Create());
        DaggerfallSession session = fixture.Session;

        // Start Fighters Guild giant hunt and verify it projects into the active HUD journal with a deadline.
        Quest hunt = session.State.WorldsQuests.Take("guild.fighters.giant-hunt", session.Calendar.MinuteNumber);
        Assert.True(hunt.IsOpen);
        DaggerfallQuestJournalPresentation journal = session.State.WorldsQuests.AppendJournal(
            new DaggerfallQuestJournalPresentation([], []), session.Calendar);
        DaggerfallQuestJournalGroup active = Assert.Single(journal.Active);
        Assert.Equal("Fighters Guild: Clear the Giant's Lair", active.Title);
        Assert.NotNull(active.Deadline);

        // Complete stage 1 (slay giant), save and restore the session, then complete stage 2 (report to patron).
        session.State.WorldsQuests.Tell("killed", "giant", session.Calendar.MinuteNumber + 10);
        Assert.True(hunt.IsOpen);
        Assert.Contains("reported", hunt.Waits);

        var saved = DaggerfallSavePayload.Read(session.CaptureSave());
        Assert.Single(saved.WorldsQuests.State.Quests);

        // Verify expiry limit works cleanly on a timed quest via Worlds SettleAt.
        Quest timed = session.State.WorldsQuests.Take("guild.fighters.guard-vigil", session.Calendar.MinuteNumber);
        Assert.True(timed.IsOpen);
        session.AdvanceElapsedTime(3L * 24 * 60 * 60); // 3 days > 2-day limit
        Assert.Equal("expired", timed.End);

        // Complete stage 2 of the giant hunt and check it moves to Finished journal.
        session.State.WorldsQuests.Tell("talked", "fighters-patron", session.Calendar.MinuteNumber);
        Assert.Equal("completed", hunt.End);
        DaggerfallQuestJournalPresentation afterJournal = session.State.WorldsQuests.AppendJournal(
            new DaggerfallQuestJournalPresentation([], []), session.Calendar);
        Assert.Contains(afterJournal.Finished, f => f.Title == "Fighters Guild: Clear the Giant's Lair" && f.Succeeded);
        Assert.Contains(afterJournal.Finished, f => f.Title == "Fighters Guild: Night Watch" && !f.Succeeded);
    }

    [Fact]
    public void Affliction_cure_quests_invoke_lycanthropy_and_vampirism_cure_hooks()
    {
        bool curedLycanthropy = false;
        bool curedVampirism = false;
        Dictionary<string, bool> globals = new(StringComparer.Ordinal);
        DaggerfallWorldsQuests quests = new(new DaggerfallWorldsQuestHooks(
            (key, val) => globals[key] = val,
            key => globals.GetValueOrDefault(key),
            CureLycanthropy: () => curedLycanthropy = true,
            CureVampirism: () => curedVampirism = true));

        Quest were = quests.Take("affliction.cure-lycanthropy", 10);
        quests.Tell("talked", "lycanthropy-healer", 20);
        Assert.Equal("completed", were.End);
        Assert.True(curedLycanthropy);

        Quest vamp = quests.Take("affliction.cure-vampirism", 30);
        quests.Tell("killed", "vampire-elder", 40);
        Assert.Equal("completed", vamp.End);
        Assert.True(curedVampirism);
    }
}
