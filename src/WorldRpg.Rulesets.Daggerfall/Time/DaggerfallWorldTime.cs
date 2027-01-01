using RustyWorlds.Time;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The world's clock: Tamriel's <see cref="DaggerfallCalendar"/> and sub-second carry, driven by Rusty Worlds'
/// <see cref="RustyWorlds.Time.Clock"/>. Ordinary play steps the clock at <see cref="GameSecondsPerRealSecond"/>
/// (also advancing <see cref="Played"/>); rest, travel, prison, training and quest intervals pass through Worlds
/// <see cref="Passage"/>s on the same clock.
/// </summary>
internal sealed class DaggerfallWorldTime : ITimeRules
{
    private double _remainder;

    internal DaggerfallWorldTime(
        DaggerfallCalendar calendar,
        double remainderSeconds,
        double gameSecondsPerRealSecond,
        double initialPlayedSeconds = 0d,
        IEnumerable<Timed>? listeners = null)
    {
        if (!double.IsFinite(gameSecondsPerRealSecond) || gameSecondsPerRealSecond <= 0d)
            throw new ArgumentOutOfRangeException(nameof(gameSecondsPerRealSecond));
        if (!double.IsFinite(initialPlayedSeconds) || initialPlayedSeconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(initialPlayedSeconds));

        Calendar = calendar;
        _remainder = remainderSeconds;
        GameSecondsPerRealSecond = gameSecondsPerRealSecond;
        Clock = new Clock(this, listeners ?? [], new ClockState(calendar.ToAbsoluteSeconds() + remainderSeconds, initialPlayedSeconds))
        {
            Pace = gameSecondsPerRealSecond,
        };
    }

    /// <summary>Shared Rusty Worlds clock backing both play time and elapsed passages (in game seconds).</summary>
    internal Clock Clock { get; }

    /// <summary>How many game seconds one admitted real second buys, from the corpus's tuning.</summary>
    internal double GameSecondsPerRealSecond { get; }

    internal DaggerfallCalendar Calendar { get; private set; }

    /// <summary>The part of a game second not yet applied to the calendar.</summary>
    internal double RemainderSeconds => _remainder;

    /// <summary>Total admitted play seconds tracked by Worlds <see cref="Clock.Played"/> (untouched by rest/travel/prison).</summary>
    internal double Played => Clock.Played;

    /// <summary>The current admitted game time, including the fraction carried between calendar seconds.</summary>
    internal double AbsoluteGameSeconds => Calendar.ToAbsoluteSeconds() + _remainder;

    /// <summary>Reads a simulation slice's minute within the interval admitted by this clock.</summary>
    internal static long MinuteAtAdmittedOffset(DaggerfallCalendar before, double remainderSeconds, double gameSeconds)
    {
        if (!double.IsFinite(gameSeconds) || gameSeconds < 0d) throw new ArgumentOutOfRangeException(nameof(gameSeconds));
        long whole = WholeSeconds(remainderSeconds + gameSeconds);
        return (whole > 0 ? before.Advance(whole, out _) : before).ToAbsoluteSeconds() / 60;
    }

    /// <summary>
    /// Advances by an interval its owner supplies in game seconds through a Worlds <see cref="Passage"/>,
    /// stopping at the first consequence.
    /// </summary>
    internal DaggerfallCalendarAdvance AdvanceInterval(
        long gameSeconds,
        IReadOnlyList<(int Identity, long SecondsFromNow)> consequences,
        string doing = "passing time")
    {
        ArgumentNullException.ThrowIfNull(consequences);
        if (gameSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gameSeconds), gameSeconds, "An interval is not negative; nothing in the corpus shortens the world's clock.");
        }

        // The remainder is already a fraction in [0, 1). An integral interval cannot make it
        // whole. In particular, applying the ordinary-update tolerance here could turn a zero
        // interval into a calendar tick and leave a negative, unsaveable remainder.
        DaggerfallCalendarAdvance advance = Calendar.AdvanceToFirstConsequence(gameSeconds, consequences);
        if (advance.AppliedSeconds > 0)
        {
            Clock.Begin(doing, advance.AppliedSeconds);
            _ = Clock.Pass();
            Calendar = advance.Calendar;
        }
        return advance;
    }

    /// <summary>Advances the clock by an admitted real duration at the given scale through Worlds <see cref="Clock.Step"/>.</summary>
    internal void Advance(double realSeconds)
    {
        if (!double.IsFinite(realSeconds) || realSeconds < 0d) throw new ArgumentOutOfRangeException(nameof(realSeconds));
        if (realSeconds == 0d) return;

        _ = Clock.Step(realSeconds);
        _remainder += realSeconds * GameSecondsPerRealSecond;
        // Three tenths of a second, three times, then a tenth is a whole second by arithmetic but not
        // in binary floating point: the floor is taken with a tolerance, or the clock would lose the
        // second the player watched it earn.
        long whole = WholeSeconds(_remainder);
        if (whole <= 0)
        {
            return;
        }

        Calendar = Calendar.Advance(whole, out _);
        _remainder -= whole;

        // The floor's tolerance can leave a remainder a hair below zero - a nanosecond at most - and the
        // save refuses a negative remainder, so the clock would emit a state it cannot load again. The
        // value is clamped at its source instead: what this clock reports is always a valid fraction,
        // and the refusal of a crafted remainder stays exactly as strict.
        if (_remainder < 0d)
        {
            _remainder = 0d;
        }
    }

    private static long WholeSeconds(double seconds) => checked((long)Math.Floor(seconds + 1e-9));
}
