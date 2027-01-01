using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Rulesets.Daggerfall.Travel;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Player-visible behaviors adopted with Rusty Worlds' <see cref="Bodies"/> effects (#12775):
/// unlimited catch-up (including a month in prison), minute-by-minute healing vs harm interleaving,
/// sunlight and full moon counting while they shine, travel-map open-sky vs lodging sunlight,
/// underwater rest refusal, and clean refusal of pre-switch save payloads.
/// </summary>
public sealed class WorldsEffectsBehaviorSessionTests
{
    [Fact]
    public void Month_in_prison_expires_a_three_day_spell_with_no_two_day_cap()
    {
        using DaggerfallSession session = StartSession();
        Stat strength = session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength"));
        double baseline = strength.Value;
        DaggerfallSpellEffectDefinition setting = new("fortify", 9, 0, 10, 0, 1, 0, 0, 1, 15, 15, 0, 0, 1);
        JsonElement payload = JsonSerializer.SerializeToElement(
            new DaggerfallCastEffectState(setting, 1, 15, 100),
            DaggerfallMagicJson.Default.DaggerfallCastEffectState);

        // 3 days (4,320 rounds) exceeds the retired 2-day (2,880-round) catch-up cap.
        Assert.Equal(DaggerfallEffectAdmissionOutcome.Started, session.State.Effects.Start(new DaggerfallEffectRequest(
            "prison-fortify", DaggerfallFortifyEffects.Key(0), "spell.fortify",
            DaggerfallActorIdentity.PlayerEntityId, DaggerfallActorIdentity.PlayerEntityId,
            "fortify", "Magic", null, 1, 3 * 1440u, payload)));
        Assert.Equal(baseline + 15d, strength.Value);

        EnterPrison(session);
        Assert.True(session.State.Crime.InPrison);
        session.AdvanceElapsedTime(30 * DaggerfallCalendar.SecondsPerDay);
        LeavePrison(session);

        Assert.Empty(session.State.Effects.Active);
        Assert.Equal(baseline, strength.Value);
    }

    [Fact]
    public void Healing_and_harm_alternate_minute_by_minute_at_full_health_and_at_one_health()
    {
        // Case A: full-health character with career regeneration (+1 HP every 4 rounds) and slow harm
        // (-1 HP/round for 20 rounds) keeps the interleaved healing rather than wasting it on full health first.
        using (DaggerfallSession full = StartSession())
        {
            CareerPassiveSessionTests.SetCareer(full, [new("regenerate-health", "general")]);
            Track health = full.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
            health.Maximum.BaseValue = 100;
            health.SetCurrent(100);
            StartPeriodicDamage(full, "slow-harm", amountPerRound: 1, rounds: 21);
            // Round 1 ran on Start (100 -> 99); 20 more minutes interleave 20 harm with 5 regen ticks (+5).
            Assert.Equal(99, health.Current);

            full.AdvanceElapsedTime(20 * DaggerfallCalendar.SecondsPerMinute);

            Assert.Equal(84, health.Current);
            Assert.False(full.State.Actors.Player.IsDefeated);
        }

        // Case B: at 1 HP in prison with career regeneration and 1 HP/minute harm, harm kills on minute 1
        // before passive regeneration can rescue the player.
        using (DaggerfallSession prison = StartSession())
        {
            CareerPassiveSessionTests.SetCareer(prison, [new("regenerate-health", "general")]);
            Track health = prison.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
            health.Maximum.BaseValue = 100;
            health.SetCurrent(2);
            StartPeriodicDamage(prison, "prison-harm", amountPerRound: 1, rounds: 11);
            // Round 1 took 2 -> 1 HP. Now enter prison at 1 HP; minute 1's harm defeats the player before regen runs.
            Assert.Equal(1, health.Current);

            EnterPrison(prison);
            prison.AdvanceElapsedTime(10 * DaggerfallCalendar.SecondsPerMinute);

            Assert.True(prison.State.Actors.Player.IsDefeated);
            Assert.Equal(0, health.Current);
        }
    }

    [Fact]
    public void Sunlight_harms_a_vampire_while_it_shines_across_a_midnight_to_midnight_stretch_and_spares_a_prison_cell()
    {
        DaggerfallSiteProfile exterior = ExteriorProfile("worlds-effects-sunlight");
        using DaggerfallSession seed = StartSession(exterior);
        DaggerfallCalendar initialCalendar = ToCalendar(DaggerfallSavePayload.Read(seed.CaptureSave()).Calendar);
        seed.State.RacialOverrides.Select(DaggerfallRacialKind.Vampire, "vampire", initialCalendar.MinuteNumber, vampireClan: 153);
        DaggerfallSavePayload saved = DaggerfallSavePayload.Read(seed.CaptureSave());
        DaggerfallCalendar midnight = ToCalendar(saved.Calendar) with { Hour = 0, Minute = 0, Second = 0 };
        DaggerfallSavePayload atMidnight = saved with
        {
            Calendar = ToCalendarSave(midnight),
            EffectClockMinutes = midnight.ToAbsoluteSeconds() / (double)DaggerfallCalendar.SecondsPerMinute,
        };

        // Outdoors midnight -> midnight: both endpoints are dark, yet sunlight shone for 12 hours in between.
        using (DaggerfallSession outdoors = RestoreSession(DaggerfallSavePayload.Encode(atMidnight), exterior))
        {
            Track health = outdoors.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
            health.Maximum.BaseValue = 5000;
            health.SetCurrent(5000);

            outdoors.AdvanceElapsedTime(DaggerfallCalendar.SecondsPerDay);

            Assert.True(health.Current < 5000d, $"Expected vampire sun damage during daytime hours, got {health.Current}.");
        }

        // In prison for 30 days ending at noon: sheltered from the sky the whole time, so 0 sun damage.
        using (DaggerfallSession cell = RestoreSession(DaggerfallSavePayload.Encode(atMidnight), exterior))
        {
            Track health = cell.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
            health.Maximum.BaseValue = 5000;
            health.SetCurrent(5000);
            EnterPrison(cell);

            cell.AdvanceElapsedTime(30 * DaggerfallCalendar.SecondsPerDay + 12 * 3600);

            Assert.Equal(5000d, health.Current);
        }
    }

    [Fact]
    public void Full_moon_transforms_a_werewolf_when_it_shines_during_a_stretch_ending_on_another_day()
    {
        using DaggerfallSession seed = StartSession();
        DaggerfallSavePayload saved = DaggerfallSavePayload.Read(seed.CaptureSave());
        DaggerfallCalendar cursor = ToCalendar(saved.Calendar);
        // Find a non-full-moon day where a full moon falls strictly between cursor and cursor + 5 days.
        while (cursor.IsFullMoon
            || !Enumerable.Range(1, 4).Any(offset => cursor.Advance(offset * DaggerfallCalendar.SecondsPerDay, out _).IsFullMoon)
            || cursor.Advance(5 * DaggerfallCalendar.SecondsPerDay, out _).IsFullMoon)
        {
            cursor = cursor.Advance(DaggerfallCalendar.SecondsPerDay, out _);
        }

        DaggerfallSavePayload staged = saved with
        {
            Calendar = ToCalendarSave(cursor),
            EffectClockMinutes = cursor.ToAbsoluteSeconds() / (double)DaggerfallCalendar.SecondsPerMinute,
        };
        using DaggerfallSession session = RestoreSession(DaggerfallSavePayload.Encode(staged));
        Assert.True(session.State.RacialOverrides.Select(DaggerfallRacialKind.Werewolf, "curse", cursor.MinuteNumber));
        Assert.False(session.State.RacialOverrides.Current!.State.BeastForm);

        session.AdvanceElapsedTime(5 * DaggerfallCalendar.SecondsPerDay);

        Assert.False(ToCalendar(DaggerfallSavePayload.Read(session.CaptureSave()).Calendar).IsFullMoon);
        Assert.True(session.State.RacialOverrides.Current!.State.BeastForm);
    }

    [Fact]
    public void Travel_map_sunlight_harms_only_under_open_sky_not_while_lodging()
    {
        DaggerfallSiteId town = TestPayload.Definitions.Locations.Records
            .First(record => record.Kind == DaggerfallSiteKind.TownCity).Id;
        DaggerfallSiteProfile exterior = ExteriorProfile("worlds-effects-travel-sun", town);
        using DaggerfallSession seed = StartSession(exterior);
        CareerPassiveSessionTests.SetCareer(seed, [], [new("damage", "sunlight")]);
        DaggerfallSavePayload saved = DaggerfallSavePayload.Read(seed.CaptureSave());
        DaggerfallCalendar morning = ToCalendar(saved.Calendar) with { Hour = 8, Minute = 0, Second = 0 };
        DaggerfallSavePayload atMorning = saved with
        {
            Calendar = ToCalendarSave(morning),
            EffectClockMinutes = morning.ToAbsoluteSeconds() / (double)DaggerfallCalendar.SecondsPerMinute,
        };

        using DaggerfallSession session = RestoreSession(DaggerfallSavePayload.Encode(atMorning), exterior);
        DaggerfallItemDefinition gold = TestPayload.Definitions.RequireItem(new DaggerfallItemId("gold-piece"));
        InventoryStackId stack = InventoryStackId.Parse("sun-test.gold");
        session.State.Inventory.Grant(new(new InventoryItemId(gold.Id.Value), stack, 500));
        session.State.ItemInstances.RegisterStack(DaggerfallItemOwner.Player, stack,
            DaggerfallItemInstanceMetadata.Default(gold, DaggerfallItemOwner.Player));

        Track health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
        health.Maximum.BaseValue = 5000;
        health.SetCurrent(5000);

        // Open the travel map at a town and lodge (Camp at a settlement -> sheltered, UnderSky == false).
        session.OpenExpedition();
        session.Expedition.SetMode(DaggerfallExpeditionMode.Camp);
        session.Expedition.SetSpeed(1);
        _ = session.Expedition.Advance(0.5);
        Assert.False(session.Expedition.UnderSky);
        Assert.Equal(5000d, health.Current);

        // Switch to Halt during daytime (standing outdoors under open sky -> UnderSky == true).
        session.Expedition.SetMode(DaggerfallExpeditionMode.Halt);
        _ = session.Expedition.Advance(0.5);
        Assert.True(session.Expedition.UnderSky);
        Assert.True(health.Current < 5000d, $"Expected daytime travel-map sunlight damage under open sky, got {health.Current}.");
    }

    [Theory]
    [InlineData("timed", "{\"action\":\"rest\",\"mode\":\"timed\",\"hours\":1}")]
    [InlineData("until-healed", "{\"action\":\"rest\",\"mode\":\"until-healed\"}")]
    [InlineData("loiter", "{\"action\":\"rest\",\"mode\":\"loiter\",\"hours\":1}")]
    public void Cannot_rest_or_loiter_under_water_in_session(string _, string actionJson)
    {
        using DaggerfallSession session = StartSession();
        session.State.PlayerControl.MoveTo(new Vector3(1000, 1, 1000));
        CharacterStepReceipt submerged = default(CharacterStepReceipt) with
        {
            Movement = new(CharacterMovementMode.Swimming, 0.5f, true, false, false, false),
        };
        session.State.Swimming.Complete(submerged, false, 50, 0.1, 0.1, 1, _ => { });
        Assert.True(session.State.Swimming.HeadSubmerged);

        session.Update(new ProductUpdate(OuterUpdate(1), [Ui(actionJson)]));

        Assert.Equal("You cannot rest under water.", session.RestPanel.View.Message);
        Assert.Equal(0, session.RestPanel.View.ElapsedSeconds);
    }

    [Fact]
    public void Pre_switch_save_without_worlds_effect_clock_or_effect_state_is_refused_clearly()
    {
        using DaggerfallSession session = StartSession();
        DaggerfallSpellEffectDefinition setting = new("fortify", 9, 0, 10, 0, 1, 0, 0, 1, 10, 10, 0, 0, 1);
        JsonElement payload = JsonSerializer.SerializeToElement(
            new DaggerfallCastEffectState(setting, 1, 10, 100),
            DaggerfallMagicJson.Default.DaggerfallCastEffectState);
        _ = session.State.Effects.Start(new DaggerfallEffectRequest(
            "pre-switch-test", DaggerfallFortifyEffects.Key(0), "spell.fortify",
            DaggerfallActorIdentity.PlayerEntityId, DaggerfallActorIdentity.PlayerEntityId,
            "fortify", "Magic", null, 1, 10u, payload));

        RulesetSavePayload captured = session.CaptureSave();

        // Missing EffectClockMinutes (pre-switch root schema).
        JsonObject rootWithoutClock = JsonNode.Parse(Encoding.UTF8.GetString(captured.Bytes.Span))!.AsObject();
        Assert.True(rootWithoutClock.Remove("EffectClockMinutes"));
        RulesetSavePayload missingClock = new(captured.Ruleset, Encoding.UTF8.GetBytes(rootWithoutClock.ToJsonString()));
        ArgumentException clockError = Assert.Throws<ArgumentException>(() => DaggerfallSavePayload.Read(missingClock));
        Assert.Contains("EffectClockMinutes", clockError.Message, StringComparison.Ordinal);

        // Legacy ActiveEffect entry carrying RemainingRounds without Worlds EffectState fields.
        JsonObject rootWithLegacyEffect = JsonNode.Parse(Encoding.UTF8.GetString(captured.Bytes.Span))!.AsObject();
        JsonObject effectNode = rootWithLegacyEffect["ActiveEffects"]!.AsArray()[0]!.AsObject();
        effectNode.Remove("EffectNumber");
        effectNode.Remove("Strength");
        effectNode.Remove("FirstStrength");
        effectNode.Remove("Begins");
        effectNode.Remove("Lasts");
        effectNode.Remove("Times");
        effectNode.Remove("Begun");
        effectNode["RemainingRounds"] = 9;
        RulesetSavePayload legacyEffect = new(captured.Ruleset, Encoding.UTF8.GetBytes(rootWithLegacyEffect.ToJsonString()));
        ArgumentException effectError = Assert.Throws<ArgumentException>(() => DaggerfallSavePayload.Read(legacyEffect));
        Assert.Contains("EffectNumber", effectError.Message, StringComparison.Ordinal);
    }

    private static void EnterPrison(DaggerfallSession session)
    {
        int region = session.Site.Region!.Value;
        session.State.Crime.RecordIncident(new(
            "prison-charge", DaggerfallCrimeKind.Theft, DaggerfallCrimeStage.Completed, 1, HoldActor(1),
            region, 0, DaggerfallCrimeTargetKind.Other,
            new(DaggerfallCrimeWitnessQuery.CompletedWithWitnesses, [HoldActor(1)]),
            DaggerfallCrimeGuildCredit.None));
        session.State.Crime.SetResponse(new DaggerfallLegalResponseSave(
            "prison-test", region, ["prison-charge"], DaggerfallLegalPhase.Prison,
            DaggerfallWorldProfileKeySave.Capture(session.Sites.Projection.Inputs.ProfileKey), 0, [],
            Penalty: new DaggerfallCourtPenalty(0, 30, false),
            Sentence: new DaggerfallCourtSentence(DaggerfallCourtOutcome.Convicted, 0, 30),
            PrisonSecondsRemaining: 30 * DaggerfallCalendar.SecondsPerDay));
    }

    private static void LeavePrison(DaggerfallSession session)
    {
        int region = session.Site.Region!.Value;
        session.State.Crime.SetResponse(new DaggerfallLegalResponseSave(
            "prison-test", region, ["prison-charge"], DaggerfallLegalPhase.Escaped,
            DaggerfallWorldProfileKeySave.Capture(session.Sites.Projection.Inputs.ProfileKey), 0, []));
    }

    private static DaggerfallCalendar ToCalendar(DaggerfallCalendarSave saved) =>
        new(saved.Year, saved.Month, saved.Day, saved.Hour, saved.Minute, saved.Second);

    private static DaggerfallCalendarSave ToCalendarSave(DaggerfallCalendar calendar) =>
        new(calendar.Year, calendar.Month, calendar.Day, calendar.Hour, calendar.Minute, calendar.Second, 0d);

    private static void StartPeriodicDamage(DaggerfallSession session, string instance, int amountPerRound, uint rounds)
    {
        DaggerfallSpellEffectDefinition setting = new("harm", 1, 0, (int)rounds, 0, 1, 100, 0, 1, amountPerRound, amountPerRound, 0, 0, 1);
        JsonElement state = DaggerfallPeriodicCast.Encode(new DaggerfallPeriodicCastState(
            new DaggerfallCastEffectState(setting, 1, amountPerRound, 100), 0));
        Assert.Equal(DaggerfallEffectAdmissionOutcome.Started, session.State.Effects.Start(new DaggerfallEffectRequest(
            instance, "continuous-damage-health", "spell.harm",
            DaggerfallActorIdentity.PlayerEntityId, DaggerfallActorIdentity.PlayerEntityId,
            "harm", "Magic", null, 1, rounds, state)));
    }

    private static DaggerfallSiteProfile ExteriorProfile(string logicalId, DaggerfallSiteId? site = null)
    {
        DaggerfallSiteProfile source = ReadInputs(TestData.RepositoryRoot);
        return new DaggerfallSiteProfile(
            new ProjectFacts(new WorldPoint(1, 1, 1), new Dictionary<long, AuthoredActor>()),
            source.Geometry, source.WorldAppearance, source.InitialLook, source.Materials,
            new Dictionary<long, NormalizedActorSprite>(), source.MobileSprites, source.Audio,
            source.ClassicPresentation, site ?? source.Site,
            profileKind: DaggerfallWorldProfileKind.Exterior, logicalProfileId: logicalId,
            billboardSprites: source.BillboardSprites, terrainTextures: source.TerrainTextures);
    }

    private static DaggerfallSession StartSession(DaggerfallSiteProfile? profile = null) => RestoreSession(null, profile);

    private static DaggerfallSession RestoreSession(RulesetSavePayload? save, DaggerfallSiteProfile? profile = null)
    {
        DaggerfallSiteProfile inputs = profile ?? ReadInputs(TestData.RepositoryRoot);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        foreach (NormalizedTerrainTexture texture in inputs.TerrainTextures.Values)
            content.Add(texture.TexturePath, texture.TextureSha256);
        IEngineContext context = EngineContextFake.Create(
            content,
            SpatialFake.Create(releases).Service,
            new AppearanceFake(releases),
            random: RandomMaximum.Create()).Context;
        DaggerfallSessionComposition composition = new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults)
        {
            Sky = profile?.ProfileKey.Kind == DaggerfallWorldProfileKind.Exterior
                ? DaggerfallSkyMedia.Read(TestSessions.Data(FullContent(TestData.RepositoryRoot)))
                : null,
        };
        return save is null
            ? DaggerfallSession.StartNew(context, composition)
            : DaggerfallSession.Restore(context, composition, save);
    }
}
