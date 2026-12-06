using WorldRpg.Kit.Combat;
using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Entities;
using Rusty.Engine.Interaction;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Targeting;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Dagger's debug overlay sets (world.overlays, world.overlay-on/off, inspect.targets): what the interaction query sees,
/// the people and their services, doors and portals, creatures and their senses, the site's markers, and the player's
/// body, what strikes meet of each actor (<c>bodies</c>: a splat character's posed hit boxes, any other's box), and the
/// grid walkers path on (<c>navigation</c>, <see cref="DaggerfallNavigationOverlay"/>). Each set is built from the owners' live facts at presentation (<see cref="Publish"/>, the last line of the
/// session's presentation), only while it is on, and drawn by the Engine's inspection overlays; nothing here changes
/// play. The transient <see cref="ProbeOverlaySet"/> draws the last spatial probe or clearance query run from the console.
/// </summary>
/// <param name="engine">The Engine, whose graphics publish the sets.</param>
/// <param name="dialogue">The conversation over the active site, rebuilt with each site.</param>
/// <param name="lootReach">The reach a target without its own is used at.</param>
internal sealed class DaggerfallDebugOverlays(IEngineContext engine, PlayerControlState player, FirstPersonCameraSystem camera,
    PlayerInputSystem input, ActorsState actors, DaggerfallNpcRegistry npcs, TargetingService targeting, DaggerfallActorRoster roster,
    DaggerfallEnemySenses senses, DaggerfallEnemyBehaviorModule enemyBehavior, DaggerfallCombatRules combat, DaggerfallPlayerAttack playerAttack,
    SpatialMovementSystem spatial, DaggerfallSiteCrossing sites, DaggerfallActivation activation, DaggerfallBuildingEntrance entrance,
    Func<DaggerfallDialogueService?> dialogue, double lootReach, IPosedActorBodies posed) : IDeveloperInspectionCommands
{
    internal const string InteractionOverlaySet = "interaction";
    internal const string PeopleOverlaySet = "people";
    internal const string DoorsOverlaySet = "doors";
    internal const string ActorsOverlaySet = "actors";
    internal const string MarkersOverlaySet = "markers";
    internal const string PlayerOverlaySet = "player";
    internal const string ProbeOverlaySet = "probe";
    internal const string SwingOverlaySet = "swing";
    internal const string BodiesOverlaySet = "bodies";
    internal const string NavigationOverlaySet = "navigation";
    /// <summary>How far from the player the place-wide sets draw: a town has thousands of doors and markers.</summary>
    private const float OverlayRadius = 60F;

    private static readonly IReadOnlyList<string> DaggerOverlaySets =
        [InteractionOverlaySet, PeopleOverlaySet, DoorsOverlaySet, ActorsOverlaySet, MarkersOverlaySet, PlayerOverlaySet, SwingOverlaySet, BodiesOverlaySet,
            NavigationOverlaySet];
    private readonly HashSet<string> _on = new(StringComparer.Ordinal);
    private readonly DaggerfallNavigationOverlay _navigation = new(engine.Spatial, spatial, sites, actors, enemyBehavior);

    public IReadOnlyList<string> Sets => DaggerOverlaySets;

    public bool IsOn(string name) => _on.Contains(name);

    public bool Set(string name, bool on)
    {
        if (!DaggerOverlaySets.Contains(name, StringComparer.Ordinal)) return false;
        if (on) _on.Add(name);
        else if (_on.Remove(name)) engine.Graphics.PublishOverlaySet(new(name, []));
        return true;
    }

    internal IReadOnlyList<InspectionTarget> InspectionTargets()
    {
        List<InspectionTarget> targets = [];
        if (player.Position is not WorldPoint position) return targets;
        targets.Add(new("player", OverlayPlace.World, camera.Viewpoint.ToVector())
            { Rotation = Quaternion.CreateFromYawPitchRoll(-player.YawRadians, 0, 0), Radius = 1.5F, Framing = "front" });
        if (dialogue()?.CurrentNpc() is { } npc && actors.TryGet(npc.DurableId, out ActorState? spoken))
            targets.Add(new("dialogue", OverlayPlace.World, spoken.Position.ToVector() + Vector3.UnitY) { Radius = 1.5F, Framing = "front" });
        if ((activation.Module?.InspectTargets() ?? []).Where(target => target.Kind is DaggerfallActivationTargetKind.Door or DaggerfallActivationTargetKind.Portal)
            .OrderBy(target => position.HorizontalDistanceTo(target.Position)).Select(target => (DaggerfallActivationTarget?)target).FirstOrDefault() is { } door)
            targets.Add(new("door", OverlayPlace.World, door.Position.ToVector()) { Radius = 2F, Framing = "front" });
        return targets;
    }

    /// <summary>Republishes every set that is on from the owners' facts at this presentation.</summary>
    internal void Publish()
    {
        if (_on.Count == 0 || player.Position is not WorldPoint position) return;
        foreach (string name in DaggerOverlaySets.Where(_on.Contains))
        {
            List<OverlayItem> items = [];
            switch (name)
            {
                case InteractionOverlaySet: InteractionOverlay(items); break;
                case PeopleOverlaySet: PeopleOverlay(items, position); break;
                case DoorsOverlaySet: DoorsOverlay(items, position); break;
                case ActorsOverlaySet: ActorsOverlay(items, position); break;
                case MarkersOverlaySet: MarkersOverlay(items, position); break;
                case PlayerOverlaySet: PlayerOverlay(items, position); break;
                case SwingOverlaySet: SwingOverlay(items); break;
                case BodiesOverlaySet: BodiesOverlay(items, position); break;
                case NavigationOverlaySet: _navigation.Draw(items, PlayerFeet(position)); break;
            }
            engine.Graphics.PublishOverlaySet(new(name, items.ToArray()));
        }
    }

    /// <summary>The player's feet, under the centre their position names.</summary>
    private Vector3 PlayerFeet(WorldPoint position)
    {
        var shape = spatial.CurrentController.Shape;
        return position.ToVector() - Vector3.UnitY * ((player.Motion.Stance == CharacterStance.Crouched ? shape.CrouchedHeight : shape.StandingHeight) * .5F);
    }

    /// <summary>The collision movement meets now: the admitted scene plus the live doors and supports.</summary>
    private CharacterStepEnvironment LiveCollision() => sites.Exterior.CharacterEnvironment(player.Motion);

    /// <summary>
    /// The last swing's arc: its rays' ends joined in order, since a ray from the eye is a point seen from the eye, with a
    /// marker where a ray met something, in the colour of what it met.
    /// </summary>
    private void SwingOverlay(List<OverlayItem> items)
    {
        IReadOnlyList<SwingRay> rays = playerAttack.LastSwing?.Rays ?? [];
        for (int ray = 0; ray < rays.Count; ray++)
        {
            Color color = rays[ray].Kind == ContactKind.Actor ? Ink.Hostile : rays[ray].Kind == ContactKind.World ? Ink.Refused : Ink.Query;
            items.Add(OverlayItem.Segment(OverlayPlace.World, rays[ray].From, rays[ray].To, color, onTop: true));
            if (ray > 0) items.Add(OverlayItem.Segment(OverlayPlace.World, rays[ray - 1].To, rays[ray].To, color, onTop: true));
            if (rays[ray].Kind != ContactKind.None) items.Add(OverlayItem.Marker(OverlayPlace.World, rays[ray].To, .1F, color, onTop: true));
        }
    }

    /// <summary>
    /// What a strike meets of each live actor near the player: a splat character's hit boxes where it was last drawn, each
    /// labelled with its bone, or any other's upright envelope box.
    /// </summary>
    private void BodiesOverlay(List<OverlayItem> items, WorldPoint position)
    {
        foreach (ActorState actor in actors.All)
        {
            if (actor.IsDefeated || position.HorizontalDistanceTo(actor.Position) > OverlayRadius) continue;
            if (posed.Posed(actor.DurableId) is not { } body)
            {
                ActorBodyEnvelope envelope = DaggerfallContactBody.Envelope;
                items.Add(OverlayItem.WireBox(OverlayPlace.World, actor.Position.ToVector() + Vector3.UnitY * envelope.Height * .5F,
                    new(envelope.HalfWidth, envelope.Height * .5F, envelope.HalfWidth), Quaternion.Identity, Ink.Body, onTop: true));
                continue;
            }
            foreach (PosedBodyPart part in body.Parts)
                items.Add(OverlayItem.WireBox(OverlayPlace.World, part.Pose.Translation, part.Shape.HalfExtents, part.Pose.Rotation, Ink.Hostile, onTop: true));
        }
    }

    /// <summary>The activation query's ray, and each target's point, reach and focus reason in its colour.</summary>
    private void InteractionOverlay(List<OverlayItem> items)
    {
        DaggerfallActivationModule? module = activation.Module;
        if (module?.Inspect(actors.Player.Actor.Entity, player, input.ResolveCurrentLook(player)) is not { } readout) return;
        var query = readout.Scene.Query;
        items.Add(OverlayItem.Segment(OverlayPlace.World, query.Origin, query.Origin + query.Direction * query.MaximumDistance, Ink.Query, onTop: true));
        items.Add(OverlayItem.Marker(OverlayPlace.World, query.Origin, .1F, Ink.Query, onTop: true));
        Dictionary<ulong, InteractionObservation> rows = readout.Focus.Candidates.ToArray().ToDictionary(row => row.Candidate.Target.Id);
        foreach (DaggerfallActivationTarget target in module.InspectTargets())
        {
            Vector3 point = target.Position.ToVector();
            if (Vector3.Distance(point, query.Origin) > OverlayRadius) continue;
            bool observed = rows.TryGetValue(target.QueryIdentity, out InteractionObservation row);
            string reason = observed ? row.Reason.ToString() : "unobserved";
            Color color = reason == "Ready" ? Ink.Ready : reason is "Occluded" or "OutOfReach" or "Unavailable" ? Ink.Refused : Ink.Unfocused;
            items.Add(OverlayItem.Marker(OverlayPlace.World, point, .25F, color, onTop: true));
            if (observed && row.WithinRelease)
                items.Add(OverlayItem.WireSphere(OverlayPlace.World, point, (float)(target.ReachDistance ?? lootReach), color));
            items.Add(OverlayItem.Label(OverlayPlace.World, point + Vector3.UnitY * .3F, $"{target.Label ?? target.Kind.ToString()} · {reason}", color, onTop: true));
        }
    }

    /// <summary>Each loaded person: where they stand, which way they face, and their role and services.</summary>
    private void PeopleOverlay(List<OverlayItem> items, WorldPoint at)
    {
        Dictionary<long, string> labels = (activation.Module?.InspectTargets() ?? []).Where(target => target.Kind == DaggerfallActivationTargetKind.Npc)
            .GroupBy(target => (long)target.Identity.Value).ToDictionary(group => group.Key, group => group.First().Label ?? "person");
        foreach (DaggerfallNpc npc in npcs.All.Where(npc => npc.Presence == DaggerfallNpcPresence.Active))
        {
            if (!actors.TryGet(npc.DurableId, out ActorState? actor) || at.HorizontalDistanceTo(actor.Position) > OverlayRadius) continue;
            Vector3 feet = actor.Position.ToVector();
            items.Add(OverlayItem.Segment(OverlayPlace.World, feet, feet + Vector3.UnitY * 1.8F, Ink.People));
            items.Add(OverlayItem.Segment(OverlayPlace.World, feet + Vector3.UnitY, feet + Vector3.UnitY + ActorHeading.Forward(actor.HeadingYawRadians) * .6F, Ink.People));
            string services = string.Join(", ", npc.Services.Where(service => service != "talk"));
            items.Add(OverlayItem.Label(OverlayPlace.World, feet + Vector3.UnitY * 2F,
                $"{labels.GetValueOrDefault(npc.DurableId, npc.Role)} · {npc.Role}{(services.Length > 0 ? $" · {services}" : "")}", Ink.People, onTop: true));
        }
    }

    /// <summary>Doors and portals: their point, outward normal, lock and, for a building's door, whether its entry rule opens it now.</summary>
    private void DoorsOverlay(List<OverlayItem> items, WorldPoint at)
    {
        DaggerfallDoorRuntime runtime = sites.Projection.Doors;
        Dictionary<EntityId, DaggerfallDoorView> doors = runtime.All.ToDictionary(door => door.Entity);
        foreach (DaggerfallActivationTarget target in (activation.Module?.InspectTargets() ?? [])
            .Where(target => target.Kind is DaggerfallActivationTargetKind.Door or DaggerfallActivationTargetKind.Portal))
        {
            if (at.HorizontalDistanceTo(target.Position) > OverlayRadius) continue;
            Vector3 point = target.Position.ToVector();
            string state = target.Kind == DaggerfallActivationTargetKind.Portal ? "portal" : "door";
            Color color = Ink.Ready;
            if (doors.TryGetValue(target.Entity, out DaggerfallDoorView door))
            {
                if (door.IsLocked) { state = $"locked {door.LockValue}"; color = Ink.Refused; }
                if (entrance.Door(runtime, door.Id, sites.ActiveProfile.Site) is { } building) state += building.Entry.Unlocked ? " · open now" : " · closed now";
            }
            items.Add(OverlayItem.Marker(OverlayPlace.World, point, .4F, color, onTop: true));
            if (target.SurfaceNormal is { } normal) items.Add(OverlayItem.Segment(OverlayPlace.World, point, point + normal, color, onTop: true));
            items.Add(OverlayItem.Label(OverlayPlace.World, point + Vector3.UnitY * .5F, $"{target.Label ?? state} · {state}", color, onTop: true));
        }
    }

    /// <summary>
    /// Creatures, from their last behaviour decision: melee reach; the sight and hearing radii the perception policy judged
    /// them with (the source's radius plus its modifier, sight bounded by the query's detection distance); a line to the
    /// target they pursued, red when the policy detected it, orange when only seen or heard, grey otherwise; and where
    /// navigation sends them next.
    /// </summary>
    private void ActorsOverlay(List<OverlayItem> items, WorldPoint at)
    {
        HashSet<long> people = [.. npcs.All.Select(npc => npc.DurableId)];
        foreach (ActorState actor in actors.All)
        {
            if (actor.DurableId == actors.Player.DurableId || people.Contains(actor.DurableId) || actor.IsDefeated
                || at.HorizontalDistanceTo(actor.Position) > OverlayRadius) continue;
            Vector3 centre = targeting.AimPoint(actor);
            string label = roster.Definitions.TryGetValue(actor.DurableId, out DaggerfallActorDefinition? definition) ? definition.Id.Value : "actor";
            Color color = definition is not null && senses.IsHostile(actor.DurableId, definition) ? Ink.Hostile : Ink.People;
            items.Add(OverlayItem.WireSphere(OverlayPlace.World, centre, (float)(combat.ReachOf(actor.DurableId) ?? 0), color));
            if (enemyBehavior.LastSenses.TryGetValue(actor.DurableId, out DaggerfallEnemyPerceptionSource? sensed))
            {
                items.Add(OverlayItem.WireSphere(OverlayPlace.World, centre,
                    (float)Math.Min(sensed.SightRadius + sensed.SightModifier, enemyBehavior.DetectionDistance), Ink.Senses));
                items.Add(OverlayItem.WireSphere(OverlayPlace.World, centre, (float)(sensed.HearingRadius + sensed.HearingModifier), Ink.Senses));
            }
            if (!enemyBehavior.LastEvidence.TryGetValue(actor.DurableId, out EnemyBehaviorEvidence? behavior))
            {
                items.Add(OverlayItem.Label(OverlayPlace.World, centre + Vector3.UnitY, $"{label} · no decision", color, onTop: true));
                continue;
            }
            string noticed = "";
            if (behavior.Target is { } target)
            {
                DaggerfallEnemyPerceptionDecision? perception = enemyBehavior.LastPerception.GetValueOrDefault(actor.DurableId);
                Color line = perception is { Detected: true } ? Ink.Hostile : perception is { InSight: true } or { InEarshot: true } ? Ink.Senses with { A = 1F } : Ink.Unfocused;
                // The player's body is the movement owner's, so a line to the player ends at its centre.
                Vector3 end = target.DurableId == actors.Player.DurableId ? player.Position!.Value.ToVector()
                    : actors.TryGet(target.DurableId, out ActorState? pursued) ? targeting.AimPoint(pursued) : target.Position.ToVector();
                items.Add(OverlayItem.Segment(OverlayPlace.World, centre, end, line, onTop: true));
                noticed = perception is null ? $" → {target.DurableId}"
                    : $" → {target.DurableId}{(perception.InSight ? " seen" : "")}{(perception.InEarshot ? " heard" : "")}{(perception.Detected ? " detected" : "")}";
            }
            if (behavior.Navigation is { NextWaypoint: Vector3 next })
                items.Add(OverlayItem.Segment(OverlayPlace.World, actor.Position.ToVector(), next, color));
            items.Add(OverlayItem.Label(OverlayPlace.World, centre + Vector3.UnitY, $"{label} · {behavior.State}{noticed}", color, onTop: true));
            if (TraceLine(actor.DurableId) is { } trace)
                items.Add(OverlayItem.Label(OverlayPlace.World, centre + Vector3.UnitY * 1.3F, trace, Ink.Senses with { A = 1F }, onTop: true));
        }
    }

    /// <summary>The traced actor's latest decision in one line (actor.trace): each gate as policy.gate reason, ✓ passed, ✗ refused, → chosen.</summary>
    private string? TraceLine(long actorId)
    {
        if (enemyBehavior.Trace.ActorId != actorId || enemyBehavior.Trace.Latest is not { } latest) return null;
        IEnumerable<string> overrides = enemyBehavior.Overrides.On(actorId);
        return string.Join(" · ", overrides.Select(value => $"[{value}]").Concat(latest.Gates.Select(gate =>
            $"{(gate.Outcome switch { DaggerfallGateOutcome.Refused => "✗", DaggerfallGateOutcome.Passed => "✓", _ => "→" })}{gate.Policy}.{gate.Gate} {gate.Reason}")));
    }

    /// <summary>The active profile's markers: dungeon enemies and treasure, quest markers, arrival anchors and street population.</summary>
    private void MarkersOverlay(List<OverlayItem> items, WorldPoint at)
    {
        DaggerfallSiteProfile profile = sites.Projection.Inputs;
        DaggerfallExteriorWorld exterior = sites.Exterior;
        void Add(WorldPoint marker, string label, Color color)
        {
            WorldPoint local = exterior.ProfileToLocal(marker);
            if (at.HorizontalDistanceTo(local) > OverlayRadius) return;
            items.Add(OverlayItem.Marker(OverlayPlace.World, local.ToVector(), .5F, color, onTop: true));
            items.Add(OverlayItem.Label(OverlayPlace.World, local.ToVector() + Vector3.UnitY * .4F, label, color, onTop: true));
        }
        foreach (var enemy in profile.DungeonPopulation.Enemies) Add(enemy.Position, $"enemy {enemy.Id}", Ink.Hostile);
        foreach (var treasure in profile.DungeonPopulation.Treasures) Add(treasure.Position, $"treasure {treasure.Id}", Ink.People);
        foreach (var quest in profile.QuestMarkers) Add(quest.Position, $"quest {quest.Kind} {quest.Id}", Ink.Marker);
        foreach (var anchor in profile.Anchors.Values) Add(anchor.Position, $"anchor {anchor.Id}", Ink.Query);
        foreach (var civilian in profile.Population) Add(civilian.Position, "population", Ink.Unfocused);
    }

    /// <summary>The player's standing capsule, the height a step clears, and the floor below.</summary>
    private void PlayerOverlay(List<OverlayItem> items, WorldPoint position)
    {
        var shape = spatial.CurrentController.Shape;
        Vector3 centre = position.ToVector();
        float height = player.Motion.Stance == CharacterStance.Crouched ? shape.CrouchedHeight : shape.StandingHeight;
        float reach = height * .5F - shape.Radius;
        items.Add(OverlayItem.WireSphere(OverlayPlace.World, centre + Vector3.UnitY * reach, shape.Radius, Ink.Body));
        items.Add(OverlayItem.WireSphere(OverlayPlace.World, centre - Vector3.UnitY * reach, shape.Radius, Ink.Body));
        foreach (Vector3 side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            items.Add(OverlayItem.Segment(OverlayPlace.World, centre + side * shape.Radius + Vector3.UnitY * reach, centre + side * shape.Radius - Vector3.UnitY * reach, Ink.Body));
        Vector3 feet = centre - Vector3.UnitY * (height * .5F);
        Vector3 step = feet + Vector3.UnitY * spatial.CurrentController.Surface.MaximumStepHeight;
        items.Add(OverlayItem.WireBox(OverlayPlace.World, step, new(shape.Radius, 0, shape.Radius), Quaternion.Identity, Ink.Query));
        SpatialHit floor = spatial.CastRay(centre, -Vector3.UnitY, height * 2F, LiveCollision());
        if (floor.Present)
        {
            items.Add(OverlayItem.Segment(OverlayPlace.World, centre, floor.Point, Ink.Ready, onTop: true));
            items.Add(OverlayItem.Marker(OverlayPlace.World, floor.Point, .3F, Ink.Ready, onTop: true));
        }
        else items.Add(OverlayItem.Segment(OverlayPlace.World, centre, centre - Vector3.UnitY * height * 2F, Ink.Refused, onTop: true));
        items.Add(OverlayItem.Label(OverlayPlace.World, centre + Vector3.UnitY * height * .6F,
            $"{player.Motion.Stance} · {(player.Motion.Grounded ? "grounded" : "airborne")}", Ink.Body, onTop: true));
    }

    /// <summary>
    /// Draws a spatial probe's or clearance query's answer as the transient <see cref="ProbeOverlaySet"/>: each ray to
    /// its hit (red) or its full range (green), and a clearance query's body at its target and its contacts.
    /// </summary>
    internal void PublishProbe(string json)
    {
        List<OverlayItem> items = [];
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        static Vector3 V(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
        if (root.TryGetProperty("samples", out JsonElement samples))
            foreach (JsonElement sample in samples.EnumerateArray())
            {
                Vector3 origin = V(sample.GetProperty("origin"));
                bool hit = sample.GetProperty("hit").GetBoolean();
                Vector3 end = hit ? V(sample.GetProperty("point")) : origin + V(sample.GetProperty("direction")) * sample.GetProperty("range").GetSingle();
                items.Add(OverlayItem.Segment(OverlayPlace.World, origin, end, hit ? Ink.Refused : Ink.Ready, onTop: true));
                if (hit) items.Add(OverlayItem.Marker(OverlayPlace.World, end, .08F, Ink.Refused, onTop: true));
            }
        if (root.TryGetProperty("targetFeet", out JsonElement targetFeet))
        {
            var shape = spatial.CurrentController.Shape;
            Vector3 centre = V(root.GetProperty("center")), target = V(targetFeet) + Vector3.UnitY * (root.GetProperty("bodyHeight").GetSingle() * .5F);
            bool overlapping = root.GetProperty("targetStatus").GetString() == "overlapping";
            float reach = root.GetProperty("bodyHeight").GetSingle() * .5F - shape.Radius;
            items.Add(OverlayItem.Segment(OverlayPlace.World, centre, target, Ink.Query, onTop: true));
            items.Add(OverlayItem.WireSphere(OverlayPlace.World, target + Vector3.UnitY * reach, shape.Radius, overlapping ? Ink.Refused : Ink.Ready));
            items.Add(OverlayItem.WireSphere(OverlayPlace.World, target - Vector3.UnitY * reach, shape.Radius, overlapping ? Ink.Refused : Ink.Ready));
            foreach (string contact in new[] { "sweep", "targetOverlap", "supportBelowTarget" })
                if (root.GetProperty(contact) is { } facts && facts.GetProperty("present").GetBoolean())
                {
                    Vector3 point = V(facts.GetProperty("point"));
                    items.Add(OverlayItem.Marker(OverlayPlace.World, point, .2F, contact == "supportBelowTarget" ? Ink.Ready : Ink.Refused, onTop: true));
                    items.Add(OverlayItem.Label(OverlayPlace.World, point + Vector3.UnitY * .2F, contact, contact == "supportBelowTarget" ? Ink.Ready : Ink.Refused, onTop: true));
                }
        }
        engine.Graphics.PublishOverlaySet(new(ProbeOverlaySet, items.ToArray()));
    }
}

/// <summary>The debug overlays' colours: green for what works, red for what refuses, grey for what is not in play.</summary>
internal static class Ink
{
    internal static readonly Color Ready = new(.2F, 1F, .3F, 1F), Refused = new(1F, .3F, .25F, 1F), Unfocused = new(.65F, .65F, .65F, 1F),
        Query = new(.2F, .9F, 1F, 1F), People = new(1F, .85F, .3F, 1F), Hostile = new(1F, .35F, .2F, 1F), Senses = new(1F, .6F, .2F, .35F),
        Marker = new(.85F, .4F, 1F, 1F), Body = new(.3F, .7F, 1F, 1F);
}
