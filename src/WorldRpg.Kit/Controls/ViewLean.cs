namespace WorldRpg.Kit.Controls;

/// <summary>How far a drawn view leans off the look it follows, in degrees: up, to the right, and tipped clockwise.</summary>
public readonly record struct ViewLean(double PitchDegrees, double YawDegrees, double RollDegrees)
{
    public static ViewLean operator +(ViewLean a, ViewLean b) => new(a.PitchDegrees + b.PitchDegrees, a.YawDegrees + b.YawDegrees, a.RollDegrees + b.RollDegrees);
    public static ViewLean operator *(ViewLean lean, double scale) => new(lean.PitchDegrees * scale, lean.YawDegrees * scale, lean.RollDegrees * scale);

    /// <summary>The lean <paramref name="share"/> (0 to 1) of the way from one to another.</summary>
    public static ViewLean Lerp(ViewLean from, ViewLean to, double share) => from * (1d - share) + to * share;
}
