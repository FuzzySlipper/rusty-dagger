using Rusty.Engine;

namespace WorldRpg.Kit.Presentation;

/// <summary>
/// The animation instance each object holds, for every crowd that draws into the same snapshots. The Engine lets an object
/// have one, and an object may pass from one figure to another between two snapshots: the people of a place get the numbers
/// of the animals of one that has just gone, or an actor takes on another look. Whoever has it now lets go of it first.
/// </summary>
public sealed class SplatObjects(Func<IAnimationService> engine)
{
    private readonly Dictionary<ulong, (AnimationInstance Instance, Action<ulong> PassedOn)> held = [];

    public IAnimationService Engine => engine();

    /// <summary>
    /// An instance of <paramref name="appearance"/> for object <paramref name="id"/>, from whoever had one there.
    /// <paramref name="passedOn"/> is told when it goes to another in its turn, while the instance still lives.
    /// </summary>
    public AnimationInstance Take(ulong id, Appearance appearance, Action<ulong> passedOn)
    {
        AnimationInstance taken;
        if (held.TryGetValue(id, out var before))
        {
            before.PassedOn(id);
            held.Remove(id);
            try { taken = Engine.ReplaceInstance(before.Instance, new(appearance, id)); }
            catch
            {
                // Nobody knows of the one that was there any more.
                before.Instance.Dispose();
                throw;
            }
        }
        else taken = Engine.CreateInstance(new(appearance, id));
        held[id] = (taken, passedOn);
        return taken;
    }

    /// <summary>Another appearance for an object whose instance the caller holds, and goes on holding.</summary>
    public AnimationInstance Change(ulong id, Appearance appearance)
    {
        var (instance, passedOn) = held[id];
        AnimationInstance changed = Engine.ReplaceInstance(instance, new(appearance, id));
        held[id] = (changed, passedOn);
        return changed;
    }

    /// <summary>Ends the instance the caller holds for an object.</summary>
    public void Release(ulong id)
    {
        if (held.Remove(id, out var last)) last.Instance.Dispose();
    }
}
