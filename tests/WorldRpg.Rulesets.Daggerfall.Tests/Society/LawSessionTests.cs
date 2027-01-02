using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Crime;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class LawSessionTests
{
    [Fact]
    public void Interior_report_spawns_real_watch_at_entrance_and_guard_death_keeps_the_case()
    {
        using var f = new Fixture(); var s = f.Session;
        f.Spatial.FloorHit = request => request.Direction.Y < 0 ? default(SpatialHit) with
        { Present = true, Point = new(request.Origin.X, 0, request.Origin.Z), Normal = Vector3.UnitY, Converged = true } : default;
        f.Charge(); f.Step();
        var response = Assert.Single(s.State.Crime.LegalResponses);
        Assert.InRange(response.Guards.Length, 2, 5);
        Assert.All(response.Guards, id => Assert.Equal(146, s.DefinitionsByActor[id].MobileId));
        Assert.NotEmpty(f.Spatial.OverlapRequests);
        Assert.All(f.Spatial.FloorProbes.Where(probe => probe.Direction.Y == 0), probe => Assert.InRange(probe.MaxDistance, 0, 3));
        Assert.Equal("arrest", s.Law.View!.Phase);
        Assert.Single(f.InitialEngine.EmittedAudio, request => request.SignalId.Contains("guard-halt"));
        f.Choose("resist");
        foreach (long id in response.Guards) s.State.Actors.Get(id).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0);
        f.Step();
        Assert.Equal(DaggerfallLegalPhase.Escaped, s.State.Crime.LegalResponses.Single().Phase);
        Assert.Single(s.State.Crime.PendingCharges(response.Region));
        using var restored = f.Restore(s.CaptureSave());
        Assert.Equal(response.Guards, restored.State.Crime.LegalResponses.Single().Guards);
    }

    [Fact]
    public void Witnessed_charge_opens_real_guard_arrest_resistance_releases_world_and_site_return_rearrests_same_guards()
    {
        using var f = new Fixture(); var s = f.Session;
        long guard = f.Guard(); f.Charge(); f.Step();
        Assert.Equal("arrest", s.Law.View!.Phase);
        string old = s.Law.View.Revision;
        Assert.Equal(ProductMode.Modal, s.PendingModeRequest);
        long pausedAt = Seconds(s);
        f.Step();
        Assert.Equal(pausedAt, Seconds(s)); // The session holds immediately, before the host acknowledges the modal mode.
        f.Choose("resist");
        Assert.Null(s.Law.View); Assert.Null(s.PendingModeRequest);
        s.ChooseLegal(old, "yield"); Assert.Null(s.Law.View);
        Assert.True(s.TryTransitionTo(f.Other.ProfileKey));
        Assert.Equal(DaggerfallLegalPhase.Escaped, s.State.Crime.LegalResponses.Single().Phase);
        Assert.True(s.TryTransitionTo(f.Inputs.ProfileKey));
        Assert.True(s.State.Actors.TryGet(guard, out _));
        f.Step();
        Assert.Equal("arrest", s.Law.View!.Phase);
        Assert.Contains(guard, s.State.Crime.LegalResponses.Single().Guards);
        s.ChooseLegal(old, "yield");
        Assert.Equal("arrest", s.Law.View!.Phase); // A choice from the first arrest cannot surrender at the later one.
        Assert.Single(s.State.Crime.Incidents);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Immediate_touch_spell_uses_actual_damage_and_crime_identities_and_repeat_delivery_is_deduplicated(bool lethal)
    {
        using var f = new Fixture(); var s = f.Session;
        long target = f.Civilian(); f.Guard();
        var health = s.State.Actors.Get(target).Stats.GetTrack(TrackId.Parse("health"));
        health.Maximum.BaseValue = 1000; health.SetCurrent(lethal ? 1 : 1000);
        var mana = s.State.Actors.Player.Stats.GetTrack(TrackId.Parse("magicka")); mana.Maximum.BaseValue = 10000; mana.SetCurrent(10000);
        s.State.Character.LearnSpell("custom-spell.1");
        Assert.Equal(DaggerfallCastOutcome.Ready, s.SpellRelease.ReadyPlayerSpell("custom-spell.1").Outcome);
        s.Touches(target);
        var result = s.SpellRelease.ReleaseReadySpell(1, Vector3.UnitZ, harmsCivilians: true);
        Assert.Equal(DaggerfallCastOutcome.DeliveryCompleted, result.Outcome);
        Assert.True(health.Current < (lethal ? 1 : 1000));
        var incident = Assert.Single(s.State.Crime.Incidents);
        Assert.Equal(target, incident.AffectedActorOrOwnerId);
        Assert.Equal(lethal ? DaggerfallCrimeKind.Murder : DaggerfallCrimeKind.Assault, incident.Crime);
        Assert.Equal(DaggerfallCrimeWitnessQuery.CompletedWithWitnesses, incident.Witnesses.Query);
        Assert.Equal(DaggerfallCastOutcome.AlreadyDelivered, s.Casting.Deliver(result.Bundle!, [target]).Outcome);
        Assert.Single(s.State.Crime.Incidents);
        using var restored = f.Restore(s.CaptureSave()); Assert.Single(restored.State.Crime.PendingCharges(incident.Region));
    }

    [Fact]
    public void Court_plea_save_judgment_and_prison_apply_fine_once_and_shared_days_then_release_controls()
    {
        using var f = new Fixture(); var s = f.Session; f.Guard(); f.Charge(); f.Step();
        f.Choose("yield"); Assert.Equal("court", s.Law.View!.Phase);
        var current = s.State.Crime.LegalResponses.Single();
        // Exercise the actual court response and settlement with a fixed already-accused penalty.
        s.State.Crime.SetResponse(current with { Penalty = new(40, 4, false) });
        ulong gold = s.State.Currency.Read().Gold;
        f.Choose("guilty"); Assert.Equal("sentence", s.Law.View!.Phase);
        var save = s.CaptureSave();
        using var restored = f.Restore(save);
        long before = Seconds(restored);
        var sentence = restored.State.Crime.LegalResponses.Single().Sentence!;
        string revision = restored.Law.View!.Revision;
        restored.ChooseLegal(revision, "accept");
        Assert.Equal(gold - (ulong)sentence.Fine, restored.State.Currency.Read().Gold);
        Assert.Equal("prison", restored.Law.View!.Phase);
        restored.ChooseLegal(revision, "accept");
        Assert.Equal(gold - (ulong)sentence.Fine, restored.State.Currency.Read().Gold);
        using var prisoner = f.Restore(restored.CaptureSave());
        prisoner.ChooseLegal(prisoner.Law.View!.Revision, "continue");
        Assert.Null(prisoner.Law.View);
        Assert.Empty(prisoner.State.Crime.PendingCharges(current.Region));
        Assert.Equal(DaggerfallCourtOutcome.Convicted, prisoner.State.Crime.Incidents.Single().Disposition!.Outcome);
        long after = Seconds(prisoner);
        Assert.Equal(sentence.PrisonDays * 86400L + 14400, after - before);
        Assert.Null(prisoner.PendingModeRequest);
    }

    [Fact]
    public void The_game_does_not_save_itself_under_arrest_in_court_at_the_sentence_or_in_prison_and_does_once_after()
    {
        using var f = new Fixture(); var s = f.Session; f.Step(); f.Guard(); f.Charge(); s.MakeDue();
        void Waits(string phase)
        {
            Assert.Equal(phase, s.Law.View!.Phase);
            s.AssertWaits("under arrest, in court or in prison");
            Assert.Null(s.TakeQuittingSave());
        }
        f.Step(); Waits("arrest");
        f.Choose("yield"); Waits("court");
        s.State.Crime.SetResponse(s.State.Crime.LegalResponses.Single() with { Penalty = new(40, 4, false) });
        f.Choose("guilty"); Waits("sentence");
        f.Choose("accept"); Waits("prison");
        s.ChooseLegal(s.Law.View!.Revision, "continue");
        Assert.Null(s.Law.View);
        // Whoever else is about sees the player in this fixture, and going for them is a bad moment of its own.
        foreach (ActorState actor in s.State.Actors.All.Where(actor => actor.DurableId != DaggerfallActorIdentity.PlayerEntityId).ToArray())
            actor.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0);
        s.AssertMadeOnce(f.Step);
    }

    [Theory]
    [InlineData("etiquette")] [InlineData("streetwise")]
    public void Accepted_trial_records_one_skill_use_and_cannot_replay_after_reload(string skill)
    {
        using var f = new Fixture(); var s = f.Session; f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        int before = s.State.Progression.SkillUses.GetValueOrDefault(skill);
        string revision = s.Law.View!.Revision;
        f.Choose(skill);
        Assert.Equal(before + 1, s.State.Progression.SkillUses[skill]);
        s.ChooseLegal(revision, skill);
        using var restored = f.Restore(s.CaptureSave()); restored.ChooseLegal(revision, skill);
        Assert.Equal(before + 1, restored.State.Progression.SkillUses[skill]);
    }

    [Fact]
    public void Court_release_falls_back_to_start_anchor_and_preserves_case_and_guards_when_relocation_fails()
    {
        // (1) Non-exterior profile without Project.PlayerPosition falls back to its "start" anchor.
        DaggerfallSiteProfile source = ReadInputs(TestData.RepositoryRoot);
        DaggerfallSiteProfile anchorOnlyRoom = new(
            new ProjectFacts(null, new Dictionary<long, AuthoredActor>()),
            source.Geometry, source.WorldAppearance, source.InitialLook, source.Materials,
            new Dictionary<long, NormalizedActorSprite>(), source.MobileSprites, source.Audio,
            source.ClassicPresentation, source.Site!.Value,
            profileKind: DaggerfallWorldProfileKind.Interior,
            logicalProfileId: "law-anchor-only",
            anchors: [new DaggerfallSiteAnchor("start", new(4.5f, 2.0f, -3.5f), 0.25f, 0f)]);
        DaggerfallSiteProfile noArrivalRoom = new(
            new ProjectFacts(null, new Dictionary<long, AuthoredActor>()),
            source.Geometry, source.WorldAppearance, source.InitialLook, source.Materials,
            new Dictionary<long, NormalizedActorSprite>(), source.MobileSprites, source.Audio,
            source.ClassicPresentation, source.Site.Value,
            profileKind: DaggerfallWorldProfileKind.Interior,
            logicalProfileId: "law-no-arrival",
            anchors: []);

        // Verify start-anchor fallback succeeds when serving a sentence releasing into anchorOnlyRoom.
        {
            using var f = new Fixture(extraProfiles: [anchorOnlyRoom, noArrivalRoom]);
            var s = f.Session;
            f.Guard(); f.Charge(); f.Step();
            f.Choose("yield");
            var current = s.State.Crime.LegalResponses.Single();
            s.State.Crime.SetResponse(current with
            {
                Profile = DaggerfallWorldProfileKeySave.Capture(anchorOnlyRoom.ProfileKey),
                Penalty = new(0, 0, false),
            });
            f.Choose("guilty");
            f.Choose("accept");
            Assert.True(s.Law.View is null, $"Expected court release to close case, outcome: '{s.Presentation.LastOutcome}'");
            Assert.Equal(anchorOnlyRoom.ProfileKey, s.Sites.ActiveProfile);
            Assert.Equal(new WorldPoint(4.5f, 2.0f, -3.5f), s.State.PlayerControl.Position);
        }

        // Verify a failed release relocation (missing arrival point OR thrown Spatial error) leaves case & guards intact.
        foreach (bool throwOnReplace in new[] { false, true })
        {
            using var f = new Fixture(extraProfiles: [anchorOnlyRoom, noArrivalRoom]);
            var s = f.Session;
            long guardId = f.Guard();
            f.Charge(); f.Step();
            f.Choose("yield");
            var current = s.State.Crime.LegalResponses.Single();
            s.State.Crime.SetResponse(current with { Penalty = new(0, 2, false) });
            f.Choose("guilty");
            f.Choose("accept");
            Assert.Equal("prison", s.Law.View!.Phase);
            var imprisoned = s.State.Crime.LegalResponses.Single();
            s.State.Crime.SetResponse(imprisoned with
            {
                Profile = DaggerfallWorldProfileKeySave.Capture(throwOnReplace ? anchorOnlyRoom.ProfileKey : noArrivalRoom.ProfileKey),
            });
            if (throwOnReplace) f.Spatial.RejectContentReplacement = true;

            f.Choose("continue");

            // Case stays open in prison, charge remains pending, guard is not retired, and outcome reports the refusal.
            Assert.NotNull(s.Law.View);
            Assert.Equal("prison", s.Law.View!.Phase);
            Assert.Single(s.State.Crime.PendingCharges(current.Region));
            Assert.True(s.State.Actors.TryGet(guardId, out _));
            Assert.Contains("court release destination", s.Presentation.LastOutcome, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Street_arrest_after_map_travel_releases_in_destination_town_while_indoor_arrest_releases_outside_building()
    {
        DaggerfallSiteProfile townA = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        DaggerfallSiteRecord siteB = TestPayload.Definitions.Locations.Records.First(record =>
            record.Region == Charing.Region && record.Id != Charing
            && record.Kind is DaggerfallSiteKind.TownCity or DaggerfallSiteKind.TownHamlet or DaggerfallSiteKind.TownVillage
            && record.Exterior is { Buildings.Count: > 0 });
        DaggerfallSiteProfile townB = Assembled(DaggerfallWorldProfileIds.Exterior(siteB.Id));
        var buildingB = siteB.Exterior!.Buildings.Values.First(building => building.Source.BuildingType is >= 0 and <= 14);
        DaggerfallSiteProfile indoorB = Assembled(DaggerfallWorldProfileIds.Interior(siteB.Id, new(buildingB.Id.BlockX, buildingB.Id.BlockY, buildingB.Id.Index)));

        List<string> releases = [];
        ContentFake content = new(releases);
        foreach (var profile in new[] { townA, townB, indoorB })
        {
            PopulateContent(content, profile);
            foreach (var tex in profile.TerrainTextures.Values) content.Add(tex.TexturePath, tex.TextureSha256);
        }
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        var perception = PerceptionFake.Create();
        perception.Responder = request => Receipt(request.Observers.ToArray().SelectMany(observer => request.Targets.ToArray()
            .Select(target => new PerceptionPair(observer.Entity, target.Entity, 1, 1, PerceptionPairKind.Visible, 1))).ToArray());
        var engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service, random: LawRandom.Create(false));
        var tuning = DaggerfallTuning.Defaults with { Law = new(0, 0, 2, 5, 12.8f, 51.2f, 3.2) };
        var composition = new DaggerfallSessionComposition(TestPayload.Definitions, townA, tuning) { Profiles = new([townA, townB, indoorB]) };

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, composition);
        session.ApplyProductMode(ProductMode.Playing);
        ulong step = 1;
        void Step() => session.Update(new ProductUpdate(OuterUpdate(step++), []));
        void Choose(string key) => session.Update(new ProductUpdate(OuterUpdate(step++), [Ui(JsonSerializer.Serialize(new { action = "legal-choice", revision = session.Law.View!.Revision, key }))]));
        void CommitAndServe(string opId)
        {
            long guard = session.SpawnActor(TestPayload.Definitions.Actors.Values.Single(v => v.MobileId == 146).Id.Value,
                new(session.State.PlayerControl.Position!.Value, 0));
            session.State.Crime.RecordIncident(new(opId, DaggerfallCrimeKind.Theft, DaggerfallCrimeStage.Completed, 1, HoldActor(1),
                session.Site.Region!.Value, 0, DaggerfallCrimeTargetKind.Other,
                new(DaggerfallCrimeWitnessQuery.CompletedWithWitnesses, [guard]), DaggerfallCrimeGuildCredit.None));
            Step();
            Choose("yield");
            var response = session.State.Crime.LegalResponses.Single();
            session.State.Crime.SetResponse(response with { Penalty = new(0, 0, false) });
            Choose("guilty");
            Choose("accept");
            Assert.Null(session.Law.View);
        }

        // Travel from town A to town B via exterior relocation (same crossing path as expedition map travel).
        DaggerfallSiteAnchor landingB = session.MapPosition.Landing(townB, null, "test-map-travel");
        Assert.True(session.Sites.TryRelocatePlayer(townB.ProfileKey, landingB));
        Assert.Equal(townB.ProfileKey, session.Sites.ActiveProfile);
        Assert.Null(session.Sites.ReturnProfile);

        // Street arrest in town B must release in town B, never back in town A.
        CommitAndServe("street-b");
        Assert.Equal(townB.ProfileKey, session.Sites.ActiveProfile);

        // Enter a building in town B -> ReturnProfile is town B -> indoor arrest releases outside in town B.
        Assert.True(session.TryTransitionTo(indoorB.ProfileKey));
        Assert.Equal(indoorB.ProfileKey, session.Sites.ActiveProfile);
        Assert.Equal(townB.ProfileKey, session.Sites.ReturnProfile);
        CommitAndServe("indoor-b");
        Assert.Equal(townB.ProfileKey, session.Sites.ActiveProfile);
    }

    [Fact]
    public void Unwitnessed_incident_has_no_response_or_reputation_penalty()
    {
        using var f = new Fixture(); int region = f.Session.Site.Region!.Value;
        int before = f.Session.State.Social.RegionalReputation(region);
        f.Charge(witnessed: false);
        f.Step(); Assert.Null(f.Session.Law.View); Assert.Empty(f.Session.State.Crime.LegalResponses);
        Assert.Equal(before, f.Session.State.Social.RegionalReputation(region));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void One_spell_bundle_deduplicates_assault_but_preserves_a_later_lethal_effect(bool lethal)
    {
        using var f = new Fixture(multipleEffects: true); var s = f.Session;
        long target = f.Civilian(); f.Guard();
        var health = s.State.Actors.Get(target).Stats.GetTrack(TrackId.Parse("health")); health.Maximum.BaseValue = 1000; health.SetCurrent(lethal ? 15 : 1000);
        var mana = s.State.Actors.Player.Stats.GetTrack(TrackId.Parse("magicka")); mana.Maximum.BaseValue = 10000; mana.SetCurrent(10000);
        s.State.Character.LearnSpell("custom-spell.1");
        Assert.Equal(DaggerfallCastOutcome.Ready, s.SpellRelease.ReadyPlayerSpell("custom-spell.1").Outcome);
        s.Touches(target);
        Assert.Equal(DaggerfallCastOutcome.DeliveryCompleted, s.SpellRelease.ReleaseReadySpell(1, Vector3.UnitZ, harmsCivilians: true).Outcome);
        Assert.True(health.Current <= 980);
        Assert.Equal(lethal ? 2 : 1, s.State.Crime.Incidents.Count);
        Assert.Single(s.State.Crime.Incidents, incident => incident.Crime == DaggerfallCrimeKind.Assault);
        if (lethal) Assert.Single(s.State.Crime.Incidents, incident => incident.Crime == DaggerfallCrimeKind.Murder);
    }

    [Fact]
    public void Wandering_guard_promotes_in_place_and_preserves_identity_after_site_return()
    {
        using var f = new Fixture(); var s = f.Session;
        long guard = f.Civilian("guard");
        string? nameBefore = s.State.Npcs.Require(guard).DisplayName;
        f.Charge(); f.Step();
        long watch = Assert.Single(s.State.Crime.LegalResponses.Single().Guards);
        Assert.Equal(guard, watch);
        Assert.True(s.State.Actors.TryGet(guard, out ActorState? liveGuard));
        Assert.Equal(DaggerfallNpcPresence.Active, s.State.Npcs.Require(guard).Presence);
        Assert.Equal(nameBefore, s.State.Npcs.Require(guard).DisplayName);
        Assert.Equal(146, s.DefinitionsByActor[watch].MobileId);
        Assert.True(liveGuard!.Actor.Get<ActorHarmPolicy>().IsCombatant);
        Assert.Equal(ActorVisualKind.DirectionalMobile, liveGuard.Actor.Get<ActorRenderComponent>().Spec.Kind);
        Assert.Equal(146, liveGuard.Actor.Get<ActorRenderComponent>().Spec.MobileId);
        Assert.True(liveGuard.Actor.Get<Modules.Behavior.DaggerfallEnemyPerceptionMemory>().ForcedHostile);
        f.Choose("resist");
        Assert.True(s.TryTransitionTo(f.Other.ProfileKey));
        Assert.True(s.TryTransitionTo(f.Inputs.ProfileKey)); f.Step();
        Assert.Equal(guard, Assert.Single(s.State.Crime.LegalResponses.Single().Guards));
        using var restored = f.Restore(s.CaptureSave());
        Assert.True(restored.State.Actors.TryGet(guard, out ActorState? restoredGuard));
        Assert.Equal(nameBefore, restored.State.Npcs.Require(guard).DisplayName);
        Assert.Equal(146, restored.DefinitionsByActor[guard].MobileId);
        Assert.True(restoredGuard!.Actor.Get<ActorHarmPolicy>().IsCombatant);
        Assert.Equal(ActorVisualKind.DirectionalMobile, restoredGuard.Actor.Get<ActorRenderComponent>().Spec.Kind);
    }

    [Fact]
    public void Surrender_from_an_interior_enters_the_admitted_exterior_before_court_and_restores_there()
    {
        using var f = new Fixture(exteriorCourt: true); var s = f.Session;
        f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        Assert.Equal("court", s.Law.View!.Phase);
        var saved = DaggerfallSavePayload.Read(s.CaptureSave());
        Assert.Equal(f.Outside!.ProfileKey, saved.Site.ActiveProfile!.Require());
        using var restored = f.Restore(s.CaptureSave());
        Assert.Equal("court", restored.Law.View!.Phase);
        Assert.Equal(f.Outside.ProfileKey, DaggerfallSavePayload.Read(restored.CaptureSave()).Site.ActiveProfile!.Require());
    }

    [Fact]
    public void Banishment_preserves_penalized_reputation_and_resolves_the_charge()
    {
        using var f = new Fixture(); var s = f.Session; f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        var response = s.State.Crime.LegalResponses.Single();
        s.State.Crime.SetResponse(response with {Penalty = new(100, 2, true)});
        int reputation = s.State.Social.RegionalReputation(response.Region);
        f.Choose("guilty"); f.Choose("accept");
        Assert.Contains(response.Region, s.State.Crime.BanishedRegions);
        Assert.Equal(reputation, s.State.Social.RegionalReputation(response.Region));
        Assert.Equal(DaggerfallCourtOutcome.Banished, s.State.Crime.Incidents.Single().Disposition!.Outcome);
    }

    [Fact]
    public void Court_accuses_every_pending_charge_and_rejects_missing_saved_guard()
    {
        using var f = new Fixture(); var s = f.Session; f.Guard(); f.Charge(); f.Charge(operation: "second", crime: DaggerfallCrimeKind.Murder); f.Step();
        var saved = DaggerfallSavePayload.Read(s.CaptureSave());
        var broken = saved with {Crime = saved.Crime with {LegalResponses = [saved.Crime.LegalResponses.Single() with {Guards = [999999]}]}};
        Assert.Throws<ArgumentException>(() => f.Restore(DaggerfallSavePayload.Encode(broken)));
        int region = s.Site.Region!.Value, reputation = s.State.Social.RegionalReputation(region);
        var parts = s.State.Crime.PendingCharges(region).Select(charge => DaggerfallCourtPolicy.Accuse(charge.Crime, reputation, ulong.MaxValue, (_, max) => max)).ToArray();
        var expected = DaggerfallCourtPolicy.FitAvailableGold(new(DaggerfallCourtOutcome.Convicted, parts.Sum(part => part.Fine), parts.Sum(part => part.PrisonDays)), s.State.Currency.Read().Gold);
        f.Choose("yield");
        Assert.Equal(2, s.Law.View!.Charges.Length);
        Assert.Equal(expected.Fine, s.State.Crime.LegalResponses.Single().Penalty!.Fine);
        Assert.Equal(expected.PrisonDays, s.State.Crime.LegalResponses.Single().Penalty!.PrisonDays);
    }

    [Fact]
    public void New_offense_after_accusation_survives_release_for_its_own_sentence()
    {
        using var f = new Fixture(); var s = f.Session; f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        var response = s.State.Crime.LegalResponses.Single();
        s.State.Crime.SetResponse(response with {Penalty = new(0, 2, false)});
        f.Choose("guilty"); f.Choose("accept");
        f.Charge(operation: "late-offense");
        int reputation = s.State.Social.RegionalReputation(response.Region);
        Assert.Equal(new[] {"charge"}, s.State.Crime.LegalResponses.Single().Charges);
        f.Choose("continue");
        Assert.NotNull(s.State.Crime.Incidents.Single(charge => charge.OperationId == "charge").Disposition);
        Assert.Null(s.State.Crime.Incidents.Single(charge => charge.OperationId == "late-offense").Disposition);
        Assert.Equal(new[] {"late-offense"}, s.State.Crime.LegalResponses.Single().Charges);
        Assert.Equal(reputation + DaggerfallCrimePolicy.RegionalReputationLoss(DaggerfallCrimeKind.Theft) / 2 - 1,
            s.State.Social.RegionalReputation(response.Region));
        using var restored = f.Restore(s.CaptureSave());
        Assert.Equal("late-offense", Assert.Single(restored.State.Crime.PendingCharges(response.Region)).OperationId);
    }

    [Fact]
    public void Insufficient_fine_confiscates_real_stolen_items_and_prison_runs_loan_and_disease_consequences()
    {
        using var f = new Fixture(); var s = f.Session;
        int region = s.Site.Region!.Value;
        long now = Seconds(s);
        var loanStart = World.DaggerfallCalendar.FromAbsoluteSeconds(now - 359L * 86400);
        Assert.True(s.State.Loans.Issue(region, 1, 100, loanStart,
            Banking.DaggerfallLoanSettlementAdapter.ForBank(s.State.Bank, s.State.Currency)).Approved);
        s.State.Progression.AdvanceTo(0, 2);
        Assert.Equal(DaggerfallDiseaseAdmission.Started, s.Diseases.Inflict(new("court-disease", "test-contact", HoldActor(1), 1, [DaggerfallClassicDisease.BrainFever])));
        var disease = Assert.Single(s.State.Effects.Active, effect => effect.Instance.Value == "court-disease");
        string diseaseBefore = disease.State.GetRawText();
        var stolen = s.State.Inventory.Read().UniqueItems.First();
        ulong id = s.State.Inventory.GetDurableItemId(stolen.Entity).Value;
        s.State.ItemInstances.ReplaceUnique(id, s.State.ItemInstances.RequireUnique(id) with {Stolen = true});
        ulong gold = s.State.Currency.Read().Gold;
        s.State.Currency.TrySpendGold(gold);
        f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        var response = s.State.Crime.LegalResponses.Single();
        s.State.Crime.SetResponse(response with {Penalty = new(160, 4, false)});
        f.Choose("guilty"); f.Choose("accept");
        Assert.Equal(0UL, s.State.Currency.Read().Gold);
        Assert.False(s.State.ItemInstances.ContainsUnique(id));
        Assert.DoesNotContain(s.State.Inventory.Read().UniqueItems, item => item.Entity == stolen.Entity);
        Assert.DoesNotContain(s.State.Equipment.Read().Assignments, assignment => assignment.Item.EntityId == stolen.Entity.Value);
        Assert.Equal(4 * 86400L + 14400, s.State.Crime.LegalResponses.Single().PrisonSecondsRemaining);
        f.Choose("continue");
        Assert.True(s.State.Loans.Read(region)!.Defaulted);
        Assert.NotEqual(diseaseBefore, disease.State.GetRawText());
        // The release UI also admits the next ordinary world slice.
        Assert.InRange(Seconds(s) - now, 4 * 86400L + 14400, 4 * 86400L + 14401);
    }

    [Fact]
    public void Confiscation_leaves_a_stolen_quest_item_with_the_player()
    {
        using var f = new Fixture(); var s = f.Session;
        var carried = s.State.Inventory.Read().UniqueItems.First();
        ulong id = s.State.Inventory.GetDurableItemId(carried.Entity).Value;
        s.State.ItemInstances.ReplaceUnique(id, s.State.ItemInstances.RequireUnique(id) with {Stolen = true, QuestId = "law.test", QuestItemSymbol = "gift"});
        s.State.Currency.TrySpendGold(s.State.Currency.Read().Gold);
        f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        var response = s.State.Crime.LegalResponses.Single();
        s.State.Crime.SetResponse(response with {Penalty = new(160, 4, false)});
        f.Choose("guilty"); f.Choose("accept");
        Assert.True(s.State.ItemInstances.ContainsUnique(id));
        Assert.Contains(s.State.Inventory.Read().UniqueItems, item => item.Entity == carried.Entity);
    }

    [Fact]
    public void A_confiscated_starting_item_stays_gone_across_a_load_and_keeps_its_authored_reservation()
    {
        using var f = new Fixture(); var s = f.Session;
        var stolen = s.State.Inventory.Read().UniqueItems.First();
        ulong id = s.State.Inventory.GetDurableItemId(stolen.Entity).Value;
        // A starting-kit item: authored ids sit below the first one the session issues.
        Assert.InRange(id, 1UL, DaggerfallUniqueItemAllocator.DefaultFirstEntityId - 1);
        s.State.ItemInstances.ReplaceUnique(id, s.State.ItemInstances.RequireUnique(id) with {Stolen = true});
        s.State.Currency.TrySpendGold(s.State.Currency.Read().Gold);
        f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        var response = s.State.Crime.LegalResponses.Single();
        s.State.Crime.SetResponse(response with {Penalty = new(160, 4, false)});
        f.Choose("guilty"); f.Choose("accept");
        Assert.False(s.State.ItemInstances.ContainsUnique(id));
        f.Choose("continue");

        using var restored = f.Restore(s.CaptureSave());
        Assert.False(restored.State.ItemInstances.ContainsUnique(id));
        Assert.DoesNotContain(restored.State.Inventory.Read().UniqueItems, item => restored.State.Inventory.GetDurableItemId(item.Entity).Value == id);
        var ledger = DaggerfallSavePayload.Read(restored.CaptureSave()).Identities.Kinds.Single(kind => kind.Kind == DurableIdentityKind.Item);
        Assert.Contains(id, ledger.Reserved);
        Assert.DoesNotContain(id, ledger.Removed);
    }

    [Fact]
    public void Trial_acquittal_keeps_money_and_items_and_resolves_each_charge_once()
    {
        using var f = new Fixture(acquit: true); var s = f.Session;
        ulong gold = s.State.Currency.Read().Gold;
        var items = s.State.Inventory.Read().UniqueItems.Select(item => item.Entity).ToArray();
        f.Guard(); f.Charge(); f.Step(); f.Choose("yield"); f.Choose("etiquette");
        Assert.Equal(DaggerfallCourtOutcome.Acquitted, s.State.Crime.LegalResponses.Single().Sentence!.Outcome);
        string judgment = s.Law.View!.Revision;
        f.Choose("accept"); s.ChooseLegal(judgment, "accept");
        Assert.Equal(gold, s.State.Currency.Read().Gold);
        Assert.Equal(items, s.State.Inventory.Read().UniqueItems.Select(item => item.Entity));
        Assert.Equal(DaggerfallCourtOutcome.Acquitted, s.State.Crime.Incidents.Single().Disposition!.Outcome);
        Assert.Null(s.Law.View);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Who_the_sun_harms_is_safe_from_it_in_court_and_prison_and_released_outdoors_by_day(bool vampire, bool acquit)
    {
        using var f = new Fixture(acquit, exteriorCourt: true); var s = f.Session;
        CourtByMorning(s);
        if (!vampire) CareerPassiveSessionTests.SetCareer(s, [], [new("damage", "sunlight")]);
        f.Guard(); f.Charge(); f.Step(); f.Choose("yield");
        Assert.Equal(f.Outside!.ProfileKey, DaggerfallSavePayload.Read(s.CaptureSave()).Site.ActiveProfile!.Require());
        var health = s.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
        Assert.Equal(1, health.Current);
        if (vampire) Assert.True(s.State.RacialOverrides.Select(DaggerfallRacialKind.Vampire, "vampire", Seconds(s) / 60, vampireClan: 153));
        if (!acquit) s.State.Crime.SetResponse(s.State.Crime.LegalResponses.Single() with { Penalty = new(0, 4, false) });

        f.Choose(acquit ? "etiquette" : "guilty"); f.Choose("accept");
        if (!acquit) f.Choose("continue");

        Assert.False(s.State.Actors.Player.IsDefeated);
        Assert.Null(s.Law.View);
        Assert.Equal(14, Seconds(s) % 86400 / 3600);
        Assert.Equal(health.Maximum.Value, health.Current);

        // Out of the cell, the same sun harms again.
        s.AdvanceElapsedTime(8 * 60);
        Assert.True(health.Current < health.Maximum.Value);
    }

    [Theory]
    [InlineData("unable")]
    [InlineData("reduced")]
    public void Magic_that_needs_light_is_whole_when_the_court_releases_the_player_into_daylight(string variant)
    {
        using var f = new Fixture(acquit: true, exteriorCourt: true); var s = f.Session;
        CourtByMorning(s);
        CareerPassiveSessionTests.SetCareer(s, [], [new("light-powered-magery", variant)]);
        var magicka = s.State.Actors.Player.Stats.GetTrack(TrackId.Parse("magicka")); magicka.Maximum.BaseValue = 100;
        f.Guard(); f.Charge(); f.Step(); f.Choose("yield"); f.Choose("etiquette"); f.Choose("accept");
        Assert.Null(s.Law.View);
        Assert.Equal(100, magicka.Maximum.Value);
        Assert.Equal(100, magicka.Current);
    }

    /// <summary>Court held at ten in the morning releases by day, whole days and four hours later.</summary>
    private static void CourtByMorning(DaggerfallSession session) =>
        session.AdvanceElapsedTime((86400 + 10 * 3600 - Seconds(session) % 86400) % 86400);

    private static long Seconds(DaggerfallSession session)
    {
        var c = DaggerfallSavePayload.Read(session.CaptureSave()).Calendar;
        return new World.DaggerfallCalendar(c.Year, c.Month, c.Day, c.Hour, c.Minute, c.Second).ToAbsoluteSeconds();
    }

    private sealed class Fixture : IDisposable
    {
        internal DaggerfallSession Session { get; }
        internal DaggerfallSiteProfile Inputs { get; }
        internal DaggerfallSiteProfile Other { get; }
        internal DaggerfallSiteProfile? Outside { get; }
        internal SpatialFake Spatial { get; private set; } = null!;
        private readonly DaggerfallSessionComposition composition;
        private ulong step;
        private readonly bool acquit;
        internal DaggerfallSiteProfile[] ExtraProfiles { get; }
        internal Fixture(bool acquit = false, bool multipleEffects = false, bool exteriorCourt = false, DaggerfallSiteProfile[]? extraProfiles = null)
        {
            this.acquit = acquit;
            ExtraProfiles = extraProfiles ?? [];
            var content = exteriorCourt ? FullContent(TestData.RepositoryRoot) : null;
            var source = exteriorCourt ? Assembled(DaggerfallWorldProfileIds.Interior(Charing, new(1, 1, 0))) : ReadInputs(TestData.RepositoryRoot);
            Inputs = exteriorCourt ? source : SameContentAt(source, source.Site!.Value, DaggerfallWorldProfileKind.Interior, "law-room");
            // Other profiles share media, but authored actor identities belong to one profile only.
            var empty = new ProjectFacts(source.Project.PlayerPosition, new Dictionary<long, AuthoredActor>());
            Other = SameContentAt(source, source.Site!.Value, DaggerfallWorldProfileKind.Interior, "law-other", empty);
            Outside = exteriorCourt ? Assembled(DaggerfallWorldProfileIds.Exterior(Charing)) : null;
            var settings = new DaggerfallSpellEffectDefinition("touch", 4, 0, 0, 0, 1, 100, 0, 1, 10, 10, 1, 1, 1);
            var definitions = TestPayload.Definitions.ForSession([new DaggerfallSpellDefinition("custom-spell.1", -1, false, "Legal touch", 4, 1, 0, 0, multipleEffects ? [settings, settings with {Key = "second"}] : [settings]) {IsPlayerCreated = true, IsCustom = true, SpellsForSale = false}], DaggerfallSpellConstruction.ValidateDefinition);
            var tuning = DaggerfallTuning.Defaults with {Law = new(0, 0, 2, 5, 12.8f, 51.2f, 3.2)};
            List<DaggerfallSiteProfile> admitted = [Inputs, Other];
            if (Outside is not null) admitted.Add(Outside);
            admitted.AddRange(ExtraProfiles);
            composition = new(definitions, Inputs, tuning) {Profiles = new(admitted)};
            InitialEngine = Engine();
            Session = DaggerfallSession.StartNew(InitialEngine.Context, composition);
            Session.ApplyProductMode(ProductMode.Playing);
        }
        internal void Step() => Session.Update(new ProductUpdate(OuterUpdate(++step), []));
        internal void Choose(string key)
        {
            var payload = JsonSerializer.Serialize(new { action = "legal-choice", revision = Session.Law.View!.Revision, key });
            Session.Update(new ProductUpdate(OuterUpdate(++step), [Ui(payload)]));
        }
        internal long Guard() => Session.SpawnActor(TestPayload.Definitions.Actors.Values.Single(value => value.MobileId == 146).Id.Value,
            new(Session.State.PlayerControl.Position!.Value, 0));
        internal long Civilian(string role = "civilian")
        {
            var site = Session.Site.ActiveSite!;
            long id = Session.State.Npcs.RegisterCivilian(new(site.Id.Region, site.Name, string.Empty), new("breton", "Female", 0, 0, 0, 0), role, ["talk"]);
            return Session.Civilians.Materialize(id, new(Session.State.PlayerControl.Position!.Value, 0));
        }
        internal void Charge(bool witnessed = true, string operation = "charge", DaggerfallCrimeKind crime = DaggerfallCrimeKind.Theft)
        {
            long guard = Session.State.Actors.All.FirstOrDefault(actor => actor.DurableId != HoldActor(1) && actor.DurableId != HoldActor(2))?.DurableId ?? HoldActor(1);
            Session.State.Crime.RecordIncident(new(operation, crime, DaggerfallCrimeStage.Completed, 1, HoldActor(1),
                Session.Site.Region!.Value, 0, DaggerfallCrimeTargetKind.Other,
                witnessed ? new(DaggerfallCrimeWitnessQuery.CompletedWithWitnesses, [guard]) : new(DaggerfallCrimeWitnessQuery.CompletedWithoutWitnesses, []), DaggerfallCrimeGuildCredit.None));
        }
        internal EngineContextFake InitialEngine { get; }
        private EngineContextFake Engine()
        {
            List<string> releases = []; ContentFake content = new(releases); PopulateContent(content, Inputs); PopulateContent(content, Other);
            if (Outside is not null) PopulateContent(content, Outside);
            foreach (var extra in ExtraProfiles) PopulateContent(content, extra);
            Spatial = SpatialFake.Create(releases); Spatial.KeepPosition = true;
            var perception = PerceptionFake.Create();
            perception.Responder = request => Receipt(request.Observers.ToArray().SelectMany(observer => request.Targets.ToArray()
                .Select(target => new PerceptionPair(observer.Entity, target.Entity, 1, 1, PerceptionPairKind.Visible, 1))).ToArray());
            return EngineContextFake.Create(content, Spatial.Service, new AppearanceFake(releases), perception.Service, random: LawRandom.Create(acquit));
        }
        internal DaggerfallSession Restore(RulesetSavePayload save)
        {
            var session = DaggerfallSession.Restore(Engine().Context, composition with {Definitions = TestPayload.Definitions}, save);
            session.ApplyProductMode(ProductMode.Playing); return session;
        }
        public void Dispose() => Session.Dispose();
    }
}

internal class LawRandom : DispatchProxy
{
    private bool acquit;
    internal static IRandomService Create(bool acquit)
    {
        var result = Create<IRandomService, LawRandom>(); ((LawRandom)(object)result).acquit = acquit; return result;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var request = (KeyedRngRequest)args![0]!;
        return new KeyedRngReceipt(request.Scope == "daggerfall.weather" || acquit && request.Key.Contains(":trial:", StringComparison.Ordinal) ? request.Minimum : request.Maximum);
    }
}
