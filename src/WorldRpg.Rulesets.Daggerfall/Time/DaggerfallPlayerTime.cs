using Rusty.Engine;
using RustyWorlds.Time;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The world's Engine time, backed by Rusty Worlds' <see cref="PlayTime"/>. Each part of the session registers
/// once what holds the world still, which open screens hold it, what player activity takes time in a waiting
/// world, and what changes play speed. This owner applies <see cref="PlayTime.Rate"/> to Engine
/// <see cref="IGameplayTimeService"/> and never advances a clock.
/// </summary>
internal sealed class DaggerfallPlayerTime(IGameplayTimeService time)
{
    private double? _selectedRate;

    /// <summary>Shared Rusty Worlds play-time policy: holds, screens, taking actions, and speed changes.</summary>
    internal PlayTime Play { get; } = new();

    /// <summary>Whether action-driven play is holding the world still now.</summary>
    internal bool Held => Play.Waits && _selectedRate == 0d;

    /// <summary>
    /// A semantic action (a spell, an item used, moved or dropped, a transport chosen) that must spend a world step
    /// once play resumes, though it arrived while none was due.
    /// </summary>
    internal bool WorldActionPending { get; private set; }

    internal void RequestWorldAction() => WorldActionPending = true;

    /// <summary>A step was spent, or explicit elapsed time already passed, so the pending action has had its time.</summary>
    internal void ClearWorldAction() => WorldActionPending = false;

    /// <summary>Chooses action-driven play (the world waits for the player) or the ordinary running world.</summary>
    internal void Select(bool actionDriven) => Play.Waits = actionDriven;

    /// <summary>
    /// Selects the world's Engine rate from <see cref="PlayTime"/> for this update.
    /// Returns true when whether action-driven play holds the world changed.
    /// </summary>
    internal bool Update(bool actionDriven)
    {
        bool wasHeld = Held;
        Play.Waits = actionDriven;
        double rate = Play.Rate;
        if (_selectedRate != rate)
        {
            time.SetRate(rate);
            _selectedRate = rate;
        }
        return wasHeld != Held;
    }
}
