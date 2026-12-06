using WorldRpg.Kit.Actors;

namespace WorldRpg.Kit.Presentation;

/// <summary>
/// A strike clip's shape: how long it lasts as made, and where in it, as fractions of its length, the swing coils (its
/// turn before the blow) and makes contact.
/// </summary>
public readonly record struct StrikeClip(float Seconds, float Coil, float Contact)
{
    /// <summary>Whether it lasts some time and coils before it makes contact, both within it.</summary>
    public bool IsValid => float.IsFinite(Seconds) && Seconds > 0F && Coil >= 0F && Coil < Contact && Contact <= 1F;
}

/// <summary>
/// A strike clip played to a strike's beats: from its start to its coil over the wind-up, a breath past the coil over the
/// hold, on to its contact over the release, so it makes contact as the blow lands, and the rest over the recovery.
/// </summary>
public readonly record struct StrikePlayback(StrikeBeats Beats, StrikeClip Clip)
{
    /// <summary>
    /// How far past its coil the clip creeps through the hold, as a fraction of the clip (at most a third of the way to its
    /// contact), so the hold breathes rather than freezes.
    /// </summary>
    public const float HoldCreep = .03F;

    /// <summary>The beat being played <paramref name="seconds"/> into the strike: 0 the wind-up, 1 the hold, 2 the release, 3 the recovery, 4 past its end.</summary>
    public int BeatAt(double seconds)
    {
        double start = 0d;
        for (int beat = 0; beat < 4; beat++)
        {
            if (seconds < start + Duration(beat)) return beat;
            start += Duration(beat);
        }
        return 4;
    }

    /// <summary>The fraction of the clip shown <paramref name="seconds"/> into the strike.</summary>
    public float ClipAt(double seconds)
    {
        int beat = BeatAt(seconds);
        if (beat == 4) return 1F;
        double start = 0d;
        for (int before = 0; before < beat; before++) start += Duration(before);
        return Mark(beat) + (float)((seconds - start) / Duration(beat)) * (Mark(beat + 1) - Mark(beat));
    }

    /// <summary>The clip's speed through <paramref name="beat"/>: the stretch of it the beat plays over the beat's time; past the end, as made.</summary>
    public float Speed(int beat) => beat is >= 0 and < 4 && Duration(beat) > 0d
        ? (float)((Mark(beat + 1) - Mark(beat)) * Clip.Seconds / Duration(beat))
        : 1F;

    private double Duration(int beat) => beat switch
    {
        0 => Beats.WindUpSeconds,
        1 => Beats.HoldSeconds,
        2 => Beats.ReleaseSeconds,
        _ => Beats.RecoverSeconds,
    };

    // The clip's fraction at each beat's start, and 1 at the end.
    private float Mark(int beat) => beat switch
    {
        0 => 0F,
        1 => Clip.Coil,
        2 => Beats.HoldSeconds > 0d ? Clip.Coil + MathF.Min(HoldCreep, (Clip.Contact - Clip.Coil) / 3F) : Clip.Coil,
        3 => Clip.Contact,
        _ => 1F,
    };
}
