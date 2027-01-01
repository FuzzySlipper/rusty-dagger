using RustyWorlds.Weather;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallWeatherTests
{
    [Fact]
    public void Source_odds_cover_all_rolls_and_snow_free_climates_remain_snow_free()
    {
        var tuning = DaggerfallWeatherTuning.Classic.Validate();
        foreach (DaggerfallSeason season in Enum.GetValues<DaggerfallSeason>())
        {
            for (int group = 0; group < 6; group++)
            {
                var patterns = Enumerable.Range(0, 100).Select(roll => tuning.Select(group, season, roll)).ToArray();
                foreach (DaggerfallWeatherKind weather in Enum.GetValues<DaggerfallWeatherKind>())
                    Assert.Equal(tuning.Odds[group * 4 + (int)season][(int)weather], patterns.Count(value => value == weather));
                if (group is 0 or 2 or 4) Assert.DoesNotContain(DaggerfallWeatherKind.Snow, patterns);
            }
        }
        Assert.Equal(3, DaggerfallWeatherState.ClimateGroup(223));
        Assert.Equal(0, DaggerfallWeatherState.ClimateGroup(225));
        Assert.Equal(1, DaggerfallWeatherState.ClimateGroup(230));
        Assert.Equal(2, DaggerfallWeatherState.ClimateGroup(227));
        Assert.Equal(4, DaggerfallWeatherState.ClimateGroup(229));
        Assert.Equal(5, DaggerfallWeatherState.ClimateGroup(232));
    }

    [Fact]
    public void Moving_worlds_fronts_change_over_time_vary_by_place_and_restore_without_extra_draws()
    {
        var random = KeyedRandomFake.Create(42);
        var calendar = new DaggerfallCalendar(405, 5, 10, 8, 0, 0);
        var weather = new DaggerfallWeatherState(random.Service, DaggerfallWeatherTuning.Classic, calendar);
        int initialDraws = random.Requests.Count;
        Assert.Equal(3, initialDraws); // seed lo, seed hi, prevailing wind

        // Across 10 days of moving fronts in Woodlands/Rainforest, more than one weather kind passes overhead.
        HashSet<DaggerfallWeatherKind> observedOverTime = [];
        for (int h = 0; h < 240; h += 4)
        {
            calendar = calendar.Advance(DaggerfallCalendar.SecondsPerMinute * 60L * 4L, out _);
            weather.Advance(calendar, 4d);
            observedOverTime.Add(weather.At(2 * 400_000d, 0d));
        }
        Assert.True(observedOverTime.Count >= 2, "Moving fronts should vary weather across time.");
        Assert.Equal(initialDraws, random.Requests.Count);

        // Save and restore reproduces exact fronts with zero additional random draws.
        var saved = weather.Capture();
        int beforeRestore = random.Requests.Count;
        var restored = new DaggerfallWeatherState(random.Service, DaggerfallWeatherTuning.Classic, calendar, saved);
        Assert.Equal(beforeRestore, random.Requests.Count);
        Assert.Equal(weather.At(2 * 400_000d, 0d), restored.At(2 * 400_000d, 0d));
        Assert.Equal(weather.Conditions(226), restored.Conditions(226));
        Assert.Equal(weather.SkyVariant(226), restored.SkyVariant(226));
    }

    [Fact]
    public void Forced_weather_uses_worlds_pushed_fronts_drives_lightning_and_survives_save()
    {
        var calendar = new DaggerfallCalendar(405, 5, 10, 8, 0, 0);
        var weather = new DaggerfallWeatherState(RandomMinimum.Create(), DaggerfallWeatherTuning.Classic, calendar);
        weather.Force(DaggerfallWeatherKind.Thunder);
        Assert.Equal(DaggerfallWeatherKind.Thunder, weather.ForClimate(226));
        Assert.Equal(DaggerfallWeatherKind.Thunder, weather.At(12_000d, -8_000d));

        // Worlds Lightning produces deterministic strikes under the forced Thunder front.
        List<Strike> strikes = [];
        weather.Lightning.Between(0d, 0d, 15_000d, weather.CurrentGameSeconds, weather.CurrentGameSeconds + 3600d, strikes);
        Assert.NotEmpty(strikes);

        var saved = weather.Capture();
        Assert.Equal(DaggerfallWeatherKind.Thunder, saved.ForcedKind);
        var restored = new DaggerfallWeatherState(RandomMinimum.Create(), DaggerfallWeatherTuning.Classic, calendar, saved);
        Assert.Equal(DaggerfallWeatherKind.Thunder, restored.ForClimate(226));

        // After 24h the forced front expires and natural fronts resume.
        calendar = calendar.Advance(DaggerfallCalendar.SecondsPerDay + 60L, out _);
        restored.Advance(calendar, 24.02d);
        Assert.Null(restored.Capture().ForcedKind);
    }

    [Fact]
    public void Rain_soaks_the_ground_through_and_it_dries_slowly_after()
    {
        var tuning = DaggerfallWeatherTuning.Classic;
        var calendar = new DaggerfallCalendar(405, 5, 10, 8, 0, 0);
        var weather = new DaggerfallWeatherState(RandomMinimum.Create(), tuning, calendar);
        weather.Force(DaggerfallWeatherKind.Rain);
        weather.Advance(calendar, tuning.SoakHours / 2);
        Assert.Equal(.5f, weather.Conditions(226).Wet, .001f);
        weather.Advance(calendar, tuning.SoakHours);
        Assert.Equal(1, weather.Conditions(226).Wet);
        weather.Force(DaggerfallWeatherKind.Sunny);
        weather.Advance(calendar, tuning.DryHours / 4);
        Assert.Equal(.75f, weather.Conditions(226).Wet, .001f);
    }

    [Fact]
    public void Snow_settles_lies_through_winter_and_melts_after_it()
    {
        var tuning = DaggerfallWeatherTuning.Classic;
        var winter = new DaggerfallCalendar(405, 11, 10, 8, 0, 0);
        Assert.Equal(DaggerfallSeason.Winter, winter.Season);
        var weather = new DaggerfallWeatherState(RandomMinimum.Create(), tuning, winter);
        weather.Force(DaggerfallWeatherKind.Snow);
        weather.Advance(winter, tuning.SnowHours);
        Assert.Equal(1, weather.Conditions(226).Snow);
        weather.Force(DaggerfallWeatherKind.Sunny);
        weather.Advance(winter, 100);
        Assert.Equal(1, weather.Conditions(226).Snow);
        var spring = new DaggerfallCalendar(405, 2, 10, 8, 0, 0);
        Assert.NotEqual(DaggerfallSeason.Winter, spring.Season);
        weather.Advance(spring, tuning.MeltHours / 2);
        Assert.Equal(.5f, weather.Conditions(226).Snow, .001f);
    }

    [Fact]
    public void Conditions_state_each_weathers_fall_and_wind_and_a_climates_own_ground()
    {
        var tuning = DaggerfallWeatherTuning.Classic;
        var calendar = new DaggerfallCalendar(405, 5, 10, 8, 0, 0);
        var weather = new DaggerfallWeatherState(RandomMinimum.Create(), tuning, calendar);
        foreach (DaggerfallWeatherKind kind in Enum.GetValues<DaggerfallWeatherKind>())
        {
            weather.Force(kind);
            DaggerfallWeatherConditions conditions = weather.Conditions(226);
            Assert.Equal(kind, conditions.Kind);
            Assert.Equal(tuning.Falling[(int)kind], conditions.Falling);
            Assert.Equal(tuning.Wind[(int)kind], conditions.Wind);
            bool falls = kind is DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Thunder or DaggerfallWeatherKind.Snow;
            Assert.Equal(falls, conditions.Falling > 0);
        }
        Assert.True(tuning.Wind[(int)DaggerfallWeatherKind.Thunder] > tuning.Wind[(int)DaggerfallWeatherKind.Rain]);
    }

    [Fact]
    public void Ground_and_wind_survive_a_save()
    {
        var calendar = new DaggerfallCalendar(405, 5, 10, 8, 0, 0);
        var random = KeyedRandomFake.Create(50);
        var weather = new DaggerfallWeatherState(random.Service, DaggerfallWeatherTuning.Classic, calendar);
        weather.Force(.4f, .7f);
        var saved = weather.Capture();
        var restored = new DaggerfallWeatherState(random.Service, DaggerfallWeatherTuning.Classic, calendar, saved);
        Assert.Equal(weather.Conditions(226), restored.Conditions(226));
        Assert.Equal(.4f, restored.Conditions(226).Wet);
        Assert.Equal(.7f, restored.Conditions(226).Snow);
        Assert.Throws<ArgumentException>(() => new DaggerfallWeatherState(random.Service, DaggerfallWeatherTuning.Classic, calendar,
            saved with { Wet = [2, 0, 0, 0, 0, 0] }));
        Assert.Throws<ArgumentException>(() => new DaggerfallWeatherState(random.Service, DaggerfallWeatherTuning.Classic, calendar,
            saved with { WindDegrees = 360 }));
    }

    [Fact]
    public void Malformed_weather_save_or_tuning_refuses_restore()
    {
        var calendar = DaggerfallCalendar.Start;
        Assert.Throws<ArgumentException>(() => new DaggerfallWeatherState(RandomMinimum.Create(),
            DaggerfallWeatherTuning.Classic, calendar, new(0UL, [], new float[6], 0)));
        Assert.Throws<ArgumentException>(() => new DaggerfallWeatherState(RandomMinimum.Create(),
            DaggerfallWeatherTuning.Classic, calendar, new(0UL, new float[6], new float[6], 0) { ForcedKind = DaggerfallWeatherKind.Rain }));
        var malformed = DaggerfallWeatherTuning.Classic with { Odds = [] };
        Assert.Throws<ArgumentException>(() => malformed.Validate());
    }

    [Fact]
    public void Admitted_daylight_curve_and_weather_scale_cover_dawn_noon_dusk_and_winter()
    {
        var tuning = DaggerfallWeatherTuning.Classic;
        var noon = new DaggerfallCalendar(405, 5, 0, 12, 0, 0);
        Assert.Equal(0f, tuning.Daylight(noon with { Hour = 6 }, DaggerfallWeatherKind.Sunny));
        Assert.Equal(.36f, tuning.Daylight(noon with { Hour = 6, Minute = 57, Second = 36 }, DaggerfallWeatherKind.Sunny), 5);
        Assert.Equal(.9f, tuning.Daylight(noon, DaggerfallWeatherKind.Sunny), 5);
        Assert.Equal(.36f, tuning.Daylight(noon with { Hour = 17, Minute = 2, Second = 24 }, DaggerfallWeatherKind.Sunny), 5);
        Assert.Equal(0f, tuning.Daylight(noon with { Hour = 18 }, DaggerfallWeatherKind.Sunny));
        Assert.Equal(.9f * .4f, tuning.Daylight(noon, DaggerfallWeatherKind.Thunder), 5);
        Assert.Equal(.9f * .65f, tuning.Daylight(noon with { Month = 0 }, DaggerfallWeatherKind.Sunny), 5);
        Assert.Equal(.9f * .6f, tuning.Daylight(noon with { Month = 0 }, DaggerfallWeatherKind.Rain), 5);
        Assert.Equal(.4f, tuning.Sunlight(DaggerfallSeason.Summer, DaggerfallWeatherKind.Thunder));
        Assert.Equal(.65f, tuning.Sunlight(DaggerfallSeason.Winter, DaggerfallWeatherKind.Sunny));
    }
}
