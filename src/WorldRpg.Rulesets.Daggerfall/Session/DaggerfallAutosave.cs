using System.Text.Json;
using RustyWorlds.Saving;
using WorldRpg.Kit;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>How often the game saves itself, in play time.</summary>
/// <param name="EveryMinutes">How long after the last save of any kind the next one is due without another reason.</param>
/// <param name="LeastMinutesApart">The shortest time between two, whatever they are for.</param>
internal sealed record DaggerfallAutosaveTuning(double EveryMinutes, double LeastMinutesApart)
{
    internal static DaggerfallAutosaveTuning Default { get; } = new(10, 2);

    internal static DaggerfallAutosaveTuning Read(JsonElement root)
    {
        double every = root.GetProperty("everyMinutes").GetDouble(), apart = root.GetProperty("leastMinutesApart").GetDouble();
        return double.IsFinite(every) && double.IsFinite(apart) && every > 0 && apart > 0
            ? new(every, apart)
            : throw new InvalidOperationException("Autosave tuning 'everyMinutes' and 'leastMinutesApart' must be positive.");
    }
}

/// <summary>
/// The game saving itself: Worlds' <see cref="Autosave"/> says when, this gives it Dagger's reasons and words, takes the
/// save at that moment and keeps it until the Host fetches it to write. The Host's word on how that went comes back here.
/// </summary>
/// <param name="isOn">The player's switch.</param>
/// <param name="capture">Takes the game as it stands.</param>
/// <param name="badMoments">What a save would break off or not keep, or nobody wants to come back to.</param>
/// <param name="say">Tells the player.</param>
internal sealed class DaggerfallAutosave
{
    /// <summary>The reasons, as the list of saves names them.</summary>
    internal const string Playing = "while playing", Arriving = "after a journey", Dungeon = "at a dungeon's door",
        Journey = "before a journey", Rest = "before a rest", Quitting = "on quitting";

    /// <summary>How long the sign stands, in seconds: a save is written in a few hundredths of one, too short to read.</summary>
    private const double SignSeconds = 1.5;

    private readonly Autosave _due;
    private readonly Func<(RulesetSavePayload Payload, SaveDescription Description)> _capture;
    private readonly Func<bool> _isOn;
    private readonly Action<string> _say;
    private SessionAutosave? _taken;
    private double _sign;
    private bool _failed;

    internal DaggerfallAutosave(DaggerfallAutosaveTuning tuning, Func<bool> isOn,
        Func<(RulesetSavePayload Payload, SaveDescription Description)> capture,
        IEnumerable<(string Name, Func<bool> IsNow)> badMoments, Action<string> say)
    {
        (_isOn, _capture, _say) = (isOn, capture, say);
        _due = new Autosave(tuning.LeastMinutesApart * 60, isOn);
        _due.Every(Playing, () => tuning.EveryMinutes * 60);
        foreach (string reason in (string[])[Arriving, Dungeon, Journey, Rest, Quitting]) _due.For(reason);
        foreach ((string name, Func<bool> isNow) in badMoments) _due.NotWhile(name, isNow);
    }

    /// <summary>Whether the sign that the game is being saved shows.</summary>
    internal bool Shows => _sign > 0;

    /// <summary>
    /// Whether quitting now saves the game first. Not once a save could not be written: the player is asked then, since
    /// the next would hardly fare better.
    /// </summary>
    internal bool SavesOnQuitting => _isOn() && !_failed && _due.NotNow is null;

    /// <summary>The bad moment that keeps the game from being saved now, or null in a good one.</summary>
    internal string? NotNow => _due.NotNow;

    /// <summary>Play has gone on by this many seconds.</summary>
    internal void Passed(double seconds) => _due.Passed(seconds);

    /// <summary>A save is due for this reason, at the next good moment.</summary>
    internal void Ask(string reason) => _due.Ask(reason);

    /// <summary>Takes one now or not at all, since the hours are about to pass.</summary>
    internal void Before(string reason) => Take(_due.Now(reason));

    /// <summary>The look once an update, after everything in it is done.</summary>
    /// <param name="seconds">The real seconds since the last look, for the sign.</param>
    internal void Look(double seconds)
    {
        _sign = Math.Max(0, _sign - seconds);
        Take(_due.Look());
    }

    /// <summary>The last save before the game closes, or null when none is made: the player was asked instead.</summary>
    internal SessionAutosave? OnQuitting()
    {
        if (!SavesOnQuitting) return null;
        Take(_due.Now(Quitting, evenSoSoon: true));
        return Fetch();
    }

    /// <summary>Hands the save that was taken to whoever writes it, once.</summary>
    internal SessionAutosave? Fetch()
    {
        SessionAutosave? taken = _taken;
        _taken = null;
        return taken;
    }

    /// <summary>The save last fetched is written, or could not be, which the player hears once until one works again.</summary>
    internal void Ended(bool written)
    {
        _failed = !written;
        if (written) { _due.Written(); return; }
        _sign = 0;
        if (_due.NotWritten()) _say("The game couldn't save itself. What was saved before is still there.");
    }

    /// <summary>The player has saved, begun or loaded a game: nothing is due.</summary>
    internal void SavedByHand()
    {
        _failed = false;
        _due.SavedByHand();
    }

    private void Take(IReadOnlyList<string>? reasons)
    {
        if (reasons is null) return;
        string label = $"Autosave {string.Join(", ", reasons)}";
        try
        {
            (RulesetSavePayload payload, SaveDescription description) = _capture();
            _taken = new(label, payload, description);
            _sign = SignSeconds;
        }
        // Nobody asked for this save, so a game that can't be taken as it stands plays on; the Host reports why.
        catch (Exception error) { _taken = new(label, null, null, error.ToString()); }
    }
}
