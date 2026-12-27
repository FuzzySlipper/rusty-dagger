using RustyWorlds.Actors;
using WorldRpg.Kit.Combat;
using System.Numerics;
using SourceSoundNames = global::Daggerfall.Import.Arena2.DaggerfallSoundNames;
using System.Text.Json;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class CombatFeedbackTests
{
    [Theory]
    [InlineData(113, "swing")]
    [InlineData(114, "swing")]
    [InlineData(115, "sound.347")]
    [InlineData(116, "swing")]
    [InlineData(117, "sound.347")]
    [InlineData(118, "sound.347")]
    [InlineData(119, "sound.347")]
    [InlineData(120, "sound.347")]
    [InlineData(121, "sound.105")]
    [InlineData(122, "sound.105")]
    [InlineData(123, "sound.105")]
    [InlineData(124, "sound.347")]
    [InlineData(125, "sound.105")]
    [InlineData(126, "sound.105")]
    [InlineData(127, "sound.105")]
    [InlineData(128, "sound.347")]
    [InlineData(129, "sound.3")]
    [InlineData(130, "sound.3")]
    public void Every_retained_weapon_template_uses_its_donor_sound_family(int template, string cue)
    {
        Assert.Equal(new DaggerfallStrikeFeedback(true, cue), DaggerfallCombatFeedbackPolicy.ForWeaponTemplate(template));
    }

    [Fact]
    public void Published_mobile_feedback_matches_source_links_and_every_cue_is_admitted()
    {
        DaggerfallSiteProfile inputs = ReadInputs(TestData.RepositoryRoot);
        Assert.NotEmpty(inputs.MobileSprites);
        foreach ((int mobileId, NormalizedActorSprite sprite) in inputs.MobileSprites)
        {
            Assert.True(global::Daggerfall.Import.Arena2.MobileSourceMetadata.TryGet(new(checked((byte)mobileId)), out var source));
            DaggerfallActorFeedback feedback = Assert.IsType<DaggerfallActorFeedback>(sprite.Feedback);
            Assert.Equal(mobileId, feedback.MobileId);
            Assert.Equal(source!.Links.BloodIndex, feedback.BloodIndex);
            Assert.Equal(source.Links.ParrySounds, feedback.ParrySounds);
            foreach ((string name, string cue) in new[] { (source.Links.MoveSoundCue, feedback.MoveCue),
                (source.Links.BarkSoundCue, feedback.BarkCue), (source.Links.AttackSoundCue, feedback.AttackCue) })
            {
                Assert.Equal($"sound.{SourceSoundNames.ForName(name)}", cue);
                Assert.Contains(inputs.Audio, audio => audio.Id == cue);
            }
        }
    }

    [Fact]
    public void Unarmed_hit_uses_only_natural_contact_clips_and_actual_live_target_position()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases),
            MediaInputs(), audio.Service, random: KeyedRandomFake.Create(100).Service);
        AttackHitFact applied = new(1, 11, 5, 5, 0, false, 1, 2);
        presentation.React(applied, actors);
        presentation.React(applied, actors);
        AudioSourceDescriptor cue = Assert.Single(audio.Voices);
        Assert.Equal((ulong)(MediaInputs().Audio.ToList().FindIndex(value => value.Id == "hit4") + 1), cue.Clip.Handle.Value);
        Assert.Equal(AudioEmitterKind.World3d, cue.EmitterKind);
        Assert.Equal(new Vector3(2, 0, 3), cue.Position);
        Assert.Equal(1F, cue.SpatialBlend);
        Assert.Equal(1.1F, cue.Pitch);
    }

    [Fact]
    public void A_parrying_mobile_uses_the_parry_family_for_weapon_contact_without_health_loss()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        DaggerfallSiteProfile inputs = FeedbackInputs(0, parry: true);
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), inputs,
            audio.Service, random: KeyedRandomFake.Create(8).Service);
        AttackHitFact blocked = new(1, 11, 0, 0, 0, false, 1, 2) { Feedback = new(true, "swing") };
        presentation.React(blocked, actors);
        presentation.React(blocked, actors);
        Assert.Equal((ulong)(inputs.Audio.ToList().FindIndex(value => value.Id == "sound.436") + 1), Assert.Single(audio.Voices).Clip.Handle.Value);
        Assert.Equal(100, actors.Get(11).Stats.GetTrack(Rusty.Engine.Mechanics.TrackId.Parse("health")).ValueInt64);
    }

    [Fact]
    public void Contact_outcomes_sound_apart_deflected_parries_absorbed_lands_without_flesh_pitch_and_a_whiff_only_swings()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        DaggerfallSiteProfile inputs = FeedbackInputs(0);
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), inputs,
            audio.Service, random: KeyedRandomFake.Create(8).Service);
        ulong Clip(string id) => (ulong)(inputs.Audio.ToList().FindIndex(value => value.Id == id) + 1);

        // Deflection parries even off a mobile with no parry sounds of its own, at the struck actor.
        AttackNegatedFact deflected = new(1, 11, HarmNegation.Deflected, false, 1, 2) { Feedback = new(true, "swing") };
        presentation.React(deflected, actors);
        presentation.React(deflected, actors);
        AudioSourceDescriptor parry = Assert.Single(audio.Voices);
        Assert.Equal((Clip("sound.436"), new Vector3(2, 0, 3), 1.1F), (parry.Clip.Handle.Value, parry.Position, parry.Pitch));

        // Armour that took the whole blow: the hit cue, at its own pitch, with no hurt state.
        AttackHitFact absorbed = new(1, 11, 5, 0, 0, false, 1, 3) { Mitigated = new(0, 5) };
        presentation.React(absorbed, actors);
        AudioSourceDescriptor thud = audio.Voices[^1];
        Assert.StartsWith("hit", inputs.Audio.ToList()[(int)thud.Clip.Handle.Value - 1].Id, StringComparison.Ordinal);
        Assert.NotEqual(1.1F, thud.Pitch);
        Assert.Equal(2, audio.Voices.Count);

        // An enemy's melee whiff is the swing alone.
        AttackWhiffedFact whiff = new(12, 11, true, 1, 4) { Feedback = new(true, "sound.347") };
        presentation.React(whiff);
        presentation.React(whiff);
        Assert.EndsWith(".sound.347", Assert.Single(audio.Emits).SignalId, StringComparison.Ordinal);
    }

    /// <summary>The archer may stand farther off than any enemy is heard, and the arrow still rings on the shield or blade it met.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void An_arrow_stopped_by_the_guard_rings_at_the_player_and_not_at_the_archer(bool shield, bool perfect)
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(0, 0, 30));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(0),
            audio.Service, random: KeyedRandomFake.Create(8).Service);
        BlowMetGuardFact met = new(11, new(GuardMet.Stopped, 1F, false, perfect, shield), Shot: true, 1, 2);
        presentation.React(met, actors);
        presentation.React(met, actors);
        AudioSourceDescriptor ring = Assert.Single(audio.Emits).Descriptor;
        Assert.Equal(AudioEmitterKind.Global2d, ring.EmitterKind);
        Assert.Empty(audio.Voices);
    }

    /// <summary>A wound of the player's is heard however far off the archer stands; a blow in close fighting is heard from its striker's side.</summary>
    [Theory]
    [InlineData("hit")]
    [InlineData("taken by armour")]
    [InlineData("negated")]
    public void An_arrow_that_reaches_the_player_sounds_at_the_player_and_a_blow_at_its_striker(string outcome)
    {
        AudioSourceDescriptor? Heard(DaggerfallStrikeFeedback feedback, out AudioRecorder audio)
        {
            List<string> releases = [];
            audio = AudioRecorder.Create();
            using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(0, 0, 30));
            using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(0),
                audio.Service, random: KeyedRandomFake.Create(8).Service);
            const long player = DaggerfallActorIdentity.PlayerEntityId;
            presentation.React(outcome switch
            {
                "negated" => new AttackNegatedFact(11, player, HarmNegation.Absorbed, true, 1, 2) { Feedback = feedback },
                "hit" => new AttackHitFact(11, player, 7, 7, 0, true, 1, 2) { Feedback = feedback },
                _ => new AttackHitFact(11, player, 7, 0, 0, true, 1, 2) { Feedback = feedback, Mitigated = new(0, 7) },
            }, actors);
            return audio.Emits.Count + audio.Voices.Count == 1 ? audio.Emits.Count == 1 ? audio.Emits[0].Descriptor : audio.Voices[0] : null;
        }

        Assert.Equal(AudioEmitterKind.Global2d, Heard(DaggerfallStrikeFeedback.Bow, out AudioRecorder shot)!.Value.EmitterKind);
        Assert.Empty(shot.Voices);
        AudioSourceDescriptor blow = Heard(new(true, "sound.347"), out _)!.Value;
        Assert.Equal((AudioEmitterKind.World3d, new Vector3(0, 0, 30)), (blow.EmitterKind, blow.Position));
    }

    /// <summary>A guard that gives way, by a blow or by being held too long, and one that a blunt blow comes half through, are heard at the player.</summary>
    [Fact]
    public void A_guard_that_breaks_and_a_blow_half_through_it_ring_low_at_the_player()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(0, 0, 30));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(0),
            audio.Service, random: KeyedRandomFake.Create(8).Service);
        var pitches = DaggerfallTuning.Defaults.PresentationAudio;
        presentation.React(new PlayerGuardBrokeFact(ByBlow: false, 1, 2), actors);
        presentation.React(new PlayerGuardBrokeFact(ByBlow: true, 1, 3), actors);
        presentation.React(new BlowMetGuardFact(11, new(GuardMet.Stopped, .5, false, false, false), Shot: false, 1, 4), actors);
        Assert.Equal([pitches.BrokenGuardPitch, pitches.BrokenGuardPitch, pitches.HeavyGuardPitch], audio.Emits.Select(cue => cue.Descriptor.Pitch));
        Assert.All(audio.Emits, cue => Assert.Equal(AudioEmitterKind.Global2d, cue.Descriptor.EmitterKind));
        Assert.Empty(audio.Voices);
    }

    [Fact]
    public void A_whiff_after_an_already_sounded_start_adds_no_second_swing_or_release_cue()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(0, parry: true),
            audio.Service, random: KeyedRandomFake.Create(8).Service);

        // The player's swing sounds at its start; meeting nothing at its hit frame adds no cue and no parry.
        presentation.React(new PlayerAttackStartedFact(1, 2) { Feedback = new(true, "swing") }, actors);
        int started = audio.Emits.Count + audio.Voices.Count;
        Assert.True(started > 0);
        presentation.React(new AttackWhiffedFact(1, null, false, 1, 2) { Feedback = new(true, "swing") }, actors);
        Assert.Equal(started, audio.Emits.Count + audio.Voices.Count);

        // A loosed shot sounded its release; flying its range without meeting a body adds nothing either.
        presentation.React(new AttackWhiffedFact(12, 11, true, 1, 3) { Feedback = new(true, "sound.3") }, actors);
        Assert.Equal(started, audio.Emits.Count + audio.Voices.Count);
    }

    [Fact]
    public void A_reflected_or_absorbed_spell_effect_sounds_its_outcome()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        DaggerfallSiteProfile inputs = FeedbackInputs(0);
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), inputs,
            audio.Service, random: KeyedRandomFake.Create(8).Service);
        ulong Clip(string id) => (ulong)(inputs.Audio.ToList().FindIndex(value => value.Id == id) + 1);
        SpellCastFact Cast(long sequence, DaggerfallCastOutcome outcome) => new(DaggerfallCastOutcome.DeliveryCompleted, sequence, 1, "spell", 5,
            [new DaggerfallCastEffectResult(0, 11, outcome)]);

        // A spell that met no one, and an applied effect, keep their own presentation: no outcome cue.
        presentation.ReactSpellCast(Cast(1, DaggerfallCastOutcome.Missed), actors, null);
        presentation.ReactSpellCast(Cast(2, DaggerfallCastOutcome.Applied), actors, null);
        Assert.Empty(audio.Voices);

        SpellCastFact reflected = Cast(3, DaggerfallCastOutcome.Reflected);
        presentation.ReactSpellCast(reflected, actors, null);
        presentation.ReactSpellCast(reflected, actors, null);
        presentation.ReactSpellCast(Cast(4, DaggerfallCastOutcome.Absorbed), actors, null);
        Assert.Equal(2, audio.Voices.Count);
        Assert.Equal((Clip("sound.436"), new Vector3(2, 0, 3), 1.1F), (audio.Voices[0].Clip.Handle.Value, audio.Voices[0].Position, audio.Voices[0].Pitch));
        Assert.StartsWith("hit", inputs.Audio.ToList()[(int)audio.Voices[1].Clip.Handle.Value - 1].Id, StringComparison.Ordinal);
        Assert.Equal(new Vector3(2, 0, 3), audio.Voices[1].Position);
    }

    [Theory]
    [InlineData("sound.347", 1)]
    [InlineData("sound.3", 0)]
    public void An_enemy_melee_whiff_sounds_its_swing_once_and_a_loosed_shot_already_sounded_at_its_start(string acceptedCue, int emitted)
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases),
            FeedbackInputs(0, parry: true), audio.Service, random: KeyedRandomFake.Create(8).Service);
        AttackWhiffedFact whiffed = new(12, 11, true, 1, 2) { Feedback = new(true, acceptedCue) };
        presentation.React(whiffed);
        presentation.React(whiffed);
        Assert.Equal(emitted, audio.Emits.Count);
        Assert.All(audio.Emits, emit => Assert.EndsWith($".{acceptedCue}", emit.SignalId, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(128, true, 0)]
    [InlineData(128, false, 1)]
    [InlineData(146, true, 1)]
    public void Mobile_attack_sounds_follow_mute_policy_and_duplicate_start_is_quiet(int mobile, bool mute, int emitted)
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(mobile), audio.Service,
            DaggerfallTuning.Defaults.PresentationAudio with { MuteHumanSounds = mute, AttackCueChancePercent = 100 });
        EnemyAttackStartedFact started = new(11, 12, true, 1, 2);
        presentation.React(started);
        presentation.React(started);
        Assert.Equal(emitted, audio.Emits.Count);
        if (emitted != 0) Assert.EndsWith(".sound.12", Assert.Single(audio.Emits).SignalId, StringComparison.Ordinal);
    }

    [Fact]
    public void Attract_time_advances_outside_radius_but_held_and_duplicate_updates_add_no_time()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(20, 0, 0));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(0), audio.Service,
            DaggerfallTuning.Defaults.PresentationAudio with { AttractMinimumDelaySeconds = 1, AttractMaximumDelaySeconds = 1, AttractMoveChancePercent = 0 });
        ProductUpdateFacts update = new(ProductLifecycleState.Running, 1, 1, 1, 1, 60, 120, 0, 1d / 60);
        presentation.AdvanceMobileFeedback(update, actors, new(0, 0, 0), (_, _) => false);
        Assert.Empty(audio.Emits);
        actors.Get(11).ApplyPose(new(new(2, 0, 0), 0));
        presentation.AdvanceMobileFeedback(update, actors, new(0, 0, 0), (_, _) => false);
        Assert.Empty(audio.Emits);
        ProductUpdateFacts held = new(ProductLifecycleState.Running, 1, 1, 2, 2, 60, 0, 0, 1d / 60);
        presentation.AdvanceMobileFeedback(held, actors, new(0, 0, 0), (_, _) => false);
        Assert.Empty(audio.Emits);
        presentation.AdvanceMobileFeedback(OuterUpdate(3), actors, new(0, 0, 0), (_, _) => true);
        presentation.AdvanceMobileFeedback(OuterUpdate(3), actors, new(0, 0, 0), (_, _) => true);
        AudioSourceDescriptor cue = Assert.Single(audio.Voices);
        Assert.Equal((ulong)(FeedbackInputs(0).Audio.ToList().FindIndex(value => value.Id == "sound.11") + 1), cue.Clip.Handle.Value);
        Assert.Equal(.25F, cue.Volume);
        Assert.Equal(AudioEmitterKind.World3d, cue.EmitterKind);
    }

    [Fact]
    public void Hearing_changes_update_the_same_playing_voice_and_completion_and_site_disposal_release_it()
    {
        List<string> releases = [];
        var audio = AudioRecorder.Create();
        using var actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        var presentation = new DaggerfallSiteAppearance(MediaContent(releases), new AppearanceFake(releases),
            MediaInputs(), audio.Service);
        float range = 16;
        presentation.UseEnemyAudibleRange(() => range);
        presentation.React(new AttackHitFact(1, 11, 5, 5, 0, false, 1, 2), actors);
        var initial = Assert.Single(audio.Voices);
        Assert.Equal(16, initial.MaxDistance);
        Assert.Equal(AudioRolloff.Linear, initial.Rolloff);
        Assert.False(initial.Looping);
        foreach (float changed in new[] { 20F, 24F, 20F, 16F })
        {
            range = changed;
            presentation.RefreshEnemyVoices(actors);
            Assert.Equal(changed, audio.Updates.Last().Descriptor.MaxDistance);
            Assert.Same(audio.VoiceHandles.Single(), audio.Updates.Last().Voice);
        }
        Assert.Single(audio.Voices);
        Assert.Empty(audio.Controls); // Changing hearing never restarts a cue.
        audio.RealizationFacts.Add(new(AudioRealizationFactKind.NaturalCompletionRetainedVoice, 1, 0, 0,
            audio.VoiceHandles.Single().Handle.Value, default));
        presentation.BeginAdmittedUpdate();
        Assert.Equal(1, audio.ReleasedVoices);
        presentation.React(new AttackHitFact(1, 11, 5, 5, 0, false, 1, 3), actors);
        presentation.RetireActor(11);
        Assert.Equal(2, audio.ReleasedVoices);
        Assert.True(actors.TryGet(11, out _)); // Suspension retains the actor, but must stop its cue.
        presentation.RefreshEnemyVoices(actors);
        presentation.Dispose();
        Assert.Equal(2, audio.ReleasedVoices);
    }

    [Fact]
    public void Completed_effect_outcomes_use_the_existing_sparkle_path_and_restore_does_not_replay_it()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs(classic: ClassicEffects()));
        DaggerfallEffectCatalog catalog = new([
            new("sparkle", "sparkle", DaggerfallEffectStacking.Stack, 1, 1, Feedback: DaggerfallEffectFeedback.MagicSparkle)]);
        using DaggerfallEffectLifecycle effects = new(actors, catalog);
        List<DaggerfallEffectOutcome> outcomes = [];
        effects.Completed += outcome => { outcomes.Add(outcome); presentation.ReactEffectOutcome(outcome, actors, null, 1, 2); };
        DaggerfallEffectRequest request = new("sparkle-a", "sparkle", "spell-a", 1, 11, "settings", "magic", null, 1, 2, JsonSerializer.SerializeToElement(new { }));
        Assert.Equal(DaggerfallEffectAdmissionOutcome.Started, effects.Start(request));
        presentation.ReactEffectOutcome(Assert.Single(outcomes), actors, null, 1, 2);
        Assert.Equal(1, EffectCount(presentation));
        Assert.Equal(new WorldPoint(2, 0, 3), Effect(presentation).Position);
        var saved = effects.Capture();
        using ActorsState restoredActors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        using DaggerfallSiteAppearance restoredPresentation = new(MediaContent(releases), new AppearanceFake(releases), MediaInputs(classic: ClassicEffects()));
        using DaggerfallEffectLifecycle restoredEffects = new(restoredActors, catalog);
        restoredEffects.Completed += outcome => restoredPresentation.ReactEffectOutcome(outcome, restoredActors, null, 1, 2);
        restoredEffects.Restore(saved);
        Assert.Single(restoredEffects.Active);
        Assert.Equal(0, EffectCount(restoredPresentation));
        Assert.Single(outcomes);
        Assert.Equal(1, EffectCount(presentation));
        Assert.True(effects.Cancel(Rusty.Engine.Mechanics.EffectInstanceId.Parse("sparkle-a")));
        Assert.Equal(0, EffectCount(presentation));
    }

    [Fact]
    public void An_enemy_attack_start_is_heard_where_the_attacker_is_drawn_and_any_other_fact_by_the_active_site_first()
    {
        List<string> releases = [];
        AudioRecorder activeAudio = AudioRecorder.Create(), residentAudio = AudioRecorder.Create();
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new(2, 0, 3));
        // The resident site draws actor 11; the active one draws only its own actor 13.
        using DaggerfallSiteAppearance active = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(0, actor: 13),
            activeAudio.Service, random: KeyedRandomFake.Create(100).Service);
        using DaggerfallSiteAppearance resident = new(MediaContent(releases), new AppearanceFake(releases), FeedbackInputs(0),
            residentAudio.Service, random: KeyedRandomFake.Create(100).Service);
        Assert.True(resident.HasActor(11));
        Assert.False(active.HasActor(11));

        EnemyAttackStartedFact started = new(11, DaggerfallActorIdentity.PlayerEntityId, true, 1, 2) { Feedback = new(true, "sound.3") };
        DaggerfallSiteAppearance.ReactAcross([active, resident], active, started, actors);
        static int Heard(AudioRecorder audio) => audio.Emits.Count + audio.Voices.Count;
        Assert.Equal(0, Heard(activeAudio));
        Assert.Equal(1, Heard(residentAudio));

        // Where no appearance draws the attacker, its attack start is the active site's.
        DaggerfallSiteAppearance.ReactAcross([active], active, started with { OriginatingSimulationStep = 3 }, actors);
        Assert.Equal(1, Heard(activeAudio));

        AttackWhiffedFact whiff = new(12, DaggerfallActorIdentity.PlayerEntityId, true, 1, 4) { Feedback = new(true, "sound.347") };
        DaggerfallSiteAppearance.ReactAcross([active, resident], active, whiff, actors);
        Assert.Equal(2, Heard(activeAudio));
        Assert.Equal(1, Heard(residentAudio));
    }

    [Fact]
    public void The_players_fall_is_heard_by_its_own_sound_beside_the_pain_clip()
    {
        List<string> releases = [];
        AudioRecorder audio = AudioRecorder.Create();
        DaggerfallSiteProfile inputs = MediaInputs(audio: [new("swing", "audio/swing.wav", Hash), new("hit1", "audio/hit.wav", Hash),
            new("sound.91", "audio/swing.wav", Hash, SourceRecordOrdinal: 91)]);
        // A draw of 100 is past the pain clip's chance, so only the fall's own sound is heard.
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), inputs,
            audio.Service, random: KeyedRandomFake.Create(100).Service);

        presentation.ReactPlayerHurt(new(DaggerfallActorIdentity.PlayerEntityId, 0, DaggerfallDamageCause.Effect, 4, 4), "breton", false, 40);
        Assert.Empty(audio.Emits);
        presentation.ReactPlayerHurt(new(DaggerfallActorIdentity.PlayerEntityId, 0, DaggerfallDamageCause.Fall, 4, 4), "breton", false, 40);
        Assert.EndsWith(".sound.91", Assert.Single(audio.Emits).SignalId, StringComparison.Ordinal);
    }

    private static DaggerfallSiteProfile FeedbackInputs(int mobile, bool parry = false, long actor = 11) => MediaInputs(spriteActorId: actor,
        feedback: new(mobile, "sound.10", "sound.11", "sound.12", parry, 0), audio: [
            new("swing", "audio/swing.wav", Hash), new("hit1", "audio/hit.wav", Hash), new("hit2", "audio/hit2.wav", Hash), new("hit3", "audio/hit3.wav", Hash), new("hit4", "audio/hit4.wav", Hash),
            new("sound.10", "audio/swing.wav", Hash), new("sound.11", "audio/swing.wav", Hash), new("sound.12", "audio/swing.wav", Hash),
            new("sound.347", "audio/swing.wav", Hash), new("sound.3", "audio/swing.wav", Hash),
            new("sound.436", "audio/swing.wav", Hash)]);
}
