using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Rulesets.Daggerfall.Policies;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallStatsSaveBoundaryTests
{
    /// <summary>A person whose stats read as unchanged is left out of the save, so any change has to show.</summary>
    [Fact]
    public void Any_change_to_an_actors_stats_shows_and_taking_it_back_does_not()
    {
        EntityId owner = new(7);
        StatsComponent stats = TestSessions.HealthyMechanics();
        DaggerfallStatsSave saved = DaggerfallStatsSaveBoundary.Capture(stats, owner);
        Assert.True(DaggerfallStatsSaveBoundary.Unchanged(stats, owner, saved));

        foreach (Stat stat in stats.Stats.Values)
        {
            double value = stat.BaseValue, maximum = stat.Maximum, quantum = stat.Quantum;
            Shows(() => stat.BaseValue = value == 0 ? 1 : value - 1, () => stat.BaseValue = value);
            Shows(() => stat.SetBounds(stat.Minimum, 5000), () => stat.SetBounds(stat.Minimum, maximum));
            Shows(() => stat.SetQuantization(quantum + 1, stat.Rounding), () => stat.SetQuantization(quantum, stat.Rounding));
            StatModifierHandle? handle = null;
            Shows(() => handle = stat.AddModifier(1), () => stat.RemoveModifier(handle!));
        }
        foreach (Track track in stats.Tracks.Values)
        {
            double current = track.Current;
            Shows(() => track.SetCurrent(current - 1), () => track.SetCurrent(current));
        }
        Stat health = stats.GetTrack(TrackId.Parse("health")).Maximum;
        StatSource source = DaggerfallLevelUpHealthSource.Create(owner, 2, 7);
        Shows(() => health.SetSources(source.Contributions[0].Stat, [source]), () => health.RemoveSource(source.Identity));

        health.SetSources(source.Contributions[0].Stat, [source]);
        saved = DaggerfallStatsSaveBoundary.Capture(stats, owner);
        Assert.True(DaggerfallStatsSaveBoundary.Unchanged(stats, owner, saved));
        Shows(() => health.RemoveSource(source.Identity), () => health.SetSources(source.Contributions[0].Stat, [source]));

        stats.AddStat(StatId.Parse("another"), new Stat(1));
        Assert.False(DaggerfallStatsSaveBoundary.Unchanged(stats, owner, saved));

        void Shows(Action change, Action back)
        {
            Dictionary<Track, double> tracks = stats.Tracks.Values.ToDictionary(track => track, track => track.Current);
            change();
            Assert.False(DaggerfallStatsSaveBoundary.Unchanged(stats, owner, saved));
            back();
            foreach ((Track track, double current) in tracks) track.SetCurrent(current);
            Assert.True(DaggerfallStatsSaveBoundary.Unchanged(stats, owner, saved));
        }
    }
}
