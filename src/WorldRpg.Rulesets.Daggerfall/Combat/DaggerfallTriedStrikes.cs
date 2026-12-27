namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The strike rhythms a developer tries for one run (<c>actor.strike-beats</c>), by the kind of actor that strikes in
/// them, in place of its body plan's in <see cref="DaggerfallActivityTuning"/>. Nothing here is saved.
/// </summary>
internal sealed class DaggerfallTriedStrikes
{
    private readonly Dictionary<string, DaggerfallStrikePace> _byKind = new(StringComparer.Ordinal);

    internal DaggerfallStrikePace? For(string? kind) => kind is not null && _byKind.TryGetValue(kind, out DaggerfallStrikePace tried) ? tried : null;

    internal void Try(string kind, DaggerfallStrikePace? strike)
    {
        if (strike is { } tried) _byKind[kind] = tried;
        else _byKind.Remove(kind);
    }
}
