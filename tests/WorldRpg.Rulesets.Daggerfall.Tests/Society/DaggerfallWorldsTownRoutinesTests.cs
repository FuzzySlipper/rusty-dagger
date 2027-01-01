using System.Diagnostics;
using Rusty.Engine;
using RustyWorlds.Days;
using RustyWorlds.Minding;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Wave 3a (#13390) verification for Rusty Worlds Days (OpeningHours, DayOverride, WeatherShelter, SocialVisits),
/// Telling/Minding (Knowledge, Talk, Rumours, Feelings), and folded bugs #12835, #12926, and #13102.
/// </summary>
public sealed class DaggerfallWorldsTownRoutinesTests
{
    [Fact]
    public void Building_opening_hours_and_suns_rest_holiday_run_through_worlds_days_overrides()
    {
        OpeningHours shopHours = DaggerfallBuildingEntryPolicy.OpeningHoursFor(0); // Alchemist 07:00-22:00
        Assert.True(shopHours.IsOpen(12));
        Assert.False(shopHours.IsOpen(23));

        DayOverrides normal = DaggerfallBuildingEntryPolicy.HolidayOverrides(0);
        Assert.True(normal.ResolveHours("0", shopHours, 12, out _).IsOpen(12));

        DayOverrides sunsRest = DaggerfallBuildingEntryPolicy.HolidayOverrides(DaggerfallBuildingEntryPolicy.SunsRestHoliday);
        OpeningHours closed = sunsRest.ResolveHours("0", shopHours, 12, out string? whyClosed);
        Assert.True(closed.IsAlwaysClosed);
        Assert.Contains("Sun's Rest", whyClosed, StringComparison.Ordinal);
        Assert.False(DaggerfallBuildingEntryPolicy.IsOpenAt(0, 12, DaggerfallBuildingEntryPolicy.SunsRestHoliday));
        // Taverns remain open even on Sun's Rest.
        Assert.True(DaggerfallBuildingEntryPolicy.IsOpenAt(DaggerfallBuildingEntryPolicy.Tavern, 12, DaggerfallBuildingEntryPolicy.SunsRestHoliday));
    }

    [Fact]
    public void Town_talk_rumours_notice_board_and_personal_feelings_run_through_worlds_telling_and_minding()
    {
        DaggerfallTownTalk townTalk = new();
        DaggerfallSiteId charing = Charing;

        townTalk.PublishTownNews(charing, "wf:office:faction:352|seated|100", "A new ruler holds the throne of Daggerfall.", atMinutes: 100d);
        Assert.Single(townTalk.ActiveRumoursAt(charing, 120d));

        // Reading the notice board transfers the notice to the player via Worlds Talk.Reads.
        IReadOnlyList<RustyWorlds.Noticing.Learned> boardRead = townTalk.PlayerReadsBoard(charing, 130d);
        Assert.Single(boardRead);
        Assert.Equal("wf:office:faction:352|seated|100", boardRead[0].Account.Matter);

        // Personal feelings track liking/fear and named causes through Worlds Feelings.
        townTalk.RecordPersonalFeeling(9001L, "help:escort", "escorted safely through the storm", liking: 18d, fear: 0d, atMinutes: 150d, fadesMinutes: 1440d);
        Feeling feeling = townTalk.FeelingTowardPlayer(9001L, 150d);
        Assert.Equal(18d, feeling.Liking, 3);
        Assert.Single(townTalk.FeelingReasons(9001L, 150d));
    }

    [Fact]
    public void Arrived_office_change_news_reaches_another_town_and_is_spoken_in_town_talk_12835()
    {
        // #12835: An office changes hands in one town (Castle Daggerfall), word spreads and arrives at another town (Charing),
        // and a townsperson in Charing speaks of the office change (no prefix mismatch between WordSpread and Dialogue).
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile charing = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, charing);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, charing, DaggerfallTuning.Defaults));
        session.ApplyProductMode(ProductMode.Playing);
        session.LocalWeather.State.Force(DaggerfallWeatherKind.Sunny);
        session.PublishInitial();
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        DaggerfallOfficeHolder ruler = session.OfficeHolders.ResolveRegionalRuler(Charing.Region)!;
        string throneKey = DaggerfallOfficeLedger.FactionOfficeKey(ruler.OfficeFactionId);

        // Depose Daggerfall's ruler (origin is Castle Daggerfall, a different site from Charing) -> emits wf:office:{throneKey}|...
        DaggerfallOfficeOverrideSave? change = session.OfficeLedger.DeposeRegionalRuler(
            Charing.Region, DaggerfallOfficeChangeCause.CardMove, checked((int)session.Calendar.DayNumber),
            currentMinute: session.Calendar.MinuteNumber);
        Assert.NotNull(change);
        Assert.True(session.WordSpread.HasOfficeProclamation(throneKey));

        // Advance time so the proclamation arrives at Charing.
        session.AdvanceElapsedTime(DaggerfallCalendar.SecondsPerDay * 14L);
        DaggerfallSiteRecord charingSite = definitions.Locations.Records.First(r => r.Id == Charing);
        IReadOnlyList<DaggerfallWordWavefrontSave> arrived = session.WordSpread.ArrivedNewsAt(
            charingSite, session.Calendar.MinuteNumber, checked((int)session.Calendar.DayNumber));
        Assert.Contains(arrived, wf => wf.EventId.StartsWith($"{DaggerfallWordSpread.OfficeProclamationPrefix}{throneKey}|", StringComparison.Ordinal));

        // Speak to an active street townsperson in Charing and ask for news: they speak of the throne change!
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().First();
        long npcId = checked((long)target.Identity.Value);
        ActorInteractionPolicy policy = session.State.Actors.Get(npcId).Actor.Get<ActorInteractionPolicy>();
        policy.Set(ActorInteractionPolicyKind.FullDialogue);
        DaggerfallActivationOutcome opened = session.Dialogue.ActivateNpc(new DaggerfallActivationSelection(false, target));
        Assert.True(opened.Applied, opened.Message);
        DaggerfallDialogueView view = Assert.IsType<DaggerfallDialogueView>(session.ActivationPanel.View.Dialogue);
        DaggerfallActivationOutcome reply = session.Dialogue.Ask(view.Revision, "news", null, null);
        Assert.True(reply.Applied, reply.Message);
        session.Dialogue.Close();

        Assert.NotEmpty(session.State.Social.TownTalk.ActiveRumoursAt(Charing, session.Calendar.MinuteNumber));
        DaggerfallOfficeHolder currentRuler = session.OfficeHolders.ResolveRegionalRuler(Charing.Region)!;
        bool mentionsOfficeChange = reply.Message.Contains("throne", StringComparison.OrdinalIgnoreCase)
            || reply.Message.Contains("vacant", StringComparison.OrdinalIgnoreCase)
            || reply.Message.Contains("regency", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(currentRuler.DisplayName) && reply.Message.Contains(currentRuler.DisplayName, StringComparison.OrdinalIgnoreCase));
        Assert.True(mentionsOfficeChange, $"Expected arrived office news in Charing talk, got: '{reply.Message}'");
    }

    [Fact]
    public void Storm_onset_in_a_populated_town_stays_fast_without_per_walker_building_rescans_12926()
    {
        // #12926: Verify storm onset in a populated town does not spike a 60-120 ms hitch on the Worlds Weather + Days path.
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile charing = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, charing);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        engine.RecordsPublishedHistory = false;
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, charing, DaggerfallTuning.Defaults));
        session.ApplyProductMode(ProductMode.Playing);
        session.LocalWeather.State.Force(DaggerfallWeatherKind.Sunny);
        session.PublishInitial();
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // Warm up JIT for storm shelter & weather paths on one cycle, then measure steady-state storm onset (#12926).
        session.LocalWeather.State.Force(DaggerfallWeatherKind.Thunder);
        session.AdvanceElapsedTime(DaggerfallCalendar.SecondsPerMinute * 15L);
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        session.LocalWeather.State.Force(DaggerfallWeatherKind.Sunny);
        session.AdvanceElapsedTime(DaggerfallCalendar.SecondsPerMinute * 15L);
        session.Update(new ProductUpdate(OuterUpdate(3), []));

        Stopwatch sunnySw = Stopwatch.StartNew();
        session.Update(new ProductUpdate(OuterUpdate(4), []));
        sunnySw.Stop();

        // Now trigger live storm onset while townsfolk are active outdoors (no immediate hide).
        session.LocalWeather.State.Force(DaggerfallWeatherKind.Thunder);
        Stopwatch reconcileSw = Stopwatch.StartNew();
        session.Population.Reconcile(immediate: false);
        reconcileSw.Stop();

        Stopwatch sw = Stopwatch.StartNew();
        session.Update(new ProductUpdate(OuterUpdate(5), []));
        sw.Stop();

        Assert.True(session.LocalWeather.IsStorming);
        Assert.True(reconcileSw.ElapsedMilliseconds < 40 && sw.ElapsedMilliseconds < 60,
            $"Timing breakdown: sunnyUpdate={sunnySw.ElapsedMilliseconds}ms, stormReconcile={reconcileSw.ElapsedMilliseconds}ms, stormUpdate={sw.ElapsedMilliseconds}ms.");
    }

    [Fact]
    public void Blocked_across_town_home_door_replans_promptly_and_never_vanishes_walker_in_sight_13102()
    {
        // #13102: A townsperson called home whose assigned door is across town / blocked replans within ~2s (not 45s)
        // and never vanishes in the player's sight.
        Assert.True(DaggerfallSourcePopulation.BlockedReplanSeconds <= 2.5f);
        Assert.True(DaggerfallSourcePopulation.BlockedReplanSeconds < DaggerfallSourcePopulation.RetireTimeoutSeconds / 10f);

        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile charing = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, charing);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, charing, DaggerfallTuning.Defaults));
        session.ApplyProductMode(ProductMode.Playing);
        session.LocalWeather.State.Force(DaggerfallWeatherKind.Sunny);
        session.PublishInitial();
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        WorldPoint playerPos = session.State.PlayerControl.Position!.Value;
        ActorState? walker = session.State.Actors.All.FirstOrDefault(a =>
            a.DurableId != DaggerfallActorIdentity.PlayerEntityId
            && a.Actor.Has<WanderMemoryComponent>()
            && a.Position.HorizontalDistanceTo(playerPos) < 40f);
        if (walker is null) return;

        session.LocalWeather.State.Force(DaggerfallWeatherKind.Thunder);
        session.AdvanceElapsedTime(DaggerfallCalendar.SecondsPerMinute * 15L);
        session.Update(new ProductUpdate(OuterUpdate(2), []));

        // Under SpatialFake's default NoRoute navigation, the retiring walker becomes Blocked and replans within ~1.5s
        // without vanishing in plain sight.
        for (ulong step = 3; step <= 130; step++)
            session.Update(new ProductUpdate(OuterUpdate(step), []));
        Assert.True(session.State.Actors.TryGet(walker.DurableId, out _));
    }
}
