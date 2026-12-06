using WorldRpg.Kit.Actors;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>
/// A classic attack sequence played to a strike's beats. The frames before its damage marker wind up over the wind-up,
/// the last of them but one (the coil) holds through the hold, and the last (the blow) shows for the release, so the
/// sprite strikes as the blow lands; the frames after it play over the recovery. A sequence with no marker strikes on
/// its last frame.
/// </summary>
internal static class DaggerfallStrikeFrames
{
    // The least a frame is shown, so a beat timed at nothing passes its frames at once rather than refusing them.
    private const double Instant = 1e-3;

    /// <summary>How long each visible frame of <paramref name="source"/> (its frame indices, -1 the damage marker) shows.</summary>
    internal static double[] Durations(IReadOnlyList<int> source, StrikeBeats beats)
    {
        int frames = source.Count(frame => frame != -1);
        if (frames == 0) return [];
        int marker = source.ToList().IndexOf(-1);
        // The frames shown before the blow lands, at least the first.
        int before = Math.Max(1, marker < 0 ? frames : source.Take(marker).Count(frame => frame != -1));
        double[] durations = new double[frames];
        if (before == 1) durations[0] = beats.ImpactSeconds;
        else
        {
            for (int frame = 0; frame < before - 1; frame++) durations[frame] = beats.WindUpSeconds / (before - 1);
            durations[before - 2] += beats.HoldSeconds;
            durations[before - 1] = beats.ReleaseSeconds;
        }
        int after = frames - before;
        if (after == 0) durations[frames - 1] += beats.RecoverSeconds;
        for (int frame = before; frame < frames; frame++) durations[frame] = beats.RecoverSeconds / after;
        return [.. durations.Select(duration => Math.Max(Instant, duration))];
    }
}
