using System.Text.Json;
using Rusty.Engine.Mechanics;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>How many dead bodies an area keeps drawn as their characters (splat bodies, fallen ragdolls) before the oldest rest.</summary>
internal sealed record DaggerfallCorpseTuning(int CharacterLimit)
{
    internal static DaggerfallCorpseTuning Default { get; } = new(8);

    internal DaggerfallCorpseTuning Validate() =>
        CharacterLimit is >= 0 and <= 256 ? this : throw new ArgumentException("An area keeps 0 to 256 bodies drawn as characters.");

    internal static DaggerfallCorpseTuning Read(JsonElement e) => new DaggerfallCorpseTuning(e.GetProperty("characterLimit").GetInt32()).Validate();
}

/// <summary>
/// A dead body that rests: it is no longer drawn as its character but as the classic corpse its record names, which the
/// refreshed art draws as the shared corpse or bone pile. It stays the same actor with the same corpse container, items,
/// durable number and quest meaning.
/// </summary>
internal sealed class DaggerfallRestedBody;

/// <summary>
/// When a body died, by the world's clock (<see cref="DaggerfallCalendar.SecondNumber"/>): its age, which a save keeps, so the
/// oldest rest first however many runs, each counting its own Engine steps from zero, they died across.
/// </summary>
internal sealed record DaggerfallBodyDeath(long WorldSecond);

/// <summary>One dead body drawn as its character: its actor, when it died by the world's clock, whether its container is empty, and whether it must stay (a quest's foe, or an authored placement, which only rests).</summary>
internal readonly record struct DaggerfallBody(long ActorId, long Death, bool Empty, bool Kept);

/// <summary>What becomes of a body past the area's limit.</summary>
internal enum DaggerfallBodyRest
{
    /// <summary>It rests as a body container holding its items, where it lay.</summary>
    Container,
    /// <summary>It held nothing and nothing keeps it: it is removed.</summary>
    Removed,
}

/// <summary>
/// Corpse handling (#11351). An area keeps at most the tuning's number of dead bodies drawn as their characters: past it
/// the oldest rest, as a body container holding their items where they lay, or, empty and kept by nothing, are removed.
/// A body that leaves with its area rests too (the site delta saves it so), so coming back shows the containers.
/// </summary>
internal static class DaggerfallCorpseRest
{
    /// <summary>
    /// One body as the limit weighs it. Its container is read only when it registered one: a body with nothing to loot
    /// has no container to read, and is empty.
    /// </summary>
    internal static DaggerfallBody Body(long actorId, long death, bool registered, Func<InventoryView> contents, bool kept)
    {
        bool empty = !registered || contents() is { Stacks.Count: 0, UniqueItems.Count: 0 };
        return new DaggerfallBody(actorId, death, empty, kept);
    }

    /// <summary>The bodies past <paramref name="limit"/>, the oldest first, and what becomes of each.</summary>
    internal static IReadOnlyList<(long ActorId, DaggerfallBodyRest Becomes)> PastLimit(IEnumerable<DaggerfallBody> characters, int limit) =>
    [
        .. characters.OrderByDescending(body => body.Death).ThenByDescending(body => body.ActorId).Skip(limit)
            .OrderBy(body => body.Death).ThenBy(body => body.ActorId)
            .Select(body => (body.ActorId, body.Empty && !body.Kept ? DaggerfallBodyRest.Removed : DaggerfallBodyRest.Container)),
    ];
}
