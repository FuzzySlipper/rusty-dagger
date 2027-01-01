using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using WorldRpg.Kit.Actors;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Rusty Worlds <see cref="RustyWorlds.Noticing.Noticing"/> and <see cref="Sides"/> backing Daggerfall enemy senses:
/// Stealth skill, crouching, ambient lighting, weather, sound, shut doors, pack alert cries, illusions, and first-contact
/// language pacification.
/// </summary>
public sealed class DaggerfallEnemyNoticingTests
{
    [Fact]
    public void Stealth_crouching_darkness_and_weather_reduce_Worlds_Noticing_sight_rate()
    {
        DaggerfallEnemyPerceptionContext dayStanding = Context();
        float baseline = DaggerfallEnemyNoticing.SightBrings(15d, 1d, dayStanding);
        float crouched = DaggerfallEnemyNoticing.SightBrings(15d, 1d, dayStanding with { TargetCrouched = true });
        float dark = DaggerfallEnemyNoticing.SightBrings(15d, 1d, dayStanding with { AmbientLight = 0.15f });
        float foggy = DaggerfallEnemyNoticing.SightBrings(15d, 1d, dayStanding with { Weather = DaggerfallWeatherKind.Fog });
        float skilled = DaggerfallEnemyNoticing.SightBrings(15d, 1d, dayStanding with { StealthSkill = 90 });

        Assert.True(baseline > crouched);
        Assert.True(baseline > dark);
        Assert.True(baseline > foggy);
        Assert.True(baseline > skilled);
        // Combined night + crouch + high Stealth drops below the Worlds fading floor at 20m -> never noticed.
        float hidden = DaggerfallEnemyNoticing.SightBrings(20d, 1d,
            dayStanding with { TargetCrouched = true, AmbientLight = 0.15f, StealthSkill = 90, Weather = DaggerfallWeatherKind.Rain });
        Assert.True(hidden <= DaggerfallEnemyNoticing.DefaultTaking.Fades);
    }

    [Fact]
    public void Sneaking_accumulates_awareness_gradually_and_trains_Stealth_when_undetected()
    {
        DaggerfallEnemyNoticing noticing = new();
        DaggerfallEnemyPerceptionMemory memory = new();
        // Crouched in dim light with high Stealth at 8m: does not notice on tick 1, builds up over seconds.
        DaggerfallEnemyPerceptionContext sneaking = Context() with
        {
            TargetCrouched = true,
            AmbientLight = 0.35f,
            StealthSkill = 80,
            Noise = 0.2d,
            TargetMovingLessThanHalfSpeed = true,
        };

        DaggerfallEnemyPerceptionDecision first = noticing.Evaluate(2000, memory, Pair(PerceptionPairKind.Visible, 8d), sneaking, 1f / 60f);
        Assert.False(first.Detected);
        Assert.True(first.StealthCheckAttempted);
        Assert.Equal(DaggerfallSkillUseReason.StealthCheck, Assert.Single(first.SkillUses).Reason);
        Assert.True(memory.AwarenessProgress > 0f && memory.AwarenessProgress < 1f);

        // Same game minute does not double-record Stealth skill use.
        DaggerfallEnemyPerceptionDecision second = noticing.Evaluate(2000, memory, Pair(PerceptionPairKind.Visible, 8d), sneaking, 1f / 60f);
        Assert.Empty(second.SkillUses);

        // Staying in view long enough fills awareness to full detection.
        DaggerfallEnemyPerceptionDecision later = second;
        for (int i = 0; i < 600 && !later.Detected; i++)
            later = noticing.Evaluate(2000, memory, Pair(PerceptionPairKind.Visible, 8d), sneaking, 0.1f);
        Assert.True(later.Detected);
        Assert.True(later.InSight);
    }

    [Fact]
    public void A_struck_actor_knows_its_attacker_immediately_until_provocation_lapses()
    {
        DaggerfallEnemyNoticing noticing = new();
        DaggerfallEnemyPerceptionMemory memory = new() { ProvokedUntilMinute = Context().GameMinute };

        Assert.True(noticing.Evaluate(2000, memory, Pair(PerceptionPairKind.Occluded), Context()).InSight);

        memory.ProvokedUntilMinute = Context().GameMinute - 1;
        Assert.False(noticing.Evaluate(2000, memory, Pair(PerceptionPairKind.Occluded), Context()).InSight);
    }

    [Fact]
    public void Illusion_effects_and_true_sight_gate_noticing()
    {
        DaggerfallEnemyNoticing noticing = new();
        DaggerfallEnemyPerceptionMemory memory = new();
        DaggerfallEnemyPerceptionContext invisible = Context() with { TargetInvisible = true };

        DaggerfallEnemyPerceptionDecision blocked = noticing.Evaluate(2000, memory, Pair(PerceptionPairKind.Visible), invisible);
        Assert.True(blocked.BlockedByIllusion);
        Assert.False(blocked.Detected);

        DaggerfallEnemyPerceptionDecision blendingBreak = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.Visible),
            Context() with { TargetBlending = true, RollPercent = _ => 7 });
        Assert.True(blendingBreak.InSight);

        DaggerfallEnemyPerceptionDecision blendingBlock = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.Visible),
            Context() with { TargetBlending = true, RollPercent = _ => 8 });
        Assert.True(blendingBlock.BlockedByIllusion);

        DaggerfallEnemyPerceptionDecision shadeBreak = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.Visible),
            Context() with { TargetShade = true, RollPercent = _ => 3 });
        Assert.True(shadeBreak.InSight);

        DaggerfallEnemyPerceptionDecision trueSight = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.Visible),
            Context() with { TargetInvisible = true, EnemySeesThroughInvisibility = true, RollPercent = _ => 99 });
        Assert.True(trueSight.InSight);
    }

    [Fact]
    public void Footsteps_are_heard_out_of_sight_when_loud_and_blocked_by_shut_doors_or_high_Stealth()
    {
        DaggerfallEnemyNoticing noticing = new();

        // Loud runner behind an enemy's back at 8m is heard.
        DaggerfallEnemyPerceptionDecision heard = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.FacingRejected, 8d),
            Context() with { Noise = 4d, TargetMovingLessThanHalfSpeed = false });
        Assert.True(heard.InEarshot);
        Assert.True(heard.Detected);

        // Shut door (SoundCarries = false) blocks hearing even at 4m.
        DaggerfallEnemyPerceptionDecision behindDoor = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.Occluded, 4d),
            Context() with { Noise = 4d, SoundCarries = () => false });
        Assert.False(behindDoor.InEarshot);
        Assert.False(behindDoor.Detected);

        // Crouched + high Stealth + rain at 8m stays unheard.
        DaggerfallEnemyPerceptionDecision quiet = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.FacingRejected, 8d),
            Context() with { Noise = 1.5d, TargetCrouched = true, TargetMovingLessThanHalfSpeed = true, StealthSkill = 90, Weather = DaggerfallWeatherKind.Rain });
        Assert.False(quiet.InEarshot);
        Assert.False(quiet.Detected);
    }

    [Fact]
    public void Pack_call_alerts_nearby_eligible_allies_through_Worlds_Knowledge()
    {
        DaggerfallEnemyNoticing noticing = new();
        IReadOnlyList<long> alerted = noticing.CallPack(100, Vector3.Zero, DaggerfallActorIdentity.PlayerEntityId, new(0, 0, 5),
        [
            (101, new(5, 0, 0), true),
            (102, new(40, 0, 0), true),  // out of pack call radius
            (103, new(4, 0, 0), false),  // ineligible (e.g. LairTruce or other faction)
        ]);

        Assert.Equal([101L], alerted);
        Assert.NotEmpty(noticing.Knowledge.Of("actor:101", 0d));
    }

    [Fact]
    public void Pacification_changes_hostility_and_records_language_skill_uses()
    {
        DaggerfallEnemyNoticing noticing = new();
        DaggerfallEnemyPerceptionDecision success = noticing.Evaluate(2000, new(), Pair(PerceptionPairKind.Visible),
            Context() with { LanguageSkill = DaggerfallSkills.Orcish, LanguageSkillValue = 100, Personality = 100, RollPercent = _ => 0 });
        Assert.True(success.Pacified);
        Assert.False(success.PursuitVisible);
        Assert.Equal(DaggerfallSkillUseReason.PacificationSucceeded, Assert.Single(success.SkillUses).Reason);

        DaggerfallEnemyPerceptionDecision etiquetteFail = noticing.Evaluate(2001, new(), Pair(PerceptionPairKind.Visible),
            Context() with { LanguageSkill = DaggerfallSkills.Etiquette, TargetWeaponSheathed = false, RollPercent = _ => 199 });
        Assert.False(etiquetteFail.Pacified);
        Assert.DoesNotContain(etiquetteFail.SkillUses, use => use.Reason == DaggerfallSkillUseReason.PacificationFailed);

        DaggerfallEnemyPerceptionDecision orcishFail = noticing.Evaluate(2002, new(), Pair(PerceptionPairKind.Visible),
            Context() with { LanguageSkill = DaggerfallSkills.Orcish, TargetWeaponSheathed = false, RollPercent = _ => 199 });
        Assert.Equal(DaggerfallSkillUseReason.PacificationFailed, Assert.Single(orcishFail.SkillUses).Reason);
    }

    [Fact]
    public void Worlds_Sides_and_Roster_govern_faction_attitudes_grudges_and_sleeping_when_far()
    {
        using DaggerfallWorldsActors worlds = new(TestPayload.Definitions.CreatureFactions);
        Assert.Equal(Attitude.Friendly, worlds.AttitudeOf(10, "spriggans", 11, "nymphs"));
        Assert.Equal(Attitude.Hostile, worlds.AttitudeOf(10, "orcs", 12, "undead"));
        Assert.Equal(Attitude.Neutral, worlds.AttitudeOf(10, "vermin", 12, "undead"));
        Assert.True(worlds.AreHostile(10, "orcs", DaggerfallActorIdentity.PlayerEntityId, "player-ally"));
        // Personal grudge overrides faction attitude: pacified orc is friendly to player, forced-hostile ally turns hostile.
        Assert.False(worlds.AreHostile(10, "orcs", DaggerfallActorIdentity.PlayerEntityId, "player-ally", observerPacified: true));
        Assert.True(worlds.AreHostile(20, "player-ally", DaggerfallActorIdentity.PlayerEntityId, "player-ally", observerForcedHostile: true));

        // Sleeping when far via Worlds Roster.
        worlds.Sync(10, "orcs", new(200, 0, 0), 0f, sleeping: true);
        Assert.True(worlds.IsAsleep(10));
        worlds.Sync(10, "orcs", new(10, 0, 0), 0f, sleeping: false);
        Assert.False(worlds.IsAsleep(10));
    }

    [Fact]
    public void Typed_effect_projection_supplies_perception_meaning_until_effect_end()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(DaggerfallActorIdentity.PlayerEntityId, new EntityTypeId("player"), Stats(), "health", DaggerfallActorFactory.PlayerCapabilities);
        DaggerfallEffectCatalog catalog = new(
        [
            new DaggerfallEffectDefinition(
                "typed-concealment",
                "typed-concealment",
                SecondDose.Beside,
                Perception: new DaggerfallPerceptionEffectState(
                    Invisible: true,
                    ComprehendLanguagesBonus: 7)),
        ]);
        using DaggerfallEffects effects = new(actors, catalog);
        using JsonDocument state = JsonDocument.Parse("{}");
        _ = effects.Start(new DaggerfallEffectRequest("typed-concealment-instance", "typed-concealment", "test-source",
            null, DaggerfallActorIdentity.PlayerEntityId, "test", null, null, 1, 2, state.RootElement));

        DaggerfallPerceptionEffectState active = effects.PerceptionFor(DaggerfallActorIdentity.PlayerEntityId);
        Assert.True(active.Invisible);
        Assert.Equal(7, active.ComprehendLanguagesBonus);
        Assert.True(effects.Cancel(EffectInstanceId.Parse("typed-concealment-instance")));
        Assert.Equal(default, effects.PerceptionFor(DaggerfallActorIdentity.PlayerEntityId));
    }

    private static DaggerfallEnemyPerceptionContext Context() =>
        DaggerfallEnemyPerceptionContext.Default(gameMinute: 0);

    private static PerceptionPair Pair(PerceptionPairKind kind, double distance = 1d) =>
        new(2000, (ulong)DaggerfallActorIdentity.PlayerEntityId, distance,
            kind == PerceptionPairKind.Visible ? 1d : 0d,
            kind,
            kind == PerceptionPairKind.Occluded ? 0d : 1d);

    private static StatsComponent Stats()
    {
        Stat maximum = new(100);
        StatsComponent stats = new();
        stats.AddStat(StatId.Parse(DaggerfallMechanicsIds.HealthMaximum.Value), maximum);
        stats.AddTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value), new Track(maximum, 100, 0));
        return stats;
    }
}
