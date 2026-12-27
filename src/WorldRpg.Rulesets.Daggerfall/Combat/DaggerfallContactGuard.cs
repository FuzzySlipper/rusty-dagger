using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Input;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>What of the guard outlives a save: how tired it is, in seconds of being up it still feels, and whether it broke and hasn't had its breath back.</summary>
internal readonly record struct DaggerfallGuardSave(float Tires, bool Out)
{
    internal void Validate()
    {
        if (!float.IsFinite(Tires) || Tires < 0F) throw new ArgumentException("Saved guard tiredness must be a finite, non-negative number of seconds.");
    }
}

/// <summary>
/// The player's guard: Rusty Worlds' <see cref="Guard"/> with Dagger's numbers, stamina and hands. It is certain from the
/// front and stops nothing from behind; it costs nothing at first and then more and more, and breaks when the stamina is
/// gone. A blunt blow comes through by its share. A shield makes it cheaper and stops arrows; a weapon turns an arrow
/// only as a perfect guard, one that began to count just before the arrow came, and empty hands never do.
/// What is drawn is <see cref="Height"/>, the same number that counts. Enemies do not guard: their deflection stays
/// passive (Dodging and Agility), since actor sprites have no guard pose to show.
/// </summary>
internal sealed class DaggerfallContactGuard(DaggerfallContactInputs session, DaggerfallContactTuning tuning)
{
    private readonly Guard _guard = new();
    private GuardHands _hands;
    private bool _forbidden;

    /// <summary>Its numbers, which a developer may change while the game runs.</summary>
    internal DaggerfallGuardTuning Numbers { get; set; } = tuning.Guard;

    /// <summary>Whether the guard is up or on its way there.</summary>
    internal bool Raised => _guard.IsUp;

    /// <summary>How far up the arms are, from 0 to 1, and whether they are coming down.</summary>
    internal float Height => _guard.Height;
    internal bool Falling => _guard.Does == GuardIs.Falling;

    /// <summary>What keeps a guard that is asked for down.</summary>
    internal KeptDown KeptDown { get; private set; }

    /// <summary>Whether it was pressed since the last step.</summary>
    internal bool Pressed { get; private set; }

    /// <summary>Whether the guard needs admitted steps now, so action-driven time runs for it.</summary>
    internal bool WantsTime => _guard.WantsTime;

    /// <summary>The guard now, for the developer's readout and the playtest's.</summary>
    internal (GuardIs Does, bool Counts, float Counted, float Tired, bool Out) Read()
    {
        GuardValues values = Now().Values;
        return (_guard.Does, _guard.Counts(values), _guard.Counted, _guard.Tired(values), _guard.Out);
    }

    private static Track? StaminaOf(StatsComponent? stats) => stats?.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Stamina.Value));
    private Track? Stamina => StaminaOf(session.StatsOf(DaggerfallActorIdentity.PlayerEntityId));

    private bool HoldsShield => session.EquipmentOf(DaggerfallActorIdentity.PlayerEntityId).Assignments.Any(assignment => assignment.Slot.Value == "left-hand"
        && session.Definitions.RequireItem(new DaggerfallItemId(assignment.Item.Definition.Value)).Shield is not null);

    private GuardNow Now()
    {
        Track? stamina = Stamina;
        return new()
        {
            // A guard nobody wants costs nothing, whatever is in the hands.
            Values = Numbers.For(_guard.Wanted && HoldsShield, stamina?.Maximum.Value ?? 0d), Breath = (float)(stamina?.Current ?? 0d), Hands = _hands, Forbidden = _forbidden || stamina is null,
        };
    }

    private void Spend(float amount)
    {
        if (amount > 0F && Stamina is { } stamina) _ = stamina.Spend(Math.Min(stamina.Current, amount));
    }

    /// <summary>Takes in what became of the block action in one update.</summary>
    internal void Observe(IEnumerable<ActionEdge> edges)
    {
        foreach (ActionEdge edge in edges)
        {
            if (edge == ActionEdge.Dropped) _guard.Drops();
            else if (edge == ActionEdge.Pressed)
            {
                _guard.Press();
                Pressed = true;
            }
            else _guard.Release();
        }
    }

    /// <summary>Advances the guard one admitted step, with what the arms are at; true when it began to rise, so whatever gave way for it is over.</summary>
    internal bool Step(double seconds, bool canGuard, GuardHands hands, ulong generation, ulong simulationStep, FactBuffer<IProductFact> facts)
    {
        (_hands, _forbidden, Pressed) = (hands, !canGuard, false);
        GuardStep step = _guard.Step((float)seconds, Now());
        KeptDown = step.Kept;
        Spend(step.Spends);
        if (step.Broke) facts.Append(new PlayerGuardBrokeFact(ByBlow: false, generation, simulationStep));
        return step.Rose;
    }

    /// <summary>The arms do something else from now on: the guard is gone at once, and one still held comes up again afterwards.</summary>
    internal void Swings() => _guard.Swings();

    /// <summary>Drops held input on a focus, mode or site change, which a missed release must not keep raised. One that is up comes down as time goes on.</summary>
    internal void Neutralize()
    {
        _guard.Drops();
        (Pressed, KeptDown) = (false, KeptDown.Nothing);
    }

    /// <summary>Time passes outside admitted steps, as in a rest or on a journey: the guard comes down and rests.</summary>
    internal void Rest(double seconds)
    {
        Neutralize();
        _ = _guard.Step((float)seconds, Now());
    }

    /// <summary>
    /// A blow on the <paramref name="channel"/> reaches the player, who stands at <paramref name="at"/> and looks along
    /// <paramref name="looks"/>, from <paramref name="from"/>: the guard answers it and pays. Null when it isn't up.
    /// </summary>
    internal DaggerfallGuardAnswer? Meets(Vector3 at, Vector3 looks, Vector3 from, HarmChannelId channel, bool shot, bool weapon)
    {
        GuardNow now = Now();
        bool shield = HoldsShield;
        GuardedBlow blow = _guard.Meets(now, Guard.Off(at, looks, from), (float)(Numbers.Blow * (shield ? Numbers.Shield : 1d)));
        if (blow.Usual == GuardMet.Down) return null;
        bool perfect = blow.Usual == GuardMet.Stopped && _guard.Counted <= Numbers.Perfect && _guard.WasDown >= Numbers.PerfectAfter;
        if (shot && !shield && !(perfect && weapon)) (perfect, blow.Stops) = (false, 0F);
        else if (channel == DaggerfallHarmChannels.Blunt) blow.Stops *= (float)Numbers.Blunt;
        if (perfect || blow.Stops <= 0F) (blow.Costs, blow.Breaks) = (0F, false);
        GuardMet met = _guard.Takes(now, ref blow);
        Spend(blow.Spends);
        return new(met, blow.Stops, blow.Breaks, perfect, shield);
    }

    internal DaggerfallGuardSave Capture() => new(_guard.State.Tires, _guard.Out);

    internal void Restore(DaggerfallGuardSave saved) => _guard.State = new Guard().State with { Tires = saved.Tires, Out = saved.Out };
}
