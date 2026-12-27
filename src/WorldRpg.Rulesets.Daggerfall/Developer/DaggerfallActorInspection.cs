using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using static WorldRpg.Rulesets.Daggerfall.DaggerfallDeveloperReplies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The developer's actor commands (<c>actor.inspect</c>, <c>actor.trace</c>, <c>ai.freeze</c> and the per-actor
/// overrides). Inspection reads the live components and the behaviour owners' latest evidence and keeps nothing of its
/// own; the trace and the overrides live on <see cref="DaggerfallEnemyBehaviorModule"/>, which reads them at its inputs.
/// </summary>
/// <param name="equipment">An actor's equipment, read from its live facade.</param>
/// <param name="team">The team an actor fights for now, quest overrides included.</param>
/// <param name="step">The latest admitted simulation step, null before the first.</param>
/// <param name="activities">What each actor is doing now.</param>
internal sealed class DaggerfallActorInspection(ActorsState actors, PlayerControlState player, DaggerfallActorRoster roster,
    DaggerfallEnemySenses senses, DaggerfallEnemyBehaviorModule behavior, DaggerfallEnemyMagicModule magic,
    DaggerfallCasting casting, DaggerfallCombatRules combat, DaggerfallEffectLifecycle effects,
    Func<long, EquipmentRead?> equipment, Func<long, string?> team, Func<ulong?> step, DaggerfallActorActivities activities,
    DaggerfallDefinitions? definitions = null, DaggerfallNpcRegistry? npcs = null, DaggerfallNames? names = null,
    Func<ulong>? worldSocialSeed = null, DaggerfallSocialState? socialState = null,
    DaggerfallSocialConsequences? socialConsequences = null, DaggerfallIntroductions? introductions = null,
    DaggerfallActorLedger? actorLedger = null, Func<DaggerfallSiteRecord?>? activeSite = null,
    DaggerfallGuardPosts? guardPosts = null, Func<DaggerfallSiteProfile>? activeSiteProfile = null,
    Func<DaggerfallSiteId, IReadOnlyList<DaggerfallPopulationPlacement>>? exteriorPlacements = null,
    IPosedActorBodies? posed = null, Action<Rusty.Engine.Entities.Actor>? kill = null)
    : IDeveloperActorCommands
{
    /// <summary>How far <c>target</c> and <c>nearest</c> look for an actor.</summary>
    private const float PickRange = 40F;
    /// <summary>How far to either side of the player's facing an actor may stand and still be <c>target</c>: 15 degrees.</summary>
    private const float TargetCone = .966F;

    public DebugCommandResult Inspect(string actor)
    {
        if (Resolve(actor) is not { } found) return Refused(Unresolved(actor));
        return Json(w => WriteActor(w, found));
    }

    public DebugCommandResult Trace(string actor)
    {
        if (actor == "off")
        {
            behavior.Trace.Follow(null);
            return DebugCommandResult.Success("Decision trace off.");
        }
        if (Resolve(actor) is not { } found) return Refused(Unresolved(actor));
        behavior.Trace.Follow(found.DurableId);
        return Json(w => WriteTrace(w, found.DurableId));
    }

    public DebugCommandResult Freeze(string state)
    {
        if (OnOff(state) is not { } on) return Refused("ai.freeze takes on or off.");
        behavior.Overrides.Frozen = on;
        return DebugCommandResult.Success(on ? "Every enemy holds still for this run." : "Enemies act again.");
    }

    public DebugCommandResult Passive(string actor, string state) => Toggle(actor, state, "passive", behavior.Overrides.SetPassive);

    public DebugCommandResult Kill(string actor)
    {
        if (kill is null) return Refused("Nothing here kills an actor.");
        if (Resolve(actor) is not { } found) return Refused(Unresolved(actor));
        if (found.IsDefeated) return Refused($"{Name(found)} is already dead.");
        kill(found.Actor);
        return DebugCommandResult.Success($"{Name(found)} is killed.");
    }

    public DebugCommandResult Hostile(string actor, string state) => Toggle(actor, state, "hostile", behavior.Overrides.SetHostile);

    public DebugCommandResult ForceState(string actor, string state)
    {
        if (Resolve(actor) is not { } found) return Refused(Unresolved(actor));
        if (state == "off")
        {
            behavior.Overrides.Force(found.DurableId, null);
            return DebugCommandResult.Success($"{Name(found)} chooses its own maneuvers again.");
        }
        if (!Enum.TryParse(state, ignoreCase: true, out PursuitState forced) || !DaggerfallEnemyOverrides.ForcibleStates.Contains(forced))
            return Refused($"STATE is one of {string.Join(", ", DaggerfallEnemyOverrides.ForcibleStates)} or off.");
        behavior.Overrides.Force(found.DurableId, forced);
        return DebugCommandResult.Success($"{Name(found)} is held in {forced} for this run.");
    }

    public DebugCommandResult Target(string actor, string target)
    {
        if (Resolve(actor) is not { } found) return Refused(Unresolved(actor));
        if (target == "off")
        {
            behavior.Overrides.SetTarget(found.DurableId, null);
            return DebugCommandResult.Success($"{Name(found)} chooses its own target again.");
        }
        long chosen;
        if (target == "player") chosen = DaggerfallActorIdentity.PlayerEntityId;
        else if (Resolve(target) is { } other && other.DurableId != found.DurableId) chosen = other.DurableId;
        else return Refused($"TARGET is player, another live actor's id, target, nearest or off; '{target}' is none of them.");
        behavior.Overrides.SetTarget(found.DurableId, chosen);
        return DebugCommandResult.Success($"{Name(found)} pursues {chosen} for this run.");
    }

    public DebugCommandResult StrikeBeats(string kind, string beats)
    {
        string named = Resolve(kind) is { } found && roster.Definitions.TryGetValue(found.DurableId, out DaggerfallActorDefinition? definition) ? definition.Id.Value : kind;
        if (!roster.Definitions.Values.Any(value => value.Id.Value == named) && definitions?.Actors.Keys.Any(id => id.Value == named) != true)
            return Refused($"KIND is an actor definition such as orc, an actor id, target or nearest; '{kind}' is none of them.");
        if (beats == "show")
            return DebugCommandResult.Success(activities.Tried.For(named) is { } now ? $"{named} strikes in {now}." : $"{named} strikes in the tuning's beats.");
        if (beats == "off")
        {
            activities.Tried.Try(named, null);
            return DebugCommandResult.Success($"{named} strikes in the tuning's beats again.");
        }
        if (!DaggerfallTriedStrike.TryParse(beats, out DaggerfallTriedStrike tried))
            return Refused("BEATS is WINDUP/HOLD/RELEASE/RECOVERY/IDLE in seconds, the release above 0 and the idle one time or a range, e.g. 0.55/0.25/0.12/0.4/1.2-2; off or show.");
        activities.Tried.Try(named, tried);
        return DebugCommandResult.Success(FormattableString.Invariant($"{named} strikes in {tried} for this run: a blow lands {tried.Beats.ImpactSeconds:0.##} s after it begins."));
    }

    private DebugCommandResult Toggle(string actor, string state, string name, Action<long, bool> set)
    {
        if (Resolve(actor) is not { } found) return Refused(Unresolved(actor));
        if (OnOff(state) is not { } on) return Refused($"actor.{name} takes an actor and on or off.");
        set(found.DurableId, on);
        return DebugCommandResult.Success($"{Name(found)} is {(on ? "" : "no longer ")}{name} for this run.");
    }

    private static bool? OnOff(string state) => state switch { "on" => true, "off" => false, _ => null };

    /// <summary>An actor by durable id, the live one most nearly ahead of the player (<c>target</c>), or the live one nearest the player (<c>nearest</c>).</summary>
    internal ActorState? Resolve(string actor)
    {
        IEnumerable<ActorState> others = actors.All.Where(value => value.DurableId != actors.Player.DurableId);
        if (long.TryParse(actor, out long id))
            return id != actors.Player.DurableId && actors.TryGet(id, out ActorState found) ? found : null;
        if (player.Position is not { } standing) return null;
        Vector3 feet = standing.ToVector();
        IEnumerable<ActorState> near = others.Where(value => !value.IsDefeated && Vector3.Distance(value.Position.ToVector(), feet) <= PickRange);
        if (actor == "nearest") return near.MinBy(value => Vector3.DistanceSquared(value.Position.ToVector(), feet));
        if (actor != "target") return null;
        Vector3 forward = ActorHeading.Forward(player.YawRadians);
        return near.Select(value => (Actor: value, Facing: Bearing(value.Position.ToVector() - feet, forward)))
            .Where(pair => pair.Facing >= TargetCone).OrderByDescending(pair => pair.Facing).Select(pair => pair.Actor).FirstOrDefault();
    }

    /// <summary>The cosine between the player's facing and the way to an actor, on the level.</summary>
    private static float Bearing(Vector3 toward, Vector3 forward)
    {
        toward.Y = forward.Y = 0;
        return toward.LengthSquared() < 1e-6F ? 1F : Vector3.Dot(Vector3.Normalize(toward), Vector3.Normalize(forward));
    }

    private static string Unresolved(string actor) =>
        $"No live actor answers to '{actor}': give an actor id, target (the one the player faces, within 15 degrees and {PickRange:0} m) or nearest.";

    private string Name(ActorState actor) =>
        roster.Definitions.TryGetValue(actor.DurableId, out DaggerfallActorDefinition? definition) ? $"{definition.Id.Value} {actor.DurableId}" : $"actor {actor.DurableId}";

    private void WriteActor(Utf8JsonWriter w, ActorState actor)
    {
        long id = actor.DurableId;
        roster.Definitions.TryGetValue(id, out DaggerfallActorDefinition? definition);
        w.WriteStartObject();
        w.WriteNumber("durableId", id);
        w.WriteNumber("entityId", actor.Actor.Entity.Value);
        w.WriteString("kind", actor.Actor.TypeId.Value);
        w.WriteBoolean("defeated", actor.IsDefeated);
        if (definition is not null)
        {
            w.WriteStartObject("definition");
            w.WriteString("id", definition.Id.Value); w.WriteString("kind", definition.Kind);
            if (definition.TemplateId is { } templateId) w.WriteString("template", templateId); else w.WriteNull("template");
            if (definition.SpawnerId is { } spawnerId) w.WriteString("spawner", spawnerId); else w.WriteNull("spawner");
            if (definition.MobileId is { } mobile) w.WriteNumber("mobileId", mobile); else w.WriteNull("mobileId");
            if (definition.Level is { } level) w.WriteNumber("level", level); else w.WriteNull("level");
            w.WriteString("career", definition.Career); w.WriteString("action", definition.ActionId); w.WriteString("team", definition.Team);
            w.WriteEndObject();
        }
        else w.WriteNull("definition");
        if (actor.Actor.TryGet<ActorInstanceIdentity>(out ActorInstanceIdentity? identity))
        {
            w.WriteStartObject("identity");
            w.WriteString("spawner", identity.SpawnerId);
            w.WriteString("template", identity.TemplateId);
            w.WriteString("gender", ActorGenderFormat.Slug(identity.Gender));
            w.WriteString("race", identity.Race);
            w.WriteString("faction", identity.FactionId);
            w.WriteEndObject();
        }
        else w.WriteNull("identity");
        Vector(w, "position", actor.Position.ToVector());
        w.WriteNumber("headingDegrees", actor.HeadingYawRadians * 180 / Math.PI);
        if (player.Position is { } standing) w.WriteNumber("distanceToPlayer", Vector3.Distance(actor.Position.ToVector(), standing.ToVector()));
        // A body drawn on a skeleton: the world box its posed parts fill, its bulkiest part's place, and each part's joint and box.
        if (posed?.Posed(actor.DurableId) is { } body)
        {
            w.WriteStartObject("posedBody");
            Vector(w, "minimum", body.Minimum);
            Vector(w, "maximum", body.Maximum);
            Vector(w, "core", body.Core);
            w.WriteStartArray("parts");
            for (int part = 0; part < body.Parts.Count; part++)
            {
                w.WriteStartObject();
                w.WriteString("bone", body.Parts[part].Bone);
                Vector(w, "joint", body.Parts[part].Pose.Translation);
                Vector(w, "minimum", body.PartBounds[part].Minimum);
                Vector(w, "maximum", body.PartBounds[part].Maximum);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteStartObject("stats");
        foreach (StatCapture stat in StatsComponentCapture.Capture(actor.Stats).Stats.OrderBy(stat => stat.Id, StringComparer.Ordinal))
            w.WriteNumber(stat.Id, actor.Stats.GetStat(StatId.Parse(stat.Id)).Value);
        w.WriteEndObject();
        w.WriteStartObject("tracks");
        foreach (var (trackId, track) in actor.Stats.Tracks.OrderBy(pair => pair.Key.Value, StringComparer.Ordinal))
        {
            w.WriteStartObject(trackId.Value); w.WriteNumber("current", track.Current); w.WriteNumber("maximum", track.Maximum.Value); w.WriteEndObject();
        }
        w.WriteEndObject();

        w.WriteStartArray("effects");
        foreach (DaggerfallActiveEffect effect in effects.Active.Where(effect => effect.Context.Target.Value == checked((ulong)id)))
        {
            w.WriteStartObject(); w.WriteString("key", effect.Definition.Key); w.WriteString("settings", effect.Settings);
            w.WriteString("element", effect.Element); w.WriteNumber("stacks", effect.Stacks); w.WriteEndObject();
        }
        w.WriteEndArray();
        ActorControlRestrictions controls = effects.ControlsFor(id);
        w.WriteStartObject("controls"); w.WriteBoolean("movementRestricted", controls.Movement); w.WriteBoolean("attacksRestricted", controls.PhysicalAttacks); w.WriteEndObject();

        w.WriteStartObject("equipment");
        if (equipment(id) is { } worn)
            foreach (WorldRpg.Kit.Inventory.EquipmentAssignment assignment in worn.Assignments)
                w.WriteString(assignment.Slot.Value, assignment.Item.Definition.Value);
        w.WriteEndObject();

        w.WriteStartObject("disposition");
        if (definition is not null) w.WriteBoolean("hostile", senses.IsHostile(id, definition));
        w.WriteString("team", team(id));
        w.WriteBoolean("pacified", behavior.IsPacified(id));
        if (actor.Actor.TryGet<DaggerfallEnemyPerceptionMemory>(out DaggerfallEnemyPerceptionMemory? memory))
        {
            w.WriteBoolean("forcedHostile", memory.ForcedHostile); w.WriteBoolean("languagePacified", memory.LanguagePacified);
            w.WriteBoolean("magicallyPacified", memory.MagicallyPacified); w.WriteBoolean("passive", memory.Passive);
            w.WriteBoolean("detected", memory.Detected); w.WriteBoolean("encounteredPlayer", memory.HasEncounteredPlayer);
            w.WriteBoolean("lairTruce", memory.LairTruce); w.WriteBoolean("factionInfighting", memory.FactionInfighting);
        }
        w.WriteEndObject();

        ActorActivity activity = activities.Now(actor);
        w.WriteStartObject("activity");
        w.WriteString("kind", activity.Kind.ToString()); w.WriteNumber("sequence", activity.Sequence);
        w.WriteNumber("startedStep", activity.StartedStep); w.WriteNumber("steps", activity.Steps); w.WriteNumber("variant", activity.Variant);
        w.WriteEndObject();
        WriteBehavior(w, actor, memory);
        WriteAttack(w, actor);
        WriteSpells(w, actor, definition);
        WriteSocial(w, actor);
        WriteWatch(w, actor, definition);
        if (actor.Actor.TryGet<WanderMemoryComponent>(out WanderMemoryComponent? wander))
        {
            w.WriteStartObject("wander");
            w.WriteString("state", wander.State.ToString()); w.WriteNumber("waypoint", wander.WaypointIndex);
            w.WriteNumber("idleSeconds", wander.IdleRemainingSeconds); w.WriteNumber("navigationFailures", wander.NavigationFailures);
            if (wander.Target is { } goal) Vector(w, "goal", goal.ToVector());
            w.WriteBoolean("staged", wander.Route is not null);
            w.WriteEndObject();
        }
        w.WriteStartArray("overrides");
        foreach (string active in behavior.Overrides.On(id)) w.WriteStringValue(active);
        w.WriteEndArray();
        w.WriteBoolean("traced", behavior.Trace.ActorId == id);
        w.WriteEndObject();
    }

    private void WriteBehavior(Utf8JsonWriter w, ActorState actor, DaggerfallEnemyPerceptionMemory? memory)
    {
        long id = actor.DurableId;
        w.WriteStartObject("behavior");
        if (actor.Actor.TryGet<PursuitMemoryComponent>(out PursuitMemoryComponent? pursuit))
        {
            w.WriteString("pursuit", pursuit.State.ToString()); w.WriteNumber("navigationFailures", pursuit.NavigationFailures);
            if (pursuit.LastKnownPosition is { } known) Vector(w, "lastKnownTarget", known.ToVector());
        }
        if (behavior.LastEvidence.TryGetValue(id, out EnemyBehaviorEvidence? evidence))
        {
            w.WriteString("decided", evidence.State.ToString());
            if (evidence.Target is { } target) w.WriteNumber("target", target.DurableId); else w.WriteNull("target");
            if (evidence.Navigation is { } navigation) w.WriteString("navigation", navigation.Outcome.ToString());
            if (evidence.Route is { } route) w.WriteString("route", route);
        }
        if (behavior.LastPerception.TryGetValue(id, out DaggerfallEnemyPerceptionDecision? perception))
        {
            w.WriteStartObject("perception");
            w.WriteBoolean("inSight", perception.InSight); w.WriteBoolean("inEarshot", perception.InEarshot);
            w.WriteBoolean("detected", perception.Detected); w.WriteBoolean("pacified", perception.Pacified);
            w.WriteBoolean("blockedByIllusion", perception.BlockedByIllusion);
            w.WriteEndObject();
        }
        if (behavior.LastSenses.TryGetValue(id, out DaggerfallEnemyPerceptionSource? source))
        {
            w.WriteNumber("sightRadius", source.SightRadius + source.SightModifier);
            w.WriteNumber("hearingRadius", source.HearingRadius + source.HearingModifier);
        }
        if (memory is not null)
        {
            DaggerfallEnemyMotorMemory motor = memory.Motor;
            w.WriteStartObject("motor");
            w.WriteBoolean("advance", motor.Advance); w.WriteNumber("advanceSeconds", motor.AdvanceTimer);
            w.WriteBoolean("strafe", motor.Strafe); w.WriteNumber("strafeSeconds", motor.StrafeTimer);
            w.WriteNumber("strafeDirection", motor.StrafeDirection); w.WriteBoolean("retreating", motor.Retreating);
            w.WriteNumber("retreatMultiplier", motor.RetreatMultiplier); w.WriteNumber("decisions", motor.Decision);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private void WriteAttack(Utf8JsonWriter w, ActorState actor)
    {
        w.WriteStartObject("attack");
        double? reach = combat.ReachOf(actor.DurableId);
        if (reach is { } value) w.WriteNumber("reach", value); else w.WriteNull("reach");
        if (player.Position is { } standing
            && combat.EnemyAttackAtDistance(actor.DurableId, DaggerfallActorIdentity.PlayerEntityId,
                Vector3.Distance(actor.Position.ToVector(), standing.ToVector())) is { } atPlayer)
        {
            w.WriteNumber("reachAtPlayer", atPlayer.Reach); w.WriteBoolean("rangedAtPlayer", atPlayer.Ranged);
        }
        if (actor.Actor.TryGet<WorldRpg.Kit.Combat.AttackState>(out WorldRpg.Kit.Combat.AttackState? attack))
        {
            ulong now = step() ?? 0;
            w.WriteBoolean("ready", attack.Pending is null && attack.ReadyAtStep <= now);
            w.WriteNumber("readyAtStep", attack.ReadyAtStep); w.WriteNumber("step", now);
            w.WriteNumber("cooldownSteps", attack.ReadyAtStep > now ? attack.ReadyAtStep - now : 0);
            w.WriteBoolean("swinging", attack.Pending is not null);
        }
        w.WriteEndObject();
    }

    private void WriteSpells(Utf8JsonWriter w, ActorState actor, DaggerfallActorDefinition? definition)
    {
        w.WriteStartObject("spells");
        w.WriteBoolean("casting", casting.HasPending(actor.DurableId));
        if (actor.Stats.TryGetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value), out Track? magicka)) w.WriteNumber("magicka", magicka.Current);
        if (definition is not null && player.Position is { } standing)
            w.WriteBoolean("rangedReady", magic.HasRangedSpellReady(actor, new PursuitTarget(DaggerfallActorIdentity.PlayerEntityId, standing),
                Vector3.Distance(actor.Position.ToVector(), standing.ToVector())));
        if (magic.LastEvidence.TryGetValue(actor.DurableId, out DaggerfallEnemySpellEvidence? last))
        {
            w.WriteStartObject("last");
            w.WriteString("spell", last.SpellKey); w.WriteString("target", last.Target.ToString());
            w.WriteString("outcome", last.Outcome.ToString()); w.WriteNumber("step", last.SimulationStep);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static string? EffectiveFamilyId(ActorState actor)
    {
        if (actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? overlay))
            return !string.IsNullOrWhiteSpace(overlay.FamilyId) ? overlay.FamilyId : null;
        return actor.Actor.TryGet<ActorPersonComponent>(out ActorPersonComponent? person)
            && !string.IsNullOrWhiteSpace(person.Snapshot.FamilyId)
                ? person.Snapshot.FamilyId
                : null;
    }

    private void WriteWatch(Utf8JsonWriter w, ActorState actor, DaggerfallActorDefinition? definition)
    {
        if (guardPosts is null)
            return;
        DaggerfallNpc? npc = npcs is not null && npcs.TryGet(actor.DurableId, out DaggerfallNpc? regNpc) ? regNpc : null;
        bool isGuard = (npc is not null && string.Equals(npc.Role, "guard", StringComparison.OrdinalIgnoreCase))
            || definition is { Capabilities.CityWatchArrest: true }
            || definition is { MobileId: 146 };
        if (!isGuard)
            return;

        DaggerfallSiteRecord? site = activeSite?.Invoke();
        DaggerfallSiteProfile? profile = activeSiteProfile?.Invoke();
        IReadOnlyList<DaggerfallPopulationPlacement> placements = site is not null && exteriorPlacements is not null
            ? exteriorPlacements(site.Id)
            : [];
        DaggerfallGuardLiveryResolution resolved = guardPosts.ResolveForLiveGuard(actor.DurableId, site, profile, npc, placements);

        w.WriteStartObject("watch");
        w.WriteString("tier", resolved.WatchTier.ToString());
        w.WriteString("tierLabel", resolved.WatchTierLabel);
        w.WriteString("postKind", resolved.PostKind.ToString());
        w.WriteString("postLabel", resolved.PostLabel);
        w.WriteBoolean("isOfficer", resolved.IsOfficer);
        w.WriteBoolean("usesLiegeLivery", resolved.UsesLiegeLivery);
        w.WriteBoolean("isOccupyingGarrison", resolved.IsOccupyingGarrison);
        w.WriteNumber("localRegion", resolved.LocalRegion);
        w.WriteString("localRegionName", resolved.LocalRegionName);
        w.WriteNumber("liveryRegion", resolved.LiveryRegion);
        if (resolved.LiveryFactionId is int lfid) w.WriteNumber("liveryFactionId", lfid); else w.WriteNull("liveryFactionId");
        w.WriteString("liveryOwner", resolved.LiveryOwnerName);
        w.WriteString("liverySlug", resolved.LiverySlug);
        w.WriteString("liveryKey", resolved.LiveryKey);
        w.WriteString("liveryTintHex", DaggerfallHeraldry.Hex(resolved.LiveryTint));
        WriteLiveryPalette(w, "heraldry", resolved.Palette);
        w.WriteEndObject();
    }

    internal static void WriteLiveryPalette(Utf8JsonWriter w, string propertyName, DaggerfallLiveryPalette? palette)
    {
        if (palette is null)
        {
            w.WriteNull(propertyName);
            return;
        }
        w.WriteStartObject(propertyName);
        w.WriteString("armsId", palette.ArmsId);
        w.WriteString("blazon", palette.Blazon);
        w.WriteString("division", palette.Division);
        w.WriteString("fieldTincture", palette.FieldTincture);
        w.WriteString("primaryHex", palette.PrimaryHex);
        w.WriteString("secondaryTincture", palette.SecondaryTincture);
        w.WriteString("secondaryHex", palette.SecondaryHex);
        w.WriteString("charge", palette.Charge);
        w.WriteString("chargeTincture", palette.ChargeTincture);
        w.WriteString("accentHex", palette.AccentHex);
        w.WriteString("liveryTincture", palette.LiveryTincture);
        w.WriteString("liveryHex", palette.LiveryHex);
        w.WriteEndObject();
    }

    private void WriteSocial(Utf8JsonWriter w, ActorState actor)
    {
        string? familyId = EffectiveFamilyId(actor);
        if (familyId is null && !actor.Actor.Has<ActorPersonComponent>())
            return;

        DaggerfallHouseholdScope scope = DaggerfallHouseholds.ScopeOf(familyId);
        ulong seed = worldSocialSeed?.Invoke() ?? 0UL;
        string? label = DaggerfallHouseholds.FormatLabel(
            familyId,
            definitions,
            names is not null ? names.Surname : null,
            names is not null ? (bank, id) => names.FirstName(bank, false, id) : null,
            seed);

        w.WriteStartObject("social");
        DaggerfallNpc? npc = npcs is not null && npcs.TryGet(actor.DurableId, out DaggerfallNpc? regNpc) ? regNpc : null;
        if (actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? routineOverlay)
            && (routineOverlay.IsSleeping || routineOverlay.AwakenedByIntruder))
        {
            w.WriteBoolean("sleeping", routineOverlay.IsSleeping);
            w.WriteBoolean("awakenedByIntruder", routineOverlay.AwakenedByIntruder);
        }
        string? displayName = actor.Actor.TryGet<ActorPersonComponent>(out ActorPersonComponent? personComp)
            ? personComp.Snapshot.DisplayName
            : npc?.DisplayName;
        if (!string.IsNullOrWhiteSpace(displayName)) w.WriteString("displayName", displayName); else w.WriteNull("displayName");
        if (familyId is not null) w.WriteString("familyId", familyId); else w.WriteNull("familyId");
        if (label is not null) w.WriteString("householdLabel", label); else w.WriteNull("householdLabel");
        w.WriteString("scope", scope switch
        {
            DaggerfallHouseholdScope.Dynasty => "dynasty",
            DaggerfallHouseholdScope.GreatHouse => "great-house",
            DaggerfallHouseholdScope.Local => "local",
            _ => "none",
        });

        DaggerfallSiteRecord? site = activeSite?.Invoke();
        int householdStanding = socialConsequences is not null && familyId is not null
            ? socialConsequences.HouseholdStandingDelta(familyId, site)
            : 0;
        DaggerfallHouseholdSnapshot householdSnap = default;
        bool hasHouseholdSnap = socialConsequences is not null
            && familyId is not null
            && socialConsequences.TryGetHouseholdSnapshot(familyId, out householdSnap);
        int persistentHouseholdStanding = hasHouseholdSnap ? householdSnap.StandingDelta : 0;
        bool feudActive = hasHouseholdSnap && householdSnap.FeudActive;
        int? mourningUntilDay = hasHouseholdSnap ? householdSnap.MourningUntilDay : null;
        int lastUpdatedDay = hasHouseholdSnap ? householdSnap.LastUpdatedDay : 0;
        bool inBloodFeud = npc is not null && introductions is not null && introductions.IsInBloodFeud(npc, site);
        if (socialState is not null && npc is not null)
        {
            DaggerfallFactionReaction reaction = socialState.ReactionForNpc(npc);
            string? factionName = reaction.FactionId > 0 && definitions is not null
                && definitions.Factions.Factions.TryGetValue(reaction.FactionId, out DaggerfallFactionDefinition? factionDef)
                    ? factionDef.Name
                    : null;
            w.WriteStartObject("reaction");
            w.WriteNumber("factionId", reaction.FactionId);
            if (!string.IsNullOrWhiteSpace(factionName)) w.WriteString("factionName", factionName); else w.WriteNull("factionName");
            w.WriteNumber("factionReputation", reaction.FactionReputation);
            w.WriteNumber("personalReputation", reaction.PersonalReputation);
            w.WriteNumber("actorDisposition", reaction.ActorDisposition);
            w.WriteNumber("vouchBonus", reaction.VouchBonus);
            w.WriteNumber("total", reaction.Value);
            w.WriteNumber("householdStanding", householdStanding);
            w.WriteNumber("persistentStandingDelta", persistentHouseholdStanding);
            w.WriteBoolean("inBloodFeud", inBloodFeud);
            w.WriteBoolean("feudActive", feudActive);
            if (mourningUntilDay is int mDay) w.WriteNumber("mourningUntilDay", mDay); else w.WriteNull("mourningUntilDay");
            w.WriteNumber("lastUpdatedDay", lastUpdatedDay);
            w.WriteEndObject();
        }
        else
        {
            w.WriteNumber("householdStanding", householdStanding);
            w.WriteNumber("persistentStandingDelta", persistentHouseholdStanding);
            w.WriteBoolean("inBloodFeud", inBloodFeud);
            w.WriteBoolean("feudActive", feudActive);
            if (mourningUntilDay is int mDay) w.WriteNumber("mourningUntilDay", mDay); else w.WriteNull("mourningUntilDay");
            w.WriteNumber("lastUpdatedDay", lastUpdatedDay);
        }

        if (introductions is not null && npc is not null)
        {
            DaggerfallIntroductionAccess access = introductions.AssessAccess(npc);
            w.WriteStartObject("access");
            w.WriteString("prominence", access.Prominence.ToString());
            w.WriteBoolean("allowed", access.Allowed);
            w.WriteNumber("requiredReach", access.RequiredReach);
            w.WriteNumber("achievedReach", access.AchievedReach);
            w.WriteNumber("skillSkip", access.SocialSkillSkip);
            w.WriteNumber("homeBonus", access.HomeStandingBonus);
            w.WriteBoolean("hasDepositWaiver", introductions.HasDepositWaiverVouch(npc));
            if (access.QualifyingVouchEvaluation is { } qEval)
            {
                w.WriteString("qualifyingVouchStatus", qEval.Status.ToString());
                w.WriteNumber("qualifyingVouchAgeDays", qEval.AgeDays);
                w.WriteNumber("qualifyingVouchReachPenalty", qEval.ReachPenalty);
            }
            else
            {
                w.WriteNull("qualifyingVouchStatus");
            }
            if (!string.IsNullOrWhiteSpace(access.DenialReason)) w.WriteString("denialReason", access.DenialReason);
            else w.WriteNull("denialReason");
            w.WriteEndObject();
        }

        IReadOnlyList<ActorVouchRecord> vouches = introductions is not null
            ? introductions.ReadVouches(actor.DurableId)
            : actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? vouchOverlay)
                ? vouchOverlay.Vouches
                : [];
        w.WriteStartArray("vouches");
        foreach (ActorVouchRecord vouch in vouches)
        {
            w.WriteStartObject();
            w.WriteNumber("referrerDurableId", vouch.ReferrerDurableId);
            if (!string.IsNullOrWhiteSpace(vouch.ReferrerName)) w.WriteString("referrerName", vouch.ReferrerName); else w.WriteNull("referrerName");
            w.WriteNumber("referrerFactionId", vouch.ReferrerFactionId);
            if (!string.IsNullOrWhiteSpace(vouch.ReferrerFamilyId)) w.WriteString("referrerFamilyId", vouch.ReferrerFamilyId); else w.WriteNull("referrerFamilyId");
            w.WriteString("kind", vouch.Kind.ToString());
            w.WriteNumber("issuedDay", vouch.IssuedDay);
            if (!string.IsNullOrWhiteSpace(vouch.OriginSiteName)) w.WriteString("originSiteName", vouch.OriginSiteName); else w.WriteNull("originSiteName");
            if (introductions is not null)
            {
                DaggerfallVouchEvaluation eval = introductions.EvaluateVouch(vouch, site);
                w.WriteString("status", eval.Status.ToString());
                w.WriteBoolean("usable", eval.IsUsable);
                w.WriteNumber("ageDays", eval.AgeDays);
                if (eval.DaysUntilLapse is int remaining) w.WriteNumber("daysUntilLapse", remaining); else w.WriteNull("daysUntilLapse");
                w.WriteNumber("reachPenalty", eval.ReachPenalty);
                w.WriteNumber("standingBonus", eval.StandingBonus);
                if (!string.IsNullOrWhiteSpace(eval.Reason)) w.WriteString("reason", eval.Reason); else w.WriteNull("reason");
                if (npc is not null)
                    w.WriteBoolean("trusted", introductions.TrustsReferrer(npc, vouch));
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();

        if (actorLedger is not null)
        {
            bool hasEntry = actorLedger.TryGet(actor.DurableId, out ActorLedgerEntry? entry) && entry is not null;
            ActorOverlayComponent? overlay = actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? ov) ? ov : null;
            w.WriteStartObject("ledger");
            w.WriteBoolean("untouched", !hasEntry);
            w.WriteBoolean("met", overlay?.Met ?? entry?.Social?.Met ?? false);
            int? lastFavourDay = overlay?.LastFavourDay ?? entry?.Social?.LastFavourDay;
            if (lastFavourDay is int favourDay) w.WriteNumber("lastFavourDay", favourDay); else w.WriteNull("lastFavourDay");
            w.WriteBoolean("familyIdCleared", entry?.Social?.FamilyIdCleared ?? false);
            w.WriteNumber("personalDispositionDelta", entry?.Social?.DispositionDelta ?? 0);
            w.WriteStartArray("dirtySections");
            if (entry is not null)
            {
                if (entry.Vitals is not null) w.WriteStringValue("vitals");
                if (entry.Pose is not null) w.WriteStringValue("pose");
                if (entry.Combat is not null) w.WriteStringValue("combat");
                if (entry.Social is not null) w.WriteStringValue("social");
                if (entry.Location is not null) w.WriteStringValue("location");
                if (entry.Referral is not null) w.WriteStringValue("referral");
            }
            w.WriteEndArray();
            HashSet<string> crimes = new(StringComparer.Ordinal);
            if (overlay is not null) foreach (string c in overlay.WitnessedCrimes) crimes.Add(c);
            if (entry?.Social?.WitnessedCrimes is { Length: > 0 } savedCrimes) foreach (string c in savedCrimes) crimes.Add(c);
            w.WriteStartArray("witnessedCrimes");
            foreach (string c in crimes.OrderBy(v => v, StringComparer.Ordinal)) w.WriteStringValue(c);
            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteStartArray("localKin");
        if (familyId is not null)
        {
            foreach (ActorState other in actors.All.OrderBy(a => a.DurableId))
            {
                if (other.DurableId == actor.DurableId || other.DurableId == actors.Player.DurableId)
                    continue;
                string? otherFamily = EffectiveFamilyId(other);
                if (!StringComparer.Ordinal.Equals(familyId, otherFamily))
                    continue;
                w.WriteStartObject();
                w.WriteNumber("durableId", other.DurableId);
                string? kinName = other.Actor.TryGet<ActorPersonComponent>(out ActorPersonComponent? kinPerson)
                    ? kinPerson.Snapshot.DisplayName
                    : npcs is not null && npcs.TryGet(other.DurableId, out DaggerfallNpc? kinNpc)
                        ? kinNpc.DisplayName
                        : null;
                if (!string.IsNullOrWhiteSpace(kinName)) w.WriteString("name", kinName);
                else w.WriteNull("name");
                w.WriteEndObject();
            }
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private void WriteTrace(Utf8JsonWriter w, long actorId)
    {
        w.WriteStartObject();
        w.WriteNumber("actor", actorId);
        w.WriteNumber("capacity", DaggerfallEnemyDecisionTrace.Capacity);
        w.WriteStartArray("decisions");
        foreach (DaggerfallDecisionRecord record in behavior.Trace.Recent)
        {
            w.WriteStartObject();
            w.WriteNumber("firstStep", record.FirstStep); w.WriteNumber("lastStep", record.LastStep); w.WriteNumber("repeats", record.Repeats);
            w.WriteString("state", record.State.ToString());
            w.WriteStartArray("gates");
            foreach (DaggerfallDecisionGate gate in record.Gates)
            {
                w.WriteStartObject();
                w.WriteString("policy", gate.Policy); w.WriteString("gate", gate.Gate);
                w.WriteString("outcome", gate.Outcome.ToString()); w.WriteString("reason", gate.Reason);
                if (gate.Values.Length > 0)
                {
                    w.WriteStartObject("values");
                    foreach (DaggerfallGateValue value in gate.Values) w.WriteNumber(value.Name, value.Value);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
