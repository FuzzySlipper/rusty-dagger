using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Encounters;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallRestSessionTests
{
    [Fact]
    public void Exterior_rest_selects_location_and_wilderness_night_encounters_from_the_live_cell()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        DaggerfallSkyMedia sky = DaggerfallSkyMedia.Read(TestSessions.Data(DaggerfallSkyMediaTests.Fixture().Content));
        foreach (bool wilderness in new[] { false, true })
        {
            List<string> releases = [];
            DaggerfallSiteProfile exterior = ExteriorContentAt(source, source.ProfileKey.Site,
                wilderness ? "rest-wilderness" : "rest-location");
            ContentFake content = new(releases);
            PopulateContent(content, exterior);
            PopulateTerrainContent(content, exterior);
            SpatialFake spatial = SpatialFake.Create(releases);
            EngineContextFake engine = EngineContextFake.Create(content, spatial.Service,
                new AppearanceFake(releases), random: RandomMinimum.Create());
            using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults) {Sky = sky});
            if (wilderness)
                session.State.PlayerControl.MoveTo(new WorldPoint(DaggerfallExteriorCellResidency.CellSize + 1f, 1f, 1f).ToVector());

            DaggerfallExteriorCellId cell = session.Exterior.CurrentExteriorCell();
            int climate = definitions.Grids.ClimateAtWorldPixel(cell.X, cell.Y).Value;
            session.Update(new ProductUpdate(OuterUpdate(1), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]));

            Assert.Equal(DaggerfallRestInterruption.Encounter, session.RestPanel.View.Interruption);
            DaggerfallEncounterResolution[] selected = DaggerfallSavePayload.Read(session.CaptureSave()).Encounters.Pending;
            Assert.NotEmpty(selected);
            Assert.All(selected, value =>
            {
                Assert.Equal(wilderness ? DaggerfallEncounterContext.WildernessNight : DaggerfallEncounterContext.LocationNight,
                    value.Request.Context);
                Assert.Equal(climate, value.Request.Climate);
            });
        }
    }

    /// <summary>A refused duration reads as the ruleset's sentence, without the .NET parameter name or value.</summary>
    [Fact]
    public void An_overlong_loiter_is_refused_in_the_rulesets_words()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults));

        session.Update(new ProductUpdate(OuterUpdate(1), [Ui("{\"action\":\"rest\",\"mode\":\"loiter\",\"hours\":12}")]));

        Assert.Equal($"Loiter cannot exceed {DaggerfallRestPolicy.MaximumLoiterHours} hours.", session.RestPanel.View.Message);
        Assert.Equal(0, session.RestPanel.View.ElapsedSeconds);
    }

    [Fact]
    public void Rejection_text_drops_the_parameter_name_and_actual_value()
    {
        Assert.Equal("Too long.", DaggerfallRejectionText.For(new ArgumentOutOfRangeException("Hours", 12, "Too long.")));
        Assert.Equal("Choose a name.", DaggerfallRejectionText.For(new ArgumentException("Choose a name.", "name")));
        Assert.Equal("Choose a name.", DaggerfallRejectionText.For(new ArgumentException("Choose a name.")));
        Assert.Equal("Not here.", DaggerfallRejectionText.For(new InvalidOperationException("Not here.")));
    }

    [Fact]
    public void Selected_rest_encounter_interrupts_at_its_minute_and_restores_the_queued_choice()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(root);
        DaggerfallSiteProfile inputs = ExteriorContentAt(source, source.ProfileKey.Site, "rest-selected-encounter");
        DaggerfallSkyMedia sky = DaggerfallSkyMedia.Read(TestSessions.Data(DaggerfallSkyMediaTests.Fixture().Content));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        PopulateTerrainContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), random: RandomMinimum.Create());
        DaggerfallSavePayload saved;
        long elapsed;
        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults) {Sky = sky}))
        {
            DaggerfallCalendarSave before = DaggerfallSavePayload.Read(session.CaptureSave()).Calendar;
            session.Update(new ProductUpdate(OuterUpdate(1), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]));
            elapsed = session.RestPanel.View.ElapsedSeconds;
            Assert.InRange(elapsed, 1, 3599);
            Assert.Equal(DaggerfallRestInterruption.Encounter, session.RestPanel.View.Interruption);
            saved = DaggerfallSavePayload.Read(session.CaptureSave());
            Assert.Equal(CalendarSeconds(before) + elapsed, CalendarSeconds(saved.Calendar));
            DaggerfallEncounterResolution selected = Assert.Single(saved.Encounters.Pending);
            Assert.NotNull(selected.Choice.MobileId);
            Assert.Null(selected.SpawnedActorId);
            // The rest window closes on the encounter and its line is published once.
            Assert.Equal(DaggerfallPanel.Resume, session.LatestPanelRequest?.Panel);
            Assert.Equal("Your rest was interrupted by an encounter.", session.RestPanel.View.Message);

            // Without a floor the foe waits; the refusal explains the unseen approaching encounter.
            session.Update(new ProductUpdate(OuterUpdate(2), []));
            Assert.Null(Assert.Single(DaggerfallSavePayload.Read(session.CaptureSave()).Encounters.Pending).SpawnedActorId);
            session.Update(new ProductUpdate(OuterUpdate(3), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]));
            Assert.Equal("Something approaches. Move or turn to let the encounter arrive before resting.", session.RestPanel.View.Message);

            WorldPoint player = session.State.PlayerControl.Position!.Value;
            spatial.FloorHit = request => request.Direction.Y < -.99f
                ? new SpatialHit { Present = true, Kind = SpatialHitKind.StaticMesh, Normal = Vector3.UnitY, Distance = 0,
                    Point = request.Origin with { Y = player.Y } }
                : default;
            session.Update(new ProductUpdate(OuterUpdate(4), []));
            DaggerfallSavePayload afterPlace = DaggerfallSavePayload.Read(session.CaptureSave());
            Assert.Empty(afterPlace.Encounters.Pending);
            long spawned = Assert.Single(afterPlace.ActiveDynamicActors(inputs.ProfileKey),
                actor => actor.Definition == selected.ActorDefinition).EntityId;
            float distance = Vector3.Distance(session.State.Actors.All.Single(actor => actor.DurableId == spawned).Position.ToVector(),
                session.State.PlayerControl.Position!.Value.ToVector());
            Assert.InRange(distance, DaggerfallEncounterPolicy.MinimumSpawnDistance(selected.Request.Context) - .01f,
                DaggerfallEncounterPolicy.MaximumSpawnDistance);
            // As the donor's line-of-sight spawn, the foe starts just past the edge of the view, not behind
            // the player where a wall at their back would refuse every placement.
            Vector3 offset = session.State.Actors.All.Single(actor => actor.DurableId == spawned).Position.ToVector()
                - session.State.PlayerControl.Position!.Value.ToVector();
            Vector3 facing = WorldRpg.Kit.Actors.ActorHeading.Forward(session.State.PlayerControl.YawRadians);
            double degrees = Math.Acos(Vector3.Dot(Vector3.Normalize(offset with { Y = 0 }), Vector3.Normalize(facing with { Y = 0 }))) * 180d / Math.PI;
            double fieldOfView = DaggerfallTuning.Defaults.Camera.FieldOfViewYDegrees;
            Assert.InRange(degrees, fieldOfView - .1d, fieldOfView + 4.1d);
        }

        ContentFake resumedContent = new(releases);
        PopulateContent(resumedContent, inputs);
        PopulateTerrainContent(resumedContent, inputs);
        SpatialFake resumedSpatial = SpatialFake.Create(releases);
        EngineContextFake resumedEngine = EngineContextFake.Create(resumedContent, resumedSpatial.Service,
            new AppearanceFake(releases), random: RandomMaximum.Create());
        ResolvedCompositionIdentity identity = TestSessions.Resolve(FullContent(root),
            new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using DaggerfallSession restored = DaggerfallSession.Restore(resumedEngine.Context,
            new(definitions, inputs, DaggerfallTuning.Defaults, identity) {Sky = sky}, DaggerfallSavePayload.Encode(saved));
        DaggerfallSavePayload after = DaggerfallSavePayload.Read(restored.CaptureSave());
        Assert.Equal(saved.Calendar, after.Calendar);
        Assert.Equal(JsonSerializer.Serialize(saved.Encounters), JsonSerializer.Serialize(after.Encounters));
    }

    [Fact]
    public void A_quest_prompt_raised_during_rest_stops_the_rest_before_further_time_passes()
    {
        JsonArray root = TestPayload.QuestRecords();
        root.Add(JsonNode.Parse("""
            {"format":"worlds-quest.v1","name":"rest-prompt","displayName":"Rest prompt","sourceFile":"rest-prompt.txt",
            "ends":["completed"],"nothingEnd":"completed","parts":[],
            "limits":[{"name":"ask","counts":"hours","minimumSeconds":1800,"maximumSeconds":1800,"flag":0,"minRange":0,"maxRange":0,"usesTravelDuration":false,"isDestinationClock":false,"why":"Ask.","opens":["yes","no"],"actions":[{"kind":"prompt","targets":["yes","no"],"messageId":1010}]}],
            "waits":[
              {"name":"begin","atFirst":true,"on":[],"repeats":false,"retriggers":false,"when":[],"starts":["ask"],"actions":[]},
              {"name":"yes","atFirst":false,"on":["prompt-answered"],"repeats":false,"retriggers":false,"when":[{"kind":"fact-equals","factKey":"prompt:ask","factValue":"yes"}],"actions":[]},
              {"name":"no","atFirst":false,"on":["prompt-answered"],"repeats":false,"retriggers":false,"when":[{"kind":"fact-equals","factKey":"prompt:ask","factValue":"no"}],"actions":[]}
            ],
            "reminders":[],"globals":[],"messages":[{"id":1010,"lines":["Will you help?"]}]}
            """));
        DaggerfallDefinitions definitions = TestPayload.WithQuests(root);
        DaggerfallSiteProfile inputs = ReadInputs(TestData.RepositoryRoot);
        DaggerfallSkyMedia sky = DaggerfallSkyMedia.Read(TestSessions.Data(DaggerfallSkyMediaTests.Fixture().Content));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        PopulateTerrainContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), random: RandomMaximum.Create());
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults) { Sky = sky });
        session.State.PlayerControl.MoveTo(new WorldPoint(1000f, 1f, 1000f).ToVector());
        session.State.Quests.Start(new("rest-prompt", "rest-prompt.txt", "rest-prompt", DaggerfallQuestLifecycle.Active, null, [], []));
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Null(session.State.Quests.Messages.Pending);
        long before = CalendarSeconds(DaggerfallSavePayload.Read(session.CaptureSave()).Calendar);

        session.Update(new ProductUpdate(OuterUpdate(2), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":2}")]));

        Assert.NotNull(session.State.Quests.Messages.Pending);
        Assert.Equal(DaggerfallRestInterruption.Stopped, session.RestPanel.View.Interruption);
        Assert.Contains("pending quest message", session.RestPanel.View.Message);
        // The question holds developer movement as it holds the rest: nothing moves until it is answered.
        Vector3 waiting = session.State.PlayerControl.Position!.Value.ToVector();
        Assert.Equal("Answer the quest's question first.", session.Commands<IDeveloperPlacementCommands>().Teleport(waiting.X + 2, waiting.Y, waiting.Z, force: true).Message);
        Assert.Equal(waiting, session.State.PlayerControl.Position!.Value.ToVector());
        long pausedAt = CalendarSeconds(DaggerfallSavePayload.Read(session.CaptureSave()).Calendar);
        session.Update(new ProductUpdate(OuterUpdate(3), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":8}")]));
        Assert.Equal(pausedAt, CalendarSeconds(DaggerfallSavePayload.Read(session.CaptureSave()).Calendar));
        Assert.Contains("pending quest message", session.RestPanel.View.Message);
        long elapsed = CalendarSeconds(DaggerfallSavePayload.Read(session.CaptureSave()).Calendar) - before;
        Assert.InRange(elapsed, 29 * DaggerfallCalendar.SecondsPerMinute, 31 * DaggerfallCalendar.SecondsPerMinute);
    }

    [Fact]
    public void Rest_ui_action_advances_once_recovers_once_round_trips_and_refuses_town_camping()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        DaggerfallSkyMedia sky = DaggerfallSkyMedia.Read(TestSessions.Data(DaggerfallSkyMediaTests.Fixture().Content));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        PopulateTerrainContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), random: RandomMaximum.Create());

        DaggerfallSavePayload restedSave;
        int medicalBefore;
        double healthBefore;
        double fatigueBefore;
        double magickaBefore;
        DaggerfallCalendarSave calendarBefore;
        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults) {Sky = sky}))
        {
            DaggerfallCalendarSave initialCalendar = DaggerfallSavePayload.Read(session.CaptureSave()).Calendar;
            session.Update(new ProductUpdate(OuterUpdate(1), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]));
            Assert.Equal(0, session.RestPanel.View.ElapsedSeconds);
            Assert.Contains("Enemies are too close", session.RestPanel.View.Message, StringComparison.Ordinal);
            Assert.Equal(initialCalendar, DaggerfallSavePayload.Read(session.CaptureSave()).Calendar);

            // Exercise an eligible camp away from the dungeon's live enemy group.
            session.State.PlayerControl.MoveTo(new WorldPoint(1000f, 1f, 1000f).ToVector());
            Track health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value));
            Track fatigue = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Fatigue.Value));
            Track magicka = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value));
            health.SetCurrent(health.MaximumValue - 10d, clamp: true);
            fatigue.SetCurrent(fatigue.MaximumValue - 100d, clamp: true);
            magicka.SetCurrent(magicka.MaximumValue - 10d, clamp: true);
            healthBefore = health.Current;
            fatigueBefore = fatigue.Current;
            magickaBefore = magicka.Current;
            medicalBefore = session.State.Progression.SkillUses["medical"];
            calendarBefore = DaggerfallSavePayload.Read(session.CaptureSave()).Calendar;

            session.Update(new ProductUpdate(OuterUpdate(2), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]));

            DaggerfallRestView view = session.RestPanel.View;
            Assert.True(view.HasResult);
            Assert.Equal("Timed", view.Mode);
            Assert.Equal(DaggerfallCalendar.SecondsPerMinute * DaggerfallCalendar.MinutesPerHour, view.ElapsedSeconds);
            Assert.Equal(1, view.RecoveryHours);
            Assert.Equal(DaggerfallRestInterruption.None, view.Interruption);
            Assert.True(view.HealthRecovered > 0);
            Assert.True(view.FatigueRecovered > 0);
            Assert.True(view.SpellPointsRecovered > 0);
            Assert.Equal(healthBefore + view.HealthRecovered, health.Current);
            Assert.Equal(fatigueBefore + view.FatigueRecovered, fatigue.Current);
            Assert.Equal(magickaBefore + view.SpellPointsRecovered, magicka.Current);
            Assert.Equal(medicalBefore + 1, session.State.Progression.SkillUses["medical"]);

            restedSave = DaggerfallSavePayload.Read(session.CaptureSave());
            Assert.Equal(CalendarSeconds(calendarBefore) + DaggerfallCalendar.SecondsPerMinute * DaggerfallCalendar.MinutesPerHour,
                CalendarSeconds(restedSave.Calendar));
        }

        ContentFake resumedContent = new(releases);
        PopulateContent(resumedContent, inputs);
        PopulateTerrainContent(resumedContent, inputs);
        SpatialFake resumedSpatial = SpatialFake.Create(releases);
        EngineContextFake resumedEngine = EngineContextFake.Create(resumedContent, resumedSpatial.Service, new AppearanceFake(releases), random: RandomMaximum.Create());
        ResolvedCompositionIdentity identity = TestSessions.Resolve(FullContent(root), new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using (DaggerfallSession restored = DaggerfallSession.Restore(resumedEngine.Context,
            new(definitions, inputs, DaggerfallTuning.Defaults, identity) {Sky = sky}, DaggerfallSavePayload.Encode(restedSave)))
        {
            DaggerfallSavePayload restoredSave = DaggerfallSavePayload.Read(restored.CaptureSave());
            Assert.Equal(restedSave.Calendar, restoredSave.Calendar);
            Assert.Equal(JsonSerializer.Serialize(restedSave.SkillUses), JsonSerializer.Serialize(restoredSave.SkillUses));
            Assert.Equal(JsonSerializer.Serialize(restedSave.ActorLedger), JsonSerializer.Serialize(restoredSave.ActorLedger));
        }

        DaggerfallSiteRecord town = definitions.Locations.Records.First(record => record.Kind == DaggerfallSiteKind.TownCity);
        DaggerfallSiteProfile townInputs = ExteriorContentAt(inputs, town.Id, "town-exterior");
        ContentFake townContent = new(releases);
        PopulateContent(townContent, townInputs);
        PopulateTerrainContent(townContent, townInputs);
        SpatialFake townSpatial = SpatialFake.Create(releases);
        EngineContextFake townEngine = EngineContextFake.Create(townContent, townSpatial.Service, new AppearanceFake(releases), random: RandomMaximum.Create());
        using DaggerfallSession townSession = DaggerfallSession.StartNew(townEngine.Context, new(definitions, townInputs, DaggerfallTuning.Defaults) {Sky = sky});
        Track townHealth = townSession.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value));
        townHealth.SetCurrent(townHealth.MaximumValue - 10d, clamp: true);
        DaggerfallSavePayload townBefore = DaggerfallSavePayload.Read(townSession.CaptureSave());
        townSession.Update(new ProductUpdate(OuterUpdate(1), [Ui("{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]));
        DaggerfallSavePayload townAfter = DaggerfallSavePayload.Read(townSession.CaptureSave());

        Assert.Equal(0, townSession.RestPanel.View.ElapsedSeconds);
        Assert.Contains("Camping in a town", townSession.RestPanel.View.Message, StringComparison.Ordinal);
        Assert.Equal(townBefore.Calendar, townAfter.Calendar);
        Assert.Equal(JsonSerializer.Serialize(townBefore.SkillUses), JsonSerializer.Serialize(townAfter.SkillUses));
        Assert.Equal(JsonSerializer.Serialize(townBefore.ActorLedger), JsonSerializer.Serialize(townAfter.ActorLedger));

        // Loitering is not camping: as the donor's loiter, which never asks where the player is, it passes in town.
        townSession.Update(new ProductUpdate(OuterUpdate(2), [Ui("{\"action\":\"rest\",\"mode\":\"loiter\",\"hours\":1}")]));
        Assert.Equal(3600, townSession.RestPanel.View.ElapsedSeconds);
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(false, 0, true)]
    [InlineData(true, 864, true)]
    [InlineData(false, 864, false)]
    [InlineData(true, 12, false)]
    public void Ordinary_world_minutes_follow_source_window_and_location_eligibility(bool wilderness, int minute, bool expected)
    {
        using WorldEncounterFixture f = new(wilderness);
        f.Session.AdvanceElapsedTime(minute * 60);
        Assert.Empty(DaggerfallSavePayload.Read(f.Session.CaptureSave()).Encounters.Pending);
        f.Session.Update(new ProductUpdate(OuterUpdate(1) with { FixedDeltaSeconds = 5 }, []));
        DaggerfallEncounterResolution[] selected = DaggerfallSavePayload.Read(f.Session.CaptureSave()).Encounters.Pending;
        if (!expected) { Assert.Empty(selected); return; }
        DaggerfallEncounterResolution pending = Assert.Single(selected);
        Assert.Null(pending.SpawnedActorId); // No valid ground yet: selection survives placement failure.
        Assert.Equal(!wilderness ? DaggerfallEncounterContext.LocationNight
            : minute == 0 ? DaggerfallEncounterContext.WildernessNight : DaggerfallEncounterContext.WildernessDay,
            pending.Request.Context);
    }

    [Fact]
    public void Ordinary_wilderness_encounter_restores_pending_then_places_on_ground_at_source_distance_once()
    {
        using WorldEncounterFixture f = new(wilderness: true);
        f.Session.Update(new ProductUpdate(OuterUpdate(1) with { FixedDeltaSeconds = 5 }, []));
        DaggerfallSavePayload pending = DaggerfallSavePayload.Read(f.Session.CaptureSave());
        DaggerfallEncounterResolution queued = Assert.Single(pending.Encounters.Pending);
        Assert.Null(queued.SpawnedActorId);
        using DaggerfallSession restored = f.Restore(pending);
        Assert.Equal(JsonSerializer.Serialize(pending.Encounters),
            JsonSerializer.Serialize(DaggerfallSavePayload.Read(restored.CaptureSave()).Encounters));
        WorldPoint player = restored.State.PlayerControl.Position!.Value;
        f.Spatial.FloorHit = request => request.Direction.Y < -.99f
            ? new SpatialHit { Present = true, Kind = SpatialHitKind.StaticMesh, Normal = Vector3.UnitY,
                Point = request.Origin with { Y = player.Y } }
            : default;
        restored.Update(new ProductUpdate(OuterUpdate(2), []));
        DaggerfallSavePayload placed = DaggerfallSavePayload.Read(restored.CaptureSave());
        Assert.Empty(placed.Encounters.Pending);
        long actorId = Assert.Single(placed.ActiveDynamicActors(placed.Site.ActiveProfile!.Require()),
            actor => actor.Definition == queued.ActorDefinition).EntityId;
        Assert.True(restored.Sites.Projection.Appearance.HasActor(actorId));
        Assert.Contains(actorId, restored.EnemyBehavior.LastEvidence.Keys);
        Assert.False(restored.Exterior.ActiveLocationLoaded);
        Assert.InRange(Vector3.Distance(restored.State.PlayerControl.Position!.Value.ToVector(), restored.State.Actors.Get(actorId).Position.ToVector()), 10f, 20f);
        Assert.NotEmpty(f.Spatial.FloorProbes);
        Assert.NotEmpty(f.Spatial.OverlapRequests);
        using DaggerfallSession again = f.Restore(placed);
        Assert.True(again.Sites.Projection.Appearance.HasActor(actorId));
        again.Update(new ProductUpdate(OuterUpdate(3), []));
        DaggerfallSavePayload againSaved = DaggerfallSavePayload.Read(again.CaptureSave());
        Assert.Empty(againSaved.Encounters.Pending);
        Assert.Equal(actorId, Assert.Single(againSaved.ActiveDynamicActors(againSaved.Site.ActiveProfile!.Require())).EntityId);
        Assert.Single(again.State.Actors.All.Where(actor => actor.DurableId == actorId));
    }

    [Fact]
    public void Ordinary_dungeon_walk_does_not_admit_the_rest_only_dungeon_spawn()
    {
        using var f = new SanguineRoseSessionTests.Fixture();
        // Five seconds of walking, a second a step: a step navigates for at most a second, and since #11353 an idle
        // hovering flyer here navigates to hold its height on every step.
        for (int second = 0; second < 5; second++) f.Update(fixedDelta: 1);
        Assert.Empty(DaggerfallSavePayload.Read(f.Session.CaptureSave()).Encounters.Pending);
    }

    private sealed class WorldEncounterFixture : IDisposable
    {
        internal readonly DaggerfallSession Session;
        internal readonly SpatialFake Spatial;
        private readonly EngineContextFake _engine;
        private readonly DaggerfallSessionComposition _inputs;

        internal WorldEncounterFixture(bool wilderness)
        {
            DaggerfallSiteProfile source = ReadInputs(TestData.RepositoryRoot);
            DaggerfallSiteProfile exterior = ExteriorContentAt(source, source.ProfileKey.Site, "ordinary-encounter");
            List<string> releases = [];
            ContentFake content = new(releases);
            PopulateContent(content, exterior);
            PopulateTerrainContent(content, exterior);
            Spatial = SpatialFake.Create(releases);
            Spatial.KeepPosition = true;
            _engine = EngineContextFake.Create(content, Spatial.Service, new AppearanceFake(releases), random: RandomMinimum.Create());
            ResolvedCompositionIdentity identity = TestSessions.Resolve(FullContent(TestData.RepositoryRoot),
                new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
            _inputs = new(TestPayload.Definitions, exterior, DaggerfallTuning.Defaults, identity)
                { Sky = DaggerfallSkyMedia.Read(TestSessions.Data(DaggerfallSkyMediaTests.Fixture().Content)) };
            Session = DaggerfallSession.StartNew(_engine.Context, _inputs);
            if (wilderness)
                Session.State.PlayerControl.MoveTo(new WorldPoint(DaggerfallExteriorCellResidency.CellSize * (DaggerfallExteriorCellResidency.StreamingRadius + 1) + 1, Session.State.PlayerControl.Position!.Value.Y, 1).ToVector());
        }
        internal DaggerfallSession Restore(DaggerfallSavePayload save) =>
            DaggerfallSession.Restore(_engine.Context, _inputs, DaggerfallSavePayload.Encode(save));
        public void Dispose() => Session.Dispose();
    }

    private static DaggerfallSiteProfile ExteriorContentAt(DaggerfallSiteProfile source, DaggerfallSiteId site,
        string logicalId) => new(
        new ProjectFacts(new WorldPoint(1f, 1f, 1f), source.Project.Actors),
        source.Geometry,
        source.WorldAppearance,
        source.InitialLook,
        source.Materials,
        source.ActorSprites,
        source.MobileSprites,
        source.Audio,
        source.ClassicPresentation,
        site,
        [],
        DaggerfallWorldProfileKind.Exterior,
        logicalId,
        source.Portals,
        source.Anchors.Values.ToArray(),
        source.Lights,
        source.GroundContainerSprites,
        null,
        [],
        [],
        null,
        source.QuestMarkers,
        source.BillboardSprites,
        [],
        source.WaterVolumes,
        source.TerrainTextures,
        []);

    private static void PopulateTerrainContent(ContentFake content, DaggerfallSiteProfile profile)
    {
        foreach (NormalizedTerrainTexture texture in profile.TerrainTextures.Values)
            content.Add(texture.TexturePath, texture.TextureSha256);
    }

    private static long CalendarSeconds(DaggerfallCalendarSave save) =>
        new DaggerfallCalendar(save.Year, save.Month, save.Day, save.Hour, save.Minute, save.Second).ToAbsoluteSeconds();
}
