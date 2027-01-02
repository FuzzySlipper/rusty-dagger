using System.Numerics;

namespace WorldRpg.Kit.Presentation;

/// <summary>
/// How fast a figure whose skin lives (its material moves of itself: fire, furnace cracks) takes on what it does: seconds to
/// flare as it strikes or is struck, to settle again, and to go out once it is dead.
/// </summary>
public sealed record LivingSkinPace(float RiseSeconds, float SettleSeconds, float DieSeconds)
{
    public void Validate()
    {
        foreach (float seconds in new[] { RiseSeconds, SettleSeconds, DieSeconds })
            if (!float.IsFinite(seconds) || seconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "A living skin takes more than 0 seconds to change.");
    }
}

/// <summary>
/// What one figure's living skin is told as it draws: how far it flares with a blow it deals, and with one it takes, and how
/// far it has gone out, each 0 to 1, and a place of its own in the skin's time, so that no two move alike.
/// </summary>
public sealed class LivingSkinState(float phase)
{
    private float flare;
    private float hurt;
    private float dead;

    public Vector4 Value => new(flare, hurt, dead, phase);

    /// <summary>It died before it was first drawn here, so it is out already.</summary>
    public void GoOut() => dead = 1F;

    public void Advance(float seconds, bool strikes, bool flinches, bool dies, LivingSkinPace pace)
    {
        flare = Toward(flare, strikes && !dies, seconds, pace);
        hurt = Toward(hurt, flinches && !dies, seconds, pace);
        // One that gets up again catches again.
        dead = Math.Clamp(dead + (dies ? seconds / pace.DieSeconds : -seconds / pace.RiseSeconds), 0F, 1F);
    }

    private static float Toward(float now, bool up, float seconds, LivingSkinPace pace) =>
        Math.Clamp(now + (up ? seconds / pace.RiseSeconds : -seconds / pace.SettleSeconds), 0F, 1F);
}
