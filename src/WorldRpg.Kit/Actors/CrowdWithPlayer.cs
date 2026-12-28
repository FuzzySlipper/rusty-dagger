using System.Collections;
using RustyWorlds.Walking;

namespace WorldRpg.Kit.Actors;

/// <summary>Everyone whose body counts in Rusty Worlds' <see cref="WalkCrowd"/>: the live actors, and the player, who walks by their own rules.</summary>
/// <param name="others">The live actors.</param>
/// <param name="player">The player as a walker, read each time the crowd steps.</param>
public sealed class CrowdWithPlayer(ActorCrowd others, Func<Walker> player) : IReadOnlyList<Walker>
{
    public int Count => others.Count + 1;

    public Walker this[int index] => index == 0 ? player() : others[index - 1];

    public IEnumerator<Walker> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
