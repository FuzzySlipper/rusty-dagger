using System.Collections;
using RustyWorlds.Walking;

namespace WorldRpg.Kit.Actors;

/// <summary>
/// The live actors as Rusty Worlds' walking reads them. Who is among them is gathered once a step; where each one stands is
/// read when it is asked, so one that has moved this step counts where it is now.
/// </summary>
/// <param name="actors">The live actors (<see cref="ActorsState.Live"/>).</param>
/// <param name="body">The room an actor's body takes.</param>
/// <param name="present">Whether an actor is out in the world, where others have to walk round them; everyone is without it.</param>
public sealed class ActorCrowd(Func<IReadOnlyList<ActorState>> actors, Func<ActorState, BodySize> body, Func<ActorState, bool>? present = null) : IReadOnlyList<Walker>
{
    private readonly List<(ActorState Actor, BodySize Body)> _about = [];
    private readonly List<ulong> _gone = [];
    private HashSet<ulong> _known = [], _before = [];
    private ulong? _gatheredAt;

    public int Count => _about.Count;

    public Walker this[int index] => Read(_about[index].Actor, _about[index].Body);

    /// <summary>The actor that <see cref="this[int]"/> gives as a walker.</summary>
    public ActorState At(int index) => _about[index].Actor;

    /// <summary>One actor as a walker.</summary>
    public Walker Of(ActorState actor) => Read(actor, body(actor));

    /// <summary>Gathers who is about on a step, once for all of them, and says who has gone since the last.</summary>
    public IReadOnlyList<ulong> Gather(ulong step)
    {
        _gone.Clear();
        if (_gatheredAt == step) return _gone;
        _gatheredAt = step;
        (_known, _before) = (_before, _known);
        _known.Clear();
        _about.Clear();
        IReadOnlyList<ActorState> live = actors();
        for (int i = 0; i < live.Count; i++)
        {
            ActorState actor = live[i];
            if (present?.Invoke(actor) == false) continue;
            _about.Add((actor, body(actor)));
            _known.Add(Id(actor));
        }
        foreach (ulong id in _before)
            if (!_known.Contains(id)) _gone.Add(id);
        return _gone;
    }

    public IEnumerator<Walker> GetEnumerator()
    {
        for (int i = 0; i < _about.Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // One that left the world within this step is out of everyone's way.
    private static Walker Read(ActorState actor, BodySize body) => actor.Actor.Store.IsAlive(actor.Actor.Entity)
        ? new(Id(actor), actor.Pose.Position.ToVector(), actor.HeadingYawRadians, body, actor.IsDefeated) : new(0, default, 0f, body, Down: true);

    private static ulong Id(ActorState actor) => checked((ulong)actor.DurableId);
}
