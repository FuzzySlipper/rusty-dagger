using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The player's cast and a released spell's delivery: readying a known spell, recalling the last one cast from a
/// spellbook, releasing the ready spell from the eye along a direction, and delivering it by touch, around its caster
/// or where its flight meets something. A spell the player releases with harm in it goes through allies and, when the
/// attack spares them, civilians.
/// </summary>
/// <param name="eyeHeight">The player's eye above the feet.</param>
/// <param name="positions">Where the player and every gameplay-active actor stand now.</param>
/// <param name="touch">Whom a touch at its cast frame reaches.</param>
/// <param name="environment">The world environment contact queries run against now.</param>
/// <param name="passesThrough">Whether a caster's harmful spell goes through an actor, given whether it harms civilians.</param>
/// <param name="playImpact">Where a flight's impact sounds: the bundle's sequence, its element and the point.</param>
internal sealed class DaggerfallSpellRelease(DaggerfallCasting casting, DaggerfallSpellTargets targets, DaggerfallDefinitions definitions,
    ActorsState actors, DaggerfallCharacterState character, MechanicsInventoryCoordinator inventory, PresentationState presentation,
    float eyeHeight, Func<IReadOnlyDictionary<long, WorldPoint>> positions, Func<DaggerfallTouchCast, DaggerfallTouchReach> touch,
    ActorContact contact, Func<CharacterStepEnvironment> environment, Func<long, long, bool, bool> passesThrough,
    Action<long, int, Vector3> playImpact)
{
    private const int SpellbookTemplateIndex = 132;

    private string? _lastPlayerSpell;

    internal DaggerfallCastResult ReadyPlayerSpell(string key)
    {
        if (!character.KnownSpells.Contains(key))
        return casting.Refuse(actors.Player.DurableId, DaggerfallCastOutcome.UnknownSpell);
        character.RequireKnownSpell(key);
        return casting.Ready(actors.Player.DurableId, key);
    }

    /// <summary>Readies the spell a cast will release: the one ready, or else the last one cast, which a spellbook recalls.</summary>
    /// <param name="report">How a cast outcome is told to the player.</param>
    /// <param name="refused">Why a cast that cannot go was refused, in the input readout's words.</param>
    internal bool Ready(Action<DaggerfallCastOutcome> report, Action<string>? refused = null)
    {
        long player = actors.Player.DurableId;
        if (casting.ReadyFor(player) is null)
        {
            if (_lastPlayerSpell is null)
            {
                presentation.SetOutcome("You have not cast a spell yet.");
                refused?.Invoke("no spell ready");
                return false;
            }
            if (!inventory.Read().UniqueItems.Any(item => definitions.SourceTemplateFor(definitions.RequireItem(new(item.Definition.Value)))?.Index == SpellbookTemplateIndex))
            {
                presentation.SetOutcome("You need a spellbook to recast a spell.");
                refused?.Invoke("no spellbook to recast from");
                return false;
            }
            if (ReadyPlayerSpell(_lastPlayerSpell).Outcome is var readied && readied != DaggerfallCastOutcome.Ready)
            {
                report(readied);
                refused?.Invoke(Refusal(readied) ?? readied.ToString());
                return false;
            }
        }
        if (casting.ReleaseRefusal(player) is not { } refusal) return true;
        report(refusal);
        refused?.Invoke(Refusal(refusal) ?? refusal.ToString());
        return false;
    }

    // A cast refusal as the input readout words it, or null for an outcome that is no refusal (a release, a delivery).
    private static string? Refusal(DaggerfallCastOutcome outcome) => outcome switch
    {
        DaggerfallCastOutcome.InsufficientMagicka => "not enough magicka",
        DaggerfallCastOutcome.Silenced => "silenced",
        DaggerfallCastOutcome.Unready or DaggerfallCastOutcome.Cancelled => "no spell ready",
        DaggerfallCastOutcome.UnknownSpell or DaggerfallCastOutcome.SourceUnavailable => "spell not available",
        DaggerfallCastOutcome.UnsupportedEffect => "spell has unavailable effects",
        DaggerfallCastOutcome.InvalidTarget or DaggerfallCastOutcome.TargetUnavailable => "no valid target",
        _ => null,
    };

    /// <summary>The cast's windup is over: the ready spell leaves the left hand along the view.</summary>
    /// <param name="report">How a cast outcome is told to the player.</param>
    /// <param name="refused">Why a cast that got past readiness was refused as it let go (no valid touch target, silenced in its
    /// wind-up), in the input readout's words.</param>
    internal void Release(Vector3 direction, bool harmsCivilians, Action<DaggerfallCastOutcome> report, Action<string>? refused = null)
    {
        long player = actors.Player.DurableId;
        DaggerfallReadySpell? ready = casting.ReadyFor(player);
        DaggerfallCastOutcome released = ReleaseReadySpell(player, direction, harmsCivilians).Outcome;
        report(released);
        if (Refusal(released) is { } reason) refused?.Invoke(reason);
        // The spell the player set active stays ready for the next cast; what an item readied was good for one.
        if (ready is { Source: DaggerfallCastSource.Spell } chosen && casting.ReadyFor(player) is null && character.KnownSpells.Contains(chosen.SpellKey))
            casting.RestoreReadySpell(chosen with { Cost = casting.AvailableSpellCost(player, chosen.SpellKey) ?? chosen.Cost });
    }

    /// <summary>Maps a Daggerfall spell target mode onto a Rusty Worlds <see cref="Cast"/> descriptor.</summary>
    internal static Cast CastFor(DaggerfallSpellTarget target, bool harmful, double radius = 4d) => target switch
    {
        DaggerfallSpellTarget.CasterOnly => new Cast(CastTo.Oneself) { Harms = harmful, Holds = float.PositiveInfinity, HandsFree = true },
        DaggerfallSpellTarget.ByTouch => new Cast(CastTo.Somebody) { Harms = harmful, Holds = float.PositiveInfinity, HandsFree = true },
        DaggerfallSpellTarget.AreaAroundCaster => new Cast(CastTo.Around)
        {
            Harms = harmful,
            Holds = float.PositiveInfinity,
            HandsFree = true,
            Bursts = new Charge(new Attack("spell-blast", (float)radius, 0f, 0f) { As = Reaching.Blow }) { Even = true },
        },
        DaggerfallSpellTarget.AreaAtRange => new Cast(CastTo.Line)
        {
            Harms = harmful,
            Holds = float.PositiveInfinity,
            HandsFree = true,
            Bursts = new Charge(new Attack("spell-blast", (float)radius, 0f, 0f) { As = Reaching.Blow }) { Even = true },
        },
        _ => new Cast(CastTo.Line) { Harms = harmful, Holds = float.PositiveInfinity, HandsFree = true },
    };

    /// <summary>Releases the ready source at its live position. Ranged bundles await Engine collision delivery.</summary>
    internal DaggerfallCastResult ReleaseReadySpell(long casterId, Vector3 direction, bool harmsCivilians = false)
    {
        if (casting.ReadyFor(casterId) is not { } ready) return new(DaggerfallCastOutcome.Unready);
        DaggerfallSpellDefinition spell = definitions.Magic.Spells[ready.SpellKey];
        var target = DaggerfallMagicCostPolicy.TargetForRangeType(spell.RangeType);
        Cast cast = CastFor(target, spell.Effects.Any(DaggerfallMagicHarm.Harms));
        if (!positions().TryGetValue(casterId, out var origin)) return casting.Release(casterId, false);
        Vector3 eye = origin.ToVector() + Vector3.UnitY * eyeHeight;
        DaggerfallTouchReach reach = default;
        if (cast.To == CastTo.Somebody)
        {
            if (!DaggerfallSpellTargets.ValidDirection(direction)) return casting.Release(casterId, false);
            reach = touch(new(casterId, eye, Vector3.Normalize(direction), Admitted: null));
        }
        DaggerfallCastResult release = casting.Release(casterId, cast.To != CastTo.Somebody || reach.Releases,
            eye, DaggerfallSpellTargets.ValidDirection(direction) ? Vector3.Normalize(direction) : null);
        if (release.Bundle is not { } bundle) return release;
        bundle.HarmsCivilians = harmsCivilians;
        if (casterId == actors.Player.DurableId && ready.Source == DaggerfallCastSource.Spell)
            _lastPlayerSpell = ready.SpellKey;
        Func<long, bool>? passes = SpellPasses(bundle);
        switch (cast.To)
        {
            case CastTo.Oneself: return casting.Deliver(bundle, [casterId]);
            case CastTo.Somebody: return casting.Deliver(bundle, [.. reach.Targets.Where(id => passes?.Invoke(id) != true)]);
            case CastTo.Around: return casting.Deliver(bundle, targets.Area(casterId, origin.ToVector(), true, cast.Bursts?.With.Reach ?? 4d, passes: passes));
            default: return release;
        }
    }

    /// <summary>
    /// The bodies a harmful spell goes through: allies on the same side (and civilians when spared). Helpful spells
    /// pass through no one so heals and buffs still reach allies, and sourceless dungeon trap spells meet everyone.
    /// </summary>
    private Func<long, bool>? SpellPasses(DaggerfallLiveSpell bundle) =>
        bundle.CasterId is long casterId && bundle.Spell.Effects.Any(DaggerfallMagicHarm.Harms)
            ? id => passesThrough(casterId, id, bundle.HarmsCivilians) : null;

    /// <summary>Actual ranged flight callers submit their physical swept segment; Engine chooses the first collision.</summary>
    internal DaggerfallCastResult DeliverSpellImpact(DaggerfallLiveSpell bundle, Vector3 from, Vector3 to)
    {
        if (casting.CheckFlight(bundle) is { } unavailable) return unavailable;
        if (bundle.Target is not (DaggerfallSpellTarget.SingleTargetAtRange or DaggerfallSpellTarget.AreaAtRange))
            return bundle.ActionSource is not null ? casting.Deliver(bundle, []) : new(DaggerfallCastOutcome.InvalidTarget, bundle);
        Vector3 delta = to - from;
        if (!DaggerfallSpellTargets.ValidDirection(delta)) return bundle.ActionSource is not null ? casting.Deliver(bundle, []) : new(DaggerfallCastOutcome.InvalidTarget, bundle);
        Func<long, bool>? passes = SpellPasses(bundle);
        SegmentContact hit = contact.Segment(bundle.CasterId, from, to, environment(), passes);
        if (hit.Kind == ContactKind.None) return new(DaggerfallCastOutcome.Released, bundle); // Still in flight.
        playImpact(bundle.Sequence, bundle.Spell.Element, hit.Point);
        if (bundle.Target == DaggerfallSpellTarget.AreaAtRange)
            return casting.Deliver(bundle, targets.Area(bundle.CasterId, hit.Point, false, passes: passes));
        return casting.Deliver(bundle, hit.ActorId is long id ? [id] : []);
    }
}
