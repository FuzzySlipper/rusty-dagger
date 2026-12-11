using System.Reflection;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class QuestFoeCurseTests
{
    private const string Curse = "disease-calirons-curse";
    private const long Player = DaggerfallActorIdentity.PlayerEntityId;

    [Fact]
    public void The_curses_spectres_lay_Calirons_Curse_on_a_new_character_instead_of_harming_them()
    {
        using var f = new SanguineRoseSessionTests.Fixture(definitions: TestPayload.Definitions, random: CurseRandom.Create());
        var s = f.Session;
        Assert.Equal(1, s.State.Actors.Player.Progression.Level);
        StartCurse(f);
        long spectre = Spectre(s);
        Track health = s.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value));
        double whole = health.Current;

        // Blow after blow takes no health; one of them lays the curse, past a new character's immunity to disease.
        int blows = Batter(s, spectre, health, whole);
        Assert.InRange(blows, 1, 200);
        Assert.Single(s.State.Effects.Active, effect => effect.Definition.Key == Curse);
        Assert.Contains(s.HudFrames.ReadActiveEffects(), row => row.Name == "Disease calirons curse");

        // A cursed player is not cursed again by it, and still takes no harm.
        for (int blow = 0; blow < 20; blow++) Strike(s, spectre);
        Assert.Equal(whole, health.Current);
        Assert.Single(s.State.Effects.Active, effect => effect.Definition.Key == Curse);

        // It keeps through a save, takes strength, agility and speed as the days pass, and a cure ends it.
        using var restored = f.Restore();
        Assert.Single(restored.State.Effects.Active, effect => effect.Definition.Key == Curse);
        int strength = Attribute(restored, DaggerfallMechanicsIds.Strength);
        for (int day = 0; day < 2; day++) restored.AdvanceElapsedTime(DaggerfallCalendar.SecondsPerDay);
        Assert.True(Attribute(restored, DaggerfallMechanicsIds.Strength) < strength);
        Assert.Equal(1, restored.Diseases.Cure(DaggerfallClassicDisease.CalironsCurse));
        Assert.DoesNotContain(restored.State.Effects.Active, effect => effect.Definition.Key == Curse);
        Assert.Equal(strength, Attribute(restored, DaggerfallMechanicsIds.Strength));
    }

    [Fact]
    public void A_ghost_no_quest_raised_harms_as_it_always_has()
    {
        using var f = new SanguineRoseSessionTests.Fixture(definitions: TestPayload.Definitions);
        var s = f.Session;
        StartCurse(f);
        long ghost = s.SpawnActor("ghost", new(new(2, 0, 2), 0));
        Track health = s.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value));
        double whole = health.Current;
        for (int blow = 0; blow < 40 && health.Current == whole; blow++) Strike(s, ghost);
        Assert.True(health.Current < whole);
        Assert.DoesNotContain(s.State.Effects.Active, effect => effect.Definition.Key == Curse);
    }

    /// <summary>Strikes the player with the spectre until it curses them, checking no blow takes health; the blows it took.</summary>
    private int Batter(DaggerfallSession s, long spectre, Track health, double whole)
    {
        for (int blow = 1; blow <= 200; blow++)
        {
            Strike(s, spectre);
            Assert.Equal(whole, health.Current);
            if (s.State.Effects.Active.Any(effect => effect.Definition.Key == Curse)) return blow;
        }
        return int.MaxValue;
    }

    private ulong _step = 13;

    /// <summary>One landed natural blow from <paramref name="attacker"/>, a game second after the last.</summary>
    private void Strike(DaggerfallSession s, long attacker)
    {
        s.AdvanceElapsedTime(1);
        s.Touches(Player);
        var facts = Facts(s);
        _step += 600;
        Assert.True(s.State.Kit.AttackExecution.Start(new(attacker, Player, 7, _step, .125, true), facts));
        s.State.Kit.AttackExecution.ApplyImpacts([new(attacker, Player, 7, _step, false)], 7, facts);
    }

    private static int Attribute(DaggerfallSession s, DaggerfallStatId id) =>
        (int)s.State.Actors.Player.Stats.GetStat(StatId.Parse(id.Value)).Value;

    /// <summary>Starts the Curse of Daggerfall, its place bound where the player stands.</summary>
    private static void StartCurse(SanguineRoseSessionTests.Fixture f)
    {
        var site = TestPayload.Definitions.Locations.Records.Single(value => value.Id == f.Inputs.Site);
        f.Session.State.Quests.Start(new("curse", "S0000977.txt", "S0000977", DaggerfallQuestLifecycle.Active, null,
            [new("daggerfall", DaggerfallQuestResourceBinding.Place(new(site.Region, site.Index)) with { PlaceSelection = new(f.Inputs.ProfileKind, site.MapId) })], []));
    }

    /// <summary>Runs the night until the curse raises a ghost or wraith, and returns it.</summary>
    private static long Spectre(DaggerfallSession s)
    {
        for (int minute = 0; minute < 180; minute++)
        {
            s.AdvanceElapsedTime(60);
            var raised = s.State.Quests.Capture().Instances.Single(value => value.SourceFile == "S0000977.txt").Resources
                .Where(resource => resource.Symbol != "lysandus" && resource.SelectedFoe is not null)
                .SelectMany(resource => resource.Binding.ActorIds).Where(id => s.State.Actors.TryGet(id, out _)).ToArray();
            if (raised.Length > 0) return raised[0];
        }
        throw new InvalidOperationException("The curse raised no ghost or wraith in three hours of night.");
    }

    private static FactBuffer<IProductFact> Facts(DaggerfallSession s) =>
        (FactBuffer<IProductFact>)typeof(DaggerfallSession).GetField("_facts", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(s)!;

    /// <summary>
    /// The session's rolls, but a curse's chance spread over its keys as a real draw is, and every disease saving throw
    /// failed, so a laid curse is admitted.
    /// </summary>
    internal class CurseRandom : SessionRandom
    {
        internal new static IRandomService Create() => DispatchProxy.Create<IRandomService, CurseRandom>();
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) =>
            method?.Name == nameof(IRandomService.DrawKeyed) && arguments![0] is KeyedRngRequest request
                ? request.Scope == DaggerfallQuestFoeCurses.RandomScope ? new KeyedRngReceipt(request.Minimum + (long)(Spread(request.Key) % (ulong)(request.Maximum - request.Minimum + 1)))
                : request.Key.StartsWith("resist:", StringComparison.Ordinal) ? new KeyedRngReceipt(request.Maximum)
                : base.Invoke(method, arguments)
                : base.Invoke(method, arguments);

        private static ulong Spread(string key)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in key) hash = unchecked((hash ^ c) * 1099511628211UL);
            return hash;
        }
    }
}
